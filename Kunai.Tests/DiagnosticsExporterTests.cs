using System.IO.Compression;
using Kunai.Infrastructure;
using Xunit;

namespace Kunai.Tests
{
    /// <summary>
    /// The export path is the only way a user can hand over diagnostics, so it has to work on a
    /// fresh install (no mission files yet) as well as on a busy one.
    /// </summary>
    public class DiagnosticsExporterTests : IDisposable
    {
        private readonly string _data;

        public DiagnosticsExporterTests()
        {
            _data = Path.Combine(Path.GetTempPath(), "kunai-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_data);
        }

        public void Dispose()
        {
            if (Directory.Exists(_data))
            {
                Directory.Delete(_data, recursive: true);
            }
        }

        private string WriteFile(string relativePath, string content)
        {
            var path = Path.Combine(_data, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }

        [Fact]
        public void Export_bundles_every_present_file()
        {
            WriteFile(@"Logs\2026-12-09.log", "line one");
            WriteFile(@"Logs\2026-12-08.log", "line two");
            WriteFile("settings.json", "{}");
            WriteFile("missions-active.json", "[]");
            WriteFile("missions-completed.json", "[]");

            var destination = Path.Combine(_data, "out.zip");
            var written = DiagnosticsExporter.Export(destination, DateTimeOffset.Now, _data);

            // Five data files (two logs, three json) plus the generated environment summary.
            Assert.Equal(6, written);

            using var archive = ZipFile.OpenRead(destination);
            var names = archive.Entries.Select(e => e.FullName).ToHashSet();

            Assert.Contains("settings.json", names);
            Assert.Contains("missions-active.json", names);
            Assert.Contains("missions-completed.json", names);
            Assert.Contains("Logs/2026-12-09.log", names);
            Assert.Contains("Logs/2026-12-08.log", names);
            Assert.Contains("environment.txt", names);
        }

        [Fact]
        public void Export_omits_protected_mission_headers()
        {
            WriteFile("missions-active.json", """[{"FileName":"sample.zip","ProtectedHeaders":"private"}]""");
            using var destination = new MemoryStream();
            DiagnosticsExporter.Export(destination, DateTimeOffset.Now, _data);
            using var archive = new ZipArchive(destination, ZipArchiveMode.Read);
            using var reader = new StreamReader(archive.GetEntry("missions-active.json")!.Open());
            var json = reader.ReadToEnd();
            Assert.Contains("sample.zip", json);
            Assert.DoesNotContain("private", json);
        }

        [Fact]
        public void Export_removes_links_credentials_and_presets_from_json_and_log_entries()
        {
            WriteFile("settings.json", """
                { "ThreadCount": 4, "ProxyAddress": "http://private", "ProxyPassword": "private",
                  "RequestCookie": "private", "RequestAuthorization": "private", "ProtectedCredentials": "private",
                  "HeaderPresets": [{"Name":"private","ProtectedHeaders":"private"}], "UnknownField":"private" }
                """);
            var rows = """[{"FileName":"sample.zip","SourceUri":"https://private","ProtectedHeaders":"private"}]""";
            WriteFile("missions-active.json", rows);
            WriteFile("missions-completed.json", rows);
            WriteFile(@"Logs\test.log", "GET https://private/a.zip?token=private\nCookie: private\nAuthorization: Bearer private");

            using var destination = new MemoryStream();
            Assert.Equal(5, DiagnosticsExporter.Export(destination, DateTimeOffset.Now, _data));
            using var archive = new ZipArchive(destination, ZipArchiveMode.Read);
            foreach (var entry in archive.Entries.Where(e => e.Name != "environment.txt"))
            {
                using var reader = new StreamReader(entry.Open());
                var content = reader.ReadToEnd();
                Assert.DoesNotContain("private", content);
                if (entry.Name == "settings.json")
                {
                    Assert.Contains("ThreadCount", content);
                }
            }
        }

        [Fact]
        public void Export_works_on_a_fresh_install_with_no_data_files()
        {
            // Only the environment summary should be produced; a missing settings file is normal
            // before the user has changed anything.
            var destination = Path.Combine(_data, "out.zip");
            var written = DiagnosticsExporter.Export(destination, DateTimeOffset.Now, _data);

            Assert.Equal(1, written);

            using var archive = ZipFile.OpenRead(destination);
            Assert.Single(archive.Entries);
            Assert.Equal("environment.txt", archive.Entries[0].FullName);
        }

        [Fact]
        public void Export_creates_the_destination_folder_when_missing()
        {
            var destination = Path.Combine(_data, "nested", "deeper", "out.zip");

            DiagnosticsExporter.Export(destination, DateTimeOffset.Now, _data);

            Assert.True(File.Exists(destination));
        }

        [Fact]
        public void Export_overwrites_an_existing_file()
        {
            // This is the case that broke in the app: FileSavePicker hands back a file it already
            // created, so the exporter must not treat "exists" as an error.
            var destination = Path.Combine(_data, "out.zip");
            File.WriteAllText(destination, "stale contents");

            var written = DiagnosticsExporter.Export(destination, DateTimeOffset.Now, _data);

            Assert.Equal(1, written);
            using var archive = ZipFile.OpenRead(destination);
            Assert.Equal("environment.txt", archive.Entries[0].FullName);
        }

        [Fact]
        public void Export_accepts_a_stream_the_caller_already_created()
        {
            // Mirrors what the save picker gives us: an open, empty file.
            var destination = Path.Combine(_data, "picker.zip");
            using var stream = new FileStream(destination, FileMode.Create, FileAccess.ReadWrite);

            var written = DiagnosticsExporter.Export(stream, DateTimeOffset.Now, _data);

            Assert.Equal(1, written);

            // The exporter leaves the caller's stream open, so read the archive back through it
            // rather than reopening the path: this FileStream was opened without sharing.
            stream.Position = 0;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            Assert.Equal("environment.txt", archive.Entries[0].FullName);
        }

        [Fact]
        public void Environment_summary_records_the_version_and_folder()
        {
            var destination = Path.Combine(_data, "out.zip");
            DiagnosticsExporter.Export(destination, new DateTimeOffset(2026, 12, 9, 17, 30, 0, TimeSpan.FromHours(8)), _data);

            using var archive = ZipFile.OpenRead(destination);
            using var reader = new StreamReader(archive.GetEntry("environment.txt")!.Open());
            var text = reader.ReadToEnd();

            Assert.Contains("Kunai ", text);
            Assert.Contains("2026-12-09 17:30:00 +08:00", text);
            Assert.Contains(_data, text);
        }

        [Theory]
        [InlineData("2026-12-09 17:30:00", "kunai-diagnostics-20261209-173000.zip")]
        [InlineData("2027-01-01 00:00:00", "kunai-diagnostics-20270101-000000.zip")]
        public void Suggested_file_name_is_timestamped(string stamp, string expected)
        {
            var timestamp = DateTimeOffset.Parse(stamp, System.Globalization.CultureInfo.InvariantCulture);

            Assert.Equal(expected, DiagnosticsExporter.SuggestedFileName(timestamp));
        }
    }
}
