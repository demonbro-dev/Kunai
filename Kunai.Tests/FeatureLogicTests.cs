using Kunai.Infrastructure;
using Kunai.Models;
using Kunai.Services;
using Xunit;

namespace Kunai.Tests
{
    /// <summary>Pins the small pure helpers the new features rely on.</summary>
    public sealed class FeatureLogicTests
    {
        [Fact]
        public void Dropped_text_yields_one_url_per_http_line()
        {
            var urls = DroppedLinks.Parse("https://example.com/a.zip\r\nhttp://example.com/b.bin\nnot a link\n");

            Assert.Equal(["https://example.com/a.zip", "http://example.com/b.bin"], urls);
        }

        [Fact]
        public void A_url_inside_surrounding_text_is_still_found()
        {
            var urls = DroppedLinks.Parse("Download: https://example.com/file.zip, thanks");

            Assert.Equal(["https://example.com/file.zip"], urls);
        }

        [Fact]
        public void Dropped_text_without_links_is_ignored()
        {
            Assert.Empty(DroppedLinks.Parse("just some words"));
            Assert.Empty(DroppedLinks.Parse(""));
            Assert.Empty(DroppedLinks.Parse(null));
        }

        [Fact]
        public void A_toast_argument_carries_the_mission_id()
        {
            Assert.Equal("abc123", NotificationService.ParseMissionArgument("mission=abc123"));
            Assert.Equal("abc123", NotificationService.ParseMissionArgument("action=open&mission=abc123&x=1"));
        }

        [Fact]
        public void A_toast_argument_without_a_mission_id_returns_null()
        {
            Assert.Null(NotificationService.ParseMissionArgument(""));
            Assert.Null(NotificationService.ParseMissionArgument("action=open"));
            Assert.Null(NotificationService.ParseMissionArgument(null));
        }

        [Fact]
        public void Eta_and_average_are_only_offered_while_downloading()
        {
            var mission = new DownloadMission
            {
                Id = "id",
                FileName = "file.bin",
                SourceUri = "https://example.com/file.bin",
                TargetPath = @"C:\downloads\file.bin",
                State = MissionState.Downloading,
                TotalBytes = 10_000,
                ReceivedBytes = 5_000,
                BytesPerSecond = 1_000,
                AverageBytesPerSecond = 800,
            };

            Assert.True(mission.ShowsEta);
            Assert.NotEmpty(mission.EtaText);
            Assert.True(mission.ShowsAverageSpeed);
            Assert.NotEmpty(mission.AverageSpeedText);

            mission.State = MissionState.Paused;
            Assert.False(mission.ShowsEta);
            Assert.False(mission.ShowsAverageSpeed);
        }
    }
}
