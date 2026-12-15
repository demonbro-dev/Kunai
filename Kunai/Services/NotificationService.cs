using Kunai.Localization;
using Kunai.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Kunai.Services
{
    /// <summary>
    /// App notifications via the Windows App SDK.
    ///
    /// A packaged app must declare a toast activator CLSID and a COM exe server in its manifest
    /// (see Package.appxmanifest); without them <see cref="AppNotificationManager.Register"/>
    /// throws. Registration is attempted once at construction and the service degrades to a
    /// no-op afterwards, so a misconfigured manifest costs a log line instead of a crash.
    ///
    /// Two reporting modes:
    ///  * per mission - one toast per finished mission, immediately.
    ///  * aggregate   - results are counted while any mission is still running, then reported
    ///                  once when the last one stops. Suits "queue ten links, walk away".
    /// </summary>
    public sealed class NotificationService : INotificationService, IDisposable
    {
        private readonly ILogger<NotificationService> _logger;
        private readonly ISettingsService _settings;

        private bool _registered;

        /// <summary>Missions currently transferring or queued for this batch.</summary>
        private int _activeCount;

        private int _pendingSucceeded;
        private int _pendingFailed;

        public NotificationService(ILogger<NotificationService> logger, ISettingsService settings)
        {
            _logger = logger;
            _settings = settings;

            Register();
        }

        public void OnMissionStarted(DownloadMission mission)
        {
            if (!_settings.Current.NotifyOnDownloadCompleted)
            {
                return;
            }

            Interlocked.Increment(ref _activeCount);
        }

        public void OnMissionFinished(DownloadMission mission, MissionOutcome outcome)
        {
            var remaining = Interlocked.Decrement(ref _activeCount);
            if (remaining < 0)
            {
                // Defensive: a stop without a matching start must not wedge the counter.
                Interlocked.Exchange(ref _activeCount, 0);
                remaining = 0;
            }

            if (!_settings.Current.NotifyOnDownloadCompleted)
            {
                return;
            }

            switch (outcome)
            {
                case MissionOutcome.Succeeded:
                    Interlocked.Increment(ref _pendingSucceeded);
                    break;

                case MissionOutcome.Failed:
                    Interlocked.Increment(ref _pendingFailed);
                    break;
            }

            if (!_settings.Current.AggregateNotifications)
            {
                if (outcome != MissionOutcome.Cancelled)
                {
                    ShowPerMission(mission, outcome == MissionOutcome.Succeeded);
                }

                return;
            }

            if (remaining > 0)
            {
                // Still missions in flight: hold the results back.
                return;
            }

            var succeeded = Interlocked.Exchange(ref _pendingSucceeded, 0);
            var failed = Interlocked.Exchange(ref _pendingFailed, 0);

            if (succeeded + failed == 0)
            {
                return;
            }

            ShowAggregate(succeeded, failed);
        }

        public void Dispose()
        {
            if (!_registered)
            {
                return;
            }

            try
            {
                AppNotificationManager.Default.Unregister();
                _logger.LogInformation("App notifications unregistered.");
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Unregistering app notifications failed.");
            }
        }

        private void ShowPerMission(DownloadMission mission, bool succeeded)
        {
            Show(
                Loc.Get(succeeded ? "Notification_CompletedTitle" : "Notification_FailedTitle"),
                Loc.Format(succeeded ? "Notification_CompletedBody" : "Notification_FailedBody", mission.FileName));
        }

        private void ShowAggregate(int succeeded, int failed)
        {
            var body = failed == 0
                ? Loc.Format("Notification_AggregateAllSucceeded", succeeded)
                : succeeded == 0
                    ? Loc.Format("Notification_AggregateAllFailed", failed)
                    : Loc.Format("Notification_AggregateMixed", succeeded, failed);

            Show(Loc.Get("Notification_AggregateTitle"), body);
        }

        private void Show(string title, string body)
        {
            if (!_registered)
            {
                return;
            }

            try
            {
                var priority = _settings.Current.PriorityNotifications;

                var builder = new AppNotificationBuilder()
                    .AddText(title)
                    .AddText(body);

                if (priority && AppNotificationBuilder.IsUrgentScenarioSupported())
                {
                    // Windows' priority notification is the "urgent" toast scenario: it can break
                    // through Do Not Disturb and is shown as important. The scenario only exists
                    // from Windows 10 19041 on, so older builds fall back to an ordinary toast.
                    builder.SetScenario(AppNotificationScenario.Urgent);
                }

                var notification = builder.BuildNotification();

                AppNotificationManager.Default.Show(notification);

                if (priority)
                {
                    // The payload is the only proof that the scenario reached the toast; it is
                    // logged only for priority notifications so ordinary logs stay short.
                    _logger.LogInformation("Notification shown: {Title} | {Body} | payload: {Payload}", title, body, notification.Payload);
                }
                else
                {
                    _logger.LogInformation("Notification shown: {Title} | {Body}", title, body);
                }
            }
            catch (Exception ex)
            {
                // The transfer already succeeded; failing to announce it is not fatal.
                _logger.LogWarning(ex, "Failed to show a notification.");
            }
        }

        private void Register()
        {
            try
            {
                AppNotificationManager.Default.Register();
                _registered = true;
                _logger.LogInformation("App notifications registered.");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "App notifications are unavailable; completion toasts will be skipped. "
                    + "Check the toast activator declaration in Package.appxmanifest.");
            }
        }
    }
}
