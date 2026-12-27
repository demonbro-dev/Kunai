using System.Text.Json.Serialization;

namespace Kunai.Models
{
    /// <summary>
    /// User-editable application settings. Plain data holder: the SettingsViewModel owns
    /// change notification and the ISettingsService persists it.
    /// </summary>
    public sealed class AppSettings
    {
        /// <summary>Version written into settings.json so a future change can migrate old files.</summary>
        public const int CurrentSchemaVersion = 1;

        /// <summary>Default thread count. Must exist in the Threads picker options.</summary>
        public const int DefaultThreadCount = 8;

        /// <summary>User-Agent used when the field is left empty.</summary>
        public const string DefaultUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) "
            + "Chrome/158.0.0.0 Safari/537.36 Edg/158.0.0.0";

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        /// <summary>Segments requested per mission (the "Threads" label in the design).</summary>
        public int ThreadCount { get; set; } = DefaultThreadCount;

        /// <summary>Aggregate download cap in bytes per second. 0 means unlimited.</summary>
        public long SpeedLimitBytesPerSecond { get; set; }

        /// <summary>User-Agent sent with every request. Empty means <see cref="DefaultUserAgent"/>.</summary>
        public string UserAgent { get; set; } = string.Empty;

        /// <summary>Directory used for in-flight segment files. Empty means "default".</summary>
        public string TempPath { get; set; } = string.Empty;

        public ProxyMode ProxyMode { get; set; } = ProxyMode.None;

        /// <summary>Only meaningful when <see cref="ProxyMode"/> is <see cref="Models.ProxyMode.Custom"/>.</summary>
        public string ProxyAddress { get; set; } = string.Empty;

        /// <summary>
        /// Custom-proxy credentials. An empty user name means the proxy needs no authentication.
        /// </summary>
        public string ProxyUsername { get; set; } = string.Empty;

        [JsonIgnore]
        public string ProxyPassword { get; set; } = string.Empty;

        // Keeping plaintext out of the JSON contract also protects incidental serialization.
        [JsonInclude]
        internal string? ProtectedCredentials { get; set; }

        public bool WatchClipboard { get; set; }
        public List<BandwidthWindow> BandwidthWindows { get; set; } = [];
        public bool SmartLimit { get; set; }
        public bool CheckUpdates { get; set; }
        public List<DownloadRule> DownloadRules { get; set; } = [];

        public List<HeaderPreset> HeaderPresets { get; set; } = [];

        /// <summary>
        /// Value forced into the HTTP Host header of every request. Empty keeps each URL's own
        /// host, which is what a plain download needs; a value is for servers that only answer
        /// when addressed by a specific name (an IP-only mirror, a CDN origin, and so on).
        /// </summary>
        public string HostHeaderOverride { get; set; } = string.Empty;

        /// <summary>Show a Windows notification when a mission finishes downloading.</summary>
        public bool NotifyOnDownloadCompleted { get; set; } = true;

        /// <summary>
        /// When several missions run together, announce them once with a summary instead of
        /// firing one toast per mission. Only meaningful while notifications are enabled.
        /// </summary>
        public bool AggregateNotifications { get; set; }

        /// <summary>
        /// Show download notifications as priority notifications (Windows 11's urgent toast
        /// scenario, which keeps the banner up and marks the toast as time-sensitive).
        /// </summary>
        public bool PriorityNotifications { get; set; }

        /// <summary>
        /// BCP-47 tag such as "en-US" or "zh-CN". Empty means follow the system language.
        /// Applied at startup only: the XAML resource lookup is resolved once.
        /// </summary>
        public string AppLanguage { get; set; } = string.Empty;

        /// <summary>Colour mode. Applied live, and again at startup before the window is shown.</summary>
        public AppTheme AppTheme { get; set; } = AppTheme.System;

        /// <summary>
        /// Try to read the server's Last-Modified header and stamp it onto the finished file, so
        /// a downloaded file keeps the origin's timestamp instead of the download time.
        /// </summary>
        public bool UseServerLastModified { get; set; } = true;

        /// <summary>
        /// Developer option: show a set of placeholder missions so the lists can be inspected
        /// without real downloads. The rows accept selection but every command ignores them.
        /// </summary>
        public bool ShowDemoTasks { get; set; }

        /// <summary>
        /// Prefill the new-task dialog with a link found on the clipboard. Saves the common
        /// copy-link-then-open-the-app round trip.
        /// </summary>
        public bool AutoPasteClipboard { get; set; } = true;

        /// <summary>
        /// Where finished files are written. Empty means the shell's Downloads folder, which the
        /// user may have redirected away from %USERPROFILE%\Downloads.
        /// </summary>
        public string DownloadPath { get; set; } = string.Empty;

        /// <summary>Group new downloads into subfolders by extension.</summary>
        public bool CategorizeDownloads { get; set; }

        /// <summary>Default number of missions allowed to transfer at the same time.</summary>
        public const int DefaultMaxConcurrentDownloads = 3;

        /// <summary>
        /// How many missions may transfer at once. Extra missions stay Queued until a slot frees
        /// up. 0 means no limit.
        /// </summary>
        public int MaxConcurrentDownloads { get; set; } = DefaultMaxConcurrentDownloads;

        /// <summary>Extra Referer header. Empty sends none.</summary>
        public string RequestReferer { get; set; } = string.Empty;

        /// <summary>Extra Cookie header, for links that need a session. Empty sends none.</summary>
        [JsonIgnore]
        public string RequestCookie { get; set; } = string.Empty;

        /// <summary>Extra Authorization header (for example "Bearer ..."). Empty sends none.</summary>
        [JsonIgnore]
        public string RequestAuthorization { get; set; } = string.Empty;

        /// <summary>Action that runs once every mission of the current batch finished successfully.</summary>
        public CompletionAction AfterAllDownloads { get; set; } = CompletionAction.None;

        /// <summary>Closing the window hides it to the tray instead of leaving the app.</summary>
        public bool CloseToTray { get; set; }

        /// <summary>
        /// Where the task search box is shown: in the page toolbar (default) or centred in the
        /// window's title bar.
        /// </summary>
        public SearchBoxPlacement SearchBoxPlacement { get; set; } = SearchBoxPlacement.InPage;
    }
}
