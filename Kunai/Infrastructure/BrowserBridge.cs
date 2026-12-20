using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Kunai.Infrastructure;

internal sealed record BrowserRequest([property: JsonPropertyName("url")] string? Url);

[JsonSerializable(typeof(BrowserRequest))]
internal partial class BrowserJsonContext : JsonSerializerContext { }

internal static class BrowserBridge
{
    internal const int MaxMessageBytes = 32 * 1024;

    public static async Task ListenAsync(Func<string, Task<bool>> accept, ILogger? logger, CancellationToken stopping)
    {
        try
        {
            // The optional host installer creates the channel. Users without the extension
            // have no listener. The random name avoids collisions with other local accounts.
            var marker = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Kunai", "BrowserBridge", "channel.txt");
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

    internal static async Task HandleAsync(Stream stream, Func<string, Task<bool>> accept, CancellationToken token)
    {
        var prefix = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(prefix, token);
        var length = BitConverter.ToInt32(prefix);
        var accepted = false;
        if (length is > 0 and <= MaxMessageBytes)
        {
            var payload = new byte[length];
            await stream.ReadExactlyAsync(payload, token);
            var url = JsonSerializer.Deserialize(payload, BrowserJsonContext.Default.BrowserRequest)?.Url;
            if (url is not null && !url.Any(char.IsControl) && !url.Any(char.IsWhiteSpace)
                && Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && uri.Scheme is "https" or "http" && uri.UserInfo.Length == 0
                && uri.Host.Length > 0 && uri.IsWellFormedOriginalString())
            {
                token.ThrowIfCancellationRequested();
                accepted = await accept(url);
            }
        }

        await stream.WriteAsync(new byte[] { accepted ? (byte)1 : (byte)0 }, token);
    }
}
