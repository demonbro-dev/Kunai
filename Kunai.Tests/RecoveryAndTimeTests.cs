using Kunai.Infrastructure;
using Kunai.Models;
using Xunit;

namespace Kunai.Tests
{
    public sealed class RecoveryAndTimeTests
    {
        [Fact]
        public void OvernightUsesStartDayAndLowestCap()
        {
            var settings = new AppSettings
            {
                SmartLimit = true,
                BandwidthWindows = [new(false, 1320, 120, 700), new(true, 60, 180, 200)],
            };
            var saturday = new DateTime(2026, 12, 19);
            Assert.Equal(700 * 1024, BandwidthWindow.Limit(settings, false, saturday));
            Assert.Equal(512 * 1024, BandwidthWindow.Limit(settings, true, saturday));
            Assert.Equal(200 * 1024, BandwidthWindow.Limit(settings, true, saturday.AddHours(1)));
            Assert.Equal(0, BandwidthWindow.Limit(settings, false, saturday.AddHours(3)));
            Assert.Equal(0, BandwidthWindow.Limit(settings, false, saturday.AddDays(1)));
        }

        [Fact]
        public async Task ManifestRejectsCorruptBlocksAndChecksShortTail()
        {
            var data = new byte[262145];
            var path = Path.GetTempFileName();
            try
            {
                static string Hash(byte[] block) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(block));
                var list = BlockManifest.Parse($"256\n{Hash(data[..^1])}\n{Hash(data[^1..])}")!;
                data[0] = 1;
                await File.WriteAllBytesAsync(path, data);
                var verified = await list.CheckAsync(path, data.Length, default);
                Assert.Equal([false, true], verified);
                Assert.False(list.MatchesLength(262144));
                Assert.Null(BlockManifest.Parse("256\nnot-a-hash"));
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
