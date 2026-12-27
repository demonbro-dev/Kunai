using System.Net;
using System.Net.Http;
using Microsoft.Extensions.Logging;

namespace Kunai.Services
{
    public sealed partial class DownloadService
    {
        // Separate header latency from payload throughput. A fast but distant server
        // benefits from longer ranges, while a local server needs little amortization.
        internal sealed class RangeSizing
        {
            private readonly Lock _gate = new();
            private double _rate;
            private double _latency;

            public long RequestBytes
            {
                get
                {
                    lock (_gate)
                    {
                        return (long)(_rate * Math.Clamp(3 * _latency, 1, 3));
                    }
                }
            }

            public void Record(long bytes, TimeSpan elapsed, TimeSpan latency)
            {
                var rate = bytes / Math.Max(0.001, (elapsed - latency).TotalSeconds);
                lock (_gate)
                {
                    var weight = _rate == 0 ? 1 : 0.25;
                    _rate += weight * (rate - _rate);
                    _latency += weight * (latency.TotalSeconds - _latency);
                }
            }

            public void BackOff()
            {
                lock (_gate)
                {
                    _rate /= 2;
                    _latency = 0;
                }
            }
        }

        private sealed class BusyException(HttpStatusCode status, DateTimeOffset retryAt)
            : HttpRequestException($"HTTP {(int)status} ({status}).", null, status)
        {
            public DateTimeOffset RetryAt { get; } = retryAt;
        }

        // EnsureSuccessStatusCode discards Retry-After. Record the deadline before the response
        // is disposed so probes, streams and parallel chunks all respect the server's request.
        internal static void EnsureTransferStatus(HttpResponseMessage response)
        {
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                var header = response.Headers.RetryAfter;
                var retryAt = header?.Date ?? DateTimeOffset.UtcNow + (header?.Delta ?? TimeSpan.Zero);
                throw new BusyException(response.StatusCode, retryAt);
            }

            response.EnsureSuccessStatusCode();
        }

        internal static TimeSpan RetryDelay(Exception error, int attempt)
        {
            var backoff = RetryBaseDelay * Math.Pow(2, attempt - 1);
            if (error is BusyException busy)
            {
                var remaining = busy.RetryAt - DateTimeOffset.UtcNow;
                if (remaining > backoff)
                {
                    return remaining;
                }
            }

            return backoff;
        }

        private static async Task DelayRetryAsync(TimeSpan delay, CancellationToken token)
        {
            // HTTP dates can exceed Task.Delay's supported range.
            var day = TimeSpan.FromDays(1);
            while (delay > day)
            {
                await Task.Delay(day, token).ConfigureAwait(false);
                delay -= day;
            }

            await Task.Delay(delay, token).ConfigureAwait(false);
        }

        /// <summary>
        /// One dispatcher owns the cursor and retry queue. In-flight workers can finish when the
        /// window shrinks, but no worker can independently start another request during backoff.
        /// </summary>
        internal static async Task DispatchChunksAsync(
            bool[] done, int maximum, Func<int, CancellationToken, Task> download,
            Action<int> reportActive, ILogger logger, string fileName, CancellationToken token,
            Func<int, int>? batchSize = null, Func<int, int, CancellationToken, Task>? downloadBatch = null,
            Action<TimeSpan>? limited = null, Action? backOff = null)
        {
            using var group = CancellationTokenSource.CreateLinkedTokenSource(token);
            var active = new List<(Task Worker, int Index, int Attempt, int Count)>(maximum);
            var retries = new Queue<(int Index, int Attempt, int Count)>();
            var cursor = 0;
            var window = Math.Min(2, maximum);
            var streak = 0;
            var reported = 0;
            Task? cooldown = null;
            long resumeAt = 0;

            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    if (cooldown?.IsCompleted == true)
                    {
                        await cooldown.ConfigureAwait(false);
                        cooldown = null;
                    }

                    while (cooldown is null && active.Count < window)
                    {
                        if (!retries.TryDequeue(out var next))
                        {
                            while (cursor < done.Length && done[cursor])
                            {
                                cursor++;
                            }

                            if (cursor == done.Length)
                            {
                                break;
                            }

                            var count = 1;
                            var limit = Math.Min(batchSize?.Invoke(cursor) ?? 1, done.Length - cursor);
                            while (count < limit && !done[cursor + count])
                            {
                                count++;
                            }

                            next = (cursor, 1, count);
                            cursor += count;
                        }

                        var worker = next.Count == 1 ? download(next.Index, group.Token)
                            : downloadBatch!(next.Index, next.Count, group.Token);
                        active.Add((worker, next.Index, next.Attempt, next.Count));
                    }

                    if (reported != active.Count)
                    {
                        reported = active.Count;
                        reportActive(reported);
                    }

                    if (active.Count == 0 && cooldown is null)
                    {
                        return;
                    }

                    var workers = active.Select(item => item.Worker);
                    var finished = await Task.WhenAny(cooldown is null ? workers : workers.Append(cooldown))
                        .ConfigureAwait(false);
                    if (finished == cooldown)
                    {
                        continue;
                    }

                    var slot = active.FindIndex(item => item.Worker == finished);
                    var (_, index, attempt, length) = active[slot];
                    active.RemoveAt(slot);
                    try
                    {
                        await finished.ConfigureAwait(false);
                        Array.Fill(done, true, index, length);

                        // Add one slot per clean window, up to the user's connection ceiling.
                        if (cooldown is null && window < maximum && ++streak >= window)
                        {
                            window++;
                            streak = 0;
                        }
                    }
                    catch (Exception ex) when (attempt < TransferAttempts && IsTransient(ex, token))
                    {
                        window = Math.Max(1, window / 2);
                        backOff?.Invoke();
                        streak = 0;
                        for (int offset = 0; offset < length; offset++)
                        {
                            if (!done[index + offset])
                            {
                                retries.Enqueue((index + offset, attempt + 1, 1));
                            }
                        }

                        var delay = RetryDelay(ex, attempt);
                        if (ex is BusyException)
                        {
                            limited?.Invoke(delay);
                        }

                        var deadline = Environment.TickCount64 + (long)delay.TotalMilliseconds;
                        if (deadline > resumeAt)
                        {
                            resumeAt = deadline;
                            cooldown = DelayRetryAsync(delay, group.Token);
                        }

                        logger.LogWarning(
                            "Chunk {Index} of {FileName} failed ({Attempt}/{Attempts}); limiting concurrency to {Window} and retrying in {Delay} ms: {Message}",
                            index, fileName, attempt, TransferAttempts, window, (long)delay.TotalMilliseconds, ex.Message);
                    }
                }
            }
            finally
            {
                // Never close the shared file handle until every writer has unwound. A cancelled
                // sibling must not mask the original error (for example a disk-full exception).
                await group.CancelAsync().ConfigureAwait(false);
                if (active.Count > 0)
                {
                    await Task.WhenAll(active.Select(item => item.Worker))
                        .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
            }
        }
    }
}
