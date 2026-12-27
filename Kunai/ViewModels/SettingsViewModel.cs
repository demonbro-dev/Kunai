using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kunai.Infrastructure;
using Kunai.Localization;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.Logging;

namespace Kunai.ViewModels
{
    /// <summary>
    /// Backs the Settings page: threads, speed limit, user agent, temporary path, proxy, and
    /// the About block. Every edit is mirrored into <see cref="ISettingsService"/> on the spot
    /// (the design has no Save button); the service persists to LocalState\settings.json.
    /// </summary>
    public partial class SettingsViewModel : ObservableObject
    {
        /// <summary>Allowed thread counts, in combo box order.</summary>
        private static readonly int[] ThreadOptionValues = [1, 2, 4, 8, 12, 16, 24, 32];

        /// <summary>Allowed "tasks downloading at once" values; the last one (0) means no limit.</summary>
        private static readonly int[] MaxConcurrentValues = [1, 2, 3, 4, 6, 8, 0];

        /// <summary>Speed cap candidates in bytes per second; 0 renders as "Unlimited".</summary>
        private static readonly long[] SpeedLimitByteValues =
        [
            0,
            256 * 1024,
            512 * 1024,
            1024 * 1024,
            2 * 1024 * 1024,
            5 * 1024 * 1024,
            10 * 1024 * 1024,
            25 * 1024 * 1024,
        ];

        /// <summary>Position of the default thread count inside <see cref="ThreadOptionValues"/>.</summary>
        private static readonly int DefaultThreadIndex =
            Array.IndexOf(ThreadOptionValues, AppSettings.DefaultThreadCount);

        private readonly ISettingsService _settings;
        private readonly IDownloadService _downloads;
        private readonly ILogger<SettingsViewModel> _logger;

        /// <summary>Suppresses persistence while the initial values are being applied.</summary>
        private bool _isInitializing = true;

        /// <summary>
        /// Set once the page has loaded. Two-way bindings write their initial values back into
        /// the view model while XAML initialises, which would otherwise fire user-facing notices
        /// (such as "restart to apply the language") before the user touched anything.
        /// </summary>
        private bool _uiReady;

        public void MarkUiReady() => _uiReady = true;

        /// <summary>Position in <see cref="ThreadOptions"/>, not the thread count itself.</summary>
        [ObservableProperty]
        public partial int ThreadCountIndex { get; set; }

        /// <summary>Position in <see cref="MaxConcurrentOptions"/>.</summary>
        [ObservableProperty]
        public partial int MaxConcurrentIndex { get; set; }

        /// <summary>Extra Referer header; empty sends none.</summary>
        [ObservableProperty]
        public partial string RequestReferer { get; set; } = string.Empty;

        /// <summary>Extra Cookie header; empty sends none.</summary>
        [ObservableProperty]
        public partial string RequestCookie { get; set; } = string.Empty;

        /// <summary>Extra Authorization header; empty sends none.</summary>
        [ObservableProperty]
        public partial string RequestAuthorization { get; set; } = string.Empty;

        // Replace the list on edits so an in-flight settings save always has a stable snapshot.
        [ObservableProperty]
        public partial List<HeaderPreset> HeaderPresets { get; set; } = [];

        /// <summary>Position in <see cref="AfterAllOptions"/> == <see cref="CompletionAction"/> value.</summary>
        [ObservableProperty]
        public partial int AfterAllIndex { get; set; }

        /// <summary>Closing the window hides it to the tray instead of exiting.</summary>
        [ObservableProperty]
        public partial bool CloseToTray { get; set; }

        /// <summary>Position in <see cref="SpeedLimitOptions"/>.</summary>
        [ObservableProperty]
        public partial int SpeedLimitIndex { get; set; }

        [ObservableProperty]
        public partial string UserAgent { get; set; } = string.Empty;

        [ObservableProperty]
        public partial string TempPath { get; set; } = string.Empty;

        /// <summary>
        /// Bridge between the radio group's SelectedIndex and <see cref="ProxyMode"/>:
        /// 0 = None, 1 = System, 2 = Custom.
        /// </summary>
        [ObservableProperty]
        public partial int ProxyModeIndex { get; set; }

        /// <summary>
        /// True while the downloading page holds real missions. Only the two path fields are
        /// locked by it: a running mission resolved them when it started, so editing them now
        /// would not move anything already in flight.
        /// </summary>
        [ObservableProperty]
        public partial bool HasActiveDownloads { get; set; }

        /// <summary>Download path and temporary path, the two settings a running mission already read.</summary>
        public bool CanEditPaths => !HasActiveDownloads;

        [ObservableProperty]
        public partial string ProxyAddress { get; set; } = string.Empty;

        [ObservableProperty]
        public partial string ProxyUsername { get; set; } = string.Empty;

        [ObservableProperty]
        public partial string ProxyPassword { get; set; } = string.Empty;

        /// <summary>
        /// Forced HTTP Host header. Empty means "use whatever host the URL names", so the field
        /// stays blank by default and the engine only overrides when the user typed something.
        /// </summary>
        [ObservableProperty]
        public partial string HostHeaderOverride { get; set; } = string.Empty;

        [ObservableProperty]
        public partial bool NotifyOnDownloadCompleted { get; set; }

        [ObservableProperty]
        public partial bool AggregateNotifications { get; set; }

        /// <summary>Windows 11 priority (urgent) notifications for download events.</summary>
        [ObservableProperty]
        public partial bool PriorityNotifications { get; set; }

        [ObservableProperty]
        public partial int LanguageIndex { get; set; }

        [ObservableProperty]
        public partial int ThemeIndex { get; set; }

        /// <summary>Position in <see cref="SearchPlacementOptions"/> == <see cref="SearchBoxPlacement"/> value.</summary>
        [ObservableProperty]
        public partial int SearchPlacementIndex { get; set; }

        [ObservableProperty]
        public partial bool UseServerLastModified { get; set; }

        [ObservableProperty]
        public partial bool ShowDemoTasks { get; set; }

        [ObservableProperty]
        public partial bool WatchClipboard { get; set; }

        [ObservableProperty]
        public partial List<BandwidthWindow> BandwidthWindows { get; set; } = [];

        [ObservableProperty]
        public partial bool SmartLimit { get; set; }

        [ObservableProperty]
        public partial bool CheckUpdates { get; set; }

        [ObservableProperty]
        public partial List<DownloadRule> DownloadRules { get; set; } = [];

        [ObservableProperty]
        public partial bool AutoPasteClipboard { get; set; }

        [ObservableProperty]
        public partial string DownloadPath { get; set; } = string.Empty;

        [ObservableProperty]
        public partial bool CategorizeDownloads { get; set; }

        /// <summary>Placeholder for the download path field: what applies when it is empty.</summary>
        public string DefaultDownloadPathHint => AppPaths.DownloadsFolder;

        /// <summary>Placeholder for the temp path field: parts go beside the finished file.</summary>
        public string DefaultTempPathHint => AppPaths.DownloadsFolder;

        /// <summary>
        /// Index 0 follows the system. The language names stay in their own language on purpose:
        /// a user who cannot read the current UI language still needs to find their own.
        /// </summary>
        public string[] LanguageOptions { get; } =
            [Loc.Get("Lang_System"), "English", "简体中文"];

        public string[] ThemeOptions { get; } =
            [Loc.Get("Theme_System"), Loc.Get("Theme_Light"), Loc.Get("Theme_Dark")];

        /// <summary>Order must match the <see cref="SearchBoxPlacement"/> numbering.</summary>
        public string[] SearchPlacementOptions { get; } =
        [
            Loc.Get("SearchPlacement_InPage"),
            Loc.Get("SearchPlacement_TitleBar"),
        ];

        public string[] MaxConcurrentOptions { get; } =
            ["1", "2", "3", "4", "6", "8", Loc.Get("MaxConcurrent_Unlimited")];

        /// <summary>Order must match the <see cref="CompletionAction"/> numbering.</summary>
        public string[] AfterAllOptions { get; } =
        [
            Loc.Get("Completion_None"),
            Loc.Get("Completion_OpenFolder"),
            Loc.Get("Completion_Sleep"),
            Loc.Get("Completion_Shutdown"),
            Loc.Get("Completion_Exit"),
        ];

        public int MaxConcurrentDownloads => MaxConcurrentValues[
            Math.Clamp(MaxConcurrentIndex, 0, MaxConcurrentValues.Length - 1)];

        public string CloseToTrayToggleText =>
            CloseToTray ? Loc.Get("Toggle_On") : Loc.Get("Toggle_Off");

        /// <summary>Aggregation is meaningless when notifications themselves are off.</summary>
        public bool CanAggregateNotifications => NotifyOnDownloadCompleted;

        /// <summary>Priority only applies to notifications, which have to be on first.</summary>
        public bool CanPriorityNotifications => NotifyOnDownloadCompleted;

        public string PriorityToggleText =>
            PriorityNotifications ? Loc.Get("Toggle_On") : Loc.Get("Toggle_Off");

        [ObservableProperty]
        public partial string StatusMessage { get; set; } = string.Empty;

        [ObservableProperty]
        public partial bool IsStatusVisible { get; set; }

        public SettingsViewModel(
            ISettingsService settings,
            IDownloadService downloads,
            ILogger<SettingsViewModel> logger)
        {
            _settings = settings;
            _downloads = downloads;
            _logger = logger;

            var current = settings.Current;

            ThreadCountIndex = IndexOfThreadCount(current.ThreadCount);
            SpeedLimitIndex = IndexOfSpeedLimit(current.SpeedLimitBytesPerSecond);
            MaxConcurrentIndex = IndexOfMaxConcurrent(current.MaxConcurrentDownloads);
            RequestReferer = current.RequestReferer;
            RequestCookie = current.RequestCookie;
            RequestAuthorization = current.RequestAuthorization;
            HeaderPresets = current.HeaderPresets;
            AfterAllIndex = (int)current.AfterAllDownloads;
            CloseToTray = current.CloseToTray;
            UserAgent = current.UserAgent;
            TempPath = current.TempPath;
            ProxyModeIndex = (int)current.ProxyMode;
            ProxyAddress = current.ProxyAddress;
            ProxyUsername = current.ProxyUsername;
            ProxyPassword = current.ProxyPassword;
            HostHeaderOverride = current.HostHeaderOverride;
            NotifyOnDownloadCompleted = current.NotifyOnDownloadCompleted;
            AggregateNotifications = current.AggregateNotifications;
            PriorityNotifications = current.PriorityNotifications;
            LanguageIndex = current.AppLanguage switch
            {
                "en-US" => 1,
                "zh-CN" => 2,
                _ => 0,
            };
            ThemeIndex = (int)current.AppTheme;
            SearchPlacementIndex = (int)current.SearchBoxPlacement;
            UseServerLastModified = current.UseServerLastModified;
            ShowDemoTasks = current.ShowDemoTasks;
            WatchClipboard = current.WatchClipboard;
            BandwidthWindows = current.BandwidthWindows;
            SmartLimit = current.SmartLimit;
            CheckUpdates = current.CheckUpdates;
            DownloadRules = current.DownloadRules;
            AutoPasteClipboard = current.AutoPasteClipboard;
            DownloadPath = current.DownloadPath;
            CategorizeDownloads = current.CategorizeDownloads;

            // Missions can already be loaded (and running) before this page is opened, so the
            // first value has to be sampled rather than waited for.
            _downloads.ActiveMissions.CollectionChanged += (_, _) => RefreshActiveDownloads();
            RefreshActiveDownloads();

            _isInitializing = false;

            _logger.LogInformation(
                "SettingsViewModel created (threads: {Threads}, speedLimit: {SpeedLimit} B/s, "
                + "language: '{Language}' index {LangIndex}, theme: {Theme} index {ThemeIndex}).",
                ThreadCount,
                SpeedLimitBytesPerSecond,
                current.AppLanguage,
                LanguageIndex,
                current.AppTheme,
                ThemeIndex);
        }

        public IReadOnlyList<int> ThreadOptions => ThreadOptionValues;

        /// <summary>Localized speed limit choices; the bytes stay language-neutral.</summary>
        public SpeedLimitOption[] SpeedLimitOptions { get; } =
        [
            new(SpeedLimitByteValues[0], Loc.Get("SpeedLimit_Unlimited")),
            new(SpeedLimitByteValues[1], "256 KB/s"),
            new(SpeedLimitByteValues[2], "512 KB/s"),
            new(SpeedLimitByteValues[3], "1 MB/s"),
            new(SpeedLimitByteValues[4], "2 MB/s"),
            new(SpeedLimitByteValues[5], "5 MB/s"),
            new(SpeedLimitByteValues[6], "10 MB/s"),
            new(SpeedLimitByteValues[7], "25 MB/s"),
        ];

        /// <summary>Order must match the <see cref="ProxyMode"/> numbering.</summary>
        public string[] ProxyModeOptions { get; } =
        [
            Loc.Get("Proxy_Mode_None"),
            Loc.Get("Proxy_Mode_System"),
            Loc.Get("Proxy_Mode_Custom"),
        ];

        /// <summary>Resolved thread count; falls back to the default while the picker is unset.</summary>
        public int ThreadCount => IsValidThreadIndex(ThreadCountIndex)
            ? ThreadOptionValues[ThreadCountIndex]
            : ThreadOptionValues[DefaultThreadIndex];

        /// <summary>Resolved cap in bytes per second; 0 (unlimited) while the picker is unset.</summary>
        public long SpeedLimitBytesPerSecond => IsValidSpeedIndex(SpeedLimitIndex)
            ? SpeedLimitByteValues[SpeedLimitIndex]
            : 0L;

        public string AppName => Loc.Get("Settings_AppTitle");

        public string AppVersion
        {
            get
            {
                var version = typeof(SettingsViewModel).Assembly.GetName().Version;
                return version is null ? "1.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
            }
        }

        public string AppDescription => Loc.Get("Settings_AppDescription");

        /// <summary>The address field is only meaningful for a custom proxy.</summary>
        public bool IsCustomProxy => ProxyModeIndex == (int)ProxyMode.Custom;

        /// <summary>
        /// Localized state word rendered to the left of the notification switch: WinUI puts
        /// OnContent/OffContent after the switch, which reads backwards in Chinese.
        /// </summary>
        public string NotificationToggleText =>
            NotifyOnDownloadCompleted ? Loc.Get("Toggle_On") : Loc.Get("Toggle_Off");

        /// <summary>Same state word for the aggregation switch.</summary>
        public string AggregateToggleText =>
            AggregateNotifications ? Loc.Get("Toggle_On") : Loc.Get("Toggle_Off");

        public string UseLastModifiedToggleText =>
            UseServerLastModified ? Loc.Get("Toggle_On") : Loc.Get("Toggle_Off");

        public string DemoToggleText =>
            ShowDemoTasks ? Loc.Get("Toggle_On") : Loc.Get("Toggle_Off");

        public string ClipboardToggleText =>
            WatchClipboard ? Loc.Get("Toggle_On") : Loc.Get("Toggle_Off");

        public string UpdateToggleText =>
            CheckUpdates ? Loc.Get("Toggle_On") : Loc.Get("Toggle_Off");

        public string SmartLimitToggleText =>
            SmartLimit ? Loc.Get("Toggle_On") : Loc.Get("Toggle_Off");

        public string AutoPasteToggleText =>
            AutoPasteClipboard ? Loc.Get("Toggle_On") : Loc.Get("Toggle_Off");

        public string CategorizeToggleText =>
            CategorizeDownloads ? Loc.Get("Toggle_On") : Loc.Get("Toggle_Off");

        /// <summary>
        /// Shown as the User-Agent placeholder: an empty field means "use this value".
        /// </summary>
        public string DefaultUserAgentHint => AppSettings.DefaultUserAgent;

        [RelayCommand]
        private void ResetToDefaults()
        {
            _isInitializing = true;

            ThreadCountIndex = DefaultThreadIndex;
            SpeedLimitIndex = 0;
            MaxConcurrentIndex = IndexOfMaxConcurrent(AppSettings.DefaultMaxConcurrentDownloads);
            RequestReferer = string.Empty;
            RequestCookie = string.Empty;
            RequestAuthorization = string.Empty;
            AfterAllIndex = 0;
            CloseToTray = false;
            UserAgent = string.Empty;
            TempPath = string.Empty;
            ProxyModeIndex = (int)ProxyMode.None;
            ProxyAddress = string.Empty;
            ProxyUsername = string.Empty;
            ProxyPassword = string.Empty;
            HostHeaderOverride = string.Empty;
            NotifyOnDownloadCompleted = true;
            AggregateNotifications = false;
            PriorityNotifications = false;
            LanguageIndex = 0;
            ThemeIndex = 0;
            SearchPlacementIndex = 0;
            UseServerLastModified = true;
            ShowDemoTasks = false;
            BandwidthWindows = [];
            CheckUpdates = SmartLimit = WatchClipboard = false;
            DownloadRules = [];
            AutoPasteClipboard = true;
            DownloadPath = string.Empty;
            CategorizeDownloads = false;

            _isInitializing = false;

            Persist();
            ShowStatus(Loc.Get("Status_ResetDone"));
        }

        partial void OnThreadCountIndexChanged(int value)
        {
            OnPropertyChanged(nameof(ThreadCount));
            Persist();
        }

        partial void OnSpeedLimitIndexChanged(int value)
        {
            OnPropertyChanged(nameof(SpeedLimitBytesPerSecond));
            Persist();
        }

        partial void OnMaxConcurrentIndexChanged(int value)
        {
            OnPropertyChanged(nameof(MaxConcurrentDownloads));
            Persist();
        }

        partial void OnRequestRefererChanged(string value) => Persist();

        partial void OnRequestCookieChanged(string value) => Persist();

        partial void OnRequestAuthorizationChanged(string value) => Persist();

        partial void OnHeaderPresetsChanged(List<HeaderPreset> value) => Persist();

        partial void OnAfterAllIndexChanged(int value) => Persist();

        partial void OnCloseToTrayChanged(bool value)
        {
            OnPropertyChanged(nameof(CloseToTrayToggleText));
            Persist();
        }

        partial void OnUserAgentChanged(string value) => Persist();

        partial void OnTempPathChanged(string value) => Persist();

        partial void OnProxyModeIndexChanged(int value)
        {
            OnPropertyChanged(nameof(IsCustomProxy));
            Persist();
        }

        partial void OnHasActiveDownloadsChanged(bool value) =>
            OnPropertyChanged(nameof(CanEditPaths));

        /// <summary>Demo rows are placeholders that never transfer, so they must not lock the page.</summary>
        private void RefreshActiveDownloads() =>
            HasActiveDownloads = _downloads.ActiveMissions.Any(mission => !mission.IsDemo);

        partial void OnProxyAddressChanged(string value) => Persist();

        partial void OnProxyUsernameChanged(string value) => Persist();

        partial void OnProxyPasswordChanged(string value) => Persist();

        partial void OnHostHeaderOverrideChanged(string value) => Persist();

        partial void OnNotifyOnDownloadCompletedChanged(bool value)
        {
            // Turning notifications off must also clear aggregation and priority, not merely
            // disable their switches: a remembered "on" would silently reactivate the moment
            // notifications are switched back on, which is not what the user asked for.
            if (!value)
            {
                AggregateNotifications = false;
                PriorityNotifications = false;
            }

            OnPropertyChanged(nameof(NotificationToggleText));
            OnPropertyChanged(nameof(CanAggregateNotifications));
            OnPropertyChanged(nameof(CanPriorityNotifications));
            Persist();
        }

        partial void OnUseServerLastModifiedChanged(bool value)
        {
            OnPropertyChanged(nameof(UseLastModifiedToggleText));
            Persist();
        }

        partial void OnShowDemoTasksChanged(bool value)
        {
            OnPropertyChanged(nameof(DemoToggleText));

            // Applied live: the rows appear or disappear while the settings page stays open.
            _downloads.SetDemoTasks(value);

            Persist();
        }

        partial void OnWatchClipboardChanged(bool value)
        {
            OnPropertyChanged(nameof(ClipboardToggleText));
            Persist();
        }

        partial void OnBandwidthWindowsChanged(List<BandwidthWindow> value) => Persist();

        partial void OnCheckUpdatesChanged(bool value)
        {
            OnPropertyChanged(nameof(UpdateToggleText));
            Persist();
        }

        partial void OnSmartLimitChanged(bool value)
        {
            OnPropertyChanged(nameof(SmartLimitToggleText));
            Persist();
        }

        partial void OnDownloadRulesChanged(List<DownloadRule> value) => Persist();

        partial void OnAutoPasteClipboardChanged(bool value)
        {
            OnPropertyChanged(nameof(AutoPasteToggleText));
            Persist();
        }

        partial void OnDownloadPathChanged(string value) => Persist();

        partial void OnCategorizeDownloadsChanged(bool value)
        {
            OnPropertyChanged(nameof(CategorizeToggleText));
            Persist();
        }

        partial void OnAggregateNotificationsChanged(bool value)
        {
            OnPropertyChanged(nameof(AggregateToggleText));
            Persist();
        }

        partial void OnPriorityNotificationsChanged(bool value)
        {
            OnPropertyChanged(nameof(PriorityToggleText));
            Persist();
        }

        partial void OnLanguageIndexChanged(int value)
        {
            // Stored immediately so the next launch picks it up; the current process keeps the
            // language it started with because XAML resource lookup is resolved once.
            Persist();

            if (!_uiReady)
            {
                return;
            }

            ShowStatus(Loc.Get("Status_LanguageRestart"));
        }

        partial void OnThemeIndexChanged(int value)
        {
            App.ApplyTheme((AppTheme)value);
            Persist();
        }

        partial void OnSearchPlacementIndexChanged(int value) => Persist();

        private static bool IsValidThreadIndex(int index) => index >= 0 && index < ThreadOptionValues.Length;

        private static bool IsValidSpeedIndex(int index) => index >= 0 && index < SpeedLimitByteValues.Length;

        private static bool IsValidMaxConcurrentIndex(int index) =>
            index >= 0 && index < MaxConcurrentValues.Length;

        private static int IndexOfMaxConcurrent(int maxConcurrent)
        {
            var index = Array.IndexOf(MaxConcurrentValues, maxConcurrent);
            return index >= 0 ? index : Array.IndexOf(MaxConcurrentValues, AppSettings.DefaultMaxConcurrentDownloads);
        }

        private static int IndexOfThreadCount(int threadCount)
        {
            var index = Array.IndexOf(ThreadOptionValues, threadCount);
            return index >= 0 ? index : DefaultThreadIndex;
        }

        private static int IndexOfSpeedLimit(long bytesPerSecond)
        {
            for (var i = 0; i < SpeedLimitByteValues.Length; i++)
            {
                if (SpeedLimitByteValues[i] == bytesPerSecond)
                {
                    return i;
                }
            }

            // An unknown persisted cap falls back to "Unlimited" rather than guessing.
            return 0;
        }

        private void Persist()
        {
            if (_isInitializing
                || ProxyModeIndex is < 0 or > (int)ProxyMode.Custom
                || !IsValidThreadIndex(ThreadCountIndex)
                || !IsValidSpeedIndex(SpeedLimitIndex)
                || !IsValidMaxConcurrentIndex(MaxConcurrentIndex))
            {
                return;
            }

            var current = _settings.Current;
            current.ThreadCount = ThreadCount;
            current.SpeedLimitBytesPerSecond = SpeedLimitBytesPerSecond;
            current.MaxConcurrentDownloads = MaxConcurrentDownloads;
            current.RequestReferer = RequestReferer;
            current.RequestCookie = RequestCookie;
            current.RequestAuthorization = RequestAuthorization;
            current.HeaderPresets = HeaderPresets;
            current.AfterAllDownloads = Enum.IsDefined((CompletionAction)AfterAllIndex)
                ? (CompletionAction)AfterAllIndex
                : CompletionAction.None;
            current.CloseToTray = CloseToTray;
            current.UserAgent = UserAgent;
            current.TempPath = TempPath;
            current.ProxyMode = (ProxyMode)ProxyModeIndex;
            current.ProxyAddress = ProxyAddress;
            current.ProxyUsername = ProxyUsername;
            current.ProxyPassword = ProxyPassword;
            current.HostHeaderOverride = HostHeaderOverride;
            current.NotifyOnDownloadCompleted = NotifyOnDownloadCompleted;
            current.AggregateNotifications = AggregateNotifications;
            current.PriorityNotifications = PriorityNotifications;
            current.AppLanguage = LanguageIndex switch
            {
                1 => "en-US",
                2 => "zh-CN",
                _ => string.Empty,
            };
            current.AppTheme = (AppTheme)ThemeIndex;
            current.SearchBoxPlacement = Enum.IsDefined((SearchBoxPlacement)SearchPlacementIndex)
                ? (SearchBoxPlacement)SearchPlacementIndex
                : SearchBoxPlacement.InPage;
            current.UseServerLastModified = UseServerLastModified;
            current.ShowDemoTasks = ShowDemoTasks;
            current.BandwidthWindows = BandwidthWindows;
            current.SmartLimit = SmartLimit;
            current.CheckUpdates = CheckUpdates;
            current.WatchClipboard = WatchClipboard;
            current.DownloadRules = DownloadRules;
            current.AutoPasteClipboard = AutoPasteClipboard;
            current.DownloadPath = DownloadPath;
            current.CategorizeDownloads = CategorizeDownloads;

            // TODO(persistence): await and surface failures once the store can actually fail.
            _ = _settings.SaveAsync();
        }

        /// <summary>Surfaces a one-line result in the page's InfoBar.</summary>
        public void ShowStatus(string message)
        {
            StatusMessage = message;
            IsStatusVisible = true;
        }
    }
}
