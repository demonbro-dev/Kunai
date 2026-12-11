using Kunai.Localization;
using Kunai.Models;
using Kunai.Services;
using Kunai.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;

namespace Kunai.Views
{
    /// <summary>
    /// Live mission queue. Mirrors the "Downloading" entry in the navigation pane.
    /// </summary>
    public sealed partial class DownloadingPage : Page
    {
        private TextBox? _urisBox;
        private bool _isDialogOpen;

        /// <summary>
        /// Resolved from the container before <see cref="Page.InitializeComponent"/> runs,
        /// because the generated x:Bind code reads it during initialization.
        /// </summary>
        public DownloadingViewModel ViewModel { get; }

        public DownloadingPage()
        {
            ViewModel = App.Services.GetRequiredService<DownloadingViewModel>();
            InitializeComponent();
        }

        /// <summary>
        /// The view model is a singleton while navigation creates new page instances, so a
        /// handler left behind by an earlier visit outlives its page. Removing first makes the
        /// subscription idempotent: a stale handler has no XamlRoot and would throw.
        /// </summary>
        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            ViewModel.NewMissionsRequested -= OnNewMissionsRequested;
            ViewModel.NewMissionsRequested += OnNewMissionsRequested;

            ViewModel.DeleteRequested -= OnDeleteRequested;
            ViewModel.DeleteRequested += OnDeleteRequested;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            ViewModel.NewMissionsRequested -= OnNewMissionsRequested;
            ViewModel.DeleteRequested -= OnDeleteRequested;
            base.OnNavigatedFrom(e);
        }

        /// <summary>
        /// Confirms a removal and its optional payload deletion. async void for the same reason
        /// as the New dialog: nothing above this frame can catch a failure.
        /// </summary>
        private async void OnDeleteRequested(object? sender, IReadOnlyList<DownloadMission> missions)
        {
            try
            {
                if (XamlRoot is null || missions.Count == 0)
                {
                    return;
                }

                var (confirmed, deleteFile) = await DeletionPrompt.ShowAsync(XamlRoot, missions);
                if (!confirmed)
                {
                    return;
                }

                // Copy the list: DeleteMissionAsync mutates the collection being iterated.
                foreach (var mission in missions.ToList())
                {
                    await ViewModel.DeleteMissionAsync(mission, deleteFile);
                }
            }
            catch (Exception ex)
            {
                App.Services
                    .GetRequiredService<ILogger<DownloadingPage>>()
                    .LogError(ex, "Failed to delete a mission.");
            }
        }

        private void OnMissionSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ViewModel.SelectedMission = MissionsList.SelectedItem as DownloadMission;
        }

        /// <summary>
        /// Right-click menu for an active mission. Built per invocation so the enabled state
        /// reflects the mission's current capability rather than a stale binding:
        /// a failed transfer cannot be restarted, and a server that ignores byte ranges cannot
        /// be paused and resumed - resuming it would start over from zero.
        /// </summary>
        private void OnMissionRightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject origin)
            {
                return;
            }

            var item = FindAncestor<ListViewItem>(origin);
            if (item?.Content is not DownloadMission mission)
            {
                return;
            }

            // In multi-select mode the menu acts on the tick set, so right-clicking an unticked
            // row ticks it rather than silently switching the target. Otherwise the clicked row
            // becomes the single selection, as before.
            if (ViewModel.IsMultiSelectMode)
            {
                if (!mission.IsTicked)
                {
                    mission.IsChecked = true;
                    ViewModel.RefreshTargets();
                }
            }
            else
            {
                ViewModel.SelectedMission = mission;
                MissionsList.SelectedItem = mission;
            }

            var targets = ViewModel.Targets;
            var anyTargets = targets.Count > 0;

            var start = new MenuFlyoutItem
            {
                Text = Loc.Get("Menu_Start"),
                Icon = new FontIcon { Glyph = "\uE768" },
                Command = ViewModel.StartSelectedCommand,

                // Every target has to allow it: mixing a resumable mission with one that cannot
                // resume disables Start for the whole set.
                IsEnabled = anyTargets && targets.All(t => t.CanResume),
            };

            var pause = new MenuFlyoutItem
            {
                Text = Loc.Get("Menu_Pause"),
                Icon = new FontIcon { Glyph = "\uE769" },
                Command = ViewModel.PauseSelectedCommand,
                IsEnabled = anyTargets && targets.All(t => t.CanPause),
            };

            var delete = new MenuFlyoutItem
            {
                Text = Loc.Get("Menu_DeleteMission"),
                Icon = new FontIcon { Glyph = "\uE74D" },
                Command = ViewModel.DeleteSelectedCommand,
                IsEnabled = anyTargets,
            };

            var flyout = new MenuFlyout();
            flyout.Items.Add(start);
            flyout.Items.Add(pause);
            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(delete);

            flyout.ShowAt(MissionsList, new FlyoutShowOptions
            {
                Position = e.GetPosition(MissionsList),
            });

            e.Handled = true;
        }

        private static T? FindAncestor<T>(DependencyObject? element)
            where T : DependencyObject
        {
            while (element is not null)
            {
                if (element is T match)
                {
                    return match;
                }

                element = VisualTreeHelper.GetParent(element);
            }

            return null;
        }

        /// <summary>
        /// Wide multi-line prompt: one URL per line becomes one mission. The dialog is built in
        /// code because it carries no bindable state and lives for a single interaction.
        ///
        /// async void: nothing above this frame can catch a failure, so it must be handled here
        /// or the process dies silently.
        /// </summary>
        /// <summary>
        /// Fills the new-task box with whatever link the clipboard holds, when the option is on.
        /// The whole clipboard block is pasted as long as at least one line parses as an http(s)
        /// URL, so a copied list of links works too.
        /// </summary>
        private async Task TryPrefillFromClipboardAsync()
        {
            if (_urisBox is null)
            {
                return;
            }

            var settings = App.Services.GetRequiredService<ISettingsService>().Current;
            if (!settings.AutoPasteClipboard)
            {
                return;
            }

            try
            {
                var content = Clipboard.GetContent();
                if (!content.Contains(StandardDataFormats.Text))
                {
                    return;
                }

                var text = (await content.GetTextAsync()).Trim();
                if (text.Length == 0)
                {
                    return;
                }

                var hasLink = text
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Trim())
                    .Any(IsWebLink);

                if (hasLink)
                {
                    _urisBox.Text = text;
                }
            }
            catch (Exception ex)
            {
                // The clipboard is shared: another app may be holding it. Not worth a dialog.
                App.Services
                    .GetRequiredService<ILogger<DownloadingPage>>()
                    .LogDebug(ex, "Could not read the clipboard for auto-paste.");
            }
        }

        private static bool IsWebLink(string candidate) =>
            Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        private async void OnNewMissionsRequested(object? sender, EventArgs e)
        {
            try
            {
                // A detached page has no XamlRoot; showing a dialog from it would throw.
                if (XamlRoot is null || _isDialogOpen)
                {
                    return;
                }

                _isDialogOpen = true;

                _urisBox = new TextBox
                {
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    Height = 220,
                    Width = 560,
                    PlaceholderText = Loc.Get("NewDialog_Placeholder"),
                };

                var content = new StackPanel { Spacing = 8 };
                content.Children.Add(new TextBlock
                {
                    Text = Loc.Get("NewDialog_Hint"),
                    TextWrapping = TextWrapping.Wrap,
                });
                content.Children.Add(_urisBox);

                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = Loc.Get("NewDialog_Title"),
                    PrimaryButtonText = Loc.Get("NewDialog_Start"),
                    CloseButtonText = Loc.Get("NewDialog_Cancel"),
                    DefaultButton = ContentDialogButton.Primary,
                    Content = content,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                };

                // Prefill before showing so the user never sees the box empty for a moment.
                await TryPrefillFromClipboardAsync();

                var result = await dialog.ShowAsync();
                if (result != ContentDialogResult.Primary)
                {
                    return;
                }

                var text = _urisBox.Text ?? string.Empty;
                var uris = text
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();

                await ViewModel.AddMissionsAsync(uris);
            }
            catch (Exception ex)
            {
                App.Services
                    .GetRequiredService<ILogger<DownloadingPage>>()
                    .LogError(ex, "Failed to show the new-download dialog.");
            }
            finally
            {
                _isDialogOpen = false;
            }
        }

        /// <summary>
        /// Writes the tick back to the model and re-evaluates the toolbar. Done here rather than
        /// through a two-way x:Bind because that binding is bool?-to-bool and silently drops the
        /// update, leaving the row checked on screen but the model unchanged.
        /// </summary>
        private void OnMissionCheckedChanged(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox { DataContext: DownloadMission mission } box)
            {
                mission.IsChecked = box.IsChecked;
                ViewModel.RefreshTargets();
            }
        }

        /// <summary>
        /// Mirrors the box's text into the view model. Every reason is applied: the filter is a
        /// pure function of the text, so a programmatic set (restoring the page) has to filter too.
        /// </summary>
        private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            ViewModel.SearchText = sender.Text;
        }
    }
}