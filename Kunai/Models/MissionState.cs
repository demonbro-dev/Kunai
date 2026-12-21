namespace Kunai.Models
{
    /// <summary>
    /// Lifecycle of a single download mission.
    /// </summary>
    public enum MissionState
    {
        /// <summary>Accepted but not started yet.</summary>
        Queued,

        /// <summary>Segments are actively transferring.</summary>
        Downloading,

        /// <summary>Stopped by the user; segments keep their offsets so it can resume.</summary>
        Paused,

        /// <summary>All segments finished and the file was merged.</summary>
        Completed,

        /// <summary>Terminated by an error.</summary>
        Failed,

        /// <summary>Restored before the first transfer. Waits for an explicit Start.</summary>
        Ready,

        WaitingForNetwork,

        Scheduled,

        InsufficientSpace,
    }
}
