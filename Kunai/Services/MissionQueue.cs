using System.Collections.ObjectModel;
using Kunai.Models;

namespace Kunai.Services
{
    /// <summary>
    /// ActiveMissions doubles as the persisted run order. Higher priorities come first;
    /// the order within a priority is FIFO unless the user drags a row.
    /// </summary>
    internal static class MissionQueue
    {
        // Rejoin the notification batch only after an explicit Start. An unprobed
        // queue entry has no range support yet, so Paused would disable Start forever.
        internal static MissionState RestoredState(DownloadMission row) => row.State switch
        {
            MissionState.Queued or MissionState.Downloading when !row.SupportsResume => MissionState.Ready,
            MissionState.Scheduled when row.StartAt is null => MissionState.Ready,
            MissionState.Queued or MissionState.Downloading or MissionState.WaitingForNetwork => MissionState.Paused,
            _ => row.State,
        };

        internal static int EndOfPriority(IReadOnlyList<DownloadMission> rows, MissionPriority priority)
        {
            var index = rows.Count;
            while (index > 0 && (rows[index - 1].IsDemo || rows[index - 1].Priority < priority))
            {
                index--;
            }

            return index;
        }

        internal static bool Reorder(
            ObservableCollection<DownloadMission> rows,
            IReadOnlyList<DownloadMission> selection,
            MissionPriority priority,
            DownloadMission? anchor = null,
            bool after = false)
        {
            // A transfer may have finished while a drag or flyout was in progress. Never
            // bring its old row back into the queue or drop against a missing anchor.
            var selected = selection.ToHashSet();
            var moving = rows.Where(selected.Contains).ToList();
            if (moving.Count == 0 || moving.Count != selected.Count || moving.Any(m => m.IsDemo)
                || (anchor is not null && (anchor.IsDemo || selected.Contains(anchor) || !rows.Contains(anchor))))
            {
                return false;
            }

            if (anchor is null && moving.All(m => m.Priority == priority))
            {
                return false;
            }

            var remaining = rows.Where(m => !selected.Contains(m)).ToList();
            var insertion = anchor is null
                ? EndOfPriority(remaining, priority)
                : remaining.IndexOf(anchor) + (after ? 1 : 0);
            var next = remaining.ElementAtOrDefault(insertion);

            // Walk backwards so each row has a stable successor, even for a disjoint
            // selection dragged over itself. Move keeps the queue intact at every step.
            for (var i = moving.Count - 1; i >= 0; i--)
            {
                var row = moving[i];
                row.Priority = anchor?.Priority ?? priority;
                var from = rows.IndexOf(row);
                var to = next is null ? rows.Count : rows.IndexOf(next);
                if (from < to)
                {
                    to--;
                }

                if (from != to)
                {
                    rows.Move(from, to);
                }

                next = row;
            }

            return true;
        }
    }
}
