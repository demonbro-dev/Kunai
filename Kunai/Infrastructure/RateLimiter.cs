using System.Diagnostics;

namespace Kunai.Infrastructure
{
    /// <summary>
    /// All segments of a task share a local limiter and the application-wide limiter.
    ///
    /// A limit of 0 (or less) disables throttling. The limiter is not a strict token bucket:
    /// it books the transfer time each chunk will cost and waits until that slot arrives, which
    /// keeps the average rate on target without letting a burst overshoot it.
    /// </summary>
    public sealed class RateLimiter
    {
        private readonly object _sync = new();

        private long _bytesPerSecond;
        private long _nextFreeTimestamp;

        /// <summary>Updates the cap. Safe to call while transfers are in flight.</summary>
        public void UpdateLimit(long bytesPerSecond)
        {
            lock (_sync)
            {
                var next = Math.Max(0, bytesPerSecond);
                if (_bytesPerSecond != next)
                {
                    Interlocked.Exchange(ref _bytesPerSecond, next);
                    _nextFreeTimestamp = 0;
                }
            }
        }

        // Bound the initial burst: 32 simultaneous 80 KB reads could otherwise consume
        // many seconds of a low cap before the first delay.
        internal int BufferSize(int maximum, int connections, RateLimiter local)
        {
            var globalLimit = Interlocked.Read(ref _bytesPerSecond);
            var localLimit = Interlocked.Read(ref local._bytesPerSecond);
            var limit = globalLimit == 0 || localLimit == 0
                ? Math.Max(globalLimit, localLimit)
                : Math.Min(globalLimit, localLimit);
            return limit == 0 ? maximum : (int)Math.Clamp(limit / (4 * connections), 256, maximum);
        }

        public Task ThrottleAsync(int bytes, CancellationToken cancellationToken, RateLimiter? local = null)
        {
            var wait = Reserve(bytes, Stopwatch.GetTimestamp(), local);
            return wait > TimeSpan.Zero ? Task.Delay(wait, cancellationToken) : Task.CompletedTask;
        }

        internal TimeSpan Reserve(int bytes, long now, RateLimiter? local)
        {
            // Reserve both budgets at the same instant. Two sequential delays would halve
            // throughput when the task limit and global limit are equal.
            var globalEnd = Book(bytes, now);
            var localEnd = local?.Book(bytes, now) ?? now;
            return Stopwatch.GetElapsedTime(now, Math.Max(globalEnd, localEnd));
        }

        private long Book(int bytes, long now)
        {
            if (bytes <= 0 || Interlocked.Read(ref _bytesPerSecond) == 0)
            {
                return now;
            }

            lock (_sync)
            {
                if (_bytesPerSecond == 0)
                {
                    return now;
                }

                var costTicks = (long)(bytes * (double)Stopwatch.Frequency / _bytesPerSecond);
                _nextFreeTimestamp = Math.Max(_nextFreeTimestamp, now) + Math.Max(1, costTicks);
                return _nextFreeTimestamp;
            }
        }
    }
}
