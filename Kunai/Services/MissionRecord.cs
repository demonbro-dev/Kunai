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

        public string? TargetPath { get; set; }

        /// <summary>Stored as text so an unknown or renamed state degrades to "Paused".</summary>
        public string? State { get; set; }

        public long TotalBytes { get; set; }

        public long ReceivedBytes { get; set; }

        public int SegmentCount { get; set; }

        /// <summary>Server accepted byte ranges, so the transfer can resume.</summary>
        public bool SupportsResume { get; set; }

        /// <summary>Per-segment byte counts; the resume state of a partially finished file.</summary>
        public long[]? SegmentOffsets { get; set; }

        public DateTimeOffset? CompletedAt { get; set; }
    }
}
