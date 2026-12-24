using System.Collections.ObjectModel;
using Kunai.Models;

namespace Kunai.Services
{
    public sealed record DownloadPreview(string FileName, long TotalBytes, bool SupportsResume, long? FreeBytes)
    {
        public string Directory { get; init; } = string.Empty;
        public long Limit { get; init; }
        public DownloadRule? Rule { get; init; }
    }

    public enum EditResult { Saved, Busy, Conflict, Invalid, StorageError }

    public enum ReplacementResult { Started, Invalid, Unavailable, RestartRequired }

    /// <summary>
    /// Segment-based download engine.
    /// </summary>
    public interface IDownloadService
    {
        SpeedHistory TotalSpeed { get; }

        /// <summary>Missions currently queued, running, paused, or failed.</summary>
        ObservableCollection<DownloadMission> ActiveMissions { get; }

        /// <summary>Missions that finished successfully.</summary>
        ObservableCollection<DownloadMission> CompletedMissions { get; }

        /// <summary>Raised whenever any mission changes state.</summary>
        event EventHandler<DownloadMission>? MissionUpdated;

        /// <summary>
        /// Queues one mission per line. Invalid or duplicate URLs are skipped; the returned list
        /// holds the missions that were actually created and started.
        /// </summary>
        Task<IReadOnlyList<DownloadMission>> CreateMissionsAsync(
            IEnumerable<string> sourceUris,
            CancellationToken cancellationToken = default,
            bool fromBrowser = false);

        Task<IReadOnlyList<DownloadMission>> CreateBrowserMissionAsync(string url, string? cookie);

        Task<IReadOnlyList<DownloadMission>> CreateMissionsAsync(
            IEnumerable<string> sourceUris,
            DownloadOptions options,
            CancellationToken cancellationToken = default);

        Task<DownloadPreview> PreviewAsync(string url, DownloadOptions options, CancellationToken cancellationToken = default);

        Task<EditResult> EditMissionAsync(DownloadMission mission, DownloadOptions options);

        Task<ReplacementResult> ReplaceSourceAsync(DownloadMission mission, string url,
            bool restart, CancellationToken cancellationToken = default);

        /// <summary>Removes a mission; when <paramref name="deleteLocalFile"/> is true the payload goes too.</summary>
        Task RemoveMissionAsync(DownloadMission mission, bool deleteLocalFile, CancellationToken cancellationToken = default);

        /// <summary>Stops transferring but keeps segment offsets so it can resume.</summary>
        Task PauseMissionAsync(DownloadMission mission, CancellationToken cancellationToken = default);

        /// <summary>Continues a paused or queued mission from its stored offsets.</summary>
        Task ResumeMissionAsync(DownloadMission mission, CancellationToken cancellationToken = default);

        /// <summary>
        /// Sets priority or drops a selection beside another row. Running transfers are never
        /// interrupted. Call on the UI thread, as the active collection is also the queue.
        /// </summary>
        void ReorderMissions(IReadOnlyList<DownloadMission> missions, MissionPriority priority,
            DownloadMission? anchor = null, bool after = false);

        /// <summary>Opens the finished file with the shell.</summary>
        Task OpenCompletedFileAsync(DownloadMission mission, CancellationToken cancellationToken = default);

        /// <summary>Shows the finished file in Explorer.</summary>
        Task RevealCompletedFileAsync(DownloadMission mission, CancellationToken cancellationToken = default);

        void Tick();

        /// <summary>
        /// Coalesced progress checkpoint. Safe to call on every progress tick: the store
        /// throttles the actual write so a fast transfer does not hammer the disk.
        /// </summary>
        Task CheckpointAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Shows or removes the developer demo missions. Rows are view-only placeholders: every
        /// command ignores them and they are never persisted. Safe to call repeatedly.
        /// </summary>
        void SetDemoTasks(bool enabled);

        /// <summary>
        /// Stops a mission for application shutdown: resumable transfers are paused, the rest are
        /// marked failed. State is applied before this returns so the caller can persist it.
        /// </summary>
        Task StopForShutdownAsync(DownloadMission mission);
    }
}
