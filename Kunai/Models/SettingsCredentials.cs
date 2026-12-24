using System.Text.Json;
using Kunai.Infrastructure;

namespace Kunai.Models
{
    internal sealed record SettingsCredentials(string? ProxyPassword, string? RequestCookie, string? RequestAuthorization)
    {
        internal static SettingsCredentials From(AppSettings settings) =>
            new(settings.ProxyPassword, settings.RequestCookie, settings.RequestAuthorization);

        // The legacy plaintext fields and the encrypted payload share the same property names.
        internal static SettingsCredentials Read(string json) =>
            JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.SettingsCredentials)
            ?? throw new JsonException();

        internal async Task<string?> ProtectAsync()
        {
            if (string.IsNullOrEmpty(ProxyPassword) && string.IsNullOrEmpty(RequestCookie)
                && string.IsNullOrEmpty(RequestAuthorization))
            {
                return null;
            }

            var json = JsonSerializer.Serialize(this, AppSettingsJsonContext.Default.SettingsCredentials);
            return await UserDataProtection.ProtectAsync(json);
        }

        internal void ApplyTo(AppSettings current)
        {
            current.ProxyPassword = ProxyPassword ?? string.Empty;
            current.RequestCookie = RequestCookie ?? string.Empty;
            current.RequestAuthorization = RequestAuthorization ?? string.Empty;
        }
    }
}
