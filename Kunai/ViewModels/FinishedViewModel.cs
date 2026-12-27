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
    /// Backs the Finished page: completed missions plus New / Delete / Open / Reveal.
    /// Behaviour delegates to <see cref="IDownloadService"/> (placeholder).
    /// </summary>
    public partial class FinishedViewModel : ObservableObject
    {
        private readonly IDownloadService _downloads;
        private readonly ILogger<FinishedViewModel> _logger;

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
        /// out, or deleted) has already dropped out of SelectedItems before this runs; that is
        /// intended - it leaves with its selection.
        /// </summary>
        public void SetSelection(IEnumerable<DownloadMission> missions)
        {
            _selection.Clear();
            _selection.AddRange(missions);

            RefreshTargets();
        }

        [ObservableProperty]
        public partial string StatusMessage { get; set; } = string.Empty;

        [ObservableProperty]
        public partial bool IsStatusVisible { get; set; }

        public FinishedViewModel(IDownloadService downloads, ILogger<FinishedViewModel> logger)
        {
            _downloads = downloads;
            _logger = logger;

            Missions.CollectionChanged += OnMissionsChanged;

            // Rows that already exist when the view model is built need the same subscription
            // that OnMissionsChanged gives to later arrivals.
            foreach (var mission in Missions)
            {
                mission.PropertyChanged += OnMissionPropertyChanged;
            }

            RebuildVisibleMissions();

            _logger.LogInformation("FinishedViewModel created with {Count} missions.", Missions.Count);
        }

        public ObservableCollection<DownloadMission> Missions => _downloads.CompletedMissions;

        /// <summary>Filter text from the toolbar search box; empty shows everything.</summary>
        [ObservableProperty]
        public partial string SearchText { get; set; } = string.Empty;

        /// <summary>
        /// What the list is bound to: <see cref="Missions"/> narrowed by <see cref="SearchText"/>.
        /// The two collections are kept in step rather than swapping ItemsSource, which would drop
        /// the selection on every keystroke.
        /// </summary>
        private readonly HistoryRows _rows = [];
        public ObservableCollection<DownloadMission> VisibleMissions => _rows;

        private sealed class HistoryRows : ObservableCollection<DownloadMission>
        {
            public void Replace(IEnumerable<DownloadMission> matches)
            {
                Items.Clear();
                foreach (var item in matches)
                {
                    Items.Add(item);
                }

                OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
                OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            }
        }

        public bool IsEmpty => Missions.Count == 0;

        public Visibility EmptyStateVisibility => IsEmpty ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>True when there are finished missions but the search hides all of them.</summary>
        public bool HasNoMatches => !IsEmpty && VisibleMissions.Count == 0;

        public Visibility NoMatchesVisibility => HasNoMatches ? Visibility.Visible : Visibility.Collapsed;

        public Visibility ListVisibility => VisibleMissions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Raised when the view should confirm before a mission is removed.</summary>
        public event EventHandler<IReadOnlyList<DownloadMission>>? DeleteRequested;

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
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

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
        private async Task OpenSelectedAsync()
        {
            foreach (var mission in Targets.ToList())
            {
                await OpenMissionAsync(mission);
            }
        }

        /// <summary>
        /// Opens a finished task's file. Shared by the toolbar button and by double-clicking a
        /// row, so both paths honour the same guards.
        /// </summary>
        public async Task OpenMissionAsync(DownloadMission mission)
        {
            if (mission.IsDemo)
            {
                return;
            }

            mission.IsFileMissing = !await Task.Run(() => File.Exists(mission.TargetPath));
            if (mission.IsFileMissing)
            {
                ShowStatus(Loc.Format("Status_OpenFailed", mission.FileName));
                return;
            }

            await _downloads.OpenCompletedFileAsync(mission);
        }

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
        private async Task RevealSelectedAsync()
        {
            // Revealing several files at once would open several Explorer windows, so multi-select
            // opens the folder of the first target only.
            var mission = Targets.FirstOrDefault();
            if (mission is null || mission.IsDemo)
            {
                return;
            }

            mission.IsFileMissing = !await Task.Run(() => File.Exists(mission.TargetPath));
            if (mission.IsFileMissing)
            {
                ShowStatus(Loc.Format("Status_OpenFailed", mission.FileName));
                return;
            }

            await _downloads.RevealCompletedFileAsync(mission);
        }

        private bool CanActOnSelected() => Targets.Count > 0;

        /// <summary>
        /// Re-evaluates the toolbar buttons against the current selection. Called whenever the
        /// selection changes and when a selected mission's state changes.
        /// </summary>
        public void RefreshTargets()
        {
            DeleteSelectedCommand.NotifyCanExecuteChanged();
            OpenSelectedCommand.NotifyCanExecuteChanged();
            RevealSelectedCommand.NotifyCanExecuteChanged();
        }

        private void ShowStatus(string message)
        {
            StatusMessage = message;
            IsStatusVisible = true;
        }

        partial void OnIsMultiSelectModeChanged(bool value) => OnPropertyChanged(nameof(SelectionMode));

        private void OnMissionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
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

        private int _filterRevision;
        private string _query = string.Empty;

        partial void OnSearchTextChanged(string value)
        {
            _ = ApplyFilterAsync(value.Trim(), ++_filterRevision);
        }

        private async Task ApplyFilterAsync(string query, int revision)
        {
            // Avoid resetting a virtualized history for each keystroke, including title-bar search.
            if (query.Length != 0 && Missions.Count >= 500)
            {
                await Task.Delay(175);
                if (revision != _filterRevision)
                {
                    return;
                }
            }

            if (string.Equals(_query, query, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _query = query;
            RebuildVisibleMissions();

            OnPropertyChanged(nameof(ListVisibility));
            OnPropertyChanged(nameof(HasNoMatches));
            OnPropertyChanged(nameof(NoMatchesVisibility));
        }

        /// <summary>Case-insensitive "contains" on the file name; an empty box matches everything.</summary>
        private bool Matches(DownloadMission mission) =>
            _query.Length == 0 || mission.FileName.Contains(_query, StringComparison.OrdinalIgnoreCase);

        private void RebuildVisibleMissions()
        {
            _rows.Replace(Missions.Where(Matches));
        }

        /// <summary>
        /// Adds or removes one row, so a renamed mission lands in the right place without
        /// disturbing the rest of the list.
        /// </summary>
        private void SyncVisibleMembership(DownloadMission mission)
        {
            var shouldShow = Matches(mission);
            var isShown = VisibleMissions.Contains(mission);

            if (shouldShow && !isShown)
            {
                VisibleMissions.Add(mission);
            }
            else if (!shouldShow && isShown)
            {
                VisibleMissions.Remove(mission);
            }
        }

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
                foreach (DownloadMission mission in e.NewItems)
                {
                    if (Matches(mission))
                    {
                        if (e.NewStartingIndex == 0)
                        {
                            VisibleMissions.Insert(0, mission);
                        }
                        else
                        {
                            VisibleMissions.Add(mission);
                        }
                    }
                }
            }
        }
    }
}
