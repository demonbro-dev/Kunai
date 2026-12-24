using Kunai.Infrastructure;
using Xunit;

namespace Kunai.Tests
{
    public sealed class DownloadOptionInputTests
    {
        [Theory]
        [InlineData("", 0)]
        [InlineData("0", 0)]
        [InlineData(" 512 ", 524288)]
        [InlineData("2147483647", 2199023254528L)]
        public void Task_limit_is_measured_in_kibibytes(string input, long expected)
        {
            Assert.True(DownloadOptionInput.TrySpeed(input, out var speed));
            Assert.Equal(expected, speed);
        }

        [Theory]
        [InlineData("-1")]
        [InlineData("1.5")]
        [InlineData("1 MiB")]
        [InlineData("2147483648")]
        public void Invalid_task_limits_cannot_fall_back_to_unlimited(string input) =>
            Assert.False(DownloadOptionInput.TrySpeed(input, out _));

        [Fact]
        public void Task_hash_is_optional_and_only_accepts_a_complete_hex_digest()
        {
            Assert.True(DownloadOptionInput.IsValidHash(""));
            Assert.True(DownloadOptionInput.IsValidHash(new string('A', 32) + new string('b', 32)));
            Assert.False(DownloadOptionInput.IsValidHash(new string('0', 63)));
            Assert.False(DownloadOptionInput.IsValidHash(new string('0', 65)));
            Assert.False(DownloadOptionInput.IsValidHash(new string('g', 64)));
        }

        [Fact]
        public void Schedule_accepts_local_minutes_and_seconds_and_rejects_past_times()
        {
            var now = new DateTimeOffset(new DateTime(2032, 1, 20, 12, 30, 20, DateTimeKind.Local));
            Assert.True(DownloadOptionInput.TryTime("", now, out var unset));
            Assert.Null(unset);
            Assert.True(DownloadOptionInput.TryTime("2032-01-20 12:31", now, out var minute));
            Assert.Equal(now.AddSeconds(40), minute);
            Assert.True(DownloadOptionInput.TryTime("2032-01-20 12:30:21", now, out var second));
            Assert.Equal(now.AddSeconds(1), second);
            Assert.False(DownloadOptionInput.TryTime("2032-01-20 12:30:20", now, out _));
            Assert.False(DownloadOptionInput.TryTime("2032-01-20 12:30", now, out _));
            Assert.False(DownloadOptionInput.TryTime("2032-02-30 12:30", now, out _));
            Assert.False(DownloadOptionInput.TryTime("12:31", now, out _));
        }
    }
}
