using System.Text.RegularExpressions;

namespace Kunai.Infrastructure
{
    internal static class DiagnosticRedaction
    {
        // Historical logs and exception messages may still contain signed URLs or raw credentials.
        private static readonly Regex Secrets = new(
            """\b(?:https?|ftp|socks5?)://\S+|\b(?:proxy-?authorization|authorization|requestauthorization|(?:set-)?cookie|requestcookie|proxypassword|password|token|access_token|api[_-]?key|sessionid|ua)["']?\s*[:=][^\r\n]*|\bBearer\s+\S+""",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

        internal static string Clean(string value) => Secrets.Replace(value, "[redacted]");

        private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        internal static string MaskProfile(string value) => Profile.Length == 0 ? value :
            value.Replace(Profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }
}
