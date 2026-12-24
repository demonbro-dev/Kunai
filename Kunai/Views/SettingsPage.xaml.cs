using System.ComponentModel;
using Kunai.Infrastructure;
using Kunai.Localization;
using Kunai.Models;
using Kunai.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using Windows.System;

namespace Kunai.Views
{
    /// <summary>
    /// Settings, grouped the way the design sketch lays them out: threads, speed limit,
    /// user agent, temp path, proxy, notifications, and a More block. Every control writes
    /// straight through to the view model.
    /// </summary>
    public sealed partial class SettingsPage : Page
    {
        private DownloadRule? _draggedRule;

        public SettingsViewModel ViewModel { get; }

        public SettingsPage()
        {
            ViewModel = App.Services.GetRequiredService<SettingsViewModel>();
            InitializeComponent();

            // Bindings write their initial values during InitializeComponent; only after the page
            // is up should a change be treated as user input.
            Loaded += async (_, _) =>
            {
                ViewModel.MarkUiReady();
                _uiReady = true;
                await SyncStartupToggleAsync();
            };

            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        private bool _uiReady;
        private bool _syncingStartupToggle;
        private bool _confirmingAfterAll;

        /// <summary>
        /// Selecting "sleep" or "shut down" changes what happens when a long download ends, so a
        /// slip of the wheel should not be able to arm it. Cancel puts the choice back to None.
        /// </summary>
        private async void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!_uiReady || _confirmingAfterAll || e.PropertyName != nameof(SettingsViewModel.AfterAllIndex))
            {
                return;
            }

            var action = (CompletionAction)ViewModel.AfterAllIndex;
            if (action is not (CompletionAction.Sleep or CompletionAction.Shutdown) || XamlRoot is null)
            {
                return;
            }

            _confirmingAfterAll = true;

            try
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = Loc.Get("AfterAll_ConfirmTitle"),
                    Content = new TextBlock
                    {
                        Text = Loc.Get(action == CompletionAction.Shutdown
                            ? "AfterAll_ConfirmShutdown"
                            : "AfterAll_ConfirmSleep"),
                        TextWrapping = TextWrapping.Wrap,
                    },
                    PrimaryButtonText = Loc.Get("AfterAll_ConfirmOk"),
                    CloseButtonText = Loc.Get("NewDialog_Cancel"),
                    DefaultButton = ContentDialogButton.Close,
                };

                if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                {
                    ViewModel.AfterAllIndex = 0;
                }
            }
            catch (Exception ex)
            {
                App.Services.GetRequiredService<ILogger<SettingsPage>>()
                    .LogWarning(ex, "Could not show the after-all confirmation; reverting to None.");
                ViewModel.AfterAllIndex = 0;
            }
            finally
            {
                _confirmingAfterAll = false;
            }
        }

        /// <summary>Reads the system-owned startup-task state into the switch.</summary>
        private async Task SyncStartupToggleAsync()
        {
            try
            {
                _syncingStartupToggle = true;
                var enabled = await StartupRegistration.IsEnabledAsync();
                if (StartupToggle.IsOn != enabled)
                {
                    StartupToggle.IsOn = enabled;
                }
            }
            finally
            {
                _syncingStartupToggle = false;
                UpdateStartupToggleText();
            }
        }

        /// <summary>State word to the left of the switch, matching the other toggles on the page.</summary>
        private void UpdateStartupToggleText()
        {
            StartupToggleText.Text = StartupToggle.IsOn ? Loc.Get("Toggle_On") : Loc.Get("Toggle_Off");
        }

        private async void OnStartupToggled(object sender, RoutedEventArgs e)
        {
            if (_syncingStartupToggle || !_uiReady)
            {
                return;
            }

            var wanted = StartupToggle.IsOn;

            try
            {
                var actual = await StartupRegistration.SetEnabledAsync(wanted);

                _syncingStartupToggle = true;
                if (StartupToggle.IsOn != actual)
                {
                    StartupToggle.IsOn = actual;
                }

                _syncingStartupToggle = false;
                UpdateStartupToggleText();

                if (actual != wanted)
                {
                    // Typically DisabledByUser / DisabledByPolicy: the system refused.
                    ViewModel.ShowStatus(Loc.Get("Status_StartupRefused"));
                }
            }
            catch (Exception ex)
            {
                App.Services.GetRequiredService<ILogger<SettingsPage>>()
                    .LogWarning(ex, "Could not change the startup task.");
                await SyncStartupToggleAsync();
            }
        }

        /// <summary>Folder picker for the download path.</summary>
        private async void OnBrowseDownloadPathClick(object sender, RoutedEventArgs e) =>
            await PickFolderAsync(path => ViewModel.DownloadPath = path);

        /// <summary>Folder picker for the temporary path.</summary>
        private async void OnBrowseTempPathClick(object sender, RoutedEventArgs e) =>
            await PickFolderAsync(path => ViewModel.TempPath = path);

        private void OnRulesStarting(object sender, DragItemsStartingEventArgs args)
        {
            _draggedRule = args.Items.OfType<DownloadRule>().FirstOrDefault();
            if (_draggedRule is null)
            {
                args.Cancel = true;
                return;
            }

            args.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
            args.Data.SetData("Kunai.Rule", "Move");
        }

        private void OnRulesFinished(ListViewBase sender, DragItemsCompletedEventArgs args) => _draggedRule = null;

        private void OnRuleDrag(object sender, DragEventArgs args) => RouteRuleDrag(sender, args, drop: false);

        private void OnRuleDrop(object sender, DragEventArgs args) => RouteRuleDrag(sender, args, drop: true);

        private void RouteRuleDrag(object sender, DragEventArgs args, bool drop)
        {
            if (_draggedRule is null || sender is not ListView list)
            {
                return;
            }

            args.Handled = true;
            var item = VisualTreeHelper.FindElementsInHostCoordinates(args.GetPosition(null), list)
                .OfType<ListViewItem>().FirstOrDefault();
            if (item?.Content is not DownloadRule target || target == _draggedRule)
            {
                return;
            }

            args.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
            var after = args.GetPosition(item).Y >= item.ActualHeight / 2;
            if (drop)
            {
                var rules = ViewModel.DownloadRules.ToList();
                rules.Remove(_draggedRule);
                rules.Insert(rules.IndexOf(target) + (after ? 1 : 0), _draggedRule);
                ViewModel.DownloadRules = rules;
            }
            else if (args.DragUIOverride is { } feedback)
            {
                var label = Loc.Format("NewDialog_Rule", ViewModel.DownloadRules.IndexOf(target) + 1);
                feedback.Caption = Loc.Format(after ? "QueueDrop_After" : "QueueDrop_Before", label);
                feedback.IsCaptionVisible = true;
            }
        }

        private void OnMoveRule(object sender, RoutedEventArgs args)
        {
            if (sender is not Button { DataContext: DownloadRule rule, Tag: string direction })
            {
                return;
            }

            var rules = ViewModel.DownloadRules.ToList();
            int from = rules.IndexOf(rule);
            int to = from + (direction == "up" ? -1 : 1);
            if (from < 0 || to < 0 || to >= rules.Count)
            {
                return;
            }
            (rules[from], rules[to]) = (rules[to], rules[from]);
            ViewModel.DownloadRules = rules;
        }

        private void OnRemoveWindow(object sender, RoutedEventArgs args)
        {
            if (sender is FrameworkElement { DataContext: BandwidthWindow item })
            {
                ViewModel.BandwidthWindows = ViewModel.BandwidthWindows.Where(w => !ReferenceEquals(w, item)).ToList();
            }
        }

        private async void OnEditWindow(object sender, RoutedEventArgs args)
        {
            var current = (sender as FrameworkElement)?.DataContext as BandwidthWindow;
            var result = await BandwidthWindowPrompt.ShowAsync(XamlRoot, current);
            if (result is null)
            {
                return;
            }

            var windows = ViewModel.BandwidthWindows.ToList();
            if (current is null)
            {
                windows.Add(result);
            }
            else
            {
                windows[windows.FindIndex(w => ReferenceEquals(w, current))] = result;
            }

            ViewModel.BandwidthWindows = windows;
        }

        private void OnRemoveRule(object sender, RoutedEventArgs args)
        {
            if (sender is FrameworkElement { DataContext: DownloadRule rule })
            {
                ViewModel.DownloadRules = ViewModel.DownloadRules.Where(r => r != rule).ToList();
            }
        }

        private async void OnEditRule(object sender, RoutedEventArgs args)
        {
            var current = (sender as FrameworkElement)?.DataContext as DownloadRule;
            var result = await RuleDialog.EditAsync(XamlRoot, current, ViewModel.HeaderPresets);
            if (result is null)
            {
                return;
            }

            var rules = ViewModel.DownloadRules.ToList();
            if (current is null)
            {
                rules.Add(result);
            }
            else
            {
                rules[rules.IndexOf(current)] = result;
            }

            ViewModel.DownloadRules = rules;
        }

        private async void OnEditPresetClick(object sender, RoutedEventArgs e)
        {
            if (XamlRoot is null)
            {
                return;
            }

            try
            {
                var current = (sender as FrameworkElement)?.DataContext as HeaderPreset;
                var items = ViewModel.HeaderPresets.ToList();
                var changed = await HeaderPresetDialog.EditAsync(XamlRoot, current, items);
                if (changed is null)
                {
                    return;
                }

                if (current is null)
                {
                    items.Add(changed);
                }
                else
                {
                    items[items.IndexOf(current)] = changed;
                    UpdateRulePresets(current.Name, changed.Name);
                }

                ViewModel.HeaderPresets = items;
            }
            catch (Exception)
            {
                ViewModel.ShowStatus(Loc.Get("Preset_Error"));
            }
        }

        private async void OnDeletePresetClick(object sender, RoutedEventArgs e)
        {
            if (XamlRoot is null || sender is not FrameworkElement { DataContext: HeaderPreset item })
            {
                return;
            }

            try
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = Loc.Format("Preset_DeleteTitle", item.Name),
                    Content = Loc.Get("Preset_DeleteHint"),
                    PrimaryButtonText = Loc.Get("Preset_Delete"),
                    CloseButtonText = Loc.Get("NewDialog_Cancel"),
                    DefaultButton = ContentDialogButton.Close,
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    UpdateRulePresets(item.Name, string.Empty);
                    ViewModel.HeaderPresets = ViewModel.HeaderPresets.Where(preset => preset != item).ToList();
                }
            }
            catch (Exception)
            {
                ViewModel.ShowStatus(Loc.Get("Preset_Error"));
            }
        }

        private void UpdateRulePresets(string previous, string replacement)
        {
            var rules = ViewModel.DownloadRules.ToList();
            foreach (var rule in rules.Where(r => r.Preset == previous))
            {
                rule.Preset = replacement;
            }

            ViewModel.DownloadRules = rules;
        }

        private bool _isCredentialsDialogOpen;

        /// <summary>
        /// Edits the custom proxy's sign-in in a dialog. The view model is only touched when the
        /// user confirms; closing the dialog leaves the saved credentials as they were.
        /// </summary>
        private async void OnProxyCredentialsClick(object sender, RoutedEventArgs e)
        {
            if (XamlRoot is null || _isCredentialsDialogOpen)
            {
                return;
            }

            _isCredentialsDialogOpen = true;

            try
            {
                var (confirmed, username, password) = await ProxyCredentialsPrompt.ShowAsync(
                    XamlRoot,
                    ViewModel.ProxyUsername,
                    ViewModel.ProxyPassword);

                if (!confirmed)
                {
                    return;
                }

                ViewModel.ProxyUsername = username;
                ViewModel.ProxyPassword = password;
            }
            finally
            {
                _isCredentialsDialogOpen = false;
            }
        }

        /// <summary>
        /// Shared picker body. <c>CreateFolderPicker</c> associates the picker with the window for
        /// us; the file type filter is a legacy requirement of the picker even though a folder
        /// picker ignores it.
        /// </summary>
        private async Task PickFolderAsync(Action<string> apply)
        {
            try
            {
                var picker = WinUIEx.WindowExtensions.CreateFolderPicker(App.Window);
                picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
                picker.FileTypeFilter.Add("*");

                var folder = await picker.PickSingleFolderAsync();
                if (folder is null)
                {
                    return;
                }

                apply(folder.Path);
            }
            catch (Exception ex)
            {
                App.Services
                    .GetRequiredService<ILogger<SettingsPage>>()
                    .LogError(ex, "Failed to pick a folder.");
            }
        }
        /// <summary>
        /// A combo box changes its selection on a bare wheel scroll, so hovering one while
        /// reading the page can silently change a setting. The event is swallowed here and
        /// forwarded to the page scroller, so the wheel still scrolls instead of doing nothing.
        /// </summary>
        private void OnComboBoxPointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            e.Handled = true;

            if (sender is not DependencyObject element)
            {
                return;
            }

            var scroller = FindAncestor<ScrollViewer>(element);
            if (scroller is null)
            {
                return;
            }

            // One wheel notch is 120 units; ~60 DIP per notch matches the default page scroll.
            var delta = e.GetCurrentPoint(null).Properties.MouseWheelDelta;
            var target = Math.Max(0, scroller.VerticalOffset - (delta / 2.0));
            scroller.ChangeView(null, target, null, disableAnimation: true);
        }

        private static T? FindAncestor<T>(DependencyObject start)
            where T : DependencyObject
        {
            var current = VisualTreeHelper.GetParent(start);

            while (current is not null)
            {
                if (current is T match)
                {
                    return match;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return null;
        }

        /// <summary>Opens the project's source repository in the default browser.</summary>
        private async void OnViewSourceClick(object sender, RoutedEventArgs e)
        {
            try
            {
                await Launcher.LaunchUriAsync(new Uri("https://github.com/demonbro-dev/Kunai"));
            }
            catch (Exception ex)
            {
                App.Services
                    .GetRequiredService<ILogger<SettingsPage>>()
                    .LogError(ex, "Failed to open the source repository.");
            }
        }

        /// <summary>Shows the licence text in a scrollable read-only dialog.</summary>
        private async void OnViewLicenseClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var body = new TextBlock
                {
                    Text = Loc.Get("License_Mit"),
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    FontFamily = new FontFamily("Consolas"),
                };

                var content = new ScrollViewer
                {
                    MaxHeight = 420,
                    Content = body,
                };

                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = Loc.Get("License_Title"),
                    Content = content,
                    CloseButtonText = Loc.Get("License_Close"),
                    DefaultButton = ContentDialogButton.Close,
                };

                await dialog.ShowAsync();
            }
            catch (Exception ex)
            {
                App.Services
                    .GetRequiredService<ILogger<SettingsPage>>()
                    .LogError(ex, "Failed to show the licence dialog.");
            }
        }

        /// <summary>Opens the issue tracker so a user can report a problem or ask a question.</summary>
        private async void OnSendFeedbackClick(object sender, RoutedEventArgs e)
        {
            try
            {
                await Launcher.LaunchUriAsync(new Uri("https://github.com/demonbro-dev/Kunai/issues/new"));
            }
            catch (Exception ex)
            {
                App.Services
                    .GetRequiredService<ILogger<SettingsPage>>()
                    .LogError(ex, "Failed to open the issue tracker.");
            }
        }

        /// <summary>
        /// Writes the logs, settings and mission records to a zip the user chooses. The picker
        /// needs the window handle or it throws on a desktop app.
        /// </summary>
        private async void OnExportDiagnosticsClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var stamp = DateTimeOffset.Now;
                var picker = new Windows.Storage.Pickers.FileSavePicker
                {
                    SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = DiagnosticsExporter.SuggestedFileName(stamp),
                };
                picker.FileTypeChoices.Add("Zip archive", new List<string> { ".zip" });

                WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);

                var file = await picker.PickSaveFileAsync();
                if (file is null)
                {
                    return;
                }

                // The picker has already created the file, so write through its stream rather
                // than reopening the path.
                using (var stream = await file.OpenStreamForWriteAsync())
                {
                    stream.SetLength(0);
                    var written = DiagnosticsExporter.Export(stream, stamp);
                    ViewModel.ShowStatus(Loc.Format("Status_DiagnosticsExported", written));
                }
            }
            catch (Exception ex)
            {
                App.Services
                    .GetRequiredService<ILogger<SettingsPage>>()
                    .LogError(ex, "Failed to export diagnostics.");
                ViewModel.ShowStatus(Loc.Get("Status_DiagnosticsFailed"));
            }
        }
    }
}
