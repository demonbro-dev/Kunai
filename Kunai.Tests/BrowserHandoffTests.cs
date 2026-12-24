using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using Kunai.Infrastructure;
using Xunit;

namespace Kunai.Tests
{
    public sealed class BrowserHandoffTests
    {
        [Fact]
        public async Task Browser_cancels_only_an_accepted_download_and_keeps_credentials_on_the_original_request()
        {
            var directory = Directory.CreateTempSubdirectory("KunaiHandoff-");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var token = timeout.Token;
            try
            {
                var browser = Path.Combine(AppContext.BaseDirectory, "browser");
                using var setup = Start("pwsh.exe", "-NoProfile", "-File", Path.Combine(browser, "install.ps1"),
                    "-BuildOnly", directory.FullName);
                await setup.WaitForExitAsync(token);
                Assert.Equal(0, setup.ExitCode);

                var channel = File.ReadAllText(Path.Combine(directory.FullName, "channel.txt"));
                await using var pipe = new NamedPipeServerStream("Kunai.Browser." + channel, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                using var worker = Start("node.exe", Path.Combine(browser, "tests", "handoff.mjs"), directory.FullName);
                try
                {
                    await pipe.WaitForConnectionAsync(token);
                    await BrowserBridge.HandleAsync(pipe, request => DownloadAsync(request, token), token);
                    pipe.WaitForPipeDrain();
                    pipe.Disconnect();

                    await pipe.WaitForConnectionAsync(token);
                    await BrowserBridge.HandleAsync(pipe, _ => Task.FromResult(false), token);
                    pipe.WaitForPipeDrain();
                    pipe.Disconnect();
                    await worker.WaitForExitAsync(token);
                    Assert.Equal(0, worker.ExitCode);
                }
                finally
                {
                    if (!worker.HasExited)
                    {
                        worker.Kill(entireProcessTree: true);
                        await worker.WaitForExitAsync();
                    }
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        private static Process Start(string executable, params string[] args)
        {
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var argument in args)
            {
                info.ArgumentList.Add(argument);
            }

            return Process.Start(info)!;
        }

        private static async Task<bool> DownloadAsync(BrowserRequest request, CancellationToken token)
        {
            var site = new LoginSite();
            var origin = new Uri(request.Url);
            using var client = new HttpClient(new MissionRedirectHandler(origin, site, request.Cookie));
            Assert.Equal("downloaded", await client.GetStringAsync(origin, token));
            Assert.Equal(2, site.RequestCount);
            return true;
        }

        private sealed class LoginSite : HttpMessageHandler
        {
            public int RequestCount { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                RequestCount++;
                if (RequestCount == 1)
                {
                    Assert.Equal("https://login.example.test/private/file", request.RequestUri!.AbsoluteUri);
                    Assert.Equal("session=test-only", Assert.Single(request.Headers.GetValues("Cookie")));
                    var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                    redirect.Headers.Location = new Uri("https://cdn.example.test/file");
                    return Task.FromResult(redirect);
                }

                Assert.Equal("https://cdn.example.test/file", request.RequestUri!.AbsoluteUri);
                Assert.False(request.Headers.Contains("Cookie"));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("downloaded"),
                });
            }
        }
    }
}
