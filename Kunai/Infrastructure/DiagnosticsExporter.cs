using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kunai.Services;

namespace Kunai.Infrastructure
{
    /// <summary>
    /// Bundles the local state into a zip a user can attach to a bug report.
    ///
    /// Nothing is uploaded anywhere: the caller supplies the destination, which comes from a save
    /// picker, so the user decides whether the archive ever leaves the machine.
    /// </summary>
    internal static class DiagnosticsExporter
    {
        /// <summary>
        /// Writes the archive into a stream the caller already owns.
        ///
        /// This overload exists because <c>FileSavePicker</c> creates the file before handing it
        /// over: opening that path again with <see cref="ZipArchiveMode.Create"/> throws
        /// "the file already exists". Writing to the provided stream sidesteps the whole problem.
        /// The stream is left open so the caller controls its lifetime.
        /// </summary>
        /// <param name="destination">Stream to write the zip into.</param>
        /// <param name="timestamp">Recorded in the environment summary.</param>
        /// <param name="dataDirectory">
        /// Where the app keeps its files. Defaults to the real LocalState; a test passes a
        /// temporary folder so the real one is never touched.
        /// </param>
        /// <returns>The number of files that made it into the archive.</returns>
        public static int Export(Stream destination, DateTimeOffset timestamp, string? dataDirectory = null)
        {
            var data = dataDirectory ?? AppPaths.DataDirectory;
            var logs = Path.Combine(data, "Logs");

            var included = 0;

            using (var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true))
            {
                if (Directory.Exists(logs))
                {
                    foreach (var log in Directory.GetFiles(logs, "*.log"))
                    {
                        archive.CreateEntryFromFile(log, $"Logs/{Path.GetFileName(log)}");
                        included++;
                    }
                }

                foreach (var (path, name) in new[]
                         {
                             (Path.Combine(data, "settings.json"), "settings.json"),
                             (Path.Combine(data, "missions-active.json"), "missions-active.json"),
                             (Path.Combine(data, "missions-completed.json"), "missions-completed.json"),
                         })
                {
                    if (File.Exists(path))
                    {
                        if (name == "missions-active.json")
                        {
                            // Even encrypted credentials have no diagnostic value.
                            try
                            {
                                if (JsonNode.Parse(File.ReadAllBytes(path)) is not JsonArray rows)
                                {
                                    continue;
                                }
                                foreach (var row in rows.OfType<JsonObject>())
                                {
                                    row.Remove(nameof(MissionRecord.ProtectedHeaders));
                                }

                                using var output = archive.CreateEntry(name).Open();
                                using var json = new Utf8JsonWriter(output);
                                rows.WriteTo(json);
                            }
                            catch (JsonException)
                            {
                                continue;
                            }
                        }
                        else
                        {
                            archive.CreateEntryFromFile(path, name);
                        }
                        included++;
                    }
                }

                var summary = archive.CreateEntry("environment.txt");
                using var writer = new StreamWriter(summary.Open(), Encoding.UTF8);
                writer.WriteLine($"Kunai {VersionOf()} (assembly)");
                writer.WriteLine($"Exported    : {timestamp:yyyy-MM-dd HH:mm:ss zzz}");
                writer.WriteLine($"OS          : {Environment.OSVersion}");
                writer.WriteLine($"Architecture: {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}");
                writer.WriteLine($"Process bits: {(Environment.Is64BitProcess ? 64 : 32)}");
                writer.WriteLine($"Data folder : {data}");
                included++;
            }

            return included;
        }

        /// <summary>
        /// Writes the archive to a path, replacing any file already there. Used by callers that own
        /// the path rather than receiving it from a picker.
        /// </summary>
        public static int Export(string path, DateTimeOffset timestamp, string? dataDirectory = null)
        {
            var parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            // File.Create truncates an existing file, which is what "replace" should mean here.
            using var stream = File.Create(path);
            return Export(stream, timestamp, dataDirectory);
        }

        /// <summary>Default file name, so the caller does not have to invent one.</summary>
        public static string SuggestedFileName(DateTimeOffset timestamp) =>
            $"kunai-diagnostics-{timestamp:yyyyMMdd-HHmmss}.zip";

        private static string VersionOf()
        {
            var assembly = Assembly.GetExecutingAssembly().GetName().Version;
            return assembly is null ? "1.0.0" : $"{assembly.Major}.{assembly.Minor}.{assembly.Build}";
        }
    }
}
