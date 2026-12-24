using System.Globalization;

namespace Kunai.Infrastructure
{
    /// <summary>Text input is in local time and KiB/s, persisted values are instants and bytes/s.</summary>
    internal static class DownloadOptionInput
    {
        internal const string Timestamp = "yyyy-MM-dd HH:mm:ss";
        private static readonly string[] Formats = ["yyyy-MM-dd HH:mm", Timestamp];

        internal static bool TryTime(string text, DateTimeOffset now, out DateTimeOffset? value)
        {
            value = null;
            if (string.IsNullOrWhiteSpace(text))
            {
                return true;
            }

            // During the spring clock change some local times do not correspond to an instant.
            if (!DateTimeOffset.TryParseExact(text.Trim(), Formats, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal, out var time)
                || time <= now || TimeZoneInfo.Local.IsInvalidTime(time.DateTime))
            {
                return false;
            }

            value = time;
            return true;
        }

        internal static bool TrySpeed(string text, out long bytesPerSecond)
        {
            bytesPerSecond = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return true;
            }

            if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var kib))
            {
                return false;
            }

            bytesPerSecond = kib * 1024L;
            return true;
        }

        internal static bool IsValidHash(string hex) =>
            hex.Length == 0 || (hex.Length == 64 && hex.All(Uri.IsHexDigit));
    }
}
