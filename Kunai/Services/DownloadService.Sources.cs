using System.Net.Http;
using Kunai.Infrastructure;
using Kunai.Models;
using Microsoft.Extensions.Logging;

namespace Kunai.Services
{
    public sealed partial class DownloadService
    {
        internal static bool ValidMirror(string link) =>
            Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0;

        private async Task<TransferPlan> FetchAsync(DownloadMission mission, ProgressPump pump, CancellationToken token)
        {
            var candidates = mission.Mirrors.Where(ValidMirror).Prepend(mission.SourceUri)
                .Distinct(StringComparer.Ordinal).OrderByDescending(link => link == mission.ActiveMirror).ToArray();
            for (int index = 0; ; index++)
            {
                token.ThrowIfCancellationRequested();
                var hasNext = index + 1 < candidates.Length;
                var mirror = candidates[index] == mission.SourceUri ? null : candidates[index];
                try
                {
                    using var client = await CreateClientAsync(mission, mirror is not null);
                    var plan = await ProbeAsync(client, mission, token, mirror);
                    token.ThrowIfCancellationRequested();

                    if (mission.RulesPending)
                    {
                        var headers = mission.ProtectedHeaders;
                        ApplyRules(mission, plan);
                        plan = plan with { PartPath = ResolvePartPath(mission) };
                        if (headers != mission.ProtectedHeaders && mirror is null)
                        {
                            // Re-probe with the chosen account before trusting length and validator.
                            using var updated = await CreateClientAsync(mission);
                            plan = await ProbeAsync(updated, mission, token);
                            mission.RulesPending = false;
                            return await FetchCandidateAsync(updated, mission, plan, pump, hasNext, mirror, token);
                        }

                        mission.RulesPending = false;
                    }

                    return await FetchCandidateAsync(client, mission, plan, pump, hasNext, mirror, token);
                }
                catch (Exception ex) when (hasNext && !token.IsCancellationRequested &&
                    ex is HttpRequestException or HttpIOException or TimeoutException or InvalidDataException
                        or ChecksumMismatchException or SourceChangedException)
                {
                    _logger.LogWarning("Trying source {Index} for {Id} after {Reason}.", index + 2, mission.Id, ex.GetType().Name);
                }
            }
        }

        private void ApplyRules(DownloadMission mission, TransferPlan plan)
        {
            var uri = new Uri(mission.SourceUri);
            var name = mission.KeepFileName ? mission.FileName : plan.SuggestedFileName ?? ResolveFileName(uri);
            var settings = _settings.Current;
            var rule = settings.DownloadRules.FirstOrDefault(r => r.Matches(uri, name, plan.TotalBytes));
            if (rule is null)
            {
                return;
            }

            if (mission.SpeedLimitBytesPerSecond == 0)
            {
                mission.SpeedLimitBytesPerSecond = rule.LimitKiB * 1024;
            }

            if (!mission.FromBrowser)
            {
                mission.ProtectedHeaders ??= rule.Headers(settings, uri);
            }

            if (rule.Folder.Length > 0 && !mission.ChunkDone.Contains(true))
            {
                var folder = Path.GetFullPath(Environment.ExpandEnvironmentVariables(rule.Folder));
                Directory.CreateDirectory(folder);
                var target = MakeUniquePath(folder, StripCopySuffix(mission.FileName), path =>
                    _reservedEdits.Contains(path) || ActiveMissions.Any(m => m != mission &&
                        string.Equals(m.TargetPath, path, StringComparison.OrdinalIgnoreCase)));
                mission.TargetPath = target;
                mission.FileName = Path.GetFileName(target);
                mission.CategoryRoot = null;
            }

            _logger.LogInformation("Applied download rule to {Id}, limit {Limit} B/s.", mission.Id, mission.SpeedLimitBytesPerSecond);
        }

        private async Task<TransferPlan> FetchCandidateAsync(HttpClient client, DownloadMission mission, TransferPlan plan,
            ProgressPump pump, bool hasNext, string? mirror, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var manifest = mission.Manifest.Length == 0 ? null : BlockManifest.Parse(mission.Manifest)
                ?? throw new ChecksumMismatchException();
            if (manifest is not null && plan.TotalBytes > 0 && !manifest.MatchesLength(plan.TotalBytes))
            {
                throw new ChecksumMismatchException();
            }

            if (mission.ActiveMirror != mirror)
            {
                if (mission.TotalBytes > 0 && mission.TotalBytes != plan.TotalBytes)
                {
                    throw new InvalidDataException("Mirror length mismatch.");
                }
                // A new origin must never inherit the previous origin's unchecked bitmap.
                mission.ChunkDone = [];
                mission.ActiveMirror = mirror;
                mission.ChunkSize = 0;
                mission.Validator = string.Empty;
                mission.ReceivedBytes = 0;
                mission.Sha256 = string.Empty;
                await _store.SaveActiveAsync(ActiveMissions, force: true);
            }

            plan = ApplyServerFileName(mission, plan);
            Directory.CreateDirectory(Path.GetDirectoryName(plan.PartPath)!);
            if (manifest is not null && plan.SupportsRange)
            {
                var verified = await manifest.CheckAsync(plan.PartPath, plan.TotalBytes, token);
                mission.ChunkSize = manifest.BlockBytes;
                mission.ChunkDone = verified;
                mission.Validator = plan.Validator ?? string.Empty;
                _logger.LogInformation("Reusing {Count} verified blocks for {Id}.", verified.Count(v => v), mission.Id);
            }
            else
            {
                PrepareChunkState(mission, plan);
            }

            var doneBytes = CompletedBytes(mission, plan.TotalBytes);

            mission.SupportsResume = plan.SupportsRange;
            mission.TotalBytes = plan.TotalBytes;
            mission.SegmentCount = plan.Connections;
            mission.ReceivedBytes = doneBytes;
            mission.TransferStartedAt = DateTimeOffset.Now;
            mission.TransferStartBytes = doneBytes;
            mission.AverageBytesPerSecond = 0;
            RaiseMissionUpdated(mission);

            _logger.LogInformation(
                "Starting {FileName}: {Total} bytes, {Connections} connection(s), {Chunks} chunk(s), {Done} already done, resume: {Resume}.",
                mission.FileName,
                plan.TotalBytes,
                plan.Connections,
                mission.ChunkDone.Length,
                doneBytes,
                plan.SupportsRange);

            CheckDestination(mission, plan);
            await TransferAndRepairAsync(mission, manifest, plan.PartPath,
                () => TransferWithWatchdogAsync(client, mission, plan, pump, hasNext, token), _logger, token);

            if (mission.ExpectedSha256.Length > 0)
            {
                await VerifyBeforeCommitAsync(mission, plan, token);
            }

            return plan;
        }

        internal static async Task TransferAndRepairAsync(DownloadMission mission, BlockManifest? manifest,
            string path, Func<Task> transfer, ILogger logger, CancellationToken token)
        {
            // A bad upstream copy should eventually fall through to the next mirror.
            const int maxRepairs = 2;
            for (var attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                await transfer();
                if (manifest is null)
                {
                    return;
                }

                bool[] verified;
                mission.IsVerifying = true;
                mission.BytesPerSecond = 0;
                try
                {
                    var length = mission.TotalBytes > 0 ? mission.TotalBytes : new FileInfo(path).Length;
                    verified = await manifest.CheckAsync(path, length, token);
                }
                finally
                {
                    mission.IsVerifying = false;
                }

                var damaged = verified.Count(valid => !valid);
                if (damaged == 0)
                {
                    return;
                }

                if (!mission.SupportsResume)
                {
                    throw new ChecksumMismatchException();
                }

                // TransferAsync uses this map directly. Discard only ranges that failed
                // the trusted digest check, even if a subsequent repair gets interrupted.
                mission.ChunkDone = verified;
                mission.ReceivedBytes = CompletedBytes(mission, mission.TotalBytes);
                if (attempt == maxRepairs)
                {
                    throw new ChecksumMismatchException(preserveCheckpoint: true);
                }

                logger.LogWarning(
                    "Repairing {Count} corrupt blocks for {Id}, first offset {Offset}, attempt {Attempt}.",
                    damaged, mission.Id, Array.IndexOf(verified, false) * mission.ChunkSize, attempt + 1);
            }
        }

        private async Task TransferWithWatchdogAsync(HttpClient client, DownloadMission mission, TransferPlan plan,
            ProgressPump pump, bool hasNext, CancellationToken token)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            var transfer = TransferAsync(client, mission, plan, pump, stop.Token);
            if (hasNext && mission.SpeedLimitBytesPerSecond == 0 && mission.ReceivedBytes == 0)
            {
                var sample = Task.Delay(TimeSpan.FromSeconds(12), stop.Token);
                if (await Task.WhenAny(transfer, sample) == sample && !token.IsCancellationRequested &&
                    mission.ReceivedBytes < 12 * 65536 && (plan.TotalBytes == 0 || mission.ReceivedBytes < plan.TotalBytes / 4) &&
                    BandwidthWindow.Limit(_settings.Current, _smartActive, DateTime.Now) == 0 && mission.ActualConnections > 0)
                {
                    stop.Cancel();
                    try
                    {
                        await transfer;
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        throw new TimeoutException("Slow download source.");
                    }
                }
            }

            await transfer;
        }
    }
}
