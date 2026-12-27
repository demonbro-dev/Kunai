using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Kunai.Infrastructure
{
    internal sealed class BrowserRequest
    {
        [JsonPropertyName("url")]
        public string Url { get; init; } = string.Empty;

        [JsonPropertyName("ping")]
        public bool Ping { get; init; }

        [JsonPropertyName("cookie")]
        public string? Cookie { get; init; }

        // Restrict the optional header even if another local client writes to the pipe.
        internal bool IsValid()
        {
            if (string.IsNullOrEmpty(Url) || Url.Any(char.IsControl) || Url.Any(char.IsWhiteSpace)
                || !Uri.TryCreate(Url, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length != 0
                || uri.Host.Length == 0 || !uri.IsWellFormedOriginalString())
            {
                return false;
            }

            return Cookie is null || (uri.Scheme == "https" && uri.IsDefaultPort && uri.Fragment.Length == 0
                && Cookie.Length is > 0 and <= 16384 && Cookie.All(c => c is >= ' ' and <= '~')
                && Cookie.Split(';').All(pair => pair.TrimStart().IndexOf('=') > 0));
        }
    }

    [JsonSerializable(typeof(BrowserRequest))]
    internal partial class BrowserJsonContext : JsonSerializerContext { }

    internal static class BrowserBridge
    {
        internal const int MaxMessageBytes = 32 * 1024;

        internal static string Folder => BridgeMaintenance.Folder;
        private static CancellationTokenSource? _listener;
        private static Task _running = Task.CompletedTask;
        private static Func<Task>? _restart;

        public static Task ListenAsync(Func<BrowserRequest, Task<bool>> accept, ILogger? logger, CancellationToken stopping)
        {
            _restart = async () =>
            {
                _listener?.Cancel();
                await _running;
                _listener?.Dispose();
                _listener = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                _running = RunAsync(accept, logger, _listener.Token);
            };
            BridgeMaintenance.Start(logger);
            return StartListenerAsync();
        }

        private static async Task StartListenerAsync()
        {
            await BridgeMaintenance.Startup;
            await RestartAsync();
        }

        internal static Task RestartAsync() => _restart?.Invoke() ?? Task.CompletedTask;

        internal static async Task<bool> TestConnectionAsync()
        {
            var channel = Guid.ParseExact(File.ReadAllText(Path.Combine(Folder, "channel.txt")), "N");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var token = timeout.Token;
            using var pipe = new NamedPipeClientStream(".", $"Kunai.Browser.{channel:N}",
                PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(token);
            var ping = JsonSerializer.SerializeToUtf8Bytes(new BrowserRequest { Ping = true }, BrowserJsonContext.Default.BrowserRequest);
            await pipe.WriteAsync(BitConverter.GetBytes(ping.Length), token);
            await pipe.WriteAsync(ping, token);
            var reply = new byte[1];
            await pipe.ReadExactlyAsync(reply, token);
            return reply[0] == 1;
        }

        private static async Task RunAsync(Func<BrowserRequest, Task<bool>> accept, ILogger? logger, CancellationToken stopping)
        {
            try
            {
                // The optional host installer creates the channel. Users without the extension
                // have no listener. The random name avoids collisions with other local accounts.
                var marker = Path.Combine(Folder, "channel.txt");
                if (!File.Exists(marker) || !Guid.TryParseExact(File.ReadAllText(marker), "N", out var channel))
                {
                    return;
                }

                logger?.LogInformation("Browser integration enabled.");
                while (!stopping.IsCancellationRequested)
                {
                    using var pipe = new NamedPipeServerStream($"Kunai.Browser.{channel:N}", PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
                    await pipe.WaitForConnectionAsync(stopping);
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                        timeout.CancelAfter(TimeSpan.FromSeconds(4));
                        // Keep the UI synchronization context: accepting the URL changes the mission list.
                        await HandleAsync(pipe, accept, timeout.Token);
                    }
                    catch (Exception ex)
                    {
                        // Never log message data: a download URL can contain a signed query.
                        logger?.LogWarning("Browser handoff failed ({Error}).", ex.GetType().Name);
                    }
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Browser integration unavailable.");
            }
        }

        internal static async Task HandleAsync(Stream stream, Func<BrowserRequest, Task<bool>> accept, CancellationToken token)
        {
            var prefix = new byte[sizeof(int)];
            await stream.ReadExactlyAsync(prefix, token);
            var length = BitConverter.ToInt32(prefix);
            var accepted = false;
            if (length is > 0 and <= MaxMessageBytes)
            {
                var payload = new byte[length];
                await stream.ReadExactlyAsync(payload, token);
                var request = JsonSerializer.Deserialize(payload, BrowserJsonContext.Default.BrowserRequest);
                if (request?.Ping == true)
                {
                    accepted = request.Url == string.Empty && request.Cookie is null;
                }
                else if (request?.IsValid() == true)
                {
                    token.ThrowIfCancellationRequested();
                    accepted = await accept(request);
                }
            }

            await stream.WriteAsync(new byte[] { accepted ? (byte)1 : (byte)0 }, token);
        }
    }
}
