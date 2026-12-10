using System.Net;
using System.Net.Http;
using Kunai.Models;
using Kunai.Services;
using Xunit;

namespace Kunai.Tests
{
    /// <summary>
    /// Retrying a download and continuing one are the two places where a transient network error
    /// turns into data loss if the rules are wrong: retry too little and a mission dies for
    /// nothing, continue against a file that changed and the result is silently corrupt.
    /// </summary>
    public sealed class ResumeAndRetryTests
    {
        private static DownloadMission Mission(string validator = "", long chunkSize = 262144) =>
            new()
            {
                Id = "id",
                FileName = "file.bin",
                SourceUri = "https://example.test/file.bin",
                ChunkSize = chunkSize,
                ChunkDone = new bool[8],
                Validator = validator,
            };

        [Fact]
        public void A_checkpoint_is_reused_when_everything_matches()
        {
            Assert.True(DownloadService.CanReuseCheckpoint(Mission("\"abc\""), 262144, 8, true, "\"abc\""));
        }

        [Fact]
        public void A_checkpoint_is_dropped_when_the_validator_changed()
        {
            Assert.False(DownloadService.CanReuseCheckpoint(Mission("\"abc\""), 262144, 8, true, "\"def\""));
        }

        [Fact]
        public void A_checkpoint_from_before_validators_existed_is_not_trusted_against_one()
        {
            // The file predates the Validator field: the checkpoint cannot be matched to a version.
            Assert.False(DownloadService.CanReuseCheckpoint(Mission(string.Empty), 262144, 8, true, "\"abc\""));
        }

        [Fact]
        public void A_checkpoint_is_dropped_when_the_part_file_is_gone_or_the_chunking_changed()
        {
            var mission = Mission("\"abc\"");

            Assert.False(DownloadService.CanReuseCheckpoint(mission, 262144, 8, partFileExists: false, "\"abc\""));
            Assert.False(DownloadService.CanReuseCheckpoint(mission, 524288, 4, true, "\"abc\""));
            Assert.False(DownloadService.CanReuseCheckpoint(mission, 262144, 9, true, "\"abc\""));
        }

        [Theory]
        [InlineData(HttpStatusCode.ServiceUnavailable, true)]
        [InlineData(HttpStatusCode.BadGateway, true)]
        [InlineData(HttpStatusCode.InternalServerError, true)]
        [InlineData(HttpStatusCode.RequestTimeout, true)]
        [InlineData(HttpStatusCode.TooManyRequests, true)]
        [InlineData(HttpStatusCode.NotFound, false)]
        [InlineData(HttpStatusCode.Forbidden, false)]
        [InlineData(HttpStatusCode.PartialContent, false)]
        public void Server_errors_are_retried_and_client_errors_are_not(HttpStatusCode status, bool expected)
        {
            var exception = new HttpRequestException("boom", null, status);

            Assert.Equal(expected, DownloadService.IsTransient(exception, CancellationToken.None));
        }

        [Fact]
        public void A_request_that_never_reached_a_response_is_retried()
        {
            Assert.True(DownloadService.IsTransient(new HttpRequestException("connection reset"), CancellationToken.None));
            Assert.True(DownloadService.IsTransient(new IOException("disk hiccup"), CancellationToken.None));
        }

        [Fact]
        public void Cancelling_stops_the_retries()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            Assert.False(DownloadService.IsTransient(new HttpRequestException("reset"), cts.Token));
        }
    }
}
