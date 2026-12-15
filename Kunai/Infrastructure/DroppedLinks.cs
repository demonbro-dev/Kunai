using System.Text.RegularExpressions;

namespace Kunai.Infrastructure
{
    /// <summary>
    /// Turns whatever text was dropped on the window into the list of download URLs. A link
    /// dragged out of a browser arrives as plain text and may carry its title or surrounding
    /// words, so absolute http(s) URLs are lifted out of the text wherever they appear.
    /// </summary>
    internal static class DroppedLinks
    {
        private static readonly Regex UrlPattern = new(
            @"https?://[^\s""'<>]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static IReadOnlyList<string> Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return [];
            }

            var result = new List<string>();

            foreach (Match match in UrlPattern.Matches(text))
            {
                // Trailing punctuation belongs to the sentence, not to the URL.
                var candidate = match.Value.TrimEnd('.', ',', ';', ')', ']', '}');

                if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    result.Add(candidate);
                }
            }

            return result;
        }
    }
}
