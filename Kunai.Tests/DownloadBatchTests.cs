using Kunai.Infrastructure;
using Kunai.Models;
using Xunit;

namespace Kunai.Tests
{
    public sealed class DownloadBatchTests
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        [Theory]
        [InlineData("工具.tar.GZ", "Archives")]
        [InlineData("clip.mp4", "Videos")]
        [InlineData("song.FLAC", "Music")]
        [InlineData("photo.avif", "Pictures")]
        [InlineData("paper.pdf", "Documents")]
        [InlineData("setup.msixbundle", "Programs")]
        [InlineData("no_extension", "")]
        [InlineData("data.bin", "")]
        public void Sorting_uses_the_final_extension_and_keeps_the_selected_root(string name, string category)
        {
            var options = new DownloadOptions(_folder, null, true);
            Assert.Equal(Path.Combine(_folder, category), options.FolderFor(name));
            Assert.Equal(_folder, (options with { Categorize = false }).FolderFor(name));
            Assert.False(Directory.Exists(_folder));
        }

        [Theory]
        [InlineData("")]
        [InlineData("..")]
        [InlineData("CON.txt")]
        [InlineData("com1.tar.gz")]
        [InlineData("LPT²")]
        [InlineData(@"..\escape.zip")]
        [InlineData("escape/name")]
        [InlineData("file:stream")]
        [InlineData("ends-in-a-dot.")]
        [InlineData("bad ")]
        public void Custom_names_must_be_safe_file_names(string name)
        {
            Assert.False(DownloadOptions.IsValidFileName(name));
            Assert.True(DownloadOptions.IsValidFileName("工作报告 (1).pdf"));
        }

        [Fact]
        public void Source_comparison_normalizes_the_host_port_and_fragment_but_preserves_path_and_query_case()
        {
            const string link = "https://example.org/report?a=B";
            Assert.True(DownloadOptions.SameSource(link, "https://EXAMPLE.ORG:443/report?a=B#page2"));
            Assert.False(DownloadOptions.SameSource(link, "https://example.org/Report?a=B"));
            Assert.False(DownloadOptions.SameSource(link, "https://example.org/report?a=b"));
        }

        [Fact]
        public void Repeated_links_are_collapsed_and_same_named_files_from_different_sources_can_be_kept()
        {
            const string first = "https://a.test/file.zip";
            const string second = "https://b.test/FILE.zip";
            var batch = DownloadBatch.Check(
                new[] { first, first + "#fragment", second }, new(_folder, null, false), Array.Empty<DownloadMission>());

            Assert.Equal(1, batch.RepeatedCount);
            Assert.Equal(new[] { first, second }, batch.Links);
            Assert.Equal(first, Assert.Single(batch.NewLinks));
            Assert.Null(Assert.Single(batch.Conflicts).SameSource);
        }

        [Fact]
        public void Duplicate_checks_cover_active_and_finished_sources_and_reserved_names_but_skip_demo_rows()
        {
            var active = new DownloadMission
            {
                Id = "1",
                SourceUri = "https://a.test/file",
                State = MissionState.Paused,
                TargetPath = Path.Combine(_folder, "reserved.zip"),
            };
            var completed = new DownloadMission
            {
                Id = "2",
                SourceUri = "https://b.test/file",
                State = MissionState.Completed,
            };
            var demo = new DownloadMission
            {
                Id = "3",
                SourceUri = "https://c.test/example.zip",
                IsDemo = true,
            };

            var batch = DownloadBatch.Check(
                new[] { active.SourceUri, completed.SourceUri, "https://other.test/reserved.zip", demo.SourceUri },
                new(_folder, null, false), new[] { active, completed, demo });

            Assert.Equal(demo.SourceUri, Assert.Single(batch.NewLinks));
            Assert.Collection(batch.Conflicts,
                conflict => Assert.Same(active, conflict.SameSource),
                conflict => Assert.Same(completed, conflict.SameSource),
                conflict => Assert.Equal(active.TargetPath, conflict.Path));
        }

        [Fact]
        public void Existing_files_are_detected_in_the_category_of_the_custom_name()
        {
            const string fileName = "report.pdf";
            var folder = Directory.CreateDirectory(Path.Combine(_folder, "Documents"));
            var fullPath = Path.Combine(folder.FullName, fileName);
            try
            {
                File.WriteAllText(fullPath, "original");
                var batch = DownloadBatch.Check(
                    new[] { "https://example.org/download" }, new(_folder, fileName, true), Array.Empty<DownloadMission>());
                Assert.Empty(batch.NewLinks);
                Assert.Equal(fullPath, Assert.Single(batch.Conflicts).Path);
                Assert.Equal("original", File.ReadAllText(fullPath));
            }
            finally
            {
                File.Delete(fullPath);
                folder.Delete();
                Directory.Delete(_folder);
            }
        }
    }
}
