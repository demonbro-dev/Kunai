using Kunai.Infrastructure;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kunai.Tests
{
    public sealed class DownloadAutomationTests
    {
        [Fact]
        public async Task BatchesSkipCompletedBlocksAndRetryOnlyUnfinishedWork()
        {
            bool[] done = [false, false, true, false, false, false];
            var singles = new List<int>();
            var batches = new List<(int, int)>();
            await DownloadService.DispatchChunksAsync(done, 1,
                (index, _) =>
                {
                    singles.Add(index);
                    return Task.CompletedTask;
                },
                _ => { }, NullLogger.Instance, "test", default, _ => 4,
                (start, count, _) =>
                {
                    batches.Add((start, count));
                    return start == 0 ? Task.FromException(new TimeoutException()) : Task.CompletedTask;
                });
            Assert.Equal([(0, 2), (3, 3)], batches);
            Assert.Equal([0, 1], singles);
            Assert.All(done, value => Assert.True(value));
        }

        [Fact]
        public void FastRangesGrowButSplitNearEnd()
        {
            Assert.Equal(1, DownloadService.RangeBatch(0, 262144, 1000, 4));
            Assert.Equal(8, DownloadService.RangeBatch(2097152, 262144, 1000, 4));
            Assert.Equal(1, DownloadService.RangeBatch(2097152, 262144, 8, 4));
        }

        [Fact]
        public void RulesRequireEveryConditionAndKnownSize()
        {
            var rule = new DownloadRule
            {
                Host = "example.org",
                Extensions = ".zip, PDF",
                MinimumMiB = 1,
                MaximumMiB = 2,
            };
            var url = new Uri("https://example.org/get");
            Assert.True(rule.Matches(url, "book.pdf", 1048576));
            Assert.True(rule.Matches(url, "book.ZIP", 2097152));
            Assert.False(rule.Matches(url, "book.zip", 0));
            Assert.False(rule.Matches(url, "book.zip", 2097153));
            Assert.False(rule.Matches(url, "book.exe", 1048576));
            Assert.False(rule.Matches(new Uri("https://sub.example.org/"), "book.zip", 1048576));
        }

        [Fact]
        public void ManualPresetsRequireAnExactHttpsHost()
        {
            var settings = new AppSettings { HeaderPresets = [new HeaderPreset { Name = "files", ProtectedHeaders = "sample" }] };
            var rule = new DownloadRule { Host = "example.org", Preset = "files" };
            Assert.Equal("sample", rule.Headers(settings, new Uri("https://example.org")));
            Assert.Null(rule.Headers(settings, new Uri("http://example.org")));
            Assert.Null(rule.Headers(settings, new Uri("https://example.org:8443")));
            Assert.Null(rule.Headers(settings, new Uri("https://other.org")));
        }

        [Theory]
        [InlineData(0, true, 524288)]
        [InlineData(1048576, true, 524288)]
        [InlineData(1024, true, 1024)]
        [InlineData(0, false, 0)]
        [InlineData(1048576, false, 1048576)]
        public void SmartCapHonoursExistingLimits(long cap, bool active, long expected) =>
            Assert.Equal(expected, DesktopActivity.Limit(cap, active));

        [Theory]
        [InlineData("https://example.org/a", true)]
        [InlineData("file:///C:/test", false)]
        [InlineData("https://user:pass@example.org/a", false)]
        public void MirrorValidation(string value, bool expected) =>
            Assert.Equal(expected, DownloadService.ValidMirror(value));
    }
}
