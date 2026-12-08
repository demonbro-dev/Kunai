using System.Text.Json.Serialization;
using Kunai.Services;

namespace Kunai.Models
{
    /// <summary>
    /// Source-generated JSON metadata for the mission list files.
    ///
    /// Same reason as <see cref="AppSettingsJsonContext"/>: Release builds trim, and the
    /// reflection-based serializers are annotated [RequiresUnreferencedCode], which would strip
    /// the members these files depend on.
    /// </summary>
    [JsonSourceGenerationOptions(WriteIndented = true)]
    [JsonSerializable(typeof(List<MissionRecord>))]
    internal sealed partial class MissionJsonContext : JsonSerializerContext;
}
