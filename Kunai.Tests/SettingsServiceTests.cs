using System.Text.Json;
using System.Text.Json.Nodes;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kunai.Tests
{
    /// <summary>
    /// Settings written by an older build are missing whatever was added since. The file is what
    /// a support case gets asked for, so it has to end up complete after one launch.
    /// </summary>
    public sealed class SettingsServiceTests : IDisposable
    {
        private readonly string _directory;
        private readonly string _path;

        public SettingsServiceTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "kunai-settings-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            _path = Path.Combine(_directory, "settings.json");
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }

        private SettingsService Load() => new(NullLogger<SettingsService>.Instance, _path);

        private JsonObject ReadFile() => JsonNode.Parse(File.ReadAllText(_path))!.AsObject();

        [Fact]
        public async Task Legacy_credentials_are_protected_immediately_and_can_be_changed_and_cleared()
        {
            File.WriteAllText(_path, """
                { "ThreadCount": 2, "ProxyPassword": "private proxy", "RequestCookie": "private cookie",
                  "RequestAuthorization": "Bearer private token" }
                """);

            var first = Load();
            Assert.Equal(2, first.Current.ThreadCount);
            Assert.Equal("private proxy", first.Current.ProxyPassword);
            Assert.DoesNotContain("private", File.ReadAllText(_path));
            Assert.False(string.IsNullOrEmpty(ReadFile()["ProtectedCredentials"]?.GetValue<string>()));
            Assert.DoesNotContain("private", JsonSerializer.Serialize(first.Current, AppSettingsJsonContext.Default.AppSettings));

            var second = Load();
            Assert.Equal("private cookie", second.Current.RequestCookie);
            Assert.Equal("Bearer private token", second.Current.RequestAuthorization);
            second.Current.RequestCookie = "private replacement";
            await second.SaveAsync();
            Assert.DoesNotContain("private", File.ReadAllText(_path));
            Assert.Equal("private replacement", Load().Current.RequestCookie);

            second.Current.RequestCookie = second.Current.RequestAuthorization = second.Current.ProxyPassword = "";
            await second.SaveAsync();
            Assert.Null(ReadFile()["ProtectedCredentials"]);
            Assert.Empty(Load().Current.RequestCookie);
        }

        [Fact]
        public async Task A_damaged_secret_is_not_sent_or_destroyed_by_a_save_of_other_settings()
        {
            File.WriteAllText(_path, """{ "ProtectedCredentials": "not-valid!", "ThreadCount": 4 }""");
            var service = Load();
            Assert.Equal(4, service.Current.ThreadCount);
            Assert.Empty(service.Current.RequestCookie);
            service.Current.AppLanguage = "zh-CN";
            await service.SaveAsync();
            Assert.Equal("not-valid!", ReadFile()["ProtectedCredentials"]!.GetValue<string>());
        }

        [Fact]
        public void Missing_values_are_filled_with_defaults_and_present_ones_survive()
        {
            File.WriteAllText(_path, """{ "ThreadCount": 4, "UserAgent": "custom-agent" }""");

            var service = Load();

            // The in-memory values are what the app runs with: present keys win, the rest default.
            Assert.Equal(4, service.Current.ThreadCount);
            Assert.Equal("custom-agent", service.Current.UserAgent);
            Assert.Equal(string.Empty, service.Current.HostHeaderOverride);

            var saved = ReadFile();

            Assert.Equal(4, saved["ThreadCount"]!.GetValue<int>());
            Assert.Equal("custom-agent", saved["UserAgent"]!.GetValue<string>());

            // Every property the model has is now on disk, so a later save cannot drop any.
            var expected = JsonSerializer
                .Serialize(new AppSettings(), AppSettingsJsonContext.Default.AppSettings);
            var names = JsonNode.Parse(expected)!.AsObject().Select(pair => pair.Key);

            foreach (var name in names)
            {
                Assert.True(saved.ContainsKey(name), $"settings.json is still missing '{name}'.");
            }
        }

        [Fact]
        public async Task File_type_sorting_is_opt_in_and_survives_a_restart()
        {
            var service = Load();
            Assert.False(service.Current.CategorizeDownloads);
            service.Current.CategorizeDownloads = true;
            await service.SaveAsync();
            Assert.True(Load().Current.CategorizeDownloads);
        }

        [Fact]
        public void A_file_from_a_newer_build_is_left_untouched()
        {
            const string content = """{ "ThreadCount": 3, "OptionFromTheFuture": true }""";
            File.WriteAllText(_path, content);

            var service = Load();

            Assert.Equal(3, service.Current.ThreadCount);
            Assert.Equal(content, File.ReadAllText(_path));
        }

        [Fact]
        public void A_complete_file_is_not_rewritten()
        {
            File.WriteAllText(
                _path,
                JsonSerializer.Serialize(new AppSettings(), AppSettingsJsonContext.Default.AppSettings));

            var before = File.ReadAllText(_path);
            _ = Load();

            Assert.Equal(before, File.ReadAllText(_path));
        }
    }
}
