using System.Text;
using Kunai.Infrastructure;
using Kunai.Models;
using Xunit;

namespace Kunai.Tests
{
    public sealed class PortableQueueTests
    {
        [Fact]
        public void Queue_file_round_trip_restores_order_and_uses_the_new_destination()
        {
            var folder = Directory.CreateTempSubdirectory("kunai-queue-");
            try
            {
                var path = Path.Combine(folder.FullName, "batch.kunai");
                var missions = Enumerable.Range(1, 12).Select(index => new DownloadMission
                {
                    Id = $"task-{index}",
                    SourceUri = $"https://example.org/{index}.bin",
                    FileName = $"item-{index}.bin",
                    KeepFileName = true,
                    SpeedLimitBytesPerSecond = index * 1024,
                    ExpectedSha256 = new string('a', 64),
                }).ToList();
                File.WriteAllBytes(path, PortableQueue.Capture(missions).Serialize());
                var imported = PortableQueue.Parse(File.ReadAllBytes(path));
                Assert.Equal(missions.Select(m => m.SourceUri), imported.Tasks.Select(t => t.Url));
                for (int i = 0; i < missions.Count; i++)
                {
                    var options = imported.Tasks[i].AtDestination(folder.FullName);
                    Assert.Equal(folder.FullName, options.Folder);
                    Assert.Equal(missions[i].SpeedLimitBytesPerSecond, options.SpeedLimitBytesPerSecond);
                    Assert.Equal(missions[i].ExpectedSha256, options.ExpectedSha256);
                    Assert.Equal(missions[i].FileName, imported.Tasks[i].Name);
                    Assert.True(options.SkipRules);
                    Assert.True(options.FromBrowser);
                }
            }
            finally
            {
                folder.Delete(true);
            }
        }

        [Fact]
        public void Export_keeps_order_and_transfer_settings_but_excludes_private_state()
        {
            var first = new DownloadMission
            {
                Id = "machine-local",
                SourceUri = "https://public.example/file",
                TargetPath = @"C:\private\file",
                KeepFileName = true,
                FileName = "named.zip",
                ExpectedSha256 = new string('b', 64),
                Priority = MissionPriority.High,
                SpeedLimitBytesPerSecond = 1024,
                Mirrors = ["https://private.example/file?token=secret"],
            };
            var queue = PortableQueue.Capture(new DownloadMission[]
            {
                first,
                new() { Id = "cookie", SourceUri = "https://example.org/a", BrowserCookie = "id=secret" },
                new() { Id = "headers", SourceUri = "https://example.org/b", ProtectedHeaders = "secret" },
                new() { Id = "signed", SourceUri = "https://example.org/c?signature=secret" },
                new() { Id = "demo", SourceUri = "https://example.org/demo", IsDemo = true },
                new() { Id = "last", SourceUri = "https://public.example/last" },
            });

            var bytes = queue.Serialize();
            var json = Encoding.UTF8.GetString(bytes);
            Assert.DoesNotContain("private", json);
            Assert.DoesNotContain("secret", json);
            Assert.DoesNotContain(first.Id, json);

            var entries = PortableQueue.Parse(bytes).Tasks;
            Assert.Equal(2, entries.Count);
            Assert.Equal(first.SourceUri, entries[0].Url);
            Assert.Equal(first.Priority, entries[0].Priority);
            Assert.Equal("https://public.example/last", entries[1].Url);
            var options = entries[0].AtDestination(@"D:\new");
            Assert.Equal(@"D:\new", options.Folder);
            Assert.Equal(first.FileName, options.FileName);
            Assert.Equal(first.ExpectedSha256, options.ExpectedSha256);
            Assert.Equal(first.SpeedLimitBytesPerSecond, options.SpeedLimitBytesPerSecond);
            Assert.True(options.FromBrowser);
            Assert.True(options.SkipRules);
        }

        [Theory]
        [InlineData("file:///C:/note.txt", null)]
        [InlineData("https://user:pass@example.org/a", null)]
        [InlineData("https://example.org/a#token", null)]
        [InlineData("https://example.org/a", "../outside")]
        [InlineData("https://example.org/a", "COM1.exe")]
        public void Invalid_entry_rejects_the_whole_import(string url, string? name)
        {
            var queue = new PortableQueue(1,
            [
                new PortableTask("https://example.org/valid", null, MissionPriority.Normal, 0, ""),
                new PortableTask(url, name, MissionPriority.Normal, 0, ""),
            ]);
            Assert.Throws<InvalidDataException>(() => PortableQueue.Parse(queue.Serialize()));
        }
    }
}
