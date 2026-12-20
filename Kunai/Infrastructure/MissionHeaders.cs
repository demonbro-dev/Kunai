using System.Net.Http;
using System.Net.Http.Headers;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace Kunai.Infrastructure;

/// <summary>One submission's overrides. Empty values suppress inherited defaults.</summary>
internal sealed class MissionHeaders
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    // The engine owns range negotiation and message framing. Overriding either could cause
    // different workers to write different representations into the same part file.
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "Range", "If-Range", "If-Match", "If-None-Match", "If-Modified-Since", "If-Unmodified-Since",
        "Accept-Encoding", "Transfer-Encoding", "Connection", "Keep-Alive", "Upgrade", "Trailer",
        "TE", "Expect", "Proxy-Authorization", "Proxy-Connection", "Content-Length",
    };

    internal static bool TryParse(string input, out MissionHeaders headers, out int errorLine)
    {
        headers = new MissionHeaders();
        errorLine = 0;
        using var reader = new StringReader(input);
        using var check = new HttpRequestMessage();
        while (reader.ReadLine() is { } line)
        {
            errorLine++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            int colon = line.IndexOf(':');
            if (colon <= 0 || line.Any(c => (c < ' ' && c != '\t') || c > '~'))
            {
                return false;
            }

            var name = line[..colon];
            var value = line[(colon + 1)..].Trim();
            if (Reserved.Contains(name) || !headers._values.TryAdd(name, value)
                || !check.Headers.TryAddWithoutValidation(name, value))
            {
                return false;
            }

            if (name.Equals("Host", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
            {
                try
                {
                    check.Headers.Host = value;
                }
                catch (FormatException)
                {
                    return false;
                }
            }
        }

        errorLine = 0;
        return true;
    }

    internal void Apply(HttpRequestHeaders headers)
    {
        foreach (var (name, value) in _values)
        {
            headers.Remove(name);
            if (value.Length > 0)
            {
                headers.TryAddWithoutValidation(name, value);
            }
        }
    }

    // Store only an opaque Windows user-bound blob. Repeated checkpoints never have to
    // re-encrypt the same cookie or bearer token.
    internal async Task<string?> ProtectAsync()
    {
        if (_values.Count == 0)
        {
            return null;
        }

        var text = string.Join("\n", _values.Select(pair => $"{pair.Key}: {pair.Value}"));
        var provider = new DataProtectionProvider("LOCAL=user");
        var data = CryptographicBuffer.ConvertStringToBinary(text, BinaryStringEncoding.Utf8);
        return CryptographicBuffer.EncodeToBase64String(await provider.ProtectAsync(data));
    }

    internal static async Task<MissionHeaders> RestoreAsync(string blob)
    {
        var data = await new DataProtectionProvider().UnprotectAsync(CryptographicBuffer.DecodeFromBase64String(blob));
        var text = CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, data);
        return TryParse(text, out var headers, out _) ? headers : throw new InvalidDataException();
    }
}
