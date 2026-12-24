namespace Kunai.Models
{
    /// <summary>Destination choices for one submission. An empty override leaves naming to the server.</summary>
    public sealed record DownloadOptions(string Folder, string? FileName, bool Categorize, bool AllowDuplicates = false)
    {
        public bool SkipRules { get; init; }

        public string Manifest { get; set; } = string.Empty;

        public string[] Mirrors { get; set; } = [];

        public long SpeedLimitBytesPerSecond { get; init; }

        public DateTimeOffset? StartAt { get; init; }

        public DateTimeOffset? PauseAt { get; init; }

        public string ExpectedSha256 { get; init; } = string.Empty;

        internal string? ProtectedHeaders { get; init; }

        internal string? BrowserCookie { get; init; }

        public bool FromBrowser { get; init; }

        public string FolderFor(string fileName)
        {
            var category = Categorize ? CategoryFor(fileName) : null;
            return category is null ? Folder : Path.Combine(Folder, category);
        }

        // Folder names stay stable across language changes. Unknown types stay in the chosen folder.
        internal static string? CategoryFor(string fileName) =>
            Path.GetExtension(fileName).ToLowerInvariant() switch
            {
                ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".bz2" or ".xz" or ".zst" or ".tgz" => "Archives",
                ".exe" or ".msi" or ".msix" or ".msixbundle" or ".appx" or ".appxbundle" or ".apk" => "Programs",
                ".mp4" or ".mkv" or ".mov" or ".avi" or ".wmv" or ".webm" or ".flv" or ".m4v" => "Videos",
                ".mp3" or ".flac" or ".wav" or ".aac" or ".m4a" or ".ogg" or ".opus" or ".wma" => "Music",
                ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".svg" or ".bmp" or ".tiff" or ".avif" or ".heic" => "Pictures",
                ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" or ".csv" or ".epub" or ".md" => "Documents",
                _ => null,
            };

        internal static bool IsValidFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 180 || name.EndsWith('.') || name.EndsWith(' ')
                || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return false;
            }

            // Windows reserves device names even with an extension, including superscript port numbers.
            var stem = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
            return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")
                && !(stem.Length == 4 && stem[..3] is "COM" or "LPT" && "123456789¹²³".Contains(stem[3]));
        }

        public static bool SameSource(string left, string right) => SourceKey(left) == SourceKey(right);

        internal static string SourceKey(string link)
        {
            // Host names are case-insensitive. Paths and signed queries are case-sensitive, and
            // fragments never reach the HTTP server.
            if (!Uri.TryCreate(link, UriKind.Absolute, out var uri))
            {
                return link;
            }

            var absolute = uri.AbsoluteUri;
            int fragment = absolute.IndexOf('#');
            return fragment < 0 ? absolute : absolute[..fragment];
        }
    }
}
