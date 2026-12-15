using Windows.ApplicationModel;

namespace Kunai.Infrastructure
{
    /// <summary>
    /// The packaged startup task declared in the manifest (TaskId KunaiStartup). Its state
    /// belongs to the system - the user can switch it off in Task Manager - so it is never
    /// mirrored into settings.json.
    /// </summary>
    internal static class StartupRegistration
    {
        private const string TaskId = "KunaiStartup";

        /// <summary>True when the task exists and is enabled (including by policy).</summary>
        public static async Task<bool> IsEnabledAsync()
        {
            try
            {
                var task = await StartupTask.GetAsync(TaskId);
                return task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
            }
            catch
            {
                // No manifest declaration (or an unpackaged run): treat as unavailable.
                return false;
            }
        }

        /// <summary>
        /// Turns the task on or off and reports the state that actually resulted. Enabling can be
        /// refused (DisabledByUser / DisabledByPolicy), in which case the switch must snap back.
        /// </summary>
        public static async Task<bool> SetEnabledAsync(bool enabled)
        {
            try
            {
                var task = await StartupTask.GetAsync(TaskId);

                if (enabled)
                {
                    var state = await task.RequestEnableAsync();
                    return state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
                }

                task.Disable();
                return false;
            }
            catch
            {
                return await IsEnabledAsync();
            }
        }
    }
}
