using System.Security.Cryptography;

namespace Kunai.Infrastructure
{
    // A user-supplied list is independent of the servers being compared. ETags and
    // Content-Length alone cannot establish that bytes from two origins are identical.
    internal sealed record BlockManifest(int BlockBytes, string[] Digests)
    {
        internal static BlockManifest? Parse(string text)
        {
            var lines = text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2 || !int.TryParse(lines[0], out var kib) || kib is < 256 or > 32768
                || lines.Skip(1).Any(s => s.Length != 64 || !s.All(Uri.IsHexDigit)))
            {
                return null;
            }

            return new BlockManifest(kib * 1024, lines[1..]);
        }

        internal bool MatchesLength(long length) => length > 0 && (length - 1) / BlockBytes + 1 == Digests.Length;

        internal async Task<bool[]> CheckAsync(string path, long length, CancellationToken token)
        {
            var valid = new bool[Digests.Length];
            if (!MatchesLength(length) || !File.Exists(path))
            {
                return valid;
            }

            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (file.Length != length)
            {
                return valid;
            }

            var buffer = new byte[81920];
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (var i = 0; i < valid.Length; i++)
            {
                var remaining = Math.Min(BlockBytes, length - file.Position);
                while (remaining > 0)
                {
                    var count = (int)Math.Min(remaining, buffer.Length);
                    await file.ReadExactlyAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    hash.AppendData(buffer, 0, count);
                    remaining -= count;
                }

                valid[i] = Convert.ToHexString(hash.GetHashAndReset()).Equals(Digests[i], StringComparison.OrdinalIgnoreCase);
            }

            return valid;
        }
    }
}
