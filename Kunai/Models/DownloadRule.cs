namespace Kunai.Models
{
    public sealed class DownloadRule
    {
        public string Host { get; set; } = string.Empty;
        public string Extensions { get; set; } = string.Empty;
        public long MinimumMiB { get; set; }
        public long MaximumMiB { get; set; }
        public string Folder { get; set; } = string.Empty;
        public long LimitKiB { get; set; }
        public string Preset { get; set; } = string.Empty;

        [System.Text.Json.Serialization.JsonIgnore]
        public string DomainLabel => Host.Length == 0 ? Localization.Loc.Get("Rule_AllHosts") : Host;

        [System.Text.Json.Serialization.JsonIgnore]
        public string SizeRange
        {
            get
            {
                if (MinimumMiB == 0 && MaximumMiB == 0)
                {
                    return string.Empty;
                }

                var maximum = MaximumMiB == 0 ? "∞" : MaximumMiB.ToString();
                return $"{MinimumMiB}–{maximum} MiB";
            }
        }

        [System.Text.Json.Serialization.JsonIgnore]
        public string LimitText => LimitKiB > 0 ? $"{LimitKiB:N0} KiB/s" : string.Empty;

        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasExtensions => Extensions.Length > 0;

        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasFolder => Folder.Length > 0;

        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasPreset => Preset.Length > 0;

        internal bool MatchesName(Uri uri, string name)
        {
            if (Host.Length > 0 && !string.Equals(uri.IdnHost, Host, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (Extensions.Length > 0 && !Extensions.Split([',', ' ', ';', '，'], StringSplitOptions.RemoveEmptyEntries)
                .Any(e => Path.GetExtension(name).Equals("." + e.TrimStart('.'), StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            return true;
        }

        internal bool Matches(Uri uri, string name, long bytes)
        {
            if (!MatchesName(uri, name))
            {
                return false;
            }

            if (MinimumMiB == 0 && MaximumMiB == 0)
            {
                return true;
            }

            return bytes > 0 && bytes >= MinimumMiB * 1048576m && (MaximumMiB == 0 || bytes <= MaximumMiB * 1048576m);
        }

        internal string? Headers(AppSettings settings, Uri uri)
        {
            // A manual-only preset requires a specific HTTPS host, never a wildcard or an arbitrary port.
            if (Preset.Length == 0 || Host.Length == 0 || !uri.IdnHost.Equals(Host, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var preset = settings.HeaderPresets.FirstOrDefault(p => p.Name == Preset);
            if (preset is null)
            {
                return null;
            }

            return (preset.Origin.Length == 0 ? uri.Scheme == "https" && uri.IsDefaultPort :
                HeaderPreset.Match(settings, uri) == preset) ? preset.ProtectedHeaders : null;
        }
    }
}
