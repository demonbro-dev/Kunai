using System.Diagnostics;
using System.Runtime.InteropServices;
using Kunai.Infrastructure;
using Kunai.Localization;
using Kunai.Models;
using Kunai.Services;
using Kunai.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Windows.Globalization;
using Windows.UI;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace Kunai
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : Application
    {
        /// <summary>Name of the single instance this app claims.</summary>
        private const string SingleInstanceKey = "Kunai.MainInstance";

        private ILogger? _logger;

        /// <summary>The instance that owns <see cref="SingleInstanceKey"/>, or null before startup.</summary>
        private AppInstance? _mainInstance;

        /// <summary>Set once the user confirmed closing; the retried close is then let through.</summary>
        private bool _allowClose;

        /// <summary>
        /// True while the close prompt is on screen. Closing can be requested again (a second X
        /// click, Alt+F4) while the dialog is open; a second ContentDialog on the same XamlRoot is
        /// not allowed, so repeat requests are simply swallowed.
        /// </summary>
        private bool _closePromptOpen;

        /// <summary>Set by the tray's Exit command: bypasses close-to-tray but not the prompt.</summary>
        private bool _exitFromTray;

        /// <summary>The notification-area icon; created on the UI thread once the window exists.</summary>
        private TrayIcon? _tray;

        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _downloadTimer;

        private readonly CancellationTokenSource _browserLifetime = new();

        /// <summary>
        /// The main application window. Use <c>App.Window</c> from any class that needs
        /// the window reference (for dialogs, pickers, interop, etc.).
        /// </summary>
        public static Window Window { get; private set; } = null!;

        /// <summary>
        /// The UI thread dispatcher. Use <c>App.DispatcherQueue</c> to marshal calls
        /// to the UI thread. Fully qualified to avoid CS0104 ambiguity with
        /// <see cref="Windows.System.DispatcherQueue"/>.
        /// </summary>
        public static Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; private set; } = null!;

        /// <summary>
        /// Application service provider. Resolve services here from code that cannot take
        /// constructor dependencies, such as pages created by <c>Frame.Navigate</c>.
        /// </summary>
        public static IServiceProvider Services { get; private set; } = null!;

        internal static DownloadStatistics Statistics { get; private set; } = null!;

        /// <summary>
        /// The native window handle (HWND). Use for file pickers,
        /// <c>DataTransferManager</c>, and any WinRT interop that requires
        /// <c>InitializeWithWindow</c>.
        /// </summary>
        public static nint WindowHandle => WinUIEx.WindowExtensions.GetWindowHandle(Window);

        /// <summary>
        /// Initializes the singleton application object.
        /// </summary>
        public App()
        {
            Services = ConfigureServices();
            _logger = Services.GetRequiredService<ILoggerFactory>().CreateLogger<App>();

            // Before any window or resource work: a second launch only forwards its activation to
            // the running instance and exits.
            if (!ClaimSingleInstance())
            {
                return;
            }

            // The language override must be in place before any XAML resource lookup happens,
            // which is why this runs before InitializeComponent.
            ApplyLanguage(Services.GetRequiredService<ISettingsService>().Current.AppLanguage);

            InitializeComponent();

            RegisterExceptionHandlers();
        }

        /// <summary>
        /// Claims the named instance that represents "the" Kunai. A second launch forwards its
        /// activation arguments to the owner, which then brings its window forward, and exits -
        /// so opening the app again never produces a duplicate window.
        /// </summary>
        /// <returns><c>true</c> when this process should continue starting up.</returns>
        private bool ClaimSingleInstance()
        {
            try
            {
                _mainInstance = AppInstance.FindOrRegisterForKey(SingleInstanceKey);

                if (_mainInstance.IsCurrent)
                {
                    // Lambda keeps the handler free of the activation-arguments type, which is not
                    // projected in every Windows SDK build.
                    _mainInstance.Activated += (_, _) => BringWindowToFront();
                    _logger?.LogInformation("Registered as the single application instance.");
                    return true;
                }

                _logger?.LogInformation("Another instance owns the key; forwarding activation and exiting.");

                var activationArgs = AppInstance.GetCurrent().GetActivatedEventArgs();
                _mainInstance.RedirectActivationToAsync(activationArgs).AsTask().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                // Losing a race here must not stop the app from starting at all.
                _logger?.LogWarning(ex, "Single-instance check failed; continuing as a normal launch.");
                return true;
            }

            Process.GetCurrentProcess().Kill();
            return false;
        }

        /// <summary>Another launch was redirected here: surface the existing window.</summary>
        private void BringWindowToFront() => DispatcherQueue?.TryEnqueue(ShowWindowToFront);

        /// <summary>Shows the window if the tray hid it, then activates it. UI thread only.</summary>
        private static void ShowWindowToFront()
        {
            if (Window is null)
            {
                return;
            }

            try
            {
                // The window may be hidden to the tray; show it again before activating.
                Window.AppWindow?.Show();
            }
            catch (Exception ex)
            {
                App.Services?.GetService<ILogger<App>>()
                    ?.LogDebug(ex, "Could not show a hidden window before activating it.");
            }

            Window.Activate();
            WinUIEx.WindowExtensions.SetForegroundWindow(Window);
        }

        /// <summary>Tray icon clicked: bring the (possibly hidden) window back.</summary>
        private void OnTrayShow()
        {
            DispatcherQueue?.TryEnqueue(BringWindowToFront);
        }

        private const uint WmClose = 0x0010;

        [DllImport("user32.dll")]
        private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// Tray menu Exit: behave like closing the window. Showing it first matters because the
        /// close prompt lives on the window and the user has to be able to see it.
        ///
        /// It posts WM_CLOSE rather than calling Window.Close(): Window.Close() raises Window.Closed
        /// but not AppWindow.Closing, so the close handler (prompt, pause / fail settlement) would
        /// be skipped and the app would exit with every mission still marked Downloading.
        /// </summary>
        internal void OnTrayExit()
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                ShowWindowToFront();
                _exitFromTray = true;
                PostMessageW(WindowHandle, WmClose, IntPtr.Zero, IntPtr.Zero);
            });
        }

        /// <summary>
        /// A toast was clicked. Per-mission toasts carry the mission id, so a click on a finished
        /// download opens its file; anything else (aggregate toasts, a file that is gone) just
        /// brings the window forward.
        /// </summary>
        private void OnNotificationActivated(object? sender, string argument)
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                BringWindowToFront();

                var missionId = NotificationService.ParseMissionArgument(argument);
                if (string.IsNullOrEmpty(missionId))
                {
                    return;
                }

                try
                {
                    var downloads = Services.GetRequiredService<IDownloadService>();
                    var mission = downloads.CompletedMissions.FirstOrDefault(m => m.Id == missionId);
                    if (mission is null || mission.IsFileMissing)
                    {
                        _logger?.LogInformation("Notification click: mission {Id} has no file to open.", missionId);
                        return;
                    }

                    _ = downloads.OpenCompletedFileAsync(mission);
                    _logger?.LogInformation("Notification click opened {FileName}.", mission.FileName);
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Could not open the file behind a notification.");
                }
            });
        }

        /// <summary>
        /// Switches the language used for XAML resource lookup. An empty tag follows the system.
        /// The lookup is resolved once per process, so this only takes effect on the next start.
        /// </summary>
        public static void ApplyLanguage(string? language)
        {
            try
            {
                ApplicationLanguages.PrimaryLanguageOverride = language ?? string.Empty;

                Services?.GetService<ILogger<App>>()?.LogInformation(
                    "Language override '{Language}'; effective order: {Languages}",
                    language,
                    string.Join(",", ApplicationLanguages.Languages));
            }
            catch (Exception ex)
            {
                Services?.GetService<ILogger<App>>()
                    ?.LogWarning(ex, "Could not apply the language override {Language}.", language);
            }
        }

        /// <summary>Root element we subscribed to, so theme changes are hooked exactly once.</summary>
        private static FrameworkElement? _themedRoot;

        /// <summary>Applies a colour mode to the window content. Takes effect immediately.</summary>
        public static void ApplyTheme(AppTheme theme)
        {
            if (Window?.Content is not FrameworkElement root)
            {
                return;
            }

            if (!ReferenceEquals(_themedRoot, root))
            {
                if (_themedRoot is not null)
                {
                    _themedRoot.ActualThemeChanged -= OnActualThemeChanged;
                }

                _themedRoot = root;
                root.ActualThemeChanged += OnActualThemeChanged;
            }

            root.RequestedTheme = theme switch
            {
                AppTheme.Light => ElementTheme.Light,
                AppTheme.Dark => ElementTheme.Dark,
                _ => ElementTheme.Default,
            };

            // The caption buttons are drawn by the window manager, not by the XAML tree, so they
            // do not follow RequestedTheme. Without this they stay white-on-white in light mode.
            UpdateCaptionButtons(root.ActualTheme);
        }

        /// <summary>
        /// Fires when the effective theme changes, including when the mode is "follow system" and
        /// Windows itself switches between light and dark. XAML recolours itself; the caption
        /// buttons have to be repainted here.
        /// </summary>
        private static void OnActualThemeChanged(FrameworkElement sender, object args)
        {
            UpdateCaptionButtons(sender.ActualTheme);
            Services?.GetService<ILogger<App>>()
                ?.LogInformation("Effective theme changed to {Theme}.", sender.ActualTheme);
        }

        private static void UpdateCaptionButtons(ElementTheme actualTheme)
        {
            var titleBar = Window?.AppWindow?.TitleBar;
            if (titleBar is null)
            {
                return;
            }

            var isDark = actualTheme == ElementTheme.Dark;
            var foreground = isDark ? Colors.White : Colors.Black;
            var inactive = isDark
                ? Color.FromArgb(0xFF, 0x9A, 0x9A, 0x9A)
                : Color.FromArgb(0xFF, 0x60, 0x60, 0x60);

            titleBar.ButtonBackgroundColor = Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
            titleBar.ButtonForegroundColor = foreground;
            titleBar.ButtonInactiveForegroundColor = inactive;
            titleBar.ButtonHoverForegroundColor = foreground;
            titleBar.ButtonPressedForegroundColor = foreground;
            titleBar.ButtonHoverBackgroundColor = isDark
                ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x18, 0x00, 0x00, 0x00);
            titleBar.ButtonPressedBackgroundColor = isDark
                ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x28, 0x00, 0x00, 0x00);
        }

        /// <summary>
        /// Asks before dropping an in-flight download. Confirmed: resumable transfers are paused so
        /// they continue next launch, the rest are marked failed, then the window closes for real.
        /// Cancelled: the close is abandoned and everything keeps running.
        /// </summary>
        private async void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
        {
            if (_allowClose)
            {
                return;
            }

            // The prompt is already up; swallow repeat requests instead of stacking dialogs.
            if (_closePromptOpen)
            {
                args.Cancel = true;
                return;
            }

            if (!_exitFromTray && Services.GetRequiredService<ISettingsService>().Current.CloseToTray)
            {
                // Hide rather than close: the window state (and every running transfer) stays.
                args.Cancel = true;
                Window.AppWindow.Hide();
                _tray?.ShowBalloon(Loc.Get("Tray_BalloonTitle"), Loc.Get("Tray_BalloonBody"));
                _logger?.LogInformation("Window hidden to the tray; downloads keep running.");
                return;
            }

            IDownloadService downloads;
            try
            {
                downloads = Services.GetRequiredService<IDownloadService>();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Could not resolve the download service while closing.");
                return;
            }

            var running = downloads.ActiveMissions
                .Where(m => m.State == MissionState.Downloading && !m.IsDemo)
                .ToList();

            if (running.Count == 0)
            {
                return;
            }

            // Ask first; the close is retried once the user has decided.
            args.Cancel = true;

            bool confirmed;
            _closePromptOpen = true;

            try
            {
                confirmed = await ConfirmCloseAsync(running.Count);
            }
            catch (Exception ex)
            {
                // Typically: another dialog already owns the XamlRoot. Refusing to close is the
                // safe outcome - the running missions keep their state.
                _logger?.LogWarning(ex, "Could not show the close confirmation; staying open.");
                confirmed = false;
            }
            finally
            {
                _closePromptOpen = false;
            }

            if (!confirmed)
            {
                // A cancelled tray-exit must not disarm close-to-tray for the rest of the session:
                // the next X click should hide to the tray again.
                _exitFromTray = false;
                return;
            }

            try
            {
                foreach (var mission in running)
                {
                    await downloads.StopForShutdownAsync(mission);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to settle running missions while closing.");
            }

            _allowClose = true;
            Window.Close();
        }

        private async Task<bool> ConfirmCloseAsync(int runningCount)
        {
            if (Window.Content is not FrameworkElement root || root.XamlRoot is null)
            {
                // No surface to ask on; treat as confirmed rather than trapping the user.
                return true;
            }

            var dialog = new ContentDialog
            {
                XamlRoot = root.XamlRoot,
                Title = Loc.Get("ClosePrompt_Title"),
                Content = new TextBlock
                {
                    Text = Loc.Format("ClosePrompt_Body", runningCount),
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = Loc.Get("ClosePrompt_Confirm"),
                CloseButtonText = Loc.Get("NewDialog_Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };

            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }

        /// <summary>
        /// Invoked when the application is launched.
        /// </summary>
        /// <param name="args">Details about the launch request and process.</param>
        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            _logger?.LogInformation("Application launching.");

            // Resolved before the window: constructing it builds the download service, whose
            // progress updates marshal onto this dispatcher.
            DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

            Statistics = new DownloadStatistics(Path.Combine(AppPaths.DataDirectory, "statistics.json"),
                Services.GetRequiredService<ILogger<DownloadStatistics>>());
            Statistics.Load();
            Window = Services.GetRequiredService<MainWindow>();

            // Before Activate so the window never flashes the system theme first.
            ApplyTheme(Services.GetRequiredService<ISettingsService>().Current.AppTheme);

            // Last chance to persist mission state; the payload is a few kilobytes.
            Window.Closed += OnWindowClosed;

            // Closing is interceptable; Closed is not. Interception is what lets an in-flight
            // download be settled before the process goes away.
            Window.AppWindow.Closing += OnWindowClosing;

            // Resolving the service also registers the toast activator; subscribing here (before
            // the first toast can fire) is what lets a click on a finished-download toast open it.
            Services.GetRequiredService<INotificationService>().Activated += OnNotificationActivated;

            try
            {
                var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
                _tray = new TrayIcon(iconPath, "Kunai", OnTrayShow, OnTrayExit);
            }
            catch (Exception ex)
            {
                // No tray icon is a degraded experience, not a reason to fail startup.
                _logger?.LogWarning(ex, "Could not create the tray icon.");
            }

            Window.Activate();

            // Developer option: view-only placeholder rows. Applied after activation so the
            // collections are already bound to visible lists.
            var downloads = Services.GetRequiredService<IDownloadService>();
            downloads.SetDemoTasks(Services.GetRequiredService<ISettingsService>().Current.ShowDemoTasks);

            var taskbar = new TaskbarProgress(WindowHandle, _logger);
            _downloadTimer = DispatcherQueue.CreateTimer();
            _downloadTimer.Interval = TimeSpan.FromSeconds(1);
            _downloadTimer.Tick += (_, _) =>
            {
                if (!_closePromptOpen && !_allowClose)
                {
                    downloads.Tick();
                    Statistics.Tick();
                    ((MainWindow)Window).CheckClipboard();
                    taskbar.Update(downloads.ActiveMissions);
                }
            };
            _downloadTimer.Start();
            if (Services.GetRequiredService<ISettingsService>().Current.CheckUpdates)
            {
                _ = ((MainWindow)Window).CheckUpdatesAsync(automatic: true);
            }

            _logger?.LogInformation("Main window activated. Handle=0x{Handle:X}", WindowHandle);
            _ = BrowserBridge.ListenAsync(AcceptBrowserLinkAsync, _logger, _browserLifetime.Token);
        }

        private async Task<bool> AcceptBrowserLinkAsync(BrowserRequest request)
        {
            if (_allowClose || _closePromptOpen || _browserLifetime.IsCancellationRequested)
            {
                return false;
            }

            var downloads = Services.GetRequiredService<IDownloadService>();
            var created = await downloads.CreateBrowserMissionAsync(request.Url, request.Cookie);
            _logger?.LogInformation("Accepted {Count} browser download(s).", created.Count);
            return created.Count == 1;
        }

        /// <summary>
        /// Builds the application container. Kept intentionally small: register services
        /// here as the app grows (data access, settings, dialogs, background workers).
        /// </summary>
        private static IServiceProvider ConfigureServices()
        {
            var services = new ServiceCollection();
            var logDirectory = AppPaths.LogDirectory;

            services.AddLogging(builder =>
            {
                builder.SetMinimumLevel(LogLevel.Debug);
#if DEBUG
                builder.AddDebug();
#endif
                builder.AddProvider(new FileLoggerProvider(logDirectory, LogLevel.Information));
            });

            services.AddSingleton<ISettingsService, SettingsService>();
            services.AddSingleton<IMissionStore, MissionStore>();
            services.AddSingleton<INotificationService, NotificationService>();
            services.AddSingleton<IDownloadService, DownloadService>();

            services.AddSingleton<MainWindow>();
            services.AddSingleton<DownloadingViewModel>();
            services.AddSingleton<FinishedViewModel>();
            services.AddSingleton<SettingsViewModel>();

            var provider = services.BuildServiceProvider();

            // Crash logs are the only diagnostic trail we have; make the path discoverable.
            System.Diagnostics.Debug.WriteLine($"[Kunai] Log directory: {logDirectory}");
            return provider;
        }

        /// <summary>
        /// Flushes both mission lists when the window closes. Blocking is intentional and cheap:
        /// the write is a couple of kilobytes and the process is about to exit.
        /// </summary>
        private void OnWindowClosed(object sender, WindowEventArgs args)
        {
            _downloadTimer?.Stop();
            _browserLifetime.Cancel();
            Statistics?.Tick(flush: true);
            try
            {
                _tray?.Dispose();
                _tray = null;

                var downloads = Services.GetRequiredService<IDownloadService>();
                var store = Services.GetRequiredService<IMissionStore>();

                store.SaveActiveAsync(downloads.ActiveMissions, force: true).GetAwaiter().GetResult();
                store.SaveCompletedAsync(downloads.CompletedMissions).GetAwaiter().GetResult();

                // Documented requirement: clean up the notification registration before exit.
                (Services.GetService(typeof(INotificationService)) as IDisposable)?.Dispose();

                _logger?.LogInformation("Mission state flushed on shutdown.");
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to flush mission state on shutdown.");
            }
        }

        /// <summary>
        /// Any unhandled exception in a WinUI app is otherwise a silent crash.
        /// Log it first, then let the runtime terminate as usual.
        /// </summary>
        private void RegisterExceptionHandlers()
        {
            UnhandledException += (_, e) =>
                _logger?.LogCritical(e.Exception, "Unhandled XAML exception: {Message}", e.Message);

            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                _logger?.LogCritical(
                    e.ExceptionObject as Exception,
                    "Unhandled AppDomain exception (terminating: {IsTerminating})",
                    e.IsTerminating);

            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                _logger?.LogError(e.Exception, "Unobserved task exception.");
                e.SetObserved();
            };
        }
    }
}
