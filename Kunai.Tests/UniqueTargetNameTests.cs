using Kunai.Services;
using Xunit;

namespace Kunai.Tests
{
    /// <summary>
    /// Downloading the same file twice must not replace the first copy; the second one gets
    /// " (1)", then " (2)", which is what every file manager does.
    /// </summary>
    public sealed class UniqueTargetNameTests : IDisposable
    {
        private readonly string _directory;

        public UniqueTargetNameTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "kunai-names-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }

        [Fact]
        public void A_free_name_is_used_as_it_is()
        {
            Assert.Equal(
                Path.Combine(_directory, "file.zip"),
                DownloadService.MakeUniquePath(_directory, "file.zip"));
        }

        [Fact]
        public void Existing_files_push_the_suffix_up()
        {
            File.WriteAllText(Path.Combine(_directory, "file.zip"), "first");
            Assert.Equal(
                Path.Combine(_directory, "file (1).zip"),
                DownloadService.MakeUniquePath(_directory, "file.zip"));

            File.WriteAllText(Path.Combine(_directory, "file (1).zip"), "second");
            Assert.Equal(
                Path.Combine(_directory, "file (2).zip"),
                DownloadService.MakeUniquePath(_directory, "file.zip"));
        }

        [Fact]
        public void Names_reserved_by_another_mission_are_skipped_too()
        {
            // Two missions created seconds apart: neither file exists yet, so only the reservation
            // keeps them from choosing the same target.
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                Path.Combine(_directory, "file.zip"),
            };

            Assert.Equal(
                Path.Combine(_directory, "file (1).zip"),
                DownloadService.MakeUniquePath(_directory, "file.zip", taken.Contains));
        }

        [Fact]
        public void The_extension_stays_at_the_end()
        {
            File.WriteAllText(Path.Combine(_directory, "archive.tar.gz"), "x");

            Assert.Equal(
                Path.Combine(_directory, "archive.tar (1).gz"),
                DownloadService.MakeUniquePath(_directory, "archive.tar.gz"));
        }

        [Theory]
        [InlineData("range.bin", "range.bin")]
        [InlineData("range (1).bin", "range.bin")]
        [InlineData("range (12).bin", "range.bin")]
        [InlineData("my (final) build.zip", "my (final) build.zip")]
        [InlineData("no-extension (1)", "no-extension")]
        public void Copy_suffixes_are_stripped_for_comparison(string name, string expected)
        {
            Assert.Equal(expected, DownloadService.StripCopySuffix(name));
        }
    }
}
