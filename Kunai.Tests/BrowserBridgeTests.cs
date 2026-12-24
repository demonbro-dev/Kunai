using System.Text.Json;
using Kunai.Infrastructure;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kunai.Tests
{
    public sealed class BrowserBridgeTests
    {
        [Fact]
        public void Browser_origin_survives_restart_to_keep_custom_credentials_isolated()
        {
            var mission = new DownloadMission
            {
                Id = "test",
                SourceUri = "https://example.org/test.zip",
                FileName = "test.zip",
                FromBrowser = true,
                BrowserCookie = "session=test-only",
            };
            var context = MissionJsonContext.Default.ListMissionRecord;
            var json = JsonSerializer.Serialize(new List<MissionRecord> { MissionStore.ToRecord(mission) }, context);
            Assert.DoesNotContain("test-only", json);
            var record = Assert.Single(JsonSerializer.Deserialize(json, context)!);
            var store = new MissionStore(NullLogger<MissionStore>.Instance);
            Assert.True(store.ToMission(record)!.FromBrowser);
        }

        [Theory]
        [InlineData("https://example.org/a.zip?token=a%2Fb&x=1", true)]
        [InlineData("http://localhost:8899/range.bin", true)]
        [InlineData("https://user:pass@example.org/file", false)]
        [InlineData("https://example.org/file https://example.org/second", false)]
        [InlineData("file:///C:/Windows/test.txt", false)]
        [InlineData("javascript:alert(1)", false)]
        [InlineData("blob:https://example.org/test", false)]
        [InlineData("", false)]
        public async Task Only_direct_links_are_submitted(string url, bool expected)
        {
            string? received = null;
            using var stream = Request(url);
            await BrowserBridge.HandleAsync(stream, link =>
            {
                received = link.Url;
                return Task.FromResult(true);
            }, default);
            Assert.Equal(expected ? url : null, received);
            Assert.Equal(expected ? 1 : 0, stream.ToArray()[^1]);
        }

        [Fact]
        public async Task A_declined_task_keeps_the_browser_download()
        {
            using var stream = Request("https://example.org/a");
            await BrowserBridge.HandleAsync(stream, _ => Task.FromResult(false), default);
            Assert.Equal(0, stream.ToArray()[^1]);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(0)]
        [InlineData(BrowserBridge.MaxMessageBytes + 1)]
        public async Task Invalid_frame_sizes_are_declined_before_reading_the_body(int size)
        {
            using var stream = new MemoryStream();
            stream.Write(BitConverter.GetBytes(size));
            stream.Position = 0;
            await BrowserBridge.HandleAsync(stream, _ => throw new InvalidOperationException(), default);
            Assert.Equal(0, stream.ToArray()[^1]);
        }

        [Theory]
        [InlineData("https://example.org/private.zip", "id=1; pref=a=b", true)]
        [InlineData("http://example.org/private.zip", "id=1", false)]
        [InlineData("https://example.org:8443/file", "id=1", false)]
        [InlineData("https://example.org/file", "id=1\r\nHost: other", false)]
        [InlineData("https://example.org/file", "invalid", false)]
        public async Task Browser_cookie_requires_a_valid_https_request(string url, string cookie, bool valid)
        {
            using var stream = Request(url, cookie);
            await BrowserBridge.HandleAsync(stream, request =>
            {
                Assert.Equal(cookie, request.Cookie);
                Assert.Equal(url, request.Url);
                return Task.FromResult(true);
            }, default);
            Assert.Equal(valid ? 1 : 0, stream.ToArray()[^1]);
        }

        [Theory]
        [InlineData("https://example.org/private.zip", true, "/public")]
        [InlineData("https://example.org/private.zip", true, "https://cdn.example.org/file")]
        [InlineData("https://example.org/changed", false, "/private.zip")]
        public async Task Cookie_is_sent_only_on_original_request(string url, bool expected, string redirect)
        {
            var origin = new Uri("https://example.org/private.zip");
            var stub = new CookieProbe(redirect);
            using var client = new HttpClient(new MissionRedirectHandler(origin, stub, "id=test"));
            using var response = await client.GetAsync(url);
            Assert.Equal(new[] { expected, false }, stub.Seen);
        }

        private sealed class CookieProbe(string redirect) : HttpMessageHandler
        {
            public List<bool> Seen { get; } = [];

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                Seen.Add(request.Headers.Contains("Cookie"));
                var response = new HttpResponseMessage();
                if (Seen.Count == 1)
                {
                    response.StatusCode = System.Net.HttpStatusCode.Redirect;
                    response.Headers.Location = new Uri(redirect, UriKind.RelativeOrAbsolute);
                }

                return Task.FromResult(response);
            }
        }

        private static MemoryStream Request(string url, string? cookie = null)
        {
            var stream = new MemoryStream();
            var request = new BrowserRequest
            {
                Url = url,
                Cookie = cookie,
            };
            var payload = JsonSerializer.SerializeToUtf8Bytes(request, BrowserJsonContext.Default.BrowserRequest);
            stream.Write(BitConverter.GetBytes(payload.Length));
            stream.Write(payload);
            stream.Position = 0;
            return stream;
        }
    }
}
