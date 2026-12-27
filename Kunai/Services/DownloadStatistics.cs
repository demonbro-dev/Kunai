using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Kunai.Services
{
    internal sealed class TransferTotals
    {
        public long Bytes { get; set; }
        public long Succeeded { get; set; }
        public long Failed { get; set; }
        public SortedDictionary<int, long> Days { get; set; } = [];

        internal void Add(int day, long bytes, long succeeded, long failed)
        {
            Bytes += bytes;
            Succeeded += succeeded;
            Failed += failed;
            Days[day] = Days.GetValueOrDefault(day) + bytes;
            while (Days.Count > 0 && Days.First().Key <= day - 30)
            {
                Days.Remove(Days.First().Key);
            }
        }
    }

    [JsonSerializable(typeof(TransferTotals))]
    internal partial class StatisticsContext : JsonSerializerContext { }

    internal sealed class DownloadStatistics(string path, ILogger logger)
    {
        private long _bytes;
        private long _succeeded;
        private long _failed;
        private volatile bool _dirty;
        private Task _writer = Task.CompletedTask;
        private long _lastWrite;

        public TransferTotals Totals { get; private set; } = new();

        public void Load()
        {
            try
            {
                if (File.Exists(path) && JsonSerializer.Deserialize(File.ReadAllBytes(path),
                    StatisticsContext.Default.TransferTotals) is { Days: not null } data)
                {
                    Totals = data;
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not read transfer statistics.");
            }
        }

        public void AddBytes(int count) => Interlocked.Add(ref _bytes, count);

        public void Finish(MissionOutcome outcome)
        {
            if (outcome == MissionOutcome.Succeeded)
            {
                Interlocked.Increment(ref _succeeded);
            }
            else if (outcome == MissionOutcome.Failed)
            {
                Interlocked.Increment(ref _failed);
            }
        }

        // Called on the UI thread. Workers only touch the atomic counters.
        public void Tick(bool flush = false)
        {
            long bytes = Interlocked.Exchange(ref _bytes, 0);
            long succeeded = Interlocked.Exchange(ref _succeeded, 0);
            long failed = Interlocked.Exchange(ref _failed, 0);
            if (bytes + succeeded + failed > 0)
            {
                Totals.Add(DateOnly.FromDateTime(DateTime.Now).DayNumber, bytes, succeeded, failed);
                _dirty = true;
            }

            if (flush)
            {
                _writer.GetAwaiter().GetResult();
            }
            else if (!_writer.IsCompleted || (succeeded + failed == 0 && Environment.TickCount64 - _lastWrite < 10000))
            {
                return;
            }

            if (!_dirty)
            {
                return;
            }

            var snapshot = JsonSerializer.SerializeToUtf8Bytes(Totals, StatisticsContext.Default.TransferTotals);
            _lastWrite = Environment.TickCount64;
            _dirty = false;
            _writer = Task.Run(() =>
            {
                try
                {
                    File.WriteAllBytes(path + ".tmp", snapshot);
                    File.Move(path + ".tmp", path, true);
                }
                catch (Exception ex)
                {
                    _dirty = true;
                    logger.LogWarning(ex, "Could not save transfer statistics.");
                }
            });
            if (flush)
            {
                _writer.GetAwaiter().GetResult();
            }
        }
    }
}
