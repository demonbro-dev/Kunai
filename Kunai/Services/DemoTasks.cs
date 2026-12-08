using Kunai.Models;

namespace Kunai.Services
{
    /// <summary>
    /// Placeholder missions for the developer "demo tasks" option.
    ///
    /// They exist so the list layouts can be inspected with every state present without waiting
    /// for real transfers. Rows carry <see cref="DownloadMission.IsDemo"/>; every command ignores
    /// them, and the store never persists them.
    /// </summary>
    internal static class DemoTasks
    {
        private const long Mb = 1024L * 1024L;
        private const long Gb = 1024L * Mb;

        /// <summary>Rows for the Downloading page: all three progress-bar colours plus a pause.</summary>
        public static List<DownloadMission> CreateActive(string downloadDirectory) =>
        [
            // Resumable transfer in flight -> green bar.
            new DownloadMission
            {
                Id = "demo-active-resumable",
                FileName = "ubuntu-24.04-desktop-amd64.iso",
                SourceUri = "https://releases.example.org/ubuntu-24.04-desktop-amd64.iso",
                TargetPath = Path.Combine(downloadDirectory, "ubuntu-24.04-desktop-amd64.iso"),
                IsDemo = true,
                State = MissionState.Downloading,
                TotalBytes = 5 * Gb,
                ReceivedBytes = (long)(4.2 * Gb),
                BytesPerSecond = 12_582_912,
                SegmentCount = 8,
                SegmentOffsets = [0, 0, 0, 0, 0, 0, 0, 0],
                SupportsResume = true,
            },

            // Single-stream transfer: cannot be paused, amber bar.
            new DownloadMission
            {
                Id = "demo-active-nonresumable",
                FileName = "dataset-2024.csv",
                SourceUri = "https://data.example.org/dataset-2024.csv",
                TargetPath = Path.Combine(downloadDirectory, "dataset-2024.csv"),
                IsDemo = true,
                State = MissionState.Downloading,
                TotalBytes = 850 * Mb,
                ReceivedBytes = (long)(620 * Mb),
                BytesPerSecond = 3_355_443,
                SegmentCount = 1,
                SegmentOffsets = [0],
                SupportsResume = false,
            },

            // Paused mid-transfer -> keeps its progress and can be resumed.
            new DownloadMission
            {
                Id = "demo-active-paused",
                FileName = "photo-archive-2019-2024.zip",
                SourceUri = "https://backup.example.net/photo-archive.zip",
                TargetPath = Path.Combine(downloadDirectory, "photo-archive-2019-2024.zip"),
                IsDemo = true,
                State = MissionState.Paused,
                TotalBytes = (long)(2.4 * Gb),
                ReceivedBytes = 780 * Mb,
                SegmentCount = 4,
                SegmentOffsets = [0, 0, 0, 0],
                SupportsResume = true,
            },

            // Failed transfer -> red bar.
            new DownloadMission
            {
                Id = "demo-active-failed",
                FileName = "broken-installer.exe",
                SourceUri = "https://mirror.example.com/broken-installer.exe",
                TargetPath = Path.Combine(downloadDirectory, "broken-installer.exe"),
                IsDemo = true,
                State = MissionState.Failed,
                TotalBytes = 64 * Mb,
                ReceivedBytes = 0,
                SegmentCount = 1,
                SegmentOffsets = [0],
                SupportsResume = false,
                FailureReason = "The remote server returned an error: (403) Forbidden.",
            },
        ];

        /// <summary>Rows for the Finished page.</summary>
        public static List<DownloadMission> CreateCompleted(string downloadDirectory) =>
        [
            new DownloadMission
            {
                Id = "demo-completed-toolkit",
                FileName = "setup-toolkit-3.2.1.exe",
                SourceUri = "https://downloads.example.com/setup-toolkit-3.2.1.exe",
                TargetPath = Path.Combine(downloadDirectory, "setup-toolkit-3.2.1.exe"),
                IsDemo = true,
                State = MissionState.Completed,
                TotalBytes = 128 * Mb,
                ReceivedBytes = 128 * Mb,
                SegmentCount = 8,
                SegmentOffsets = [0, 0, 0, 0, 0, 0, 0, 0],
                SupportsResume = true,
                CompletedAt = DateTimeOffset.Now.AddHours(-3),
            },

            new DownloadMission
            {
                Id = "demo-completed-trailer",
                FileName = "movie-trailer-1080p.mp4",
                SourceUri = "https://media.example.com/movie-trailer-1080p.mp4",
                TargetPath = Path.Combine(downloadDirectory, "movie-trailer-1080p.mp4"),
                IsDemo = true,
                State = MissionState.Completed,
                TotalBytes = (long)(1.8 * Gb),
                ReceivedBytes = (long)(1.8 * Gb),
                SegmentCount = 8,
                SegmentOffsets = [0, 0, 0, 0, 0, 0, 0, 0],
                SupportsResume = true,
                CompletedAt = DateTimeOffset.Now.AddDays(-1),
            },
        ];
    }
}
