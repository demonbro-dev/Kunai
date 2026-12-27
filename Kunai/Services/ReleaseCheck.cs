using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Kunai.Services
{
    internal static class ReleaseCheck
    {
        private static readonly HttpClient Client = new(new HttpClientHandler { UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = 1024 * 1024,
        };

        internal static Version Parse(string? tag)
        {
            if (tag?.StartsWith('v') == true && Version.TryParse(tag[1..], out var version)
                && version.Build >= 0 && version.Revision < 0)
            {
                return version;
            }

            throw new InvalidDataException("Invalid release tag.");
        }

        internal static async Task<Version?> LatestAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://api.github.com/repos/demonbro-dev/Kunai/releases/latest");
            request.Headers.UserAgent.ParseAdd("Kunai/" + typeof(ReleaseCheck).Assembly.GetName().Version);
            using var response = await Client.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
            return Parse(json.RootElement.GetProperty("tag_name").GetString());
        }
    }
}
