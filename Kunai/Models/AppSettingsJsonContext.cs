using System.Text.Json.Serialization;

namespace Kunai.Models
{
    /// <summary>
    /// Source-generated JSON metadata for <see cref="AppSettings"/>.
    ///
    /// The reflection-based JsonSerializer overloads are annotated
    /// [RequiresUnreferencedCode]: Release builds enable PublishTrimmed, and trimming would
    /// strip the properties the serializer looks up at runtime, so settings would silently
    /// stop round-tripping. The generated context keeps the members rooted.
    /// </summary>
    [JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
    [JsonSerializable(typeof(AppSettings))]
    [JsonSerializable(typeof(SettingsCredentials))]
    internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;
}
