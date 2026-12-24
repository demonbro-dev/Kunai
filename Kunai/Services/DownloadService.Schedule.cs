using Kunai.Infrastructure;
using Kunai.Models;
using Microsoft.Extensions.Logging;

namespace Kunai.Services
{
    public sealed partial class DownloadService
    {
        // The window dispatcher keeps ticking in the tray. The store coalesces checkpoints
        // independently of the number of missions, connections and UI progress events.
        private volatile bool _smartActive;

        public void Tick()
        {
            var settings = _settings.Current;
            var busy = settings.SmartLimit && !_running.IsEmpty && DesktopActivity.IsBusy();
            _rateLimiter.UpdateLimit(BandwidthWindow.Limit(settings, busy, DateTime.Now));
            if (_smartActive != busy)
            {
                _smartActive = busy;
                _logger.LogInformation("Smart bandwidth limit active: {Active}.", busy);
            }

            if (ApplySchedules(DateTimeOffset.Now))
            {
                ScheduleQueuedMissions();
            }

            if (!_running.IsEmpty)
            {
                _ = CheckpointAsync();
            }
        }

        private bool ApplySchedules(DateTimeOffset now)
        {
            bool changed = false;
            foreach (var mission in ActiveMissions)
            {
                if (mission.IsDemo || _editing.Contains(mission.Id))
                {
                    continue;
                }

                // After sleep or restart both deadlines may already have passed. Do not
                // briefly start a transfer that was supposed to stop before we woke up.
                if (mission.RetryAt <= now)
                {
                    mission.RetryAt = null;
                }

                if (mission.PauseAt <= now)
                {
                    changed = true;
                    mission.PauseAt = null;
                    mission.StartAt = null;
                    switch (mission.State)
                    {
                        case MissionState.Scheduled:
                        case MissionState.Queued:
                            mission.State = mission.SupportsResume ? MissionState.Paused : MissionState.Ready;
                            _notifications.OnMissionFinished(mission, MissionOutcome.Cancelled);
                            break;
                        case MissionState.WaitingForNetwork:
                        case MissionState.Downloading:
                            _ = PauseMissionAsync(mission);
                            break;
                    }

                    _logger.LogInformation("Scheduled pause reached for {FileName}.", mission.FileName);
                    RaiseMissionUpdated(mission);
                }
                else if (mission.State == MissionState.Scheduled && mission.StartAt <= now)
                {
                    changed = true;
                    mission.StartAt = null;
                    mission.State = MissionState.Queued;
                    _logger.LogInformation("Scheduled start reached for {FileName}.", mission.FileName);
                    RaiseMissionUpdated(mission);
                }
            }

            if (changed)
            {
                _ = _store.SaveActiveAsync(ActiveMissions, force: true);
            }

            return changed;
        }
    }
}
