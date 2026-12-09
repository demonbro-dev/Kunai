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
    /// Backs the Finished page: completed missions plus New / Delete / Open / Reveal.
    /// Behaviour delegates to <see cref="IDownloadService"/> (placeholder).
    /// </summary>
    public partial class FinishedViewModel : ObservableObject
    {
        private readonly IDownloadService _downloads;
        private readonly ILogger<FinishedViewModel> _logger;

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

            _logger.LogInformation("FinishedViewModel created with {Count} missions.", Missions.Count);
        }

        public ObservableCollection<DownloadMission> Missions => _downloads.CompletedMissions;

        public bool IsEmpty => Missions.Count == 0;

        public Visibility EmptyStateVisibility => IsEmpty ? Visibility.Visible : Visibility.Collapsed;

        public Visibility ListVisibility => IsEmpty ? Visibility.Collapsed : Visibility.Visible;

        public string SummaryText => Missions.Count == 1
            ? Loc.Get("Finished_Summary_One")
            : Loc.Format("Finished_Summary_Many", Missions.Count);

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
            SelectedMission = null;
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

            if (mission.IsFileMissing)
            {
                ShowStatus(Loc.Format("Status_OpenFailed", mission.FileName));
                return;
            }

            await _downloads.RevealCompletedFileAsync(mission);
        }

        private bool CanActOnSelected() => Targets.Count > 0;

        /// <summary>Flips multi-select and keeps every row's checkbox in step with it.</summary>
        [RelayCommand]
        private void ToggleMultiSelect() => IsMultiSelectMode = !IsMultiSelectMode;

        /// <summary>
        /// Called by the page when a row's checkbox changes, so the toolbar buttons re-evaluate
        /// what the current tick set allows.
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

        partial void OnSelectedMissionChanged(DownloadMission? value) => RefreshTargets();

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
    }
}
