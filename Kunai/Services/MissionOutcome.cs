namespace Kunai.Services
{
    /// <summary>
    /// How a mission left the running state. Cancellation is tracked because aggregation has to
    /// know when the last mission of a batch stops, even if that mission was paused rather than
    /// finished.
    /// </summary>
    public enum MissionOutcome
    {
        Succeeded,
        Failed,
        Cancelled,
    }
}
