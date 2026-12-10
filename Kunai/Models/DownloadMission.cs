using CommunityToolkit.Mvvm.ComponentModel;
using Kunai.Localization;

namespace Kunai.Models
{
    /// <summary>
    /// One download mission. Observable so the list updates while a transfer is running;
    /// the derived text/progress properties are re-raised from the generated change hooks.
    /// </summary>
    public partial class DownloadMission : ObservableObject
    {
        public required string Id { get; init; }

        /// <summary>
        /// Shown in the list. Observable because the name can be corrected after the first probe:
        /// the URL often says "download" while the server's Content-Disposition knows better.
        /// </summary>
        [ObservableProperty]
        public partial string FileName { get; set; } = string.Empty;

        public required string SourceUri { get; init; }

        /// <summary>Where the payload is written. Empty until the engine assigns a destination.</summary>
        public string TargetPath { get; set; } = string.Empty;

        /// <summary>
        /// Placeholder row created by the developer "demo tasks" option. It is rendered like a
        /// real mission and may be selected, but every command ignores it and it is never saved.
        /// </summary>
        public bool IsDemo { get; init; }

        /// <summary>
        /// Set when a cancellation must be reported as a failure instead of a pause. Used when the
        /// window closes while a mission that cannot resume is still running.
        /// </summary>
        public bool CancelAsFailure { get; set; }

        /// <summary>Set when a completed mission points at a file that no longer exists.</summary>
        [ObservableProperty]
        public partial bool IsFileMissing { get; set; }

        /// <summary>
        /// Ticked while the page is in multi-select mode. Nullable because that is the type
        /// <see cref="CheckBox.IsChecked"/> uses; a bool here makes the two-way binding silently
        /// drop updates.
        /// </summary>
        [ObservableProperty]
        public partial bool? IsChecked { get; set; }

        /// <summary>Readable form of <see cref="IsChecked"/> for LINQ: null counts as not ticked.</summary>
        public bool IsTicked => IsChecked == true;

        /// <summary>
        /// Drives the per-row checkbox. The view model flips this across every mission when
        /// multi-select is toggled on or off, so the row template does not have to reach out of
        /// its data context to find the page's state.
        /// </summary>
        [ObservableProperty]
        public partial bool ShowsCheckBox { get; set; }

        /// <summary>
        /// True when the server honoured a byte-range request, which is what makes resuming
        /// (and therefore multi-segment downloading) possible.
        /// </summary>
        [ObservableProperty]
        public partial bool SupportsResume { get; set; }

        /// <summary>
        /// Resume state. The transfer pulls fixed-size chunks from a shared queue instead of
        /// handing each connection one contiguous range, so progress is "which chunks are on
        /// disk" rather than "how far each connection got". That is also what lets the queue
        /// rebalance: an idle connection simply takes the next chunk.
        /// </summary>
        public long ChunkSize { get; set; }

        /// <summary>One flag per chunk; true means the bytes are already in the part file.</summary>
        public bool[] ChunkDone { get; set; } = [];

        /// <summary>
        /// ETag or Last-Modified of the file the checkpoint was built from. A resume only continues
        /// when the server still reports the same value; anything else means the bytes on disk
        /// belong to a different file.
        /// </summary>
        public string Validator { get; set; } = string.Empty;

        /// <summary>Localized reason shown when <see cref="State"/> is Failed.</summary>
        [ObservableProperty]
        public partial string FailureReason { get; set; } = string.Empty;

        [ObservableProperty]
        public partial MissionState State { get; set; }

        [ObservableProperty]
        public partial long TotalBytes { get; set; }

        [ObservableProperty]
        public partial long ReceivedBytes { get; set; }

        [ObservableProperty]
        public partial double BytesPerSecond { get; set; }

        [ObservableProperty]
        public partial int SegmentCount { get; set; }

        [ObservableProperty]
        public partial DateTimeOffset? CompletedAt { get; set; }

        /// <summary>0-100, safe against a zero or unknown total size.</summary>
        public double ProgressPercent =>
            TotalBytes <= 0 ? 0 : Math.Clamp(ReceivedBytes * 100d / TotalBytes, 0, 100);

        public string ProgressText => $"{ProgressPercent:0.0}%";

        /// <summary>
        /// Bar fill. A mission that reached a terminal state reads as a full bar: at 0% a failed
        /// row would look empty, which is the wrong signal for an error, and a completed row whose
        /// byte count was clamped short of the total would look unfinished.
        /// </summary>
        public double ProgressBarValue => State is MissionState.Failed or MissionState.Completed
            ? 100
            : ProgressPercent;

        public string SizeText => $"{FormatBytes(ReceivedBytes)} / {FormatBytes(TotalBytes)}";

        public string TotalSizeText => FormatBytes(TotalBytes);

        public string SpeedText => State switch
        {
            MissionState.Downloading => Loc.Format("Mission_Speed", FormatBytes((long)BytesPerSecond)),
            MissionState.Paused => Loc.Get("Mission_Status_Paused"),
            MissionState.Queued => Loc.Get("Mission_Status_Waiting"),
            MissionState.Failed => Loc.Get("Mission_Status_Failed"),
            _ => Loc.Get("Mission_Status_Done"),
        };

        public string StatusText => State switch
        {
            MissionState.Queued => Loc.Get("Mission_Status_Queued"),
            MissionState.Downloading => Loc.Format("Mission_Segments", SegmentCount),
            MissionState.Paused => Loc.Get("Mission_Status_Paused"),
            MissionState.Completed => Loc.Get("Mission_Status_Completed"),
            MissionState.Failed => Loc.Get("Mission_Status_Failed"),
            _ => "-",
        };

        public string SegmentsText => Loc.Format("Mission_Segments", SegmentCount);

        /// <summary>
        /// Resume capability, worded for the running list. Rendered in the progress-bar colour so
        /// the row explains why its bar is green or amber.
        /// </summary>
        public string ResumeHintText =>
            SupportsResume ? Loc.Get("Mission_Resumable") : Loc.Get("Mission_NotResumable");

        /// <summary>Failed rows have no resume story to tell.</summary>
        public bool ShowsResumeHint => State != MissionState.Failed;

        public string CompletedText =>
            CompletedAt is { } completed ? completed.ToString("yyyy-MM-dd HH:mm") : "-";

        /// <summary>True while a transfer bar makes sense (queued, running, paused, or failed).</summary>
        public bool ShowsProgressBar => State is MissionState.Queued or MissionState.Downloading
            or MissionState.Paused or MissionState.Failed;

        /// <summary>
        /// Colour category for the progress bar: green when the transfer can resume, amber when
        /// the server ignores ranges, red once it failed.
        /// </summary>
        public MissionProgressKind ProgressKind =>
            State == MissionState.Failed ? MissionProgressKind.Failed
            : SupportsResume ? MissionProgressKind.Resumable
            : MissionProgressKind.NonResumable;

        /// <summary>
        /// True only while a mission can be paused: it must be transferring, and the server must
        /// honour byte ranges. Pausing a transfer that cannot resume would strand it in a state
        /// the user can neither continue (resume is refused) nor restart - so the pause button is
        /// simply not offered.
        /// </summary>
        public bool CanPause => State == MissionState.Downloading && SupportsResume;

        /// <summary>
        /// True when a paused or queued mission can continue from where it stopped. That needs the
        /// server to honour byte ranges: without them the engine truncates the part file and starts
        /// over, so offering "Start" would silently throw the transfer away.
        /// </summary>
        public bool CanResume =>
            (State is MissionState.Paused or MissionState.Queued) && SupportsResume;

        public static string FormatBytes(long bytes)
        {
            if (bytes < 1024)
            {
                return $"{bytes} B";
            }

            string[] units = ["KB", "MB", "GB", "TB"];
            double value = bytes;
            var unit = -1;

            do
            {
                value /= 1024d;
                unit++;
            }
            while (value >= 1024d && unit < units.Length - 1);

            return $"{value:0.0} {units[unit]}";
        }

        partial void OnStateChanged(MissionState value) => RaiseDerived();

        partial void OnTotalBytesChanged(long value) => RaiseDerived();

        partial void OnReceivedBytesChanged(long value) => RaiseDerived();

        partial void OnBytesPerSecondChanged(double value) => RaiseDerived();

        partial void OnSegmentCountChanged(int value) => RaiseDerived();

        partial void OnCompletedAtChanged(DateTimeOffset? value) => RaiseDerived();

        partial void OnSupportsResumeChanged(bool value) => RaiseDerived();

        private void RaiseDerived()
        {
            OnPropertyChanged(nameof(ProgressPercent));
            OnPropertyChanged(nameof(ProgressText));
            OnPropertyChanged(nameof(ProgressBarValue));
            OnPropertyChanged(nameof(SizeText));
            OnPropertyChanged(nameof(TotalSizeText));
            OnPropertyChanged(nameof(SpeedText));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(SegmentsText));
            OnPropertyChanged(nameof(CompletedText));
            OnPropertyChanged(nameof(ShowsProgressBar));
            OnPropertyChanged(nameof(ProgressKind));
            OnPropertyChanged(nameof(CanPause));
            OnPropertyChanged(nameof(CanResume));

            // Both depend on SupportsResume, which only becomes known after the probe.
            OnPropertyChanged(nameof(ResumeHintText));
            OnPropertyChanged(nameof(ShowsResumeHint));
        }
    }
}
