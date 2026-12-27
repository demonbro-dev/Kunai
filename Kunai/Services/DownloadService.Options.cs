using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Kunai.Infrastructure;
using Kunai.Models;
using Microsoft.Extensions.Logging;

namespace Kunai.Services
{
    public sealed partial class DownloadService
    {
        private readonly HashSet<string> _editing = [];
        private readonly HashSet<string> _reservedEdits = new(StringComparer.OrdinalIgnoreCase);

        private string? HeadersFor(DownloadOptions options, Uri uri)
        {
            if (options.FromBrowser)
            {
                return null;
            }

            var settings = _settings.Current;
            var headers = options.ProtectedHeaders ?? HeaderPreset.Match(settings, uri)?.ProtectedHeaders;
            if (headers is not null || options.SkipRules)
            {
                return headers;
            }

            // Sites can require credentials even for the initial one-byte probe. Stop at
            // a size-dependent rule until the server has supplied that information.
            var name = options.FileName ?? ResolveFileName(uri);
            foreach (var rule in settings.DownloadRules)
            {
                if (!rule.MatchesName(uri, name))
                {
                    continue;
                }

                return rule.MinimumMiB == 0 && rule.MaximumMiB == 0 ? rule.Headers(settings, uri) : null;
            }

            return null;
        }

        internal static bool ValidOptions(DownloadOptions options) =>
            options.SpeedLimitBytesPerSecond >= 0
            && (options.ExpectedSha256.Length == 0
                || options.ExpectedSha256.Length == 64 && options.ExpectedSha256.All(Uri.IsHexDigit))
            && (options.StartAt is null || options.PauseAt is null || options.StartAt < options.PauseAt);

        public async Task<DownloadPreview> PreviewAsync(string url, DownloadOptions options,
            CancellationToken cancellationToken = default)
        {
            var uri = new Uri(url, UriKind.Absolute);
            if (uri.Scheme is not ("http" or "https"))
            {
                throw new ArgumentException("Expected an HTTP(S) link.", nameof(url));
            }

            var name = ResolveFileName(uri);
            var mission = new DownloadMission
            {
                Id = Guid.NewGuid().ToString("N"),
                SourceUri = url,
                FileName = name,
                FromBrowser = options.FromBrowser,
                ProtectedHeaders = HeadersFor(options, uri),
                TargetPath = Path.Combine(options.Folder, name),
            };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var client = await CreateClientAsync(mission);
            var plan = await ProbeOnceAsync(client, mission, timeout.Token, preview: true).ConfigureAwait(false);
            if (plan.SuggestedFileName is { } suggested && DownloadOptions.IsValidFileName(SanitizeFileName(suggested)))
            {
                name = SanitizeFileName(suggested);
            }

            var fileName = options.FileName ?? name;
            var rule = options.SkipRules ? null : _settings.Current.DownloadRules.FirstOrDefault(r => r.Matches(uri, fileName, plan.TotalBytes));
            var folder = rule is { Folder.Length: > 0 } ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(rule.Folder))
                : options.FolderFor(fileName);
            var limit = options.SpeedLimitBytesPerSecond > 0 ? options.SpeedLimitBytesPerSecond : (rule?.LimitKiB ?? 0) * 1024;
            return new DownloadPreview(fileName, plan.TotalBytes, plan.SupportsRange, AvailableBytes(folder))
            {
                Directory = folder,
                Limit = limit,
                Rule = rule,
            };
        }

        public async Task<EditResult> EditMissionAsync(DownloadMission mission, DownloadOptions options)
        {
            if (!ActiveMissions.Contains(mission) || !mission.CanEdit || _running.ContainsKey(mission.Id)
                || !_editing.Add(mission.Id))
            {
                return EditResult.Busy;
            }

            string? reserved = null;
            try
            {
                if (!ValidOptions(options) || options.FileName is not { } name || !DownloadOptions.IsValidFileName(name)
                    || !Path.IsPathFullyQualified(options.Folder))
                {
                    return EditResult.Invalid;
                }

                var folder = Path.GetFullPath(options.Folder);
                var target = Path.Combine(folder, name);
                if (!string.Equals(target, mission.TargetPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(target) || Directory.Exists(target)
                        || ActiveMissions.Any(m => string.Equals(m.TargetPath, target, StringComparison.OrdinalIgnoreCase))
                        || !_reservedEdits.Add(target))
                    {
                        return EditResult.Conflict;
                    }

                    reserved = target;
                    var previous = ResolvePartPath(mission);
                    var next = ResolvePartPath(target, mission.Id);
                    await Task.Run(() =>
                    {
                        Directory.CreateDirectory(folder);
                        if (!previous.Equals(next, StringComparison.OrdinalIgnoreCase) && File.Exists(previous))
                        {
                            // Preserve the checkpoint even if the new volume is unavailable or full.
                            File.Move(previous, next, overwrite: false);
                        }
                    });
                }

                mission.TargetPath = target;
                mission.FileName = name;
                mission.KeepFileName = true;
                mission.CategoryRoot = null;
                mission.ProtectedHeaders = mission.FromBrowser ? null : options.ProtectedHeaders;
                mission.SpeedLimitBytesPerSecond = options.SpeedLimitBytesPerSecond;
                mission.Manifest = options.Manifest;
                mission.Mirrors = options.Mirrors;
                mission.RulesPending = false;
                mission.ExpectedSha256 = options.ExpectedSha256;
                mission.PauseAt = options.PauseAt;
                mission.StartAt = options.StartAt;
                if (mission.StartAt.HasValue)
                {
                    if (mission.State is not (MissionState.Scheduled or MissionState.Queued))
                    {
                        _notifications.OnMissionStarted(mission);
                    }

                    mission.State = MissionState.Scheduled;
                }
                else if (mission.State == MissionState.Scheduled)
                {
                    mission.State = MissionState.Queued;
                }

                RaiseMissionUpdated(mission);
                await _store.SaveActiveAsync(ActiveMissions, force: true);
                _logger.LogInformation("Edited destination and options for mission {Id}.", mission.Id);
                return EditResult.Saved;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                _logger.LogWarning(ex, "Could not change destination for mission {Id}.", mission.Id);
                return EditResult.StorageError;
            }
            finally
            {
                if (reserved is not null)
                {
                    _reservedEdits.Remove(reserved);
                }

                _editing.Remove(mission.Id);
                ScheduleQueuedMissions();
            }
        }

        // Query the actual directory, since the target may be a mounted volume or a network share.
        [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool GetFreeBytes(string path, out ulong available, nint total, nint free);

        internal static long? AvailableBytes(string? directory)
        {
            while (!string.IsNullOrWhiteSpace(directory) && !Directory.Exists(directory))
            {
                directory = Path.GetDirectoryName(directory);
            }

            return !string.IsNullOrEmpty(directory) && GetFreeBytes(directory, out var bytes, 0, 0)
                ? (long)Math.Min(bytes, (ulong)long.MaxValue) : null;
        }

        private sealed class SpaceException : Exception;

        internal static bool HasSpace(long? available, long required) => available is null
            || required <= 0 || available >= required && available - required >= 1024 * 1024;

        private static void CheckWriteSpace(string path, long position)
        {
            if (position % (4 * 1024 * 1024) < BufferSize &&
                !HasSpace(AvailableBytes(Path.GetDirectoryName(path)), BufferSize))
            {
                throw new SpaceException();
            }
        }

        private static void CheckDestination(DownloadMission mission, TransferPlan plan, bool committing = false)
        {
            var existing = new FileInfo(plan.PartPath);
            var total = committing && existing.Exists ? existing.Length : plan.TotalBytes;
            if (!committing && !HasSpace(AvailableBytes(existing.DirectoryName),
                total - (existing.Exists ? existing.Length : 0)))
            {
                throw new SpaceException();
            }

            if (!string.Equals(Path.GetPathRoot(plan.PartPath), Path.GetPathRoot(mission.TargetPath),
                    StringComparison.OrdinalIgnoreCase)
                && !HasSpace(AvailableBytes(Path.GetDirectoryName(mission.TargetPath)), total))
            {
                throw new SpaceException();
            }
        }

        internal sealed class ChecksumMismatchException(bool preserveCheckpoint = false) : Exception
        {
            public bool PreserveCheckpoint { get; } = preserveCheckpoint;
        }

        internal static async Task<string> HashFileAsync(string path, CancellationToken token)
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
        }

        private async Task VerifyBeforeCommitAsync(DownloadMission mission, TransferPlan plan, CancellationToken token)
        {
            UiInvoke(() =>
            {
                mission.IsVerifying = true;
                mission.BytesPerSecond = 0;
            });
            var hash = await HashFileAsync(plan.PartPath, token).ConfigureAwait(false);
            UiInvoke(() => mission.Sha256 = hash);
            if (!hash.Equals(mission.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new ChecksumMismatchException();
            }

            _logger.LogInformation("Verified SHA-256 for {FileName}: {Hash}", mission.FileName, hash);
        }
    }
}
