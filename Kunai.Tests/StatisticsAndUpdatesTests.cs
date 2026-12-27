using Kunai.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kunai.Tests
{
    public sealed class StatisticsAndUpdatesTests
    {
        [Fact]
        public void Totals_survive_day_rollover_and_ignore_cancelled_tasks()
        {
            var path = Path.GetTempFileName();
            try
            {
                File.Delete(path);
                var stats = new DownloadStatistics(path, NullLogger.Instance);
                int today = DateOnly.FromDateTime(DateTime.Now).DayNumber;
                stats.Totals.Add(today - 31, 42, 0, 0);
                Parallel.For(0, 100, _ => stats.AddBytes(1000));
                stats.Finish(MissionOutcome.Succeeded);
                stats.Finish(MissionOutcome.Cancelled);
                stats.Finish(MissionOutcome.Failed);
                stats.Tick(flush: true);
                var restored = new DownloadStatistics(path, NullLogger.Instance);
                restored.Load();
                Assert.Equal(100042, restored.Totals.Bytes);
                Assert.Equal(100000, Assert.Single(restored.Totals.Days).Value);
                Assert.Equal(1, restored.Totals.Succeeded);
                Assert.Equal(1, restored.Totals.Failed);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void Release_versions_compare_numerically_and_reject_preview_tags()
        {
            Assert.True(ReleaseCheck.Parse("v1.0.10") > ReleaseCheck.Parse("v1.0.9"));
            Assert.Throws<InvalidDataException>(() => ReleaseCheck.Parse("v1.0.5-beta"));
            Assert.Throws<InvalidDataException>(() => ReleaseCheck.Parse(null));
        }
    }
}
