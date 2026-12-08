using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kunai.Localization;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;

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

        /// <summary>Raised when the view should confirm before a mission is removed.</summary>
        public event EventHandler<DownloadMission>? DeleteRequested;

        [RelayCommand(CanExecute = nameof(CanDeleteSelected))]
        private void DeleteSelected()
        {
            if (SelectedMission is not { } mission)
            {
                return;
            }

            // Demo rows confirm like real ones; the confirmed handler is what ignores them.
            DeleteRequested?.Invoke(this, mission);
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
            if (SelectedMission is not { } mission || mission.IsDemo)
            {
                return;
            }

            await _downloads.ResumeMissionAsync(mission);
            ShowStatus(Loc.Format("Status_Resumed", mission.FileName));
        }

        [RelayCommand(CanExecute = nameof(CanPauseSelected))]
        private async Task PauseSelectedAsync()
        {
            if (SelectedMission is not { } mission || mission.IsDemo)
            {
                return;
            }

            await _downloads.PauseMissionAsync(mission);
            ShowStatus(Loc.Format("Status_Paused", mission.FileName));
        }

        private bool CanDeleteSelected() => SelectedMission is not null;

        /// <summary>Only queued or paused missions can be started.</summary>
        private bool CanStartSelected() => SelectedMission?.CanResume == true;

        /// <summary>Only a mission that is actually transferring can be paused.</summary>
        private bool CanPauseSelected() => SelectedMission?.CanPause == true;

        private void ShowStatus(string message)
        {
            StatusMessage = message;
            IsStatusVisible = true;
        }

        partial void OnSelectedMissionChanged(DownloadMission? value)
        {
            DeleteSelectedCommand.NotifyCanExecuteChanged();
            StartSelectedCommand.NotifyCanExecuteChanged();
            PauseSelectedCommand.NotifyCanExecuteChanged();
        }

        /// <summary>
        /// A mission entering or leaving the transfer state changes what Start / Pause can do,
        /// even when the selection itself did not move.
        /// </summary>
        private void OnMissionUpdated(object? sender, DownloadMission mission)
        {
            if (!ReferenceEquals(mission, SelectedMission))
            {
                return;
            }

            StartSelectedCommand.NotifyCanExecuteChanged();
            PauseSelectedCommand.NotifyCanExecuteChanged();
        }

        private void OnMissionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(EmptyStateVisibility));
            OnPropertyChanged(nameof(ListVisibility));
            OnPropertyChanged(nameof(SummaryText));
        }
    }
}
