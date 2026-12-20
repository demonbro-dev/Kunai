using System.Collections.ObjectModel;
using System.Text.Json;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kunai.Tests
{
    public sealed class MissionQueueTests
    {
        private static DownloadMission Mission(string id, bool demo = false) => new()
        {
            Id = id,
            FileName = id,
            SourceUri = $"https://example.org/{id}",
            State = MissionState.Queued,
            IsDemo = demo,
        };

        [Fact]
        public void Priority_orders_new_and_existing_work_without_preempting_a_transfer()
        {
            var first = Mission("first");
            var running = Mission("running");
            running.State = MissionState.Downloading;
            var last = Mission("last");
            ObservableCollection<DownloadMission> queue = [first, running, last];

            MissionQueue.Reorder(queue, [last], MissionPriority.High);
            MissionQueue.Reorder(queue, [first], MissionPriority.Low);
            var next = Mission("next");
            queue.Insert(MissionQueue.EndOfPriority(queue, next.Priority), next);

            Assert.Equal(["last", "running", "next", "first"], queue.Select(m => m.Id));
            Assert.Equal(MissionState.Downloading, running.State);
            Assert.True(first.ShowsPriority);
            Assert.False(next.ShowsPriority);
            Assert.Equal(MissionPriority.Low, first.Priority);
            Assert.Equal(MissionPriority.High, last.Priority);
        }

        [Theory]
        [InlineData(false, "acbde")]
        [InlineData(true, "acebd")]
        public void Dropping_disjoint_rows_preserves_queue_order_and_adopts_anchor_priority(bool after, string expected)
        {
            var a = Mission("a");
            var b = Mission("b");
            var c = Mission("c");
            var d = Mission("d");
            var e = Mission("e");
            e.Priority = MissionPriority.Low;
            ObservableCollection<DownloadMission> queue = [a, b, c, d, e];

            Assert.True(MissionQueue.Reorder(queue, [d, b], e.Priority, e, after));

            Assert.Equal(expected, string.Concat(queue.Select(m => m.Id)));
            Assert.Equal(e.Priority, b.Priority);
            Assert.Equal(e.Priority, d.Priority);
        }

        [Fact]
        public void Drag_to_front_preserves_the_new_order_at_equal_priority()
        {
            var a = Mission("a");
            var b = Mission("b");
            var c = Mission("c");
            ObservableCollection<DownloadMission> queue = [a, b, c];

            Assert.True(MissionQueue.Reorder(queue, [c], a.Priority, a));

            Assert.Equal(["c", "a", "b"], queue.Select(m => m.Id));
            Assert.False(c.ShowsPriority);
        }

        [Fact]
        public void A_never_started_queue_entry_can_still_be_started_after_reopening()
        {
            var row = Mission("queued");
            row.State = MissionQueue.RestoredState(row);

            Assert.Equal(MissionState.Ready, row.State);
            Assert.True(row.CanResume);
            Assert.False(row.ShowsResumeHint);
            Assert.Equal(MissionState.Ready, MissionQueue.RestoredState(row));
        }

        [Fact]
        public void Persisted_order_round_trips_and_old_priorities_default_to_normal()
        {
            var high = Mission("high");
            high.Priority = MissionPriority.High;
            var old = MissionStore.ToRecord(Mission("old"));
            old.Priority = null;
            var unknown = MissionStore.ToRecord(Mission("unknown"));
            unknown.Priority = "99";
            List<MissionRecord> records = [MissionStore.ToRecord(high), old, unknown];
            var context = MissionJsonContext.Default.ListMissionRecord;
            var json = JsonSerializer.Serialize(records, context);
            var store = new MissionStore(NullLogger<MissionStore>.Instance);

            var restored = JsonSerializer.Deserialize(json, context)!.Select(record => store.ToMission(record)!).ToList();
            Assert.Equal(["high", "old", "unknown"], restored.Select(row => row.Id));
            Assert.Equal([MissionPriority.High, MissionPriority.Normal, MissionPriority.Normal],
                restored.Select(row => row.Priority));
        }

        [Fact]
        public void Demos_and_missions_that_left_during_a_drag_are_ignored()
        {
            var a = Mission("a");
            var b = Mission("b");
            var demo = Mission("demo", demo: true);
            ObservableCollection<DownloadMission> queue = [a, demo];

            Assert.False(MissionQueue.Reorder(queue, [a, b], MissionPriority.High));
            Assert.False(MissionQueue.Reorder(queue, [a], b.Priority, b));
            Assert.False(MissionQueue.Reorder(queue, [a], a.Priority, a));
            Assert.False(MissionQueue.Reorder(queue, [demo], MissionPriority.High));
            Assert.False(MissionQueue.Reorder(queue, [a], demo.Priority, demo));
            Assert.Equal(["a", "demo"], queue.Select(m => m.Id));
            Assert.All(queue, row => Assert.Equal(MissionPriority.Normal, row.Priority));
        }
    }
}
