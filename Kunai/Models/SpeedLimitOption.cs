namespace Kunai.Models
{
    /// <summary>
    /// One entry of the "Speed limit" picker. <see cref="BytesPerSecond"/> of 0 means unlimited;
    /// the display text is what the combo box shows.
    /// </summary>
    public sealed record SpeedLimitOption(long BytesPerSecond, string Display);
}
