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
    /// Backs the Finished page: completed missions plus New / Delete / Open / Reveal.
    /// Behaviour delegates to <see cref="IDownloadService"/> (placeholder).
    /// </summary>
    public partial class FinishedViewModel : ObservableObject
    {
        private readonly IDownloadService _downloads;
        private readonly ILogger<FinishedViewModel> _logger;

        [ObservableProperty]
        public partial DownloadMission? SelectedMission { get; set; }

        [ObservableProperty]
        public partial string StatusMessage { get; set; } = string.Empty;

        [ObservableProperty]
        public partial bool IsStatusVisible { get; set; }

        public FinishedViewModel(IDownloadService downloads, ILogger<FinishedViewModel> logger)
        {
            _downloads = downloads;
            _logger = logger;

            Missions.CollectionChanged += OnMissionsChanged;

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
        public event EventHandler<DownloadMission>? DeleteRequested;

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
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

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
        private async Task OpenSelectedAsync()
        {
            if (SelectedMission is { } mission)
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
            if (SelectedMission is not { } mission || mission.IsDemo)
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

        private bool CanActOnSelected() => SelectedMission is not null;

        private void ShowStatus(string message)
        {
            StatusMessage = message;
            IsStatusVisible = true;
        }

        partial void OnSelectedMissionChanged(DownloadMission? value)
        {
            DeleteSelectedCommand.NotifyCanExecuteChanged();
            OpenSelectedCommand.NotifyCanExecuteChanged();
            RevealSelectedCommand.NotifyCanExecuteChanged();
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
