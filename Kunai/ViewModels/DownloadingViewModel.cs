using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kunai.Localization;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;


namespace Kunai.ViewModels
{
    /// <summary>
    /// Backs the Downloading page: the live mission list plus the New / Delete actions.
    /// </summary>
    public partial class DownloadingViewModel : ObservableObject
    {
        private readonly IDownloadService _downloads;
        private readonly ILogger<DownloadingViewModel> _logger;

        /// <summary>
        /// While on, the list switches to the control's Multiple mode so every row carries a
        /// checkbox - the way to pick several rows by touch, where there is no Ctrl or Shift.
        /// Off (the default) is Extended mode: plain click selects one row, Ctrl+click toggles a
        /// row and Shift+click selects the run from the anchor to the clicked row.
        /// </summary>
        [ObservableProperty]
        public partial bool IsMultiSelectMode { get; set; }

        /// <summary>The ListView's selection mode; see <see cref="IsMultiSelectMode"/>.</summary>
        public ListViewSelectionMode SelectionMode =>
            IsMultiSelectMode ? ListViewSelectionMode.Multiple : ListViewSelectionMode.Extended;

        private readonly List<DownloadMission> _selection = [];

        /// <summary>
        /// Rows the toolbar and the context menu act on. The ListView owns the selection -
        /// Ctrl/Shift and the checkboxes are its own behaviour - and the page hands the
        /// resulting set over on every SelectionChanged.
        /// </summary>
        public IReadOnlyList<DownloadMission> Targets => _selection;

        /// <summary>
        /// Takes the selection the ListView reports. An item removed from the list (filtered
        /// out, or a finished download leaving this page) has already dropped out of SelectedItems
        /// before this runs; that is intended - it leaves with its selection.
        /// </summary>
        public void SetSelection(IEnumerable<DownloadMission> missions)
        {
            _selection.Clear();
            _selection.AddRange(missions);

            RefreshTargets();
        }

        /// <summary>Filter text from the toolbar search box; empty shows everything.</summary>
        [ObservableProperty]
        public partial string SearchText { get; set; } = string.Empty;

        /// <summary>
        /// What the list is bound to: <see cref="Missions"/> narrowed by <see cref="SearchText"/>.
        /// The two collections are kept in step rather than swapping ItemsSource, which would drop
        /// the selection on every keystroke.
        /// </summary>
        public ObservableCollection<DownloadMission> VisibleMissions { get; } = [];

        [ObservableProperty]
        public partial string StatusMessage { get; set; } = string.Empty;

        [ObservableProperty]
        public partial bool IsStatusVisible { get; set; }

        public DownloadingViewModel(IDownloadService downloads, ILogger<DownloadingViewModel> logger)
        {
            _downloads = downloads;
            _logger = logger;

            Missions.CollectionChanged += OnMissionsChanged;
            _downloads.MissionUpdated += OnMissionUpdated;

            // Rows that already exist when the view model is built need the same subscription
            // that OnMissionsChanged gives to later arrivals.
            foreach (var mission in Missions)
            {
                mission.PropertyChanged += OnMissionPropertyChanged;
            }

            RebuildVisibleMissions();

            _logger.LogInformation("DownloadingViewModel created with {Count} missions.", Missions.Count);
        }

        /// <summary>Same instance the service owns, so background updates land in the list.</summary>
        public ObservableCollection<DownloadMission> Missions => _downloads.ActiveMissions;

        public void SetPriority(IReadOnlyList<DownloadMission> selection, MissionPriority priority) =>
            _downloads.ReorderMissions(selection, priority);

        public void MoveBeside(IReadOnlyList<DownloadMission> selection, DownloadMission anchor, bool after) =>
            _downloads.ReorderMissions(selection, anchor.Priority, anchor, after);

        public bool IsEmpty => Missions.Count == 0;

        public Visibility EmptyStateVisibility => IsEmpty ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>True when there are tasks but the search hides all of them.</summary>
        public bool HasNoMatches => !IsEmpty && VisibleMissions.Count == 0;

        public Visibility NoMatchesVisibility => HasNoMatches ? Visibility.Visible : Visibility.Collapsed;

        public Visibility ListVisibility => VisibleMissions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Raised when the view should prompt for URLs; the page owns the dialog.</summary>
        public event EventHandler? NewMissionsRequested;

        [RelayCommand]
        private void NewMission() => NewMissionsRequested?.Invoke(this, EventArgs.Empty);

        public async Task AddMissionsAsync(IReadOnlyList<string> sourceUris, DownloadOptions options, int repeatedCount)
        {
            if (sourceUris.Count == 0)
            {
                ShowStatus(Loc.Get("Status_NoValidUrls"));
                return;
            }

            var created = await _downloads.CreateMissionsAsync(sourceUris, options);
            var skipped = repeatedCount + sourceUris.Count - created.Count;
            ShowStatus(skipped > 0
                ? Loc.Format("NewDialog_Skipped", created.Count, skipped)
                : Loc.Format("Status_QueuedCount", created.Count));
        }

        /// <summary>Raised when the view should confirm before missions are removed.</summary>
        public event EventHandler<IReadOnlyList<DownloadMission>>? DeleteRequested;

        [RelayCommand(CanExecute = nameof(CanDeleteSelected))]
        private void DeleteSelected()
        {
            var targets = Targets;
            if (targets.Count == 0)
            {
                return;
            }

            // Demo rows confirm like real ones; the confirmed handler is what ignores them.
            DeleteRequested?.Invoke(this, targets);
        }

        /// <summary>Removes the mission once the view has confirmed the prompt.</summary>
        public async Task DeleteMissionAsync(DownloadMission mission, bool deleteLocalFile)
        {
            if (mission.IsDemo)
            {
                return;
            }

            await _downloads.RemoveMissionAsync(mission, deleteLocalFile);
            ShowStatus(Loc.Format("Status_Deleted", mission.FileName));
        }

        [RelayCommand(CanExecute = nameof(CanStartSelected))]
        private async Task StartSelectedAsync()
        {
            // Each resume can immediately occupy a slot. Honor queue order even when
            // the user selected rows in reverse order with Ctrl+click.
            var selected = Targets.ToHashSet();
            var targets = Missions.Where(mission => !mission.IsDemo && selected.Contains(mission)).ToList();
            foreach (var mission in targets)
            {
                await _downloads.ResumeMissionAsync(mission);
            }

            if (targets.Count == 1)
            {
                ShowStatus(Loc.Format("Status_Resumed", targets[0].FileName));
            }
            else if (targets.Count > 1)
            {
                ShowStatus(Loc.Format("Status_ResumedMany", targets.Count));
            }
        }

        [RelayCommand(CanExecute = nameof(CanPauseSelected))]
        private async Task PauseSelectedAsync()
        {
            var targets = Targets.Where(mission => !mission.IsDemo).ToList();
            foreach (var mission in targets)
            {
                await _downloads.PauseMissionAsync(mission);
            }

            if (targets.Count == 1)
            {
                ShowStatus(Loc.Format("Status_Paused", targets[0].FileName));
            }
            else if (targets.Count > 1)
            {
                ShowStatus(Loc.Format("Status_PausedMany", targets.Count));
            }
        }

        private bool CanDeleteSelected() => Targets.Count > 0;

        /// <summary>
        /// Every target has to allow the action. Mixing a resumable mission with one that cannot
        /// resume therefore disables Pause for the whole selection.
        /// </summary>
        private bool CanStartSelected() => Targets.Count > 0 && Targets.All(mission => mission.CanResume);

        /// <summary>Only missions that are actually transferring can be paused.</summary>
        private bool CanPauseSelected() => Targets.Count > 0 && Targets.All(mission => mission.CanPause);

        private void ShowStatus(string message)
        {
            StatusMessage = message;
            IsStatusVisible = true;
        }

        /// <summary>
        /// Re-evaluates the toolbar buttons against the current selection. Called whenever the
        /// selection changes and when a selected mission's state changes.
        /// </summary>
        public void RefreshTargets()
        {
            DeleteSelectedCommand.NotifyCanExecuteChanged();
            StartSelectedCommand.NotifyCanExecuteChanged();
            PauseSelectedCommand.NotifyCanExecuteChanged();
        }

        private void OnMissionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(DownloadMission.FileName) && sender is DownloadMission mission)
            {
                // A mission can be renamed after its probe, so the filter has to follow it.
                SyncVisibleMembership(mission);

                OnPropertyChanged(nameof(ListVisibility));
                OnPropertyChanged(nameof(HasNoMatches));
                OnPropertyChanged(nameof(NoMatchesVisibility));
            }
        }

        partial void OnIsMultiSelectModeChanged(bool value) => OnPropertyChanged(nameof(SelectionMode));

        /// <summary>
        /// A mission entering or leaving the transfer state changes what Start / Pause can do,
        /// even when the selection itself did not move.
        /// </summary>
        private void OnMissionUpdated(object? sender, DownloadMission mission)
        {
            if (_selection.Contains(mission))
            {
                RefreshTargets();
            }
        }

        private void OnMissionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Move)
            {
                var moved = Missions[e.NewStartingIndex];
                var from = VisibleMissions.IndexOf(moved);
                if (from >= 0)
                {
                    var to = VisibleIndex(e.NewStartingIndex);
                    if (from != to)
                    {
                        VisibleMissions.Move(from, to);
                    }
                }

                return;
            }

            SyncVisibleList(e);

            if (e.NewItems is not null)
            {
                foreach (DownloadMission mission in e.NewItems)
                {
                    mission.PropertyChanged += OnMissionPropertyChanged;
                }
            }

            if (e.OldItems is not null)
            {
                foreach (DownloadMission mission in e.OldItems)
                {
                    mission.PropertyChanged -= OnMissionPropertyChanged;
                }
            }

            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(EmptyStateVisibility));
            OnPropertyChanged(nameof(ListVisibility));
            OnPropertyChanged(nameof(HasNoMatches));
            OnPropertyChanged(nameof(NoMatchesVisibility));
        }

        partial void OnSearchTextChanged(string value)
        {
            RebuildVisibleMissions();

            OnPropertyChanged(nameof(ListVisibility));
            OnPropertyChanged(nameof(HasNoMatches));
            OnPropertyChanged(nameof(NoMatchesVisibility));
        }

        /// <summary>Case-insensitive "contains" on the file name; an empty box matches everything.</summary>
        private bool Matches(DownloadMission mission)
        {
            var query = SearchText.Trim();

            return query.Length == 0
                || mission.FileName.Contains(query, StringComparison.OrdinalIgnoreCase);
        }

        private void RebuildVisibleMissions()
        {
            VisibleMissions.Clear();

            foreach (var mission in Missions)
            {
                if (Matches(mission))
                {
                    VisibleMissions.Add(mission);
                }
            }
        }

        /// <summary>
        /// Adds or removes one row, so an arriving mission or a renamed one lands in the right
        /// place without disturbing the rest of the list.
        /// </summary>
        private void SyncVisibleMembership(DownloadMission mission, int index = -1)
        {
            var shouldShow = Matches(mission);
            var isShown = VisibleMissions.Contains(mission);

            if (shouldShow && !isShown)
            {
                VisibleMissions.Insert(VisibleIndex(index < 0 ? Missions.IndexOf(mission) : index), mission);
            }
            else if (!shouldShow && isShown)
            {
                VisibleMissions.Remove(mission);
            }
        }

        // Moving or renaming a row under a filter must preserve the service's actual order.
        private int VisibleIndex(int index) => string.IsNullOrWhiteSpace(SearchText)
            ? index
            : Missions.Take(index).Count(Matches);

        private void SyncVisibleList(NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                RebuildVisibleMissions();
                return;
            }

            if (e.OldItems is not null)
            {
                foreach (DownloadMission mission in e.OldItems)
                {
                    VisibleMissions.Remove(mission);
                }
            }

            if (e.NewItems is not null)
            {
                var index = e.NewStartingIndex;
                foreach (DownloadMission mission in e.NewItems)
                {
                    SyncVisibleMembership(mission, index++);
                }
            }
        }
    }
}
