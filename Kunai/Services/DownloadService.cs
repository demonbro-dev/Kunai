using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Kunai.Infrastructure;
using Kunai.Localization;
using Kunai.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace Kunai.Services
{
    /// <summary>
    /// Segment-based download engine.
    ///
    /// A mission is probed with a one-byte range request first. If the server answers 206 the
    /// file is split into ranges and fetched in parallel, and a drop can resume from the stored
    /// per-segment offsets. If the server ignores the range header the transfer runs as a single
    /// stream that always restarts from zero - that difference is what the green/amber progress
    /// bar reports to the user.
    /// </summary>
    public sealed class DownloadService : IDownloadService
    {
        private const int BufferSize = 81920;

        /// <summary>UI progress updates are coalesced; a fast transfer must not flood the dispatcher.</summary>
        private const int ProgressIntervalMs = 200;

        /// <summary>Smallest worthwhile segment; below this the split costs more than it saves.</summary>
        private const long MinimumSegmentBytes = 256 * 1024;

        private readonly ILogger<DownloadService> _logger;
        private readonly ISettingsService _settings;
        private readonly IMissionStore _store;
        private readonly INotificationService _notifications;
        private readonly RateLimiter _rateLimiter = new();
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, ProgressPump> _pumps = new(StringComparer.Ordinal);

        public DownloadService(
            ILogger<DownloadService> logger,
            ISettingsService settings,
            IMissionStore store,
            INotificationService notifications)
        {
            _logger = logger;
            _settings = settings;
            _store = store;
            _notifications = notifications;

            LoadPersistedMissions();

            ActiveMissions.CollectionChanged += OnActiveMissionsChanged;
            CompletedMissions.CollectionChanged += OnCompletedMissionsChanged;

            _rateLimiter.UpdateLimit(settings.Current.SpeedLimitBytesPerSecond);
            settings.Changed += (_, updated) => _rateLimiter.UpdateLimit(updated.SpeedLimitBytesPerSecond);

            _logger.LogInformation(
                "DownloadService ready ({Active} active, {Completed} completed; threads: {Threads}, proxy: {ProxyMode}, limit: {Limit} B/s).",
                ActiveMissions.Count,
                CompletedMissions.Count,
                settings.Current.ThreadCount,
                settings.Current.ProxyMode,
                settings.Current.SpeedLimitBytesPerSecond);
        }

        public ObservableCollection<DownloadMission> ActiveMissions { get; } = [];

        public ObservableCollection<DownloadMission> CompletedMissions { get; } = [];

        public event EventHandler<DownloadMission>? MissionUpdated;

        public async Task<IReadOnlyList<DownloadMission>> CreateMissionsAsync(
            IEnumerable<string> sourceUris,
            CancellationToken cancellationToken = default)
        {
            var created = new List<DownloadMission>();
            var downloadsFolder = ResolveDownloadsFolder();

            foreach (var raw in sourceUris)
            {
                var text = raw.Trim();
                if (text.Length == 0)
                {
                    continue;
                }

                if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
                    || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    _logger.LogWarning("Skipping '{Input}': not an http(s) URL.", text);
                    continue;
                }

                if (ActiveMissions.Any(m => string.Equals(m.SourceUri, text, StringComparison.OrdinalIgnoreCase)))
                {
                    _logger.LogInformation("Skipping '{Input}': already queued.", text);
                    continue;
                }

                var target = MakeUniquePath(downloadsFolder, ResolveFileName(uri));

                var mission = new DownloadMission
                {
                    Id = Guid.NewGuid().ToString("N"),
                    FileName = Path.GetFileName(target),
                    SourceUri = text,
                    TargetPath = target,
                    State = MissionState.Queued,
                    SegmentCount = Math.Clamp(_settings.Current.ThreadCount, 1, 32),
                };

                ActiveMissions.Add(mission);
                created.Add(mission);

                StartMission(mission);
            }

            _logger.LogInformation("Queued {Count} of {Requested} requested missions.", created.Count, sourceUris.Count());

            await Task.CompletedTask.ConfigureAwait(false);
            return created;
        }

        public async Task RemoveMissionAsync(
            DownloadMission mission,
            bool deleteLocalFile,
            CancellationToken cancellationToken = default)
        {
            // Take the mission out of the lists before cancelling: cancelling flips the state to
            // Paused, and a task on its way out should not flash "paused" in the list. Doing this
            // first also keeps every collection change on the UI thread, which the awaits below
            // would otherwise leave.
            UiInvoke(() =>
            {
                if (ActiveMissions.Contains(mission))
                {
                    ActiveMissions.Remove(mission);
                }
                else if (CompletedMissions.Contains(mission))
                {
                    CompletedMissions.Remove(mission);
                }
            });

            if (_running.TryRemove(mission.Id, out var cts))
            {
                TryCancel(cts);
            }

            _pumps.TryRemove(mission.Id, out _);

            if (deleteLocalFile)
            {
                // Cancelling a mission does not release its file handle synchronously, so a delete
                // issued immediately afterwards hits a sharing violation. Retry briefly instead of
                // silently leaving the file behind.
                await DeleteWithRetryAsync(mission.TargetPath);

                // The in-progress file lives beside the temp directory until it is renamed.
                await DeleteWithRetryAsync(ResolvePartPath(mission));
            }

            DeleteSegmentParts(mission.Id);

            _logger.LogInformation(
                "Removed mission {FileName} (delete file: {DeleteFile}).",
                mission.FileName,
                deleteLocalFile);
        }

        public Task PauseMissionAsync(DownloadMission mission, CancellationToken cancellationToken = default)
        {
            if (_running.TryGetValue(mission.Id, out var cts))
            {
                TryCancel(cts);
                _logger.LogInformation("Pausing {FileName}.", mission.FileName);
            }

            return Task.CompletedTask;
        }

        public Task ResumeMissionAsync(DownloadMission mission, CancellationToken cancellationToken = default)
        {
            if (mission.State is MissionState.Downloading or MissionState.Completed)
            {
                return Task.CompletedTask;
            }

            _logger.LogInformation("Resuming {FileName}.", mission.FileName);
            StartMission(mission);
            return Task.CompletedTask;
        }

        public Task OpenCompletedFileAsync(DownloadMission mission, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(mission.TargetPath) || !File.Exists(mission.TargetPath))
            {
                _logger.LogWarning("Cannot open {FileName}: file is missing.", mission.FileName);
                return Task.CompletedTask;
            }

            Process.Start(new ProcessStartInfo(mission.TargetPath) { UseShellExecute = true });
            return Task.CompletedTask;
        }

        public Task RevealCompletedFileAsync(DownloadMission mission, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(mission.TargetPath) || !File.Exists(mission.TargetPath))
            {
                _logger.LogWarning("Cannot reveal {FileName}: file is missing.", mission.FileName);
                return Task.CompletedTask;
            }

            Process.Start("explorer.exe", $"/select,\"{mission.TargetPath}\"");
            return Task.CompletedTask;
        }

        /// <summary>
        /// Stops a mission because the application is closing. A resumable transfer is paused so it
        /// can continue next launch; one that cannot resume is marked failed, because a
        /// half-written file it cannot continue is not a pause. State is written here rather than
        /// left to the transfer loop's cancellation handler, so the caller can persist it
        /// immediately.
        /// </summary>
        public Task StopForShutdownAsync(DownloadMission mission)
        {
            if (mission.SupportsResume)
            {
                if (_running.TryRemove(mission.Id, out var pauseCts))
                {
                    TryCancel(pauseCts);
                }

                UiInvoke(() =>
                {
                    mission.BytesPerSecond = 0;
                    mission.State = MissionState.Paused;
                    RaiseMissionUpdated(mission);
                });

                _logger.LogInformation("Paused {FileName} for shutdown.", mission.FileName);
            }
            else
            {
                mission.CancelAsFailure = true;

                if (_running.TryRemove(mission.Id, out var stopCts))
                {
                    TryCancel(stopCts);
                }

                UiInvoke(() =>
                {
                    mission.BytesPerSecond = 0;
                    mission.State = MissionState.Failed;
                    mission.FailureReason = Loc.Get("Status_ClosedWhileDownloading");
                    RaiseMissionUpdated(mission);
                });

                _logger.LogInformation(
                    "Marked {FileName} as failed for shutdown (cannot resume).",
                    mission.FileName);
            }

            _pumps.TryRemove(mission.Id, out _);
            return Task.CompletedTask;
        }

        public Task CheckpointAsync(CancellationToken cancellationToken = default) =>
            _store.SaveActiveAsync(ActiveMissions, force: false, cancellationToken);

        /// <summary>
        /// Shows or removes the developer demo rows. They are added to the same collections the
        /// pages bind to, so they render exactly like real missions; each carries
        /// <see cref="DownloadMission.IsDemo"/>, which every command checks and the store skips.
        /// </summary>
        public void SetDemoTasks(bool enabled)
        {
            UiInvoke(() =>
            {
                var existing = ActiveMissions
                    .Concat(CompletedMissions)
                    .Where(m => m.IsDemo)
                    .ToList();

                if (!enabled)
                {
                    foreach (var demo in existing)
                    {
                        ActiveMissions.Remove(demo);
                        CompletedMissions.Remove(demo);
                    }

                    _logger.LogInformation("Demo tasks removed ({Count} rows).", existing.Count);
                    return;
                }

                if (existing.Count > 0)
                {
                    return;
                }

                var directory = ResolveDownloadsFolder();
                var active = DemoTasks.CreateActive(directory);
                var completed = DemoTasks.CreateCompleted(directory);

                foreach (var demo in active)
                {
                    ActiveMissions.Add(demo);
                }

                foreach (var demo in completed)
                {
                    CompletedMissions.Insert(0, demo);
                }

                _logger.LogInformation(
                    "Demo tasks shown ({Active} active, {Completed} completed rows).",
                    active.Count,
                    completed.Count);
            });
        }

        // ---------------------------------------------------------------- transfer

        private void StartMission(DownloadMission mission)
        {
            var cts = new CancellationTokenSource();
            var pump = new ProgressPump();

            if (!_running.TryAdd(mission.Id, cts))
            {
                cts.Dispose();
                return;
            }

            _pumps[mission.Id] = pump;
            _ = RunMissionAsync(mission, cts, pump);
        }

        private async Task RunMissionAsync(DownloadMission mission, CancellationTokenSource cts, ProgressPump pump)
        {
            var token = cts.Token;

            try
            {
                UiInvoke(() =>
                {
                    mission.State = MissionState.Downloading;
                    mission.FailureReason = string.Empty;
                    mission.BytesPerSecond = 0;
                });

                // Lets the notification service know a mission entered the batch.
                _notifications.OnMissionStarted(mission);

                using var client = CreateClient();

                var plan = await ProbeAsync(client, mission, token).ConfigureAwait(false);

                // Segment count can change when resuming against a different file size.
                if (mission.SegmentOffsets.Length != plan.Segments)
                {
                    mission.SegmentOffsets = new long[plan.Segments];
                }

                if (!plan.SupportsRange)
                {
                    // No resume possible: always start clean rather than write into a stale part.
                    mission.SegmentOffsets = new long[1];
                    TryDeleteFile(plan.PartPath);
                }

                var resumed = SumOffsets(mission.SegmentOffsets);

                UiInvoke(() =>
                {
                    mission.SupportsResume = plan.SupportsRange;
                    mission.TotalBytes = plan.TotalBytes;
                    mission.SegmentCount = plan.Segments;
                    mission.ReceivedBytes = resumed;
                    RaiseMissionUpdated(mission);
                });

                _logger.LogInformation(
                    "Starting {FileName}: {Total} bytes, {Segments} segment(s), resume: {Resume}.",
                    mission.FileName,
                    plan.TotalBytes,
                    plan.Segments,
                    plan.SupportsRange);

                await TransferAsync(client, mission, plan, pump, token).ConfigureAwait(false);
                await CommitAsync(mission, plan, token).ConfigureAwait(false);

                UiInvoke(() =>
                {
                    mission.ReceivedBytes = mission.TotalBytes;
                    mission.BytesPerSecond = 0;
                    mission.State = MissionState.Completed;
                    mission.CompletedAt = DateTimeOffset.Now;
                    mission.SegmentOffsets = [];

                    ActiveMissions.Remove(mission);
                    CompletedMissions.Insert(0, mission);
                    RaiseMissionUpdated(mission);
                });

                _logger.LogInformation("Completed {FileName} -> {Path}.", mission.FileName, mission.TargetPath);

                // Announced after the file is committed, and only if the user wants toasts.
                _notifications.OnMissionFinished(mission, MissionOutcome.Succeeded);
            }
            catch (OperationCanceledException)
            {
                // A mission that cannot resume has nothing to pause: a half-written file it can
                // never continue is reported as a failure instead.
                var asFailure = mission.CancelAsFailure;

                UiInvoke(() =>
                {
                    mission.BytesPerSecond = 0;
                    mission.State = asFailure ? MissionState.Failed : MissionState.Paused;

                    if (asFailure)
                    {
                        mission.FailureReason = Loc.Get("Status_ClosedWhileDownloading");
                    }

                    RaiseMissionUpdated(mission);
                });

                _logger.LogInformation(
                    asFailure
                        ? "Stopped {FileName} as failed at {Received}/{Total} bytes (cannot resume)."
                        : "Paused {FileName} at {Received}/{Total} bytes.",
                    mission.FileName,
                    mission.ReceivedBytes,
                    mission.TotalBytes);

                // A paused mission leaves the batch without a result to report.
                _notifications.OnMissionFinished(
                    mission,
                    asFailure ? MissionOutcome.Failed : MissionOutcome.Cancelled);
            }
            catch (Exception ex)
            {
                UiInvoke(() =>
                {
                    mission.BytesPerSecond = 0;
                    mission.State = MissionState.Failed;
                    mission.FailureReason = ex.Message;
                    RaiseMissionUpdated(mission);
                });

                _logger.LogError(ex, "Mission failed: {FileName} ({Uri}).", mission.FileName, mission.SourceUri);
                _notifications.OnMissionFinished(mission, MissionOutcome.Failed);
            }
            finally
            {
                _running.TryRemove(mission.Id, out _);
                _pumps.TryRemove(mission.Id, out _);
                cts.Dispose();

                // Snapshot on the UI thread: this runs on a worker, and enumerating the live
                // ObservableCollection from here would race with user edits on the UI thread and
                // throw InvalidOperationException out of the finally block.
                UiInvoke(() => _ = _store.SaveActiveAsync(ActiveMissions.ToArray(), force: true));
            }
        }

        /// <summary>
        /// One-byte range request: yields the total size and whether the server honours ranges.
        /// </summary>
        private async Task<TransferPlan> ProbeAsync(
            HttpClient client,
            DownloadMission mission,
            CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, mission.SourceUri);
            request.Headers.Range = new RangeHeaderValue(0, 0);

            using var response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);

            long total;
            bool supportsRange;

            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                supportsRange = true;
                total = response.Content.Headers.ContentRange?.Length
                        ?? response.Content.Headers.ContentLength
                        ?? 0;
            }
            else
            {
                response.EnsureSuccessStatusCode();
                supportsRange = false;
                total = response.Content.Headers.ContentLength ?? 0;
            }

            var threads = Math.Clamp(_settings.Current.ThreadCount, 1, 32);
            var segments = supportsRange && total > 0
                ? (int)Math.Clamp(total / MinimumSegmentBytes, 1, threads)
                : 1;

            // Optional: keep the origin's timestamp instead of the download time.
            var lastModified = _settings.Current.UseServerLastModified
                ? response.Content.Headers.LastModified
                : null;

            var segmentStart = new long[segments];
            var segmentEnd = new long[segments];

            for (var i = 0; i < segments; i++)
            {
                segmentStart[i] = total > 0 ? total * i / segments : 0;
                segmentEnd[i] = total > 0 ? (total * (i + 1) / segments) - 1 : long.MaxValue;
            }

            return new TransferPlan(
                total,
                supportsRange,
                segments,
                ResolvePartPath(mission),
                segmentStart,
                segmentEnd,
                lastModified);
        }

        private async Task TransferAsync(
            HttpClient client,
            DownloadMission mission,
            TransferPlan plan,
            ProgressPump pump,
            CancellationToken token)
        {
            var offsets = mission.SegmentOffsets;

            // One handle shared by every segment: RandomAccess takes an explicit offset per call,
            // so concurrent writes to disjoint ranges need no locking.
            using var handle = File.OpenHandle(
                plan.PartPath,
                FileMode.OpenOrCreate,
                FileAccess.Write,
                FileShare.None,
                FileOptions.Asynchronous);

            if (plan.TotalBytes > 0)
            {
                // Pre-allocate so segments never race to grow the file.
                RandomAccess.SetLength(handle, plan.TotalBytes);
            }

            var tasks = new Task[plan.Segments];

            for (var i = 0; i < plan.Segments; i++)
            {
                var index = i;
                tasks[i] = Task.Run(
                    () => DownloadSegmentAsync(client, mission, plan, index, offsets, handle, pump, token),
                    token);
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        private async Task DownloadSegmentAsync(
            HttpClient client,
            DownloadMission mission,
            TransferPlan plan,
            int index,
            long[] offsets,
            SafeFileHandle handle,
            ProgressPump pump,
            CancellationToken token)
        {
            var position = plan.SegmentStart[index] + Interlocked.Read(ref offsets[index]);
            var to = plan.SegmentEnd[index];

            if (position > to)
            {
                return;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, mission.SourceUri);
            if (plan.SupportsRange)
            {
                request.Headers.Range = new RangeHeaderValue(position, to);
            }

            using var response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);

            response.EnsureSuccessStatusCode();

            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);

            var buffer = new byte[BufferSize];
            int read;

            while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                // Write straight into this segment's slice of the target file.
                await RandomAccess
                    .WriteAsync(handle, buffer.AsMemory(0, read), position, token)
                    .ConfigureAwait(false);

                position += read;
                Interlocked.Add(ref offsets[index], read);
                pump.Publish(mission, offsets);
                await _rateLimiter.ThrottleAsync(read, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Finishes a mission. The part file already holds every byte at its final offset, so
        /// completion is a rename rather than a copy; on the same volume that is metadata-only.
        /// </summary>
        private Task CommitAsync(DownloadMission mission, TransferPlan plan, CancellationToken token)
        {
            var directory = Path.GetDirectoryName(mission.TargetPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.Move(plan.PartPath, mission.TargetPath, overwrite: true);

            if (plan.LastModified is { } modified)
            {
                // Cosmetic, so a failure must not fail the mission.
                try
                {
                    File.SetLastWriteTimeUtc(mission.TargetPath, modified.UtcDateTime);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
                {
                    _logger.LogDebug(ex, "Could not stamp {Path} with the server timestamp.", mission.TargetPath);
                }
            }

            return Task.CompletedTask;
        }

        private HttpClient CreateClient()
        {
            var settings = _settings.Current;

            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                ConnectTimeout = TimeSpan.FromSeconds(30),
                AllowAutoRedirect = true,
            };

            switch (settings.ProxyMode)
            {
                case ProxyMode.None:
                    handler.UseProxy = false;
                    break;

                case ProxyMode.Custom when Uri.TryCreate(settings.ProxyAddress, UriKind.Absolute, out var proxyUri):
                    handler.UseProxy = true;
                    handler.Proxy = new WebProxy(proxyUri);
                    break;

                case ProxyMode.System:
                default:
                    handler.UseProxy = true;
                    handler.Proxy = null;
                    break;
            }

            var client = new HttpClient(handler)
            {
                // Large downloads must not be cut off by a blanket timeout.
                Timeout = Timeout.InfiniteTimeSpan,
            };

            var agent = string.IsNullOrWhiteSpace(settings.UserAgent)
                ? AppSettings.DefaultUserAgent
                : settings.UserAgent;

            try
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", agent);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Rejected custom User-Agent; falling back to the default.");
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", AppSettings.DefaultUserAgent);
            }

            // A forced Host lets a mission reach a server that only answers to a specific name (an
            // IP-only mirror, a CDN origin). Only the header is replaced: the connection still goes
            // to the URL's own host, so SNI and certificate validation are unchanged.
            var hostOverride = settings.HostHeaderOverride?.Trim() ?? string.Empty;
            if (hostOverride.Length > 0)
            {
                try
                {
                    client.DefaultRequestHeaders.Host = hostOverride;
                    _logger.LogInformation("Host header forced to {Host}.", hostOverride);
                }
                catch (FormatException)
                {
                    _logger.LogWarning(
                        "Ignoring the invalid Host header override {Host}; requests use the URL's own host.",
                        hostOverride);
                }
            }

            return client;
        }

        // ---------------------------------------------------------------- helpers

        private void LoadPersistedMissions()
        {
            foreach (var mission in _store.LoadActive())
            {
                if (mission.State == MissionState.Downloading)
                {
                    mission.State = MissionState.Paused;
                    _logger.LogInformation(
                        "Demoted \"{FileName}\" from Downloading to Paused during load.",
                        mission.FileName);
                }

                ActiveMissions.Add(mission);
            }

            foreach (var mission in _store.LoadCompleted())
            {
                if (!string.IsNullOrEmpty(mission.TargetPath) && !File.Exists(mission.TargetPath))
                {
                    mission.IsFileMissing = true;
                    _logger.LogWarning(
                        "Completed mission \"{FileName}\" points at a missing file: {Path}.",
                        mission.FileName,
                        mission.TargetPath);
                }

                CompletedMissions.Add(mission);
            }
        }

        private string ResolveTempDirectory()
        {
            var configured = _settings.Current.TempPath;

            if (!string.IsNullOrWhiteSpace(configured))
            {
                try
                {
                    Directory.CreateDirectory(configured);
                    return configured;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    _logger.LogWarning(ex, "Temp path {Path} is unusable; using the app data folder.", configured);
                }
            }

            var fallback = Path.Combine(AppPaths.DataDirectory, "Temp");
            Directory.CreateDirectory(fallback);
            return fallback;
        }

        /// <summary>
        /// Where a mission's bytes live while it is still downloading. The file keeps every byte
        /// at its final offset, so finishing is a rename; the single ".part" file also makes
        /// cleanup on delete unambiguous.
        /// </summary>
        private string ResolvePartPath(DownloadMission mission)
        {
            var directory = ResolveTempDirectory();
            return Path.Combine(directory, $"{mission.Id}.part");
        }

        private string ResolveDownloadsFolder()
        {
            var configured = _settings.Current.DownloadPath;

            if (!string.IsNullOrWhiteSpace(configured))
            {
                try
                {
                    var expanded = Environment.ExpandEnvironmentVariables(configured);
                    Directory.CreateDirectory(expanded);
                    return expanded;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                    or ArgumentException or NotSupportedException)
                {
                    _logger.LogWarning(
                        ex,
                        "Download path {Path} is unusable; falling back to the system folder.",
                        configured);
                }
            }

            var fallback = AppPaths.DownloadsFolder;
            Directory.CreateDirectory(fallback);
            return fallback;
        }

        private static string ResolveFileName(Uri uri)
        {
            var name = Path.GetFileName(uri.LocalPath);
            if (string.IsNullOrWhiteSpace(name))
            {
                name = $"download-{Guid.NewGuid():N}"[..16];
            }

            foreach (var invalid in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(invalid, '_');
            }

            return name;
        }

        private static string MakeUniquePath(string folder, string fileName)
        {
            var path = Path.Combine(folder, fileName);
            if (!File.Exists(path))
            {
                return path;
            }

            var stem = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);

            for (var i = 1; i < 1000; i++)
            {
                var candidate = Path.Combine(folder, $"{stem} ({i}){extension}");
                if (!File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return Path.Combine(folder, $"{stem}-{Guid.NewGuid():N}{extension}");
        }

        private void DeleteSegmentParts(string missionId)
        {
            try
            {
                var directory = ResolveTempDirectory();
                foreach (var file in Directory.EnumerateFiles(directory, $"{missionId}.*.part"))
                {
                    TryDeleteFile(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Could not clear part files for mission {Id}.", missionId);
            }
        }

        private static long SumOffsets(long[] offsets)
        {
            long total = 0;

            // Indexed loop: a foreach iteration variable cannot be passed by ref to Interlocked.
            for (var i = 0; i < offsets.Length; i++)
            {
                total += Interlocked.Read(ref offsets[i]);
            }

            return total;
        }

        private static void TryCancel(CancellationTokenSource cts)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already finished.
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort.
            }
        }

        /// <summary>
        /// Deletes a file, retrying while another handle is still closing. Deleting right after a
        /// cancellation commonly loses a race with the transfer loop releasing its file handle;
        /// a handful of short retries makes the delete reliable without blocking the UI thread.
        /// </summary>
        private async Task DeleteWithRetryAsync(string path, int attempts = 10)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            for (var attempt = 0; attempt < attempts; attempt++)
            {
                try
                {
                    if (!File.Exists(path))
                    {
                        return;
                    }

                    File.Delete(path);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == attempts - 1)
                    {
                        _logger.LogWarning(ex, "Could not delete {Path} after {Attempts} attempts.", path, attempts);
                        return;
                    }

                    await Task.Delay(50).ConfigureAwait(false);
                }
            }
        }

        /// <summary>Marshals one action onto the UI thread, where bound properties must change.</summary>
        private static void UiInvoke(Action action)
        {
            var dispatcher = App.DispatcherQueue;

            if (dispatcher is null || dispatcher.HasThreadAccess)
            {
                action();
                return;
            }

            dispatcher.TryEnqueue(() => action());
        }

        private void OnActiveMissionsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
            _store.SaveActiveAsync(ActiveMissions, force: true);

        private void OnCompletedMissionsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
            _store.SaveCompletedAsync(CompletedMissions);

        private void RaiseMissionUpdated(DownloadMission mission) => MissionUpdated?.Invoke(this, mission);

        private sealed record TransferPlan(
            long TotalBytes,
            bool SupportsRange,
            int Segments,
            string PartPath,
            long[] SegmentStart,
            long[] SegmentEnd,
            DateTimeOffset? LastModified);

        /// <summary>
        /// Per-mission progress coalescer: turns the byte counters the segment tasks bump into
        /// throttled, UI-thread property updates with a speed estimate.
        /// </summary>
        private sealed class ProgressPump
        {
            private long _lastTimestamp;
            private long _lastBytes;

            public void Publish(DownloadMission mission, long[] offsets)
            {
                var now = Stopwatch.GetTimestamp();
                var last = Interlocked.Read(ref _lastTimestamp);

                if (last != 0 && now - last < Stopwatch.Frequency * ProgressIntervalMs / 1000)
                {
                    return;
                }

                if (Interlocked.CompareExchange(ref _lastTimestamp, now, last) != last)
                {
                    return;
                }

                var received = SumOffsets(offsets);
                var previous = Interlocked.Exchange(ref _lastBytes, received);
                var elapsed = last == 0 ? 0 : (now - last) / (double)Stopwatch.Frequency;
                var speed = elapsed > 0.05 ? Math.Max(0, (received - previous) / elapsed) : 0;

                UiInvoke(() =>
                {
                    mission.ReceivedBytes = received;
                    mission.BytesPerSecond = speed;
                });
            }
        }
    }
}
