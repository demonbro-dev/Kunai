using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Kunai.Infrastructure;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Kunai.Tests
{
    public sealed class MissionHeadersTests
    {
        [Theory]
        [InlineData("missing-colon")]
        [InlineData("Bad Name: x")]
        [InlineData("Host: invalid host")]
        [InlineData("Range: bytes=12-13")]
        [InlineData("if-range: tag")]
        [InlineData("Content-Length: 24")]
        [InlineData("Connection: close")]
        [InlineData("X-Bad: a\0b")]
        [InlineData("COOKIE: duplicate")]
        public void Rejects_unsafe_or_duplicate_lines(string line)
        {
            Assert.False(MissionHeaders.TryParse($"Cookie: sample\r\n{line}", out _, out var error));
            Assert.Equal(2, error);
        }

        [Fact]
        public async Task Empty_input_leaves_defaults_alone()
        {
            Assert.True(MissionHeaders.TryParse(" \r\n ", out var overrides, out _));
            Assert.Null(await overrides.ProtectAsync());
            using var request = new HttpRequestMessage();
            request.Headers.Host = "default.test";
            overrides.Apply(request.Headers);
            Assert.Equal("default.test", request.Headers.Host);
        }

        [Fact]
        public async Task Headers_survive_pause_and_restart_but_are_absent_from_history()
        {
            const string input = "cookie: session=private\rAuthorization:\r\nUser-Agent: Agent/1.0\nX-Example: a:b";
            Assert.True(MissionHeaders.TryParse(input, out var headers, out _));
            var mission = new DownloadMission
            {
                Id = "job",
                FileName = "file",
                SourceUri = "https://example.test/",
                State = MissionState.Paused,
                ProtectedHeaders = await headers.ProtectAsync(),
            };
            var type = MissionJsonContext.Default.ListMissionRecord;
            var json = JsonSerializer.Serialize(new List<MissionRecord> { MissionStore.ToRecord(mission) }, type);
            Assert.DoesNotContain("private", json);
            var store = new MissionStore(NullLogger<MissionStore>.Instance);
            var restored = store.ToMission(Assert.Single(JsonSerializer.Deserialize(json, type)!))!;
            var decoded = await MissionHeaders.RestoreAsync(restored.ProtectedHeaders!);
            using var request = new HttpRequestMessage();
            request.Headers.Add("Cookie", "old=default");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "default");
            request.Headers.Referrer = new Uri("https://example.test/");
            decoded.Apply(request.Headers);
            Assert.Equal("session=private", Assert.Single(request.Headers.GetValues("Cookie")));
            Assert.Null(request.Headers.Authorization);
            Assert.NotNull(request.Headers.Referrer);
            Assert.Equal("Agent/1.0", request.Headers.UserAgent.ToString());
            Assert.Equal("a:b", Assert.Single(request.Headers.GetValues("X-Example")));
            restored.State = MissionState.Completed;
            Assert.Null(MissionStore.ToRecord(restored).ProtectedHeaders);
        }

        [Theory]
        [InlineData("/next", true)]
        [InlineData("https://source.test:444/next", false)]
        [InlineData("https://other.test/next", false)]
        public async Task Redirects_keep_range_but_limit_headers_to_original_origin(string target, bool sameOrigin)
        {
            var origin = new Uri("https://source.test/file");
            using var client = new HttpClient(new MissionRedirectHandler(origin, new RedirectStub(target, sameOrigin)));
            Assert.True(MissionHeaders.TryParse("Cookie: sample=yes\nX-Key: private\nAuthorization: Bearer private",
                out var headers, out _));
            headers.Apply(client.DefaultRequestHeaders);
            using var request = new HttpRequestMessage(HttpMethod.Get, origin);
            request.Headers.Range = new RangeHeaderValue(0, 0);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        }

        private sealed class RedirectStub(string target, bool sameOrigin) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                bool initial = request.RequestUri!.AbsolutePath == "/file";
                Assert.Equal("bytes=0-0", request.Headers.Range!.ToString());
                foreach (var name in new[] { "Cookie", "X-Key", "Authorization" })
                {
                    Assert.Equal(initial || sameOrigin, request.Headers.Contains(name));
                }

                var reply = new HttpResponseMessage(initial ? HttpStatusCode.Found : HttpStatusCode.PartialContent);
                if (initial)
                {
                    reply.Headers.Location = new Uri(target, UriKind.RelativeOrAbsolute);
                }

                return Task.FromResult(reply);
            }
        }
    }
}
