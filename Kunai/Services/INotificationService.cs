using Kunai.Models;

namespace Kunai.Services
{
    /// <summary>
    /// Surface for user-facing notifications. Kept separate from the download engine so the
    /// engine does not need to know how a notification is delivered.
    /// </summary>
    public interface INotificationService
    {
        /// <summary>
        /// Called when a mission actually starts transferring. Aggregation uses this to know how
        /// many missions are still in flight.
        /// </summary>
        void OnMissionStarted(DownloadMission mission);

        /// <summary>
        /// Called when a mission stops running. With aggregation enabled the results are held
        /// back until the last mission of the batch stops, then reported in one notification.
        /// Never throws: a failed toast must not affect the transfer that just ended.
        /// </summary>
        void OnMissionFinished(DownloadMission mission, MissionOutcome outcome);

        /// <summary>
        /// Raised when the user clicks a notification. The argument is the toast's argument
        /// string: "mission=&lt;id&gt;" for a per-mission toast, empty for an aggregate one.
        /// The event can arrive on a background thread.
        /// </summary>
        event EventHandler<string>? Activated;
    }
}
