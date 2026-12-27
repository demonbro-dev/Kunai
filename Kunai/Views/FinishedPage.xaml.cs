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
    /// Completed missions. Mirrors the "Finished" entry in the navigation pane.
    /// </summary>
    public sealed partial class FinishedPage : Page
    {
        public FinishedViewModel ViewModel { get; }

        /// <summary>The settings service whose Changed event keeps the page search box visibility in step.</summary>
        private ISettingsService? _settings;

        public FinishedPage()
        {
            ViewModel = App.Services.GetRequiredService<FinishedViewModel>();
            InitializeComponent();
            _refresh.Tick += OnRefreshVisibleFiles;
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

            _settings = App.Services.GetRequiredService<ISettingsService>();
            _settings.Changed -= OnSettingsChanged;
            _settings.Changed += OnSettingsChanged;
            ApplySearchBoxPlacement(_settings.Current);
            _refresh.Start();
            OnRefreshVisibleFiles(this, EventArgs.Empty);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            ViewModel.DeleteRequested -= OnDeleteRequested;

            if (_settings is not null)
            {
                _settings.Changed -= OnSettingsChanged;
            }

            _refresh.Stop();
            base.OnNavigatedFrom(e);
        }

        private void OnSettingsChanged(object? sender, AppSettings updated) =>
            DispatcherQueue?.TryEnqueue(() => ApplySearchBoxPlacement(updated));

        /// <summary>
        /// The page keeps its toolbar search box only while the setting says "in the task page".
        /// In title-bar mode the window's TitleBar hosts the box instead.
        /// </summary>
        private void ApplySearchBoxPlacement(AppSettings settings) =>
            PageSearchBox.Visibility = settings.SearchBoxPlacement == SearchBoxPlacement.TitleBar
                ? Visibility.Collapsed
                : Visibility.Visible;

        private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(3) };
        private readonly SemaphoreSlim _fileChecks = new(4);
        private readonly HashSet<DownloadMission> _pending = [];

        private void OnRefreshVisibleFiles(object? sender, object args)
        {
            if (MissionsList.ItemsPanelRoot is not ItemsStackPanel panel || panel.FirstVisibleIndex < 0)
            {
                return;
            }

            int last = Math.Min(panel.LastVisibleIndex, ViewModel.VisibleMissions.Count - 1);
            for (int i = panel.FirstVisibleIndex; i <= last; i++)
            {
                CheckFile(ViewModel.VisibleMissions[i], i);
            }
        }

        private void OnHistoryRow(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (!args.InRecycleQueue && args.Phase == 0 && args.Item is DownloadMission mission)
            {
                CheckFile(mission, args.ItemIndex);
            }
        }

        // Bound outstanding probes during fast scrolling. A slow share must not queue a
        // background operation for every row that flashed past the viewport.
        private async void CheckFile(DownloadMission mission, int index)
        {
            var path = mission.TargetPath;
            if (mission.IsDemo || string.IsNullOrEmpty(path) || _pending.Count >= 64 || !_pending.Add(mission))
            {
                return;
            }

            await _fileChecks.WaitAsync();
            try
            {
                if (!_refresh.IsEnabled || index < 0 || index >= ViewModel.VisibleMissions.Count
                    || ViewModel.VisibleMissions[index] != mission || MissionsList.ContainerFromIndex(index) is null)
                {
                    return;
                }

                var exists = await Task.Run(() => File.Exists(path));
                if (mission.TargetPath == path)
                {
                    mission.IsFileMissing = !exists;
                }
            }
            finally
            {
                _pending.Remove(mission);
                _fileChecks.Release();
            }
        }

        private void OnMissionSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ViewModel.SetSelection(MissionsList.SelectedItems.OfType<DownloadMission>().ToList());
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

            // The menu acts on the whole selection. Right-clicking a row that is already selected
            // keeps that selection (so a group can be opened or deleted in one go); right-clicking
            // any other row makes it the only selected row, the way Explorer behaves.
            if (!MissionsList.SelectedItems.Contains(mission))
            {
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
            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(CreateDetailsItem(mission));
            flyout.Items.Add(CreateCopyItem("Menu_CopyLink", mission.SourceUri));
            flyout.Items.Add(CreateCopyItem("Menu_CopyPath", mission.TargetPath));

            flyout.ShowAt(MissionsList, new FlyoutShowOptions
            {
                Position = e.GetPosition(MissionsList),
            });

            e.Handled = true;
        }

        private MenuFlyoutItem CreateDetailsItem(DownloadMission mission)
        {
            var item = new MenuFlyoutItem
            {
                Text = Loc.Get("Menu_Details"),
                Icon = new FontIcon { Glyph = "\uE946" },
            };

            item.Click += async (_, _) =>
            {
                if (XamlRoot is null)
                {
                    return;
                }

                try
                {
                    await MissionDetailsDialog.ShowAsync(XamlRoot, mission);
                }
                catch (Exception ex)
                {
                    App.Services.GetRequiredService<ILogger<FinishedPage>>()
                        .LogWarning(ex, "Could not show the mission details.");
                }
            };

            return item;
        }

        private MenuFlyoutItem CreateCopyItem(string textKey, string value)
        {
            var item = new MenuFlyoutItem
            {
                Text = Loc.Get(textKey),
                Icon = new FontIcon { Glyph = "\uE8C8" },
            };

            item.Click += (_, _) => CopyToClipboard(value);
            return item;
        }

        private void CopyToClipboard(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            try
            {
                var package = new DataPackage();
                package.SetText(text);
                Clipboard.SetContent(package);
                ViewModel.StatusMessage = Loc.Get("Status_Copied");
                ViewModel.IsStatusVisible = true;
            }
            catch (Exception ex)
            {
                App.Services.GetRequiredService<ILogger<FinishedPage>>()
                    .LogWarning(ex, "Could not copy to the clipboard.");
            }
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
        /// Mirrors the box's text into the view model. Every reason is applied: the filter is a
        /// pure function of the text, so a programmatic set (restoring the page) has to filter too.
        /// </summary>
        private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            ViewModel.SearchText = sender.Text;
        }
    }
}