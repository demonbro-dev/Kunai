namespace Kunai.Services
{
    /// <summary>
    /// Serialization shape of one mission.
    ///
    /// Deliberately separate from <see cref="Models.DownloadMission"/>, which uses
    /// <c>required init</c> members: a missing key there throws and would fail the whole file.
    /// Here every field is optional, so a single damaged record can be dropped while the rest
    /// of the list survives, and adding a model field later does not break existing files.
    /// </summary>
    internal sealed class MissionRecord
    {
        public string? Id { get; set; }

        public string? FileName { get; set; }

        public string? SourceUri { get; set; }

        public bool KeepFileName { get; set; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? ProtectedHeaders { get; set; }

        public bool FromBrowser { get; set; }

        public string Manifest { get; set; } = string.Empty;

        public string[] Mirrors { get; set; } = [];

        public string? ActiveMirror { get; set; }

        public bool RulesPending { get; set; }

        public long SpeedLimitBytesPerSecond { get; set; }

        public DateTimeOffset? StartAt { get; set; }

        public DateTimeOffset? PauseAt { get; set; }

        public string ExpectedSha256 { get; set; } = string.Empty;

        public string? CategoryRoot { get; set; }

        public string? TargetPath { get; set; }

        /// <summary>Stored as text so an unknown or renamed state degrades to "Paused".</summary>
        public string? State { get; set; }

        public string? Priority { get; set; }

        public long TotalBytes { get; set; }

        public long ReceivedBytes { get; set; }

        public int SegmentCount { get; set; }

        /// <summary>Server accepted byte ranges, so the transfer can resume.</summary>
        public bool SupportsResume { get; set; }

        /// <summary>Size of one transfer chunk; 0 when the transfer is not chunked.</summary>
        public long ChunkSize { get; set; }

        /// <summary>
        /// One entry per chunk, in file order. A record written by an older build has neither
        /// this nor <see cref="ChunkSize"/>, which the store treats as "no progress yet".
        /// </summary>
        public bool[]? ChunkDone { get; set; }

        /// <summary>ETag or Last-Modified the checkpoint belongs to; empty for older records.</summary>
        public string? Validator { get; set; }

        public DateTimeOffset? CompletedAt { get; set; }

        /// <summary>SHA-256 of the finished file, computed after it was committed.</summary>
        public string? Sha256 { get; set; }
    }
}
