using Kunai.Infrastructure;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kunai.Tests
{
    public sealed class HeaderPresetTests
    {
        [Theory]
        [InlineData("example.com", "https://example.com")]
        [InlineData("HTTPS://EXAMPLE.COM:443/", "https://example.com")]
        [InlineData("http://localhost:8899", "http://localhost:8899")]
        [InlineData("", "")]
        public void Origins_are_normalized(string input, string expected)
        {
            Assert.True(HeaderPreset.TryNormalizeOrigin(input, out var normalized));
            Assert.Equal(expected, normalized);
        }

        [Theory]
        [InlineData("https://example.com/dir")]
        [InlineData("https://example.com/dir/..")]
        [InlineData("https://example.com?token=123")]
        [InlineData("https://user:pass@example.com")]
        [InlineData("*.example.com")]
        [InlineData("ftp://example.com")]
        public void Invalid_origins_are_rejected(string input)
        {
            Assert.False(HeaderPreset.TryNormalizeOrigin(input, out _));
        }

        [Theory]
        [InlineData("https://example.com/file?key=test", true)]
        [InlineData("https://EXAMPLE.com:443/file", true)]
        [InlineData("https://sub.example.com", false)]
        [InlineData("https://example.com.evil.test", false)]
        [InlineData("http://example.com", false)]
        [InlineData("https://example.com:444", false)]
        [InlineData("https://user:pass@example.com", false)]
        public void Automatic_selection_requires_an_exact_origin(string url, bool matched)
        {
            var preset = new HeaderPreset { Origin = "https://example.com", Name = "Auto" };
            var settings = new AppSettings { HeaderPresets = [new HeaderPreset { Name = "Manual" }, preset] };
            Assert.Equal(matched ? preset : null, HeaderPreset.Match(settings, new Uri(url)));
        }

        [Fact]
        public async Task Presets_round_trip_without_cleartext()
        {
            var data = Directory.CreateTempSubdirectory("kunai-preset-");
            try
            {
                var path = Path.Combine(data.FullName, "settings.json");
                var store = new SettingsService(NullLogger<SettingsService>.Instance, path);
                const string text = "Cookie: session=private\nX-Key: private";
                Assert.True(MissionHeaders.TryParse(text, out var headers, out _));
                store.Current.HeaderPresets = [new HeaderPreset
                {
                    Name = "Test", Origin = "https://example.com", ProtectedHeaders = (await headers.ProtectAsync())!,
                }];
                await store.SaveAsync();
                Assert.DoesNotContain("private", File.ReadAllText(path));
                var restored = new SettingsService(NullLogger<SettingsService>.Instance, path);
                var preset = Assert.Single(restored.Current.HeaderPresets);
                Assert.Equal(text, await preset.ReadAsync());
            }
            finally
            {
                data.Delete(recursive: true);
            }
        }
    }
}
