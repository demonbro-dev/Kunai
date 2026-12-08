using Kunai.Models;

namespace Kunai.Services
{
    /// <summary>
    /// Persists the mission lists to LocalState so they survive restarts.
    /// </summary>
    public interface IMissionStore
    {
        /// <summary>Missions that were queued, running, paused, or failed.</summary>
        IReadOnlyList<DownloadMission> LoadActive();

        IReadOnlyList<DownloadMission> LoadCompleted();

        /// <summary>
        /// Writes the active list. Unless <paramref name="force"/> is set, consecutive progress
        /// updates are coalesced into at most one write per few seconds - a download updating
        /// bytes received dozens of times a second must not hit the disk that often.
        /// </summary>
        Task SaveActiveAsync(IEnumerable<DownloadMission> missions, bool force = false, CancellationToken cancellationToken = default);

        Task SaveCompletedAsync(IEnumerable<DownloadMission> missions, CancellationToken cancellationToken = default);
    }
}
