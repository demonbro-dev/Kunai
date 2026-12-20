namespace Kunai.Models
{
    /// <summary>Actual bytes transferred in each of the last sixty full seconds, including retries.</summary>
    public sealed class SpeedHistory
    {
        private const int Seconds = 60;
        private readonly Lock _gate = new();
        private long[]? _bytes;
        private long _last;

        internal void Record(int count, long second)
        {
            lock (_gate)
            {
                _bytes ??= new long[Seconds + 1];
                Advance(second);
                _bytes[_last % _bytes.Length] += count;
            }
        }

        internal long[] Snapshot(long second)
        {
            var values = new long[Seconds];
            lock (_gate)
            {
                if (_bytes is not null)
                {
                    Advance(second);
                    for (var i = 0; i < Seconds; i++)
                    {
                        values[i] = _bytes[(_last + 1 + i) % _bytes.Length];
                    }
                }
            }

            return values;
        }

        private void Advance(long second)
        {
            // A sleeping PC can skip many buckets in a single tick.
            _last = Math.Max(_last, second - _bytes!.Length);
            while (_last < second)
            {
                _bytes[++_last % _bytes.Length] = 0;
            }
        }
    }
}
