using Kunai.Localization;
using Kunai.Models;
using Kunai.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace Kunai.Views
{
    /// <summary>
    /// Completed missions. Mirrors the "Finished" entry in the navigation pane.
    /// </summary>
    public sealed partial class FinishedPage : Page
    {
        public FinishedViewModel ViewModel { get; }

        public FinishedPage()
        {
            ViewModel = App.Services.GetRequiredService<FinishedViewModel>();
            InitializeComponent();
        }

        /// <summary>
        /// Same lifetime rule as the downloading page: the view model is a singleton, so the
        /// subscription must be removed before it is added again.
        /// </summary>
        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);

            ViewModel.DeleteRequested -= OnDeleteRequested;
            ViewModel.DeleteRequested += OnDeleteRequested;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            ViewModel.DeleteRequested -= OnDeleteRequested;
            base.OnNavigatedFrom(e);
        }

        private void OnMissionSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ViewModel.SelectedMission = MissionsList.SelectedItem as DownloadMission;
        }

        /// <summary>
        /// Confirms a removal and its optional payload deletion. async void: the failure has to
        /// be caught here.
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
                    .GetRequiredService<ILogger<FinishedPage>>()
                    .LogError(ex, "Failed to delete a mission.");
            }
        }

        /// <summary>
        /// Right-click menu for a finished mission. Open and Open folder are disabled when the
        /// payload is gone - the mission can outlive its file, and the entry then only exists to
        /// be removed from the history.
        /// </summary>
        /// <summary>
        /// Double-clicking a finished task opens its file, matching the toolbar button. Demo rows
        /// and missing files are filtered inside <see cref="FinishedViewModel.OpenMissionAsync"/>.
        /// </summary>
        private async void OnMissionDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            try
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

                await ViewModel.OpenMissionAsync(mission);
            }
            catch (Exception ex)
            {
                App.Services
                    .GetRequiredService<ILogger<FinishedPage>>()
                    .LogError(ex, "Failed to open a file from a double-click.");
            }
        }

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

            // A target whose file is gone can still be removed, but not opened.
            var canOpen = anyTargets && targets.All(t => !t.IsFileMissing);

            var open = new MenuFlyoutItem
            {
                Text = Loc.Get("Menu_Open"),
                Icon = new FontIcon { Glyph = "\uE8E5" },
                Command = ViewModel.OpenSelectedCommand,
                IsEnabled = canOpen,
            };

            var reveal = new MenuFlyoutItem
            {
                Text = Loc.Get("Menu_OpenFolder"),
                Icon = new FontIcon { Glyph = "\uE838" },
                Command = ViewModel.RevealSelectedCommand,
                IsEnabled = canOpen,
            };

            var delete = new MenuFlyoutItem
            {
                Text = Loc.Get("Menu_DeleteMission"),
                Icon = new FontIcon { Glyph = "\uE74D" },
                Command = ViewModel.DeleteSelectedCommand,
                IsEnabled = anyTargets,
            };

            var flyout = new MenuFlyout();
            flyout.Items.Add(open);
            flyout.Items.Add(reveal);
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