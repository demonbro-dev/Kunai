using System.Globalization;

namespace Kunai.Models
{
    public sealed record BandwidthWindow(bool Weekend, int Start, int End, int KiB)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public string TimeRange => $"{Start / 60:00}:{Start % 60:00} – {End / 60:00}:{End % 60:00}";

        [System.Text.Json.Serialization.JsonIgnore]
        public string LimitText => $"{KiB:N0} KiB/s";

        [System.Text.Json.Serialization.JsonIgnore]
        public string Days => Localization.Loc.Get(Weekend ? "Time_Weekend" : "Time_Weekday");

        public static bool TryMinute(string value, out int minute)
        {
            bool valid = TimeOnly.TryParseExact(value.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time);
            minute = time.Hour * 60 + time.Minute;
            return valid;
        }

        internal bool Applies(DateTime now)
        {
            var minute = now.Hour * 60 + now.Minute;
            var overnight = Start > End;
            var day = overnight && minute < End ? now.AddDays(-1) : now;
            return Weekend == (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                && (overnight ? minute >= Start || minute < End : minute >= Start && minute < End);
        }

        internal static long Limit(AppSettings settings, bool busy, DateTime now)
        {
            long limit = Infrastructure.DesktopActivity.Limit(settings.SpeedLimitBytesPerSecond, busy && settings.SmartLimit);
            foreach (var window in settings.BandwidthWindows)
            {
                var cap = window.KiB * 1024L;
                if (window.Applies(now) && (limit == 0 || cap < limit))
                {
                    limit = cap;
                }
            }

            return limit;
        }
    }
}
