using Kunai.Models;
using Kunai.Services;

namespace Kunai.Infrastructure
{
    internal sealed record DownloadConflict(string Path, DownloadMission? SameSource);

    /// <summary>
    /// A repeated URL in one paste is one request. Distinct URLs sharing a target may be
    /// different files, so the user gets to decide whether to keep both.
    /// </summary>
    internal sealed class DownloadBatch
    {
        public List<string> Links { get; } = [];
        public List<string> NewLinks { get; } = [];
        public List<DownloadConflict> Conflicts { get; } = [];
        public int RepeatedCount { get; private set; }

        public static DownloadBatch Check(
            IEnumerable<string> links,
            DownloadOptions options,
            IEnumerable<DownloadMission> existing)
        {
            var sources = new Dictionary<string, DownloadMission>(StringComparer.Ordinal);
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mission in existing)
            {
                if (!mission.IsDemo)
                {
                    sources.TryAdd(DownloadOptions.SourceKey(mission.SourceUri), mission);
                    if (mission.State != MissionState.Completed)
                    {
                        targets.Add(mission.TargetPath);
                    }
                }
            }

            var result = new DownloadBatch();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var link in links)
            {
                var key = DownloadOptions.SourceKey(link);
                if (!seen.Add(key))
                {
                    result.RepeatedCount++;
                    continue;
                }

                result.Links.Add(link);
                var fileName = options.FileName ?? DownloadService.ResolveFileName(new Uri(link));
                var path = Path.Combine(options.FolderFor(fileName), fileName);
                if (sources.TryGetValue(key, out var sameSource))
                {
                    result.Conflicts.Add(new DownloadConflict(sameSource.TargetPath, sameSource));
                }
                else if (!targets.Add(path) || File.Exists(path) || Directory.Exists(path))
                {
                    result.Conflicts.Add(new DownloadConflict(path, null));
                }
                else
                {
                    result.NewLinks.Add(link);
                }
            }

            return result;
        }
    }
}
