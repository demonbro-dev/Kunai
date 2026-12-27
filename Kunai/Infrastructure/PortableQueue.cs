using System.Text.Json;
using System.Text.Json.Serialization;
using Kunai.Models;

namespace Kunai.Infrastructure
{
    // Use an allowlist independent of MissionRecord. Checkpoints, local paths and
    // credentials are meaningful only on the device that created the mission.
    internal sealed record PortableTask(string Url, string? Name, MissionPriority Priority, long SpeedLimit, string Sha256)
    {
        internal bool IsValid =>
            !string.IsNullOrWhiteSpace(Url) && !Url.Any(char.IsControl)
            && Uri.TryCreate(Url, UriKind.Absolute, out var uri)
            && uri.IsWellFormedOriginalString() && uri.Scheme is "http" or "https"
            && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            && (Name is null || DownloadOptions.IsValidFileName(Name))
            && Enum.IsDefined(Priority) && SpeedLimit is >= 0 and <= (int.MaxValue * 1024L)
            && Sha256 is not null && DownloadOptionInput.IsValidHash(Sha256);

        internal DownloadOptions AtDestination(string folder) =>
            new(folder, Name, false)
            {
                // Files from other computers have the same trust boundary as browser requests.
                FromBrowser = true,
                SkipRules = true,
                SpeedLimitBytesPerSecond = SpeedLimit,
                ExpectedSha256 = Sha256,
            };
    }

    internal sealed record PortableQueue(int Version, List<PortableTask> Tasks)
    {
        internal const int MaximumBytes = 4 * 1024 * 1024;

        internal static PortableQueue Capture(IEnumerable<DownloadMission> missions)
        {
            var queue = new PortableQueue(1, []);
            foreach (var mission in missions)
            {
                if (mission.IsDemo || mission.ProtectedHeaders is not null || mission.BrowserCookie is not null
                    || mission.Manifest.Length != 0)
                {
                    continue;
                }

                var entry = new PortableTask(mission.SourceUri, mission.KeepFileName ? mission.FileName : null,
                    mission.Priority, mission.SpeedLimitBytesPerSecond, mission.ExpectedSha256);
                if (entry.IsValid)
                {
                    queue.Tasks.Add(entry);
                }
            }

            return queue;
        }

        internal byte[] Serialize()
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(this, QueueJsonContext.Default.PortableQueue);
            if (bytes.Length > MaximumBytes)
            {
                throw new InvalidDataException();
            }

            return bytes;
        }

        internal static PortableQueue Parse(byte[] bytes)
        {
            if (bytes.Length > MaximumBytes)
            {
                throw new InvalidDataException();
            }

            var queue = JsonSerializer.Deserialize(bytes, QueueJsonContext.Default.PortableQueue);
            if (queue is not { Version: 1, Tasks.Count: > 0 }
                || queue.Tasks.Any(task => task is null || !task.IsValid))
            {
                throw new InvalidDataException();
            }

            return queue;
        }
    }

    [JsonSerializable(typeof(PortableQueue))]
    internal partial class QueueJsonContext : JsonSerializerContext
    {
    }
}
