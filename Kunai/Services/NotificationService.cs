using System.Diagnostics;
using System.Runtime.InteropServices;
using Kunai.Infrastructure;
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
    ///
    /// It also owns two batch-wide side effects that share the same "last mission stopped"
    /// moment: the optional completion action (open folder / sleep / shut down).
    /// </summary>
    public sealed class NotificationService : INotificationService, IDisposable
    {
        private readonly ILogger<NotificationService> _logger;
        private readonly ISettingsService _settings;

        private bool _registered;

        /// <summary>
        /// Missions currently queued or transferring in this batch. A mission counts from the
        /// moment it is queued, so a concurrency-limited queue is still one batch.
        /// </summary>
        private int _activeCount;

        private int _pendingSucceeded;
        private int _pendingFailed;
        private int _pendingCancelled;

        public NotificationService(ILogger<NotificationService> logger, ISettingsService settings)
        {
            _logger = logger;
            _settings = settings;

            // The manager insists that handlers are attached before Register is called.
            try
            {
                AppNotificationManager.Default.NotificationInvoked += OnNotificationInvoked;
                _invokedSubscribed = true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not subscribe to notification activations.");
            }

            Register();
        }

        private bool _invokedSubscribed;

        /// <summary>Raised when the user clicks a toast; the argument is the toast's argument string.</summary>
        public event EventHandler<string>? Activated;

        public void OnMissionStarted(DownloadMission mission)
        {
            Interlocked.Increment(ref _activeCount);
        }

        public void OnMissionFinished(DownloadMission mission, MissionOutcome outcome)
        {
            App.Statistics?.Finish(outcome);
            var remaining = Interlocked.Decrement(ref _activeCount);
            if (remaining < 0)
            {
                // Defensive: a stop without a matching start must not wedge the counter.
                Interlocked.Exchange(ref _activeCount, 0);
                remaining = 0;
            }

            switch (outcome)
            {
                case MissionOutcome.Succeeded:
                    Interlocked.Increment(ref _pendingSucceeded);
                    break;

                case MissionOutcome.Failed:
                    Interlocked.Increment(ref _pendingFailed);
                    break;

                default:
                    Interlocked.Increment(ref _pendingCancelled);
                    break;
            }

            var settings = _settings.Current;

            if (settings.NotifyOnDownloadCompleted && !settings.AggregateNotifications)
            {
                if (outcome != MissionOutcome.Cancelled)
                {
                    ShowPerMission(mission, outcome == MissionOutcome.Succeeded);
                }
            }

            if (remaining > 0)
            {
                // Still missions in flight: hold the results back.
                return;
            }

            var succeeded = Interlocked.Exchange(ref _pendingSucceeded, 0);
            var failed = Interlocked.Exchange(ref _pendingFailed, 0);
            var cancelled = Interlocked.Exchange(ref _pendingCancelled, 0);

            if (settings.NotifyOnDownloadCompleted && settings.AggregateNotifications && succeeded + failed > 0)
            {
                ShowAggregate(succeeded, failed);
            }

            // Only a clean batch triggers the completion action: a failure or a pause means the
            // user may still want the machine awake to deal with it.
            if (ShouldRunCompletionAction(succeeded, failed, cancelled))
            {
                RunCompletionAction(settings.AfterAllDownloads, succeeded);
            }
        }

        internal static bool ShouldRunCompletionAction(int succeeded, int failed, int cancelled) =>
            succeeded > 0 && failed == 0 && cancelled == 0;

        public void Dispose()
        {
            if (!_registered)
            {
                return;
            }

            try
            {
                if (_invokedSubscribed)
                {
                    AppNotificationManager.Default.NotificationInvoked -= OnNotificationInvoked;
                    _invokedSubscribed = false;
                }

                AppNotificationManager.Default.Unregister();
                _logger.LogInformation("App notifications unregistered.");
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Unregistering app notifications failed.");
            }
        }

        private void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
        {
            try
            {
                var argument = args.Argument ?? string.Empty;
                _logger.LogInformation("Notification activated: '{Argument}'.", argument);
                Activated?.Invoke(this, argument);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Handling a notification activation failed.");
            }
        }

        private void ShowPerMission(DownloadMission mission, bool succeeded)
        {
            Show(
                Loc.Get(succeeded ? "Notification_CompletedTitle" : "Notification_FailedTitle"),
                Loc.Format(succeeded ? "Notification_CompletedBody" : "Notification_FailedBody", mission.FileName),
                mission.Id);
        }

        private void ShowAggregate(int succeeded, int failed)
        {
            var body = failed == 0
                ? Loc.Format("Notification_AggregateAllSucceeded", succeeded)
                : succeeded == 0
                    ? Loc.Format("Notification_AggregateAllFailed", failed)
                    : Loc.Format("Notification_AggregateMixed", succeeded, failed);

            Show(Loc.Get("Notification_AggregateTitle"), body, null);
        }

        private void Show(string title, string body, string? missionId)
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

                // The click handler reads this back to know which finished file to open.
                if (missionId is not null)
                {
                    builder.AddArgument("mission", missionId);
                }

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

        private void RunCompletionAction(CompletionAction action, int succeeded)
        {
            if (action == CompletionAction.None)
            {
                return;
            }

            try
            {
                switch (action)
                {
                    case CompletionAction.OpenFolder:
                    {
                        var folder = string.IsNullOrWhiteSpace(_settings.Current.DownloadPath)
                            ? AppPaths.DownloadsFolder
                            : _settings.Current.DownloadPath;
                        Directory.CreateDirectory(folder);
                        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
                        break;
                    }

                    case CompletionAction.Exit:
                        App.DispatcherQueue?.TryEnqueue(() =>
                        {
                            if (Volatile.Read(ref _activeCount) == 0 && Microsoft.UI.Xaml.Application.Current is App app)
                            {
                                app.OnTrayExit();
                            }
                        });
                        break;

                    case CompletionAction.Sleep:
                        SetSuspendState(false, true, false);
                        break;

                    case CompletionAction.Shutdown:
                        Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0")
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true,
                        });
                        break;
                }

                _logger.LogInformation(
                    "Completion action {Action} ran after {Succeeded} successful mission(s).",
                    action,
                    succeeded);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Completion action {Action} failed.", action);
            }
        }

        /// <summary>
        /// Reads the mission id out of a toast argument string ("mission=abc", possibly followed
        /// by other key=value pairs). Returns null when the toast carries none.
        /// </summary>
        internal static string? ParseMissionArgument(string? argument)
        {
            if (string.IsNullOrEmpty(argument))
            {
                return null;
            }

            foreach (var part in argument.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = part.IndexOf('=');
                if (separator <= 0)
                {
                    continue;
                }

                if (!string.Equals(part[..separator].Trim(), "mission", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var value = Uri.UnescapeDataString(part[(separator + 1)..]).Trim();
                return value.Length == 0 ? null : value;
            }

            return null;
        }

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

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
