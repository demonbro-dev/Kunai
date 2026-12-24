using Kunai.Infrastructure;
using Kunai.Localization;
using System.Text.Json.Serialization;

namespace Kunai.Models
{
    /// <summary>An empty origin makes the preset manual-only. The header payload is user-bound.</summary>
    public sealed class HeaderPreset
    {
        public string Name { get; init; } = string.Empty;
        public string Origin { get; init; } = string.Empty;
        public string ProtectedHeaders { get; init; } = string.Empty;

        [JsonIgnore]
        public string ScopeLabel => string.IsNullOrEmpty(Origin) ? Loc.Get("Preset_Manual") : Origin;

        public async Task<string> ReadAsync() =>
            (await MissionHeaders.RestoreAsync(ProtectedHeaders)).ToHeaderText();

        public static HeaderPreset? Match(AppSettings settings, Uri url)
        {
            if (!url.IsAbsoluteUri || url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0)
            {
                return null;
            }

            var origin = OriginOf(url);
            return settings.HeaderPresets.FirstOrDefault(preset =>
                string.Equals(preset.Origin, origin, StringComparison.OrdinalIgnoreCase));
        }

        // A bare domain never grants HTTP, arbitrary ports or subdomains access to the same credentials.
        internal static bool TryNormalizeOrigin(string input, out string origin)
        {
            origin = string.Empty;
            var value = input.Trim();
            if (value.Length == 0)
            {
                return true;
            }

            if (!value.Contains("://", StringComparison.Ordinal))
            {
                value = "https://" + value;
            }

            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
                || uri.UserInfo.Length != 0 || uri.Host.Length == 0 || uri.AbsolutePath != "/"
                || uri.Query.Length != 0 || uri.Fragment.Length != 0 || !uri.IsWellFormedOriginalString()
                || value.AsSpan(value.IndexOf("://", StringComparison.Ordinal) + 3).TrimEnd('/').Contains('/'))
            {
                return false;
            }

            origin = OriginOf(uri);
            return true;
        }

        private static string OriginOf(Uri uri) =>
            new UriBuilder(uri.Scheme, uri.IdnHost, uri.Port).Uri.GetLeftPart(UriPartial.Authority);
    }
}
