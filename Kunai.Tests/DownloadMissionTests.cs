using Kunai.Models;
using Xunit;

namespace Kunai.Tests
{
    /// <summary>
    /// Pins the capability rules the multi-select toolbar depends on. If these drift, the buttons
    /// start enabling actions a mission cannot perform.
    /// </summary>
    public class DownloadMissionCapabilityTests
    {
        private static DownloadMission Mission(MissionState state, bool supportsResume = true) =>
            new()
            {
                Id = "id",
                FileName = "file.bin",
                SourceUri = "https://example.com/file.bin",
                TargetPath = @"C:\downloads\file.bin",
                State = state,
                SupportsResume = supportsResume,
            };

        [Theory]
        [InlineData(MissionState.Downloading, true, true)]
        [InlineData(MissionState.Downloading, false, false)]
        [InlineData(MissionState.Paused, true, false)]
        [InlineData(MissionState.Paused, false, false)]
        [InlineData(MissionState.Queued, true, false)]
        [InlineData(MissionState.Completed, true, false)]
        [InlineData(MissionState.Failed, true, false)]
        public void CanPause_requires_downloading_and_resumable(
            MissionState state, bool supportsResume, bool expected)
        {
            Assert.Equal(expected, Mission(state, supportsResume).CanPause);
        }

        [Theory]
        [InlineData(MissionState.Paused, true)]
        [InlineData(MissionState.Queued, true)]
        [InlineData(MissionState.Downloading, false)]
        [InlineData(MissionState.Completed, false)]
        [InlineData(MissionState.Failed, true)]
        public void CanResume_covers_paused_queued_and_failed(MissionState state, bool expected)
        {
            Assert.Equal(expected, Mission(state).CanResume);
        }

        [Fact]
        public void A_failed_mission_is_retryable_even_when_range_support_is_unknown()
        {
            // A failure before the first probe (a 407, a dead host) leaves SupportsResume false;
            // after fixing the cause the retry has to be offered, because it probes again.
            var mission = Mission(MissionState.Failed, supportsResume: false);

            Assert.True(mission.CanResume);
            Assert.False(mission.CanPause);
        }

        [Fact]
        public void CanStart_is_false_for_a_mission_that_cannot_resume_even_when_paused()
        {
            // A server that ignores Range leaves the mission non-resumable; Pause and Start must
            // both stay disabled so the multi-select toolbar does not offer a dead action.
            var mission = Mission(MissionState.Paused, supportsResume: false);

            Assert.False(mission.CanResume);
            Assert.False(mission.CanPause);
        }

        [Fact]
        public void Progress_and_status_follow_state_changes()
        {
            var mission = Mission(MissionState.Queued);
            mission.TotalBytes = 1000;
            mission.ReceivedBytes = 250;

            Assert.Equal(25, mission.ProgressBarValue);

            mission.State = MissionState.Downloading;
            Assert.False(string.IsNullOrWhiteSpace(mission.StatusText));

            mission.State = MissionState.Completed;
            Assert.Equal(100, mission.ProgressBarValue);
        }
    }
}
