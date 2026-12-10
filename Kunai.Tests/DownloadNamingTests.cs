using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Kunai.Services;
using Xunit;

namespace Kunai.Tests
{
    /// <summary>
    /// An API endpoint (".../download?fileId=...") rarely names the file, while the response's
    /// Content-Disposition does. These pin the two checks that stand between a server-supplied
    /// name and the file system: reading it, and making it safe to create.
    /// </summary>
    public sealed class DownloadNamingTests
    {
        private static HttpResponseMessage ResponseWith(string contentDisposition, string url = "http://example.test/api/download")
        {
            var content = new StringContent(string.Empty);
            content.Headers.ContentDisposition = ContentDispositionHeaderValue.Parse(contentDisposition);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, url),
                Content = content,
            };
        }

        [Fact]
        public void Quoted_filename_from_content_disposition_is_used()
        {
            var response = ResponseWith("attachment; filename=\"VSCodiumSetup-x64-1.143.17232.exe\"");

            Assert.Equal("VSCodiumSetup-x64-1.143.17232.exe", DownloadService.ReadSuggestedFileName(response));
        }

        [Fact]
        public void Rfc5987_filename_wins_and_is_decoded()
        {
            var response = ResponseWith("attachment; filename=\"fallback.bin\"; filename*=UTF-8''%E6%B5%8B%E8%AF%95.zip");

            Assert.Equal("测试.zip", DownloadService.ReadSuggestedFileName(response));
        }

        [Fact]
        public void A_redirected_url_names_the_file_when_the_header_does_not()
        {
            var content = new StringContent(string.Empty);

            var redirected = new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://example.test/releases/1.2/tool.zip"),
                Content = content,
            };

            Assert.Equal("tool.zip", DownloadService.ReadSuggestedFileName(redirected));

            var stillAnEndpoint = new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://example.test/api/download?fileId=42"),
                Content = new StringContent(string.Empty),
            };

            Assert.Null(DownloadService.ReadSuggestedFileName(stillAnEndpoint));
        }

        [Theory]
        [InlineData("VSCodiumSetup-x64-1.143.17232.exe", "VSCodiumSetup-x64-1.143.17232.exe")]
        [InlineData("../../evil.exe", "evil.exe")]
        [InlineData("a<b>c.exe", "a_b_c.exe")]
        [InlineData("name with trailing dots... ", "name with trailing dots")]
        public void Server_names_are_made_safe_to_create(string candidate, string expected)
        {
            Assert.Equal(expected, DownloadService.SanitizeFileName(candidate));
        }
    }
}
