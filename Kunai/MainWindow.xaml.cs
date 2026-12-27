using Kunai.Infrastructure;
using Kunai.Localization;
using Kunai.Models;
using Kunai.Services;
using Kunai.ViewModels;
using Kunai.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using WinUIEx;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace Kunai
{
    /// <summary>
    /// The application window: custom title bar plus a navigation pane that hosts the three
    /// top-level pages. Page content lives in Views, not here.
    ///
    /// Derives from <see cref="WindowEx"/> so the minimum size is a property instead of a
    /// WM_GETMINMAXINFO subclass.
    /// </summary>
    public sealed partial class MainWindow : WindowEx
    {
        private uint _clipboardSequence = DesktopActivity.GetClipboardSequenceNumber();
        private string? _clipboardLink;
        private long _hideClipboardAt;

        internal async Task<string> CheckUpdatesAsync(bool automatic)
        {
            try
            {
                var latest = await ReleaseCheck.LatestAsync();
                var current = typeof(MainWindow).Assembly.GetName().Version;
                if (latest is null || latest <= current)
                {
                    UpdateNotice.IsOpen = false;
                    return Loc.Get(latest is null ? "Update_None" : "Update_Current");
                }

                var message = Loc.Format("Update_Available", latest);
                if (!automatic || _settings.Current.CheckUpdates)
                {
                    UpdateNotice.Message = message;
                    UpdateNotice.IsOpen = true;
                }

                return message;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Update check failed.");
                return Loc.Get("Update_Failed");
            }
        }

        internal async void CheckClipboard()
        {
            var sequence = DesktopActivity.GetClipboardSequenceNumber();
            if (!_settings.Current.WatchClipboard || Environment.TickCount64 >= _hideClipboardAt)
            {
                ClipboardPrompt.IsOpen = false;
                _clipboardLink = null;
            }

            if (_clipboardSequence == sequence)
            {
                return;
            }

            _clipboardSequence = sequence;
            ClipboardPrompt.IsOpen = false;
            _clipboardLink = null;
            if (!_settings.Current.WatchClipboard)
            {
                return;
            }

            try
            {
                var data = Clipboard.GetContent();
                if (!data.Contains(StandardDataFormats.Text))
                {
                    return;
                }

                var link = (await data.GetTextAsync()).Trim();
                if (sequence != _clipboardSequence || !_settings.Current.WatchClipboard ||
                    link.Length > 8192 || link.Any(char.IsWhiteSpace) || !DownloadService.ValidMirror(link))
                {
                    return;
                }

                var uri = new Uri(link);
                _clipboardLink = link;
                _hideClipboardAt = Environment.TickCount64 + 15000;
                ClipboardPrompt.Title = Localization.Loc.Format("Clip_Found", uri.IdnHost);
                ClipboardPrompt.IsOpen = true;
            }
            catch (Exception)
            {
                // Clipboard ownership may change while a delayed format is being rendered.
            }
        }

        private async void OnClipboardDownload(object sender, RoutedEventArgs args)
        {
            ClipboardPrompt.IsOpen = false;
            if (_clipboardLink is not { } link)
            {
                return;
            }

            _clipboardLink = null;
            try
            {
                if (NavView.MenuItems[0] is NavigationViewItem item)
                {
                    NavView.SelectedItem = item;
                    NavigateTo(item.Tag as string);
                }

                var model = App.Services.GetRequiredService<DownloadingViewModel>();
                await NewDownloadDialog.ShowAsync(ContentFrame.XamlRoot, model, link);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Clipboard download failed: {Reason}.", ex.GetType().Name);
            }
        }

        private readonly ILogger<MainWindow> _logger;
        private readonly ISettingsService _settings;

        /// <summary>The navigation tag of the page currently in the frame ("downloading", …).</summary>
        private string? _currentTag;

        public MainWindow(ILogger<MainWindow> logger, ISettingsService settings)
        {
            _logger = logger;
            _settings = settings;

            InitializeComponent();

            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);

            // The search box placement can change at run time; settings are saved off the UI thread.
            _settings.Changed += OnSettingsChanged;

            // Resolve the icon against the app directory: a relative path depends on the
            // process working directory, which differs between "dotnet run", a packaged
            // launch from Start, and a debugger launch — the title bar icon would silently
            // fall back to the default one in two of those.
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
            if (File.Exists(iconPath))
            {
                AppWindow.SetIcon(iconPath);
            }
            else
            {
                _logger.LogWarning("App icon not found at {IconPath}; using the default window icon.", iconPath);
            }

            ApplySystemBackdrop();

            // The pane plus the four toolbar buttons need ~900 DIP of width; below that the
            // layout starts clipping, so the window refuses to go smaller.
            MinWidth = 900;
            MinHeight = 600;

            // Select the first pane entry up front so the frame is never empty.
            if (NavView.MenuItems[0] is NavigationViewItem first)
            {
                NavView.SelectedItem = first;
                NavigateTo(first.Tag as string);
            }

            _logger.LogInformation("Main window constructed.");
        }

        /// <summary>
        /// Mica needs Windows 11 (build 22000+). Older targets fall back to Acrylic and then
        /// to the default solid background instead of silently showing an unstyled window.
        /// </summary>
        private void ApplySystemBackdrop()
        {
            if (MicaController.IsSupported())
            {
                SystemBackdrop = new MicaBackdrop();
                _logger.LogInformation("System backdrop applied: {Backdrop}.", "Mica");
            }
            else if (DesktopAcrylicController.IsSupported())
            {
                SystemBackdrop = new DesktopAcrylicBackdrop();
                _logger.LogInformation("System backdrop applied: {Backdrop}.", "DesktopAcrylic");
            }
            else
            {
                _logger.LogWarning("No system backdrop is supported on this OS; using the solid background.");
            }
        }

        private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
        {
            if (args.SelectedItem is NavigationViewItem item)
            {
                NavigateTo(item.Tag as string);
            }
        }

        /// <summary>
        /// Links dragged into the window are accepted as text or as a URL; anything else (files,
        /// images) gets the no-drop cursor.
        /// </summary>
        private void OnWindowDragOver(object sender, DragEventArgs e)
        {
            var hasLink = e.DataView.Contains(StandardDataFormats.Text)
                || e.DataView.Contains(StandardDataFormats.WebLink);

            e.AcceptedOperation = hasLink ? DataPackageOperation.Copy : DataPackageOperation.None;

            if (hasLink && e.DragUIOverride is not null)
            {
                e.DragUIOverride.Caption = Localization.Loc.Get("Drop_Caption");
                e.DragUIOverride.IsCaptionVisible = true;
                e.DragUIOverride.IsContentVisible = false;
            }
        }

        /// <summary>A dropped link becomes a mission, exactly as if it had been typed into New.</summary>
        private async void OnWindowDrop(object sender, DragEventArgs e)
        {
            try
            {
                string? text = null;

                if (e.DataView.Contains(StandardDataFormats.Text))
                {
                    text = await e.DataView.GetTextAsync();
                }
                else if (e.DataView.Contains(StandardDataFormats.WebLink))
                {
                    var link = await e.DataView.GetWebLinkAsync();
                    text = link?.ToString();
                }

                var urls = DroppedLinks.Parse(text);
                if (urls.Count == 0)
                {
                    _logger.LogInformation("A drop carried no http(s) link.");
                    return;
                }

                _logger.LogInformation("Dropped {Count} link(s) on the window.", urls.Count);

                // Show the list the new tasks land in.
                if (NavView.MenuItems[0] is NavigationViewItem first)
                {
                    NavView.SelectedItem = first;
                    NavigateTo(first.Tag as string);
                }

                var downloading = App.Services.GetRequiredService<DownloadingViewModel>();
                await NewDownloadDialog.AddAsync(ContentFrame.XamlRoot, downloading, urls);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not add the dropped links.");
            }
        }

        /// <summary>
        /// Navigation targets are resolved from the pane item's <c>Tag</c>, so the mapping
        /// between pane entries and pages lives in exactly one place.
        /// </summary>
        private void NavigateTo(string? tag)
        {
            Type? pageType = tag switch
            {
                "downloading" => typeof(DownloadingPage),
                "finished" => typeof(FinishedPage),
                "settings" => typeof(SettingsPage),
                _ => null,
            };

            if (pageType is null)
            {
                return;
            }

            _currentTag = tag;

            if (ContentFrame.CurrentSourcePageType != pageType)
            {
                ContentFrame.Navigate(pageType, null, new EntranceNavigationTransitionInfo());
                _logger.LogInformation("Navigated to {Page}.", pageType.Name);
            }

            UpdateTitleSearch();
        }

        private void OnSettingsChanged(object? sender, AppSettings updated) =>
            DispatcherQueue?.TryEnqueue(UpdateTitleSearch);

        /// <summary>
        /// Shows the title-bar search box while the setting asks for it and a task page is
        /// open, and mirrors that page's filter text into the box. On the settings page there is
        /// nothing to search, so the box stays hidden there.
        /// </summary>
        private void UpdateTitleSearch()
        {
            var onTaskPage = _currentTag is "downloading" or "finished";
            var showInTitle = onTaskPage && _settings.Current.SearchBoxPlacement == SearchBoxPlacement.TitleBar;

            TitleSearchBox.Visibility = showInTitle ? Visibility.Visible : Visibility.Collapsed;

            if (showInTitle)
            {
                var text = CurrentSearchText();
                if (TitleSearchBox.Text != text)
                {
                    TitleSearchBox.Text = text;
                }
            }
        }

        private string CurrentSearchText() => _currentTag switch
        {
            "downloading" => App.Services.GetRequiredService<DownloadingViewModel>().SearchText,
            "finished" => App.Services.GetRequiredService<FinishedViewModel>().SearchText,
            _ => string.Empty,
        };

        /// <summary>
        /// The title-bar box edits whichever task list is on screen. The page view models keep
        /// owning the filter text, so switching pages swaps the text with them.
        /// </summary>
        private void OnTitleSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            switch (_currentTag)
            {
                case "downloading":
                    App.Services.GetRequiredService<DownloadingViewModel>().SearchText = sender.Text;
                    break;

                case "finished":
                    App.Services.GetRequiredService<FinishedViewModel>().SearchText = sender.Text;
                    break;
            }
        }
    }
}
