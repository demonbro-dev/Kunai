using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kunai.Localization;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;


namespace Kunai.ViewModels
{
    /// <summary>
    /// Backs the Downloading page: the live mission list plus the New / Delete actions.
    /// All behaviour calls into <see cref="IDownloadService"/>, which is still a placeholder,
    /// so the commands log and surface a hint instead of moving bytes.
    /// </summary>
    public partial class DownloadingViewModel : ObservableObject
    {
        private readonly IDownloadService _downloads;
        private readonly ILogger<DownloadingViewModel> _logger;

        [ObservableProperty]
        public partial DownloadMission? SelectedMission { get; set; }

        /// <summary>
        /// While on, every row shows a checkbox and the toolbar acts on everything ticked
        /// instead of on the single selected row.
        /// </summary>
        [ObservableProperty]
        public partial bool IsMultiSelectMode { get; set; }

        /// <summary>
        /// Rows the toolbar and the context menu act on: everything ticked in multi-select mode,
        /// otherwise just the selected row.
        /// </summary>
        public IReadOnlyList<DownloadMission> Targets => IsMultiSelectMode
            ? Missions.Where(mission => mission.IsTicked).ToList()
            : SelectedMission is { } single ? [single] : [];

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

            _logger.LogInformation("DownloadingViewModel created with {Count} missions.", Missions.Count);
        }

        /// <summary>Same instance the service owns, so background updates land in the list.</summary>
        public ObservableCollection<DownloadMission> Missions => _downloads.ActiveMissions;

        public bool IsEmpty => Missions.Count == 0;

        public Visibility EmptyStateVisibility => IsEmpty ? Visibility.Visible : Visibility.Collapsed;

        public Visibility ListVisibility => IsEmpty ? Visibility.Collapsed : Visibility.Visible;

        public string SummaryText => Missions.Count == 1
            ? Loc.Get("Downloading_Summary_One")
            : Loc.Format("Downloading_Summary_Many", Missions.Count);

        /// <summary>Raised when the view should prompt for URLs; the page owns the dialog.</summary>
        public event EventHandler? NewMissionsRequested;

        [RelayCommand]
        private void NewMission() => NewMissionsRequested?.Invoke(this, EventArgs.Empty);

        /// <summary>Creates one mission per line of input typed into the New dialog.</summary>
        public async Task AddMissionsAsync(IReadOnlyList<string> sourceUris)
        {
            if (sourceUris.Count == 0)
            {
                ShowStatus(Loc.Get("Status_NoValidUrls"));
                return;
            }

            var created = await _downloads.CreateMissionsAsync(sourceUris);

            ShowStatus(created.Count == 0
                ? Loc.Get("Status_NoValidUrls")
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
            SelectedMission = null;
            ShowStatus(Loc.Format("Status_Deleted", mission.FileName));
        }

        [RelayCommand(CanExecute = nameof(CanStartSelected))]
        private async Task StartSelectedAsync()
        {
            var targets = Targets.Where(mission => !mission.IsDemo).ToList();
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

        /// <summary>Flips multi-select and keeps every row's checkbox in step with it.</summary>
        [RelayCommand]
        private void ToggleMultiSelect() => IsMultiSelectMode = !IsMultiSelectMode;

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
        /// Called by the page when a row's checkbox changes, so the toolbar buttons re-evaluate
        /// what the current tick set allows.
        /// </summary>
        public void RefreshTargets()
        {

            DeleteSelectedCommand.NotifyCanExecuteChanged();
            StartSelectedCommand.NotifyCanExecuteChanged();
            PauseSelectedCommand.NotifyCanExecuteChanged();
        }

        /// <summary>
        /// Ticking a row has to re-evaluate the toolbar. This is driven by the model rather than
        /// the CheckBox events because those fire before the two-way binding has written the new
        /// value back, which made the buttons read a stale tick set.
        /// </summary>
        private void OnMissionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(DownloadMission.IsChecked))
            {
                RefreshTargets();
            }
        }

        partial void OnIsMultiSelectModeChanged(bool value)
        {
            foreach (var mission in Missions)
            {
                mission.ShowsCheckBox = value;

                // Leaving multi-select must not leave ticks behind, or the next entry would act
                // on a set the user never chose.
                if (!value)
                {
                    mission.IsChecked = false;
                }
            }

            if (value)
            {
                SelectedMission = null;
            }

            RefreshTargets();
        }

        partial void OnSelectedMissionChanged(DownloadMission? value) => RefreshTargets();

        /// <summary>
        /// A mission entering or leaving the transfer state changes what Start / Pause can do,
        /// even when the selection itself did not move.
        /// </summary>
        private void OnMissionUpdated(object? sender, DownloadMission mission)
        {
            if (IsMultiSelectMode ? mission.IsTicked : ReferenceEquals(mission, SelectedMission))
            {
                RefreshTargets();
            }
        }

        private void OnMissionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {

            // Rows added while multi-select is on still need their checkbox visible.
            if (e.NewItems is not null)
            {
                foreach (DownloadMission mission in e.NewItems)
                {
                    mission.PropertyChanged += OnMissionPropertyChanged;
                    mission.ShowsCheckBox = IsMultiSelectMode;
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
            OnPropertyChanged(nameof(SummaryText));
        }
    }
}
