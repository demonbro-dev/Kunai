namespace Kunai.Models
{
    /// <summary>
    /// Drives the colour of a mission's progress bar.
    /// </summary>
    public enum MissionProgressKind
    {
        /// <summary>Server accepted byte ranges: the transfer can resume. Green.</summary>
        Resumable,

        /// <summary>Server ignores Range requests, so a dropped transfer restarts. Amber.</summary>
        NonResumable,

        /// <summary>Transfer ended in an error. Red.</summary>
        Failed,
    }
}
