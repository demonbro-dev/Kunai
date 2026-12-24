using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Kunai.Infrastructure;
using Kunai.Models;
using Microsoft.Extensions.Logging;

namespace Kunai.Services
{
    public sealed partial class DownloadService
    {
        private readonly Dictionary<string, CancellationTokenSource> _waiting = [];

        // Limit idle time, never the total duration of a large file or the rate limiter's delay.
        private static async Task<HttpResponseMessage> SendWithTimeoutAsync(HttpClient client,
            HttpRequestMessage request, CancellationToken token)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
            idle.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException("Timed out waiting for response headers.", ex);
            }
        }

        private static async ValueTask<int> ReadWithTimeoutAsync(Stream stream, byte[] buffer,
            CancellationTokenSource idle, CancellationToken token)
        {
            idle.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                return await stream.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException("Timed out waiting for download data.", ex);
            }
            finally
            {
                idle.CancelAfter(Timeout.Infinite);
            }
        }

        internal static bool IsNetworkInterruption(Exception error) => error switch
        {
            HttpRequestException
            {
                StatusCode: null, HttpRequestError: HttpRequestError.ConnectionError
                or HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded
            } => true,
            HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded } => true,
            IOException { InnerException: SocketException } or SocketException or TimeoutException => true,
            _ => false,
        };

        // A network wait keeps its place in the notification batch but releases the connection
        // slot. A virtual adapter can keep Windows "online" through a real outage, so also retry
        // on a timer when the availability signal never arrives.
        private async Task WaitForNetworkAsync(DownloadMission mission)
        {
            if (!ActiveMissions.Contains(mission) || mission.State != MissionState.Downloading)
            {
                _notifications.OnMissionFinished(mission, MissionOutcome.Cancelled);
                return;
            }

            using var wait = new CancellationTokenSource();
            _waiting.Add(mission.Id, wait);
            mission.BytesPerSecond = 0;
            mission.ReceivedBytes = CompletedBytes(mission, mission.TotalBytes);
            mission.State = MissionState.WaitingForNetwork;
            RaiseMissionUpdated(mission);
            _logger.LogInformation("Waiting for network to resume {FileName}.", mission.FileName);

            var online = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnChange(object? sender, NetworkAvailabilityEventArgs args)
            {
                if (args.IsAvailable)
                {
                    online.TrySetResult();
                }
            }

            try
            {
                NetworkChange.NetworkAvailabilityChanged += OnChange;
                var seconds = Math.Min(60, 10 << Math.Min(3, mission.NetworkWaitCount++));
                await online.Task.WaitAsync(TimeSpan.FromSeconds(seconds), wait.Token);
            }
            catch (TimeoutException) { }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (NetworkInformationException)
            {
                await Task.Delay(TimeSpan.FromSeconds(30));
            }
            finally
            {
                NetworkChange.NetworkAvailabilityChanged -= OnChange;
            }

            if (wait.IsCancellationRequested || !_waiting.Remove(mission.Id))
            {
                return;
            }

            mission.State = MissionState.Queued;
            RaiseMissionUpdated(mission);
            _logger.LogInformation("Requeued {FileName} after network interruption.", mission.FileName);
            ScheduleQueuedMissions();
        }

        private void CancelNetworkWait(DownloadMission mission)
        {
            if (_waiting.Remove(mission.Id, out var wait))
            {
                wait.Cancel();
                mission.State = MissionState.Paused;
                _notifications.OnMissionFinished(mission, MissionOutcome.Cancelled);
                RaiseMissionUpdated(mission);
                _ = _store.SaveActiveAsync(ActiveMissions, force: true);
            }
        }

        internal static bool MatchesReplacement(DownloadMission mission, Uri candidate, long size, string? validator)
        {
            // Entity tags belong to one resource. A new signature can change the query, but
            // another host or path could use the same tag for entirely different content.
            return mission.ActiveMirror is null && Uri.TryCreate(mission.SourceUri, UriKind.Absolute, out var source)
                && source.GetLeftPart(UriPartial.Path) == candidate.GetLeftPart(UriPartial.Path)
                && size > 0 && size == mission.TotalBytes
                && EntityTagHeaderValue.TryParse(validator, out var tag)
                && !tag.IsWeak && tag.Tag != "*" && validator == mission.Validator;
        }

        public async Task<ReplacementResult> ReplaceSourceAsync(DownloadMission mission, string url,
            bool restart, CancellationToken cancellationToken = default)
        {
            bool CanEdit() => !mission.IsDemo && ActiveMissions.Contains(mission)
                && mission.State is MissionState.Failed or MissionState.Paused or MissionState.Ready
                && !_running.ContainsKey(mission.Id);

            if (!CanEdit() || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0 || url.Any(char.IsControl))
            {
                return ReplacementResult.Invalid;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var client = await CreateClientAsync(mission);
            var probe = await ProbeOnceAsync(client, mission, timeout.Token, url);
            timeout.Token.ThrowIfCancellationRequested();
            if (!CanEdit() || ActiveMissions.Any(other => other != mission && !other.IsDemo
                && DownloadOptions.SameSource(other.SourceUri, url)))
            {
                return ReplacementResult.Unavailable;
            }

            if (!restart && (mission.ReceivedBytes > 0 || mission.ChunkDone.Contains(true))
                && (!probe.SupportsRange || !MatchesReplacement(mission, uri, probe.TotalBytes, probe.Validator)
                    || !CheckpointMatches(mission, probe)))
            {
                return ReplacementResult.RestartRequired;
            }

            if (restart)
            {
                mission.ChunkDone = [];
                mission.ChunkSize = 0;
                mission.ReceivedBytes = 0;
                mission.TotalBytes = 0;
                mission.Validator = string.Empty;
                mission.SupportsResume = false;
            }

            if (mission.ProtectedHeaders is not null && !MissionRedirectHandler.SameOrigin(new Uri(mission.SourceUri), uri))
            {
                mission.ProtectedHeaders = null;
            }

            mission.ActiveMirror = null;
            mission.Mirrors = [];
            mission.RulesPending = false;
            mission.BrowserCookie = null;
            mission.SourceUri = url;
            mission.KeepFileName = true;
            _logger.LogInformation("Replaced source for {FileName} (restart: {Restart}).", mission.FileName, restart);
            await ResumeMissionAsync(mission);
            await _store.SaveActiveAsync(ActiveMissions, force: true);
            return ReplacementResult.Started;
        }
    }
}
