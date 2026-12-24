using System.Text.Json;
using Kunai.Infrastructure;
using Kunai.Models;
using Microsoft.Extensions.Logging;

namespace Kunai.Services
{
    /// <summary>
    /// JSON-backed mission store. Two files, not one:
    ///
    ///   missions-active.json     - written often (progress checkpoints)
    ///   missions-completed.json  - written rarely (history)
    ///
    /// Splitting them means a progress update does not rewrite the whole history, and a damaged
    /// active file cannot take the completed list down with it.
    /// </summary>
    public sealed class MissionStore : IMissionStore
    {
        /// <summary>Progress updates are coalesced into at most one write per interval.</summary>
        private static readonly TimeSpan MinimumActiveWriteInterval = TimeSpan.FromSeconds(5);

        private readonly ILogger<MissionStore> _logger;
        private readonly SemaphoreSlim _activeGate = new(1, 1);
        private readonly SemaphoreSlim _completedGate = new(1, 1);

        private DateTimeOffset _lastActiveWrite = DateTimeOffset.MinValue;

        public MissionStore(ILogger<MissionStore> logger)
        {
            _logger = logger;
        }

        public IReadOnlyList<DownloadMission> LoadActive() =>
            Load(AppPaths.ActiveMissionsFile, "active");

        public IReadOnlyList<DownloadMission> LoadCompleted() =>
            Load(AppPaths.CompletedMissionsFile, "completed");

        public Task SaveActiveAsync(
            IEnumerable<DownloadMission> missions,
            bool force = false,
            CancellationToken cancellationToken = default)
        {
            var now = DateTimeOffset.Now;

            if (!force && now - _lastActiveWrite < MinimumActiveWriteInterval)
            {
                // Coalesced: the next checkpoint (or the shutdown write) picks up this state.
                return Task.CompletedTask;
            }

            _lastActiveWrite = now;
            return WriteAsync(AppPaths.ActiveMissionsFile, missions, _activeGate, "active", cancellationToken);
        }

        public Task SaveCompletedAsync(
            IEnumerable<DownloadMission> missions,
            CancellationToken cancellationToken = default) =>
            WriteAsync(AppPaths.CompletedMissionsFile, missions, _completedGate, "completed", cancellationToken);

        private IReadOnlyList<DownloadMission> Load(string path, string kind)
        {
            try
            {
                if (!File.Exists(path))
                {
                    _logger.LogInformation("No {Kind} mission file at {Path}.", kind, path);
                    return [];
                }

                var json = File.ReadAllText(path);
                var records = JsonSerializer.Deserialize(json, MissionJsonContext.Default.ListMissionRecord);

                if (records is null)
                {
                    _logger.LogWarning("The {Kind} mission file {Path} held no data.", kind, path);
                    return [];
                }

                var missions = new List<DownloadMission>(records.Count);
                foreach (var record in records)
                {
                    if (ToMission(record) is { } mission)
                    {
                        missions.Add(mission);
                    }
                }

                _logger.LogInformation(
                    "Loaded {Count} of {Total} {Kind} missions from {Path}.",
                    missions.Count,
                    records.Count,
                    kind,
                    path);

                return missions;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger.LogError(ex, "Failed to load the {Kind} mission file {Path}; starting empty.", kind, path);
                return [];
            }
        }

        private async Task WriteAsync(
            string path,
            IEnumerable<DownloadMission> missions,
            SemaphoreSlim gate,
            string kind,
            CancellationToken cancellationToken)
        {
            List<MissionRecord> records;
            string json;

            try
            {
                // Demo rows are view-only placeholders; persisting them would resurrect fake
                // missions on the next launch even after the option was turned off.
                records = missions.Where(m => !m.IsDemo).Select(ToRecord).ToList();
                json = JsonSerializer.Serialize(records, MissionJsonContext.Default.ListMissionRecord);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                // InvalidOperationException means the caller handed us a live collection that was
                // mutated mid-enumeration. Skipping one write is better than faulting the caller.
                _logger.LogWarning(ex, "Could not snapshot the {Kind} mission list; skipping this write.", kind);
                return;
            }

            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                // Write-then-swap: a crash mid-write cannot leave a truncated list behind.
                var tempPath = path + ".tmp";
                await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
                File.Move(tempPath, path, overwrite: true);

                _logger.LogDebug("Saved {Count} {Kind} missions to {Path}.", records.Count, kind, path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "Failed to save the {Kind} mission file {Path}.", kind, path);
            }
            finally
            {
                gate.Release();
            }
        }

        internal static MissionRecord ToRecord(DownloadMission mission) => new()
        {
            Id = mission.Id,
            FileName = mission.FileName,
            SourceUri = mission.SourceUri,
            TargetPath = mission.TargetPath,
            KeepFileName = mission.KeepFileName,
            FromBrowser = mission.FromBrowser,
            ProtectedHeaders = mission.State == MissionState.Completed ? null : mission.ProtectedHeaders,
            Manifest = mission.Manifest,
            Mirrors = mission.Mirrors,
            ActiveMirror = mission.ActiveMirror,
            RulesPending = mission.RulesPending,
            SpeedLimitBytesPerSecond = mission.SpeedLimitBytesPerSecond,
            StartAt = mission.StartAt,
            PauseAt = mission.PauseAt,
            ExpectedSha256 = mission.ExpectedSha256,
            CategoryRoot = mission.CategoryRoot,
            State = mission.State.ToString(),
            Priority = mission.Priority.ToString(),
            TotalBytes = mission.TotalBytes,
            ReceivedBytes = mission.ReceivedBytes,
            SegmentCount = mission.SegmentCount,
            SupportsResume = mission.SupportsResume,
            ChunkSize = mission.ChunkSize,
            ChunkDone = mission.ChunkDone.Length == 0 ? null : mission.ChunkDone,
            Validator = string.IsNullOrEmpty(mission.Validator) ? null : mission.Validator,
            CompletedAt = mission.CompletedAt,
            Sha256 = string.IsNullOrEmpty(mission.Sha256) ? null : mission.Sha256,
        };

        /// <summary>
        /// Maps a record to a model, repairing anything a stale or hand-edited file could carry.
        /// Returns null when the record is too damaged to display, so the rest of the list lives.
        /// </summary>
        internal DownloadMission? ToMission(MissionRecord record)
        {
            if (string.IsNullOrWhiteSpace(record.Id) || string.IsNullOrWhiteSpace(record.FileName))
            {
                _logger.LogWarning("Skipping a mission record without an id or file name.");
                return null;
            }

            var totalBytes = Math.Max(0, record.TotalBytes);
            var receivedBytes = totalBytes > 0
                ? Math.Clamp(record.ReceivedBytes, 0, totalBytes)
                : Math.Max(0, record.ReceivedBytes);

            var state = Enum.TryParse<MissionState>(record.State, ignoreCase: true, out var parsed)
                        && Enum.IsDefined(parsed)
                ? parsed
                : MissionState.Paused;

            return new DownloadMission
            {
                Id = record.Id,
                FileName = record.FileName,
                SourceUri = record.SourceUri ?? string.Empty,
                TargetPath = record.TargetPath ?? string.Empty,
                KeepFileName = record.KeepFileName,
                FromBrowser = record.FromBrowser,
                ProtectedHeaders = record.ProtectedHeaders,
                Manifest = record.Manifest ?? string.Empty,
                Mirrors = record.Mirrors ?? [],
                ActiveMirror = record.ActiveMirror,
                RulesPending = record.RulesPending,
                SpeedLimitBytesPerSecond = Math.Max(0, record.SpeedLimitBytesPerSecond),
                StartAt = record.StartAt,
                PauseAt = record.PauseAt,
                ExpectedSha256 = record.ExpectedSha256 ?? string.Empty,
                CategoryRoot = record.CategoryRoot,
                State = state,
                Priority = Enum.TryParse<MissionPriority>(record.Priority, ignoreCase: true, out var priority)
                    && Enum.IsDefined(priority) ? priority : MissionPriority.Normal,
                TotalBytes = totalBytes,
                ReceivedBytes = receivedBytes,
                SegmentCount = Math.Max(0, record.SegmentCount),
                SupportsResume = record.SupportsResume,
                ChunkSize = Math.Max(0, record.ChunkSize),
                ChunkDone = record.ChunkDone ?? [],
                Validator = record.Validator ?? string.Empty,
                CompletedAt = record.CompletedAt,
                Sha256 = record.Sha256 ?? string.Empty,
            };
        }
    }
}
