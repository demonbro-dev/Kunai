using System.Diagnostics;

namespace Kunai.Infrastructure
{
    /// <summary>
    /// Shared bandwidth limiter. Every segment of every mission calls
    /// <see cref="ThrottleAsync"/>, so the configured cap applies to the whole app rather than
    /// per connection.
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
        public void UpdateLimit(long bytesPerSecond) =>
            Interlocked.Exchange(ref _bytesPerSecond, Math.Max(0, bytesPerSecond));

        /// <summary>Waits until <paramref name="bytes"/> fits inside the configured budget.</summary>
        public async Task ThrottleAsync(int bytes, CancellationToken cancellationToken)
        {
            var limit = Interlocked.Read(ref _bytesPerSecond);
            if (limit <= 0 || bytes <= 0)
            {
                return;
            }

            TimeSpan wait;

            lock (_sync)
            {
                var now = Stopwatch.GetTimestamp();

                // Never schedule into the past: after an idle period the queue starts fresh.
                if (_nextFreeTimestamp < now)
                {
                    _nextFreeTimestamp = now;
                }

                var costTicks = (long)(bytes * (double)Stopwatch.Frequency / limit);
                _nextFreeTimestamp += Math.Max(1, costTicks);
                wait = Stopwatch.GetElapsedTime(now, _nextFreeTimestamp);
            }

            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
