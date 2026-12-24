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

        public required string SourceUri { get; set; }

        public string Manifest { get; set; } = string.Empty;

        public string[] Mirrors { get; set; } = [];

        public string? ActiveMirror { get; set; }

        public bool RulesPending { get; set; }

        public long SpeedLimitBytesPerSecond { get; set; }

        [ObservableProperty]
        public partial DateTimeOffset? StartAt { get; set; }

        public DateTimeOffset? PauseAt { get; set; }

        public string ExpectedSha256 { get; set; } = string.Empty;

        [ObservableProperty]
        public partial int ActualConnections { get; set; }

        [ObservableProperty]
        public partial bool IsVerifying { get; set; }

        public bool CanEdit => !IsDemo && State is MissionState.Paused or MissionState.Ready or MissionState.Failed
            or MissionState.Queued or MissionState.Scheduled or MissionState.InsufficientSpace;

        public bool KeepFileName { get; set; }

        internal string? ProtectedHeaders { get; set; }

        public bool FromBrowser { get; init; }

        // This belongs only to the current transfer, never to a persisted mission or header preset.
        [System.Text.Json.Serialization.JsonIgnore]
        internal string? BrowserCookie { get; set; }

        // Keep the selected root for a server-supplied name with a different extension.
        public string? CategoryRoot { get; set; }

        /// <summary>Where the payload is written. Empty until the engine assigns a destination.</summary>
        public string TargetPath { get; set; } = string.Empty;

        /// <summary>
        /// Placeholder row created by the developer "demo tasks" option. It is rendered like a
        /// real mission and may be selected, but every command ignores it and it is never saved.
        /// </summary>
        public bool IsDemo { get; init; }

        internal int NetworkWaitCount { get; set; }

        internal SpeedHistory SpeedHistory { get; } = new();

        [ObservableProperty]
        public partial MissionPriority Priority { get; set; }

        public bool ShowsPriority => Priority != MissionPriority.Normal;

        public string PriorityText => Loc.Get($"QueuePriority_{Priority}");

        /// <summary>
        /// Set when a cancellation must be reported as a failure instead of a pause. Used when the
        /// window closes while a mission that cannot resume is still running.
        /// </summary>
        public bool CancelAsFailure { get; set; }

        /// <summary>Set when a completed mission points at a file that no longer exists.</summary>
        [ObservableProperty]
        public partial bool IsFileMissing { get; set; }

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

        /// <summary>
        /// When the current transfer run started and how many bytes were already on disk then.
        /// Average speed is measured from these two, so a resumed transfer does not count the
        /// bytes of the previous run against its own clock.
        /// </summary>
        public DateTimeOffset? TransferStartedAt { get; set; }

        public long TransferStartBytes { get; set; }

        [ObservableProperty]
        public partial double AverageBytesPerSecond { get; set; }

        /// <summary>Hex SHA-256 of the finished file, filled in once it has been committed.</summary>
        [ObservableProperty]
        public partial string Sha256 { get; set; } = string.Empty;

        /// <summary>0-100, safe against a zero or unknown total size.</summary>
        public double ProgressPercent =>
            TotalBytes <= 0 ? 0 : Math.Clamp(ReceivedBytes * 100d / TotalBytes, 0, 100);

        public string ProgressText => TotalBytes <= 0 && State == MissionState.Downloading
            ? "—" : $"{ProgressPercent:0.0}%";

        /// <summary>
        /// Bar fill. A mission that reached a terminal state reads as a full bar: at 0% a failed
        /// row would look empty, which is the wrong signal for an error, and a completed row whose
        /// byte count was clamped short of the total would look unfinished.
        /// </summary>
        public double ProgressBarValue => State is MissionState.Failed or MissionState.Completed
            ? 100
            : ProgressPercent;

        public string SizeText => TotalBytes <= 0 && State == MissionState.Downloading
            ? $"{FormatBytes(ReceivedBytes)} / —" : $"{FormatBytes(ReceivedBytes)} / {FormatBytes(TotalBytes)}";

        public string TotalSizeText => FormatBytes(TotalBytes);

        /// <summary>Rough time left at the current speed; empty while the speed is unknown.</summary>
        public string EtaText => ShowsEta
            ? Loc.Format("Mission_Eta", FormatDuration(TimeSpan.FromSeconds((TotalBytes - ReceivedBytes) / BytesPerSecond)))
            : string.Empty;

        public bool ShowsEta =>
            State == MissionState.Downloading && BytesPerSecond > 0 && TotalBytes > ReceivedBytes;

        /// <summary>Average speed over the current run, including the time spent at the start.</summary>
        public string AverageSpeedText => AverageBytesPerSecond > 0
            ? Loc.Format("Mission_AverageSpeed", FormatBytes((long)AverageBytesPerSecond))
            : string.Empty;

        public bool ShowsAverageSpeed => State == MissionState.Downloading && AverageBytesPerSecond > 0;

        private static string FormatDuration(TimeSpan span)
        {
            var total = span.TotalSeconds >= 1 ? Math.Ceiling(span.TotalSeconds) : 1;
            var rounded = TimeSpan.FromSeconds(total);

            return rounded.TotalHours >= 1
                ? $"{(int)rounded.TotalHours}:{rounded.Minutes:00}:{rounded.Seconds:00}"
                : $"{rounded.Minutes}:{rounded.Seconds:00}";
        }

        public string SpeedText => State switch
        {
            MissionState.Scheduled => StartAt?.ToLocalTime().ToString("g") ?? "—",
            MissionState.InsufficientSpace => Loc.Get("Mission_Status_Paused"),
            MissionState.WaitingForNetwork => Loc.Get("Mission_NetworkRetry"),
            MissionState.Downloading => Loc.Format("Mission_Speed", FormatBytes((long)BytesPerSecond)),
            MissionState.Paused => Loc.Get("Mission_Status_Paused"),
            MissionState.Queued or MissionState.Ready => Loc.Get("Mission_Status_Waiting"),
            MissionState.Failed => Loc.Get("Mission_Status_Failed"),
            _ => Loc.Get("Mission_Status_Done"),
        };

        public string StatusText => State switch
        {
            MissionState.Scheduled => Loc.Get("Mission_Scheduled"),
            MissionState.InsufficientSpace => Loc.Get("Mission_LowSpace"),
            MissionState.Downloading when IsVerifying => Loc.Get("Mission_Verifying"),
            MissionState.WaitingForNetwork => Loc.Get("Mission_WaitNetwork"),
            MissionState.Queued => Loc.Get("Mission_Status_Queued"),
            MissionState.Ready => Loc.Get("Mission_Status_Paused"),
            MissionState.Downloading => Loc.Format("Mission_Segments", IsDemo ? SegmentCount : ActualConnections),
            MissionState.Paused => Loc.Get("Mission_Status_Paused"),
            MissionState.Completed => Loc.Get("Mission_Status_Completed"),
            MissionState.Failed when Sha256.Length > 0 && ExpectedSha256.Length > 0 => Loc.Get("Mission_HashMismatch"),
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

        /// <summary>Before the first probe the server's range capability is unknown.</summary>
        public bool ShowsResumeHint => State is not (MissionState.Failed or MissionState.Ready or MissionState.Scheduled)
            && (State != MissionState.Queued || SupportsResume);

        public string CompletedText =>
            CompletedAt is { } completed ? completed.ToString("yyyy-MM-dd HH:mm") : "-";

        /// <summary>True while a transfer bar makes sense (queued, running, paused, or failed).</summary>
        public bool ShowsProgressBar => State is MissionState.Queued or MissionState.Downloading
            or MissionState.Paused or MissionState.Failed or MissionState.Ready or MissionState.WaitingForNetwork
            or MissionState.Scheduled or MissionState.InsufficientSpace;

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
        public bool CanPause => State is MissionState.Downloading or MissionState.WaitingForNetwork && SupportsResume;

        /// <summary>
        /// True when a paused or queued mission can continue from where it stopped. That needs the
        /// server to honour byte ranges: without them the engine truncates the part file and starts
        /// over, so offering "Start" would silently throw the transfer away.
        ///
        /// A failed mission is always retryable: the retry probes again, so even a failure before
        /// the first probe (a 407, a dead host) can be attempted once the cause is fixed, and a
        /// failed non-resumable transfer simply starts over.
        /// </summary>
        public bool CanResume =>
            State is MissionState.Failed or MissionState.Ready or MissionState.Scheduled or MissionState.InsufficientSpace
            || ((State is MissionState.Paused or MissionState.Queued) && SupportsResume);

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

        [ObservableProperty]
        public partial DateTimeOffset? RetryAt { get; set; }

        public string RecoveryText => State switch
        {
            MissionState.Failed => FailureReason,
            MissionState.InsufficientSpace => Loc.Get("Mission_SpaceHint"),
            MissionState.WaitingForNetwork => Loc.Get("Fix_Network"),
            MissionState.Downloading when RetryAt is { } retry => Loc.Format("Fix_Wait", retry.ToString("T")),
            _ => string.Empty,
        };

        public bool HasRecovery => RecoveryText.Length != 0;
        public bool ShowRetry => !IsDemo && CanResume && State is MissionState.Failed or MissionState.Paused
            or MissionState.Ready or MissionState.InsufficientSpace;
        public bool ShowReplace => !IsDemo && State is MissionState.Failed or MissionState.Paused or MissionState.Ready;
        public bool ShowFolder => !IsDemo && State is MissionState.InsufficientSpace or MissionState.Paused or MissionState.Ready;
        public string RetryLabel => Loc.Get(State == MissionState.Failed ? "Fix_Retry" : "Fix_Resume");

        partial void OnRetryAtChanged(DateTimeOffset? value) => RaiseDerived();
        partial void OnFailureReasonChanged(string value) => RaiseDerived();
        partial void OnStartAtChanged(DateTimeOffset? value) => RaiseDerived();

        partial void OnActualConnectionsChanged(int value) => RaiseDerived();

        partial void OnIsVerifyingChanged(bool value) => RaiseDerived();

        partial void OnSha256Changed(string value) => RaiseDerived();

        partial void OnStateChanged(MissionState value) => RaiseDerived();

        partial void OnPriorityChanged(MissionPriority value)
        {
            OnPropertyChanged(nameof(ShowsPriority));
            OnPropertyChanged(nameof(PriorityText));
        }

        partial void OnTotalBytesChanged(long value) => RaiseDerived();

        partial void OnReceivedBytesChanged(long value) => RaiseDerived();

        partial void OnBytesPerSecondChanged(double value) => RaiseDerived();

        partial void OnSegmentCountChanged(int value) => RaiseDerived();

        partial void OnCompletedAtChanged(DateTimeOffset? value) => RaiseDerived();

        partial void OnSupportsResumeChanged(bool value) => RaiseDerived();

        partial void OnAverageBytesPerSecondChanged(double value) => RaiseDerived();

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
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(RecoveryText));
            OnPropertyChanged(nameof(HasRecovery));
            OnPropertyChanged(nameof(ShowRetry));
            OnPropertyChanged(nameof(ShowReplace));
            OnPropertyChanged(nameof(ShowFolder));
            OnPropertyChanged(nameof(RetryLabel));
            OnPropertyChanged(nameof(CanPause));
            OnPropertyChanged(nameof(CanResume));
            OnPropertyChanged(nameof(EtaText));
            OnPropertyChanged(nameof(ShowsEta));
            OnPropertyChanged(nameof(AverageSpeedText));
            OnPropertyChanged(nameof(ShowsAverageSpeed));

            // Both depend on SupportsResume, which only becomes known after the probe.
            OnPropertyChanged(nameof(ResumeHintText));
            OnPropertyChanged(nameof(ShowsResumeHint));
        }
    }
}
