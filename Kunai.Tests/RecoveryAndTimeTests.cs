using Kunai.Infrastructure;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.Logging.Abstractions;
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

        [Theory]
        [InlineData(true, true, 2)]
        [InlineData(true, false, 3)]
        [InlineData(false, false, 1)]
        public async Task RepairRetriesOnlyInvalidRangesAndBoundsAttempts(bool resumable, bool fixes, int expectedCalls)
        {
            var path = Path.GetTempFileName();
            try
            {
                var mission = new DownloadMission
                {
                    Id = "test",
                    SourceUri = "https://example.test/file",
                    TotalBytes = 9,
                    ChunkSize = 4,
                    SupportsResume = resumable,
                    ChunkDone = [false, false, false],
                };
                static string Hash(string text) =>
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(text)));

                var manifest = new BlockManifest(4, [Hash("AAAA"), Hash("BBBB"), Hash("C")]);
                var calls = 0;
                async Task Transfer()
                {
                    if (++calls == 1)
                    {
                        await File.WriteAllBytesAsync(path, "AAAAXXXXC"u8.ToArray());
                    }
                    else
                    {
                        Assert.Equal([true, false, true], mission.ChunkDone);
                        Assert.Equal(5, mission.ReceivedBytes);
                        if (fixes)
                        {
                            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Write);
                            RandomAccess.Write(file, "BBBB"u8, 4);
                        }
                    }

                    Array.Fill(mission.ChunkDone, true);
                }

                var transfer = DownloadService.TransferAndRepairAsync(mission, manifest, path, Transfer, NullLogger.Instance, default);
                if (fixes)
                {
                    await transfer;
                    Assert.Equal("AAAABBBBC", await File.ReadAllTextAsync(path));
                }
                else
                {
                    await Assert.ThrowsAsync<DownloadService.ChecksumMismatchException>(() => transfer);
                    if (resumable)
                    {
                        Assert.Equal([true, false, true], mission.ChunkDone);
                    }
                }

                Assert.Equal(expectedCalls, calls);
                Assert.False(mission.IsVerifying);
            }
            finally
            {
                File.Delete(path);
            }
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
