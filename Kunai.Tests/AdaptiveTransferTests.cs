using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Kunai.Infrastructure;
using Kunai.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kunai.Tests
{
    public sealed class AdaptiveTransferTests
    {
        [Theory]
        [InlineData(0, 0, 0)]
        [InlineData(0, 1000, 1)]
        [InlineData(1000, 0, 1)]
        [InlineData(1000, 1000, 1)]
        [InlineData(500, 2000, 2)]
        [InlineData(2000, 500, 2)]
        public void Bandwidth_budgets_overlap_instead_of_adding_delays(int app, int task, int seconds)
        {
            var global = new RateLimiter();
            var local = new RateLimiter();
            global.UpdateLimit(app);
            local.UpdateLimit(task);
            var now = Stopwatch.GetTimestamp();
            Assert.Equal(TimeSpan.FromSeconds(seconds), global.Reserve(1000, now, local));
            Assert.Equal(TimeSpan.FromSeconds(seconds * 2), global.Reserve(1000, now, local));
        }

        [Fact]
        public void A_task_cannot_spend_another_tasks_local_budget()
        {
            var global = new RateLimiter();
            var slow = new RateLimiter();
            slow.UpdateLimit(1024);
            var now = Stopwatch.GetTimestamp();
            Assert.Equal(TimeSpan.FromSeconds(1), global.Reserve(1024, now, slow));
            Assert.Equal(TimeSpan.Zero, global.Reserve(1024, now, new RateLimiter()));
            Assert.True(global.BufferSize(81920, 8, slow) < 81920);
        }

        [Theory]
        [InlineData(0, null, 0)]
        [InlineData(0, null, 5000)]
        [InlineData(0, 5000L, 5000)]
        [InlineData(5000, null, 5000)]
        public void Whole_stream_uses_the_exact_number_of_received_bytes(int probed, long? advertised, int received)
        {
            Assert.Equal(received, DownloadService.ValidateStreamLength(probed, advertised, received));
        }

        [Theory]
        [InlineData(0, 100L, 99)]
        [InlineData(200, null, 199)]
        [InlineData(100, 100L, 123)]
        public void Short_or_mismatched_streams_do_not_complete(int probed, long? advertised, int received)
        {
            Assert.Throws<HttpIOException>(() => DownloadService.ValidateStreamLength(probed, advertised, received));
        }

        [Theory]
        [InlineData(39)]
        [InlineData(112)]
        public void Disk_full_is_not_a_network_retry(int code)
        {
            var error = new IOException("Full", unchecked((int)0x80070000) | code);
            Assert.False(DownloadService.IsTransient(error, CancellationToken.None));
        }

        [Theory]
        [InlineData(HttpStatusCode.TooManyRequests, true)]
        [InlineData(HttpStatusCode.ServiceUnavailable, false)]
        public void Retry_after_delta_or_date_takes_precedence_over_shorter_backoff(HttpStatusCode status, bool useDelta)
        {
            using var response = new HttpResponseMessage(status);
            response.Headers.RetryAfter = useDelta
                ? new RetryConditionHeaderValue(TimeSpan.FromSeconds(90))
                : new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(90));
            var ex = Assert.ThrowsAny<HttpRequestException>(() => DownloadService.EnsureTransferStatus(response));
            Assert.Equal(status, ex.StatusCode);
            Assert.InRange(DownloadService.RetryDelay(ex, 1).TotalSeconds, 85, 91);
        }

        [Fact]
        public async Task A_healthy_queue_grows_up_to_its_ceiling_and_skips_finished_chunks()
        {
            var done = new bool[32];
            done[1] = true;
            var touched = new List<int>();
            var counts = new List<int>();
            await DownloadService.DispatchChunksAsync(done, 5, (index, _) =>
            {
                touched.Add(index);
                return Task.CompletedTask;
            }, counts.Add, NullLogger.Instance, "test", default);
            Assert.Equal(2, counts.First());
            Assert.Equal(5, counts.Max());
            Assert.Equal(0, counts.Last());
            Assert.DoesNotContain(1, touched);
            Assert.Equal(31, touched.Distinct().Count());
            Assert.Equal(31, touched.Count);
            Assert.All(done, flag => Assert.True(flag));
        }

        [Fact]
        public async Task Throttling_pauses_the_queue_then_retries_at_lower_concurrency()
        {
            var calls = new List<int>();
            var counts = new List<int>();
            var done = new bool[8];
            var clock = Stopwatch.StartNew();
            TimeSpan retried = default;
            await DownloadService.DispatchChunksAsync(done, 6, (index, _) =>
            {
                calls.Add(index);
                if (calls.Count == 1)
                {
                    return Task.FromException(new HttpRequestException("Busy", null, HttpStatusCode.TooManyRequests));
                }

                if (calls.Count == 3)
                {
                    retried = clock.Elapsed;
                }

                return Task.CompletedTask;
            }, counts.Add, NullLogger.Instance, "test", default);
            Assert.True(retried >= TimeSpan.FromMilliseconds(450));
            Assert.Equal([0, 1, 0], calls.Take(3).ToArray());
            Assert.Equal([2, 1, 0, 1], counts.Take(4).ToArray());
            Assert.All(done, flag => Assert.True(flag));
        }

        [Fact]
        public async Task A_permanent_error_waits_for_sibling_cleanup()
        {
            var released = false;
            async Task Worker(int index, CancellationToken token)
            {
                if (index == 0)
                {
                    throw new HttpRequestException("Expired", null, HttpStatusCode.Forbidden);
                }

                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                finally
                {
                    released = true;
                }
            }

            var ex = await Assert.ThrowsAsync<HttpRequestException>(() => DownloadService.DispatchChunksAsync(
                new bool[4], 4, Worker, _ => { }, NullLogger.Instance, "test", default));
            Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
            Assert.True(released);
        }
    }
}
