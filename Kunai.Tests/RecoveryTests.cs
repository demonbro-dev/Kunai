using System.Net;
using System.Net.Http;
using Kunai.Models;
using Kunai.Services;
using Xunit;

namespace Kunai.Tests
{
    public class RecoveryTests
    {
        [Theory]
        [InlineData("https://cdn.test/file?key=new", 42, "\"v1\"", true)]
        [InlineData("https://cdn.test/file?key=new", 42, "\"v2\"", false)]
        [InlineData("https://cdn.test/file?key=new", 41, "\"v1\"", false)]
        [InlineData("https://other.test/file", 42, "\"v1\"", false)]
        [InlineData("https://cdn.test/other", 42, "\"v1\"", false)]
        [InlineData("https://cdn.test/file", 42, "", false)]
        [InlineData("https://cdn.test/file", 42, "W/\"v1\"", false)]
        public void A_refreshed_signature_requires_the_same_resource_and_strong_etag(
            string replacement, long length, string validator, bool match)
        {
            var mission = new DownloadMission
            {
                Id = "job",
                SourceUri = "https://cdn.test/file?key=old",
                Validator = "\"v1\"",
                TotalBytes = 42,
            };

            Assert.Equal(match, DownloadService.MatchesReplacement(mission, new Uri(replacement), length, validator));
        }

        [Fact]
        public void Recovery_only_requeues_network_interruptions()
        {
            Assert.True(DownloadService.IsNetworkInterruption(new HttpRequestException(HttpRequestError.ConnectionError)));
            Assert.True(DownloadService.IsNetworkInterruption(new HttpIOException(HttpRequestError.ResponseEnded)));
            Assert.False(DownloadService.IsNetworkInterruption(new IOException("Disk is full")));
            Assert.False(DownloadService.IsNetworkInterruption(new HttpRequestException("Expired", null, HttpStatusCode.Forbidden)));
            Assert.False(DownloadService.IsNetworkInterruption(new OperationCanceledException()));
        }

        [Fact]
        public void Network_wait_can_be_paused_and_does_not_restart_on_launch()
        {
            var mission = new DownloadMission
            {
                Id = "job",
                SourceUri = "https://cdn.test/file",
                SupportsResume = true,
                State = MissionState.WaitingForNetwork,
            };

            Assert.True(mission.CanPause);
            Assert.False(mission.CanResume);
            Assert.Equal(MissionState.Paused, MissionQueue.RestoredState(mission));
        }

        [Fact]
        public void Speed_history_sums_workers_inserts_idle_seconds_and_expires_samples()
        {
            var history = new SpeedHistory();
            history.Record(300, 100);
            history.Record(100, 100);
            Assert.Equal(400, history.Snapshot(101)[^1]);
            history.Record(200, 102);
            Assert.Equal(new long[] { 400, 0, 200 }, history.Snapshot(103)[^3..]);
            Assert.Equal(400, history.Snapshot(160)[0]);
            Assert.Equal(200, history.Snapshot(161).Sum());
            Assert.Equal(0, history.Snapshot(100000).Sum());
        }
    }
}
