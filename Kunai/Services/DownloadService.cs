using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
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
    public sealed partial class DownloadService : IDownloadService
    {
        private const int BufferSize = 81920;

        /// <summary>UI progress updates are coalesced; a fast transfer must not flood the dispatcher.</summary>
        private const int ProgressIntervalMs = 200;

        /// <summary>Smallest worthwhile segment; below this the split costs more than it saves.</summary>
        private const long MinimumSegmentBytes = 256 * 1024;

        /// <summary>
        /// How many chunks a file is cut into. Chunks, not connections, are the unit of work:
        /// whoever finishes first pulls the next one, so the tail never waits on one connection.
        /// </summary>
        private const int TargetChunkCount = 1024;

        private const long MinimumChunkBytes = 256 * 1024;

        private const long MaximumChunkBytes = 32 * 1024 * 1024;

        /// <summary>Attempts per request. Transient network errors are the norm, not the exception.</summary>
        private const int TransferAttempts = 4;

        /// <summary>The probe is retried too: a mission should not die on one reset connection.</summary>
        private const int ProbeAttempts = 3;

        private static readonly TimeSpan RetryBaseDelay = TimeSpan.FromMilliseconds(500);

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

            _rateLimiter.UpdateLimit(BandwidthWindow.Limit(settings.Current, false, DateTime.Now));
            settings.Changed += (_, updated) =>
            {
                _rateLimiter.UpdateLimit(BandwidthWindow.Limit(updated, _smartActive, DateTime.Now));
                UiInvoke(ScheduleQueuedMissions);
            };

            _logger.LogInformation(
                "DownloadService ready ({Active} active, {Completed} completed; threads: {Threads}, proxy: {ProxyMode}, limit: {Limit} B/s).",
                ActiveMissions.Count,
                CompletedMissions.Count,
                settings.Current.ThreadCount,
                settings.Current.ProxyMode,
                settings.Current.SpeedLimitBytesPerSecond);
        }

        public SpeedHistory TotalSpeed { get; } = new();

        public ObservableCollection<DownloadMission> ActiveMissions { get; } = [];

        public ObservableCollection<DownloadMission> CompletedMissions { get; } = [];

        public event EventHandler<DownloadMission>? MissionUpdated;

        public Task<IReadOnlyList<DownloadMission>> CreateMissionsAsync(
            IEnumerable<string> sourceUris,
            CancellationToken cancellationToken = default,
            bool fromBrowser = false) =>
            CreateMissionsAsync(sourceUris,
                new DownloadOptions(ResolveDownloadsFolder(), null, _settings.Current.CategorizeDownloads)
                {
                    FromBrowser = fromBrowser,
                },
                cancellationToken);

        public Task<IReadOnlyList<DownloadMission>> CreateBrowserMissionAsync(string url, string? cookie) =>
            CreateMissionsAsync([url], new DownloadOptions(ResolveDownloadsFolder(), null, _settings.Current.CategorizeDownloads)
            {
                FromBrowser = true,
                BrowserCookie = cookie,
            });

        public Task<IReadOnlyList<DownloadMission>> CreateMissionsAsync(
            IEnumerable<string> sourceUris,
            DownloadOptions options,
            CancellationToken cancellationToken = default)
        {
            if (!ValidOptions(options) || options.FileName is { } name && !DownloadOptions.IsValidFileName(name))
            {
                throw new ArgumentException("Invalid file name.", nameof(options));
            }

            var created = new List<DownloadMission>();
            var sources = ActiveMissions.Where(m => !m.IsDemo)
                .Select(m => DownloadOptions.SourceKey(m.SourceUri)).ToHashSet(StringComparer.Ordinal);
            var reserved = ActiveMissions.Select(m => m.TargetPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            reserved.UnionWith(_reservedEdits);
            foreach (var raw in sourceUris)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var text = raw.Trim();
                if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
                    || uri.Scheme is not ("http" or "https")
                    || (!options.AllowDuplicates && !sources.Add(DownloadOptions.SourceKey(text))))
                {
                    continue;
                }

                var fileName = options.FileName ?? ResolveFileName(uri);
                var folder = options.FolderFor(fileName);
                Directory.CreateDirectory(folder);
                var target = MakeUniquePath(folder, fileName, reserved.Contains);
                reserved.Add(target);
                created.Add(new DownloadMission
                {
                    Id = Guid.NewGuid().ToString("N"),
                    FileName = Path.GetFileName(target),
                    SourceUri = text,
                    Mirrors = options.Mirrors,
                    Manifest = options.Manifest,
                    RulesPending = !options.SkipRules && _settings.Current.DownloadRules.Count > 0,
                    TargetPath = target,
                    FromBrowser = options.FromBrowser,
                    BrowserCookie = options.BrowserCookie,
                    ProtectedHeaders = HeadersFor(options, uri),
                    ExpectedSha256 = options.ExpectedSha256,
                    SpeedLimitBytesPerSecond = options.SpeedLimitBytesPerSecond,
                    StartAt = options.StartAt,
                    PauseAt = options.PauseAt,
                    KeepFileName = options.FileName is not null,
                    CategoryRoot = options.Categorize ? options.Folder : null,
                    State = options.StartAt.HasValue ? MissionState.Scheduled : MissionState.Queued,
                    SegmentCount = Math.Clamp(_settings.Current.ThreadCount, 1, 32),
                });
            }

            // Resolve every destination first so a bad folder cannot leave half a batch queued.
            foreach (var mission in created)
            {
                ActiveMissions.Insert(MissionQueue.EndOfPriority(ActiveMissions, mission.Priority), mission);
                _notifications.OnMissionStarted(mission);
            }

            ScheduleQueuedMissions();
            _logger.LogInformation("Queued {Count} missions.", created.Count);
            return Task.FromResult<IReadOnlyList<DownloadMission>>(created);
        }

        public async Task RemoveMissionAsync(
            DownloadMission mission,
            bool deleteLocalFile,
            CancellationToken cancellationToken = default)
        {
            if (_editing.Contains(mission.Id))
            {
                return;
            }

            // Take the mission out of the lists before cancelling: cancelling flips the state to
            // Paused, and a task on its way out should not flash "paused" in the list. Doing this
            // first also keeps every collection change on the UI thread, which the awaits below
            // would otherwise leave.
            UiInvoke(() =>
            {
                mission.BrowserCookie = null;
                if (ActiveMissions.Contains(mission))
                {
                    ActiveMissions.Remove(mission);
                }
                else if (CompletedMissions.Contains(mission))
                {
                    CompletedMissions.Remove(mission);
                }
            });

            CancelNetworkWait(mission);
            if (_running.TryRemove(mission.Id, out var cts))
            {
                TryCancel(cts);
            }
            else if (mission.State is MissionState.Queued or MissionState.Scheduled)
            {
                // A queued mission never started, so the transfer loop will not report its end.
                // Count it as cancelled here or the batch would never be seen as finished.
                _notifications.OnMissionFinished(mission, MissionOutcome.Cancelled);
            }

            _pumps.TryRemove(mission.Id, out _);

            if (deleteLocalFile)
            {
                // An active mission only owns its part file. A new file at its reserved target
                // could have been created by another app since the duplicate check.
                if (mission.State == MissionState.Completed)
                {
                    await DeleteWithRetryAsync(mission.TargetPath);
                }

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
            CancelNetworkWait(mission);
            if (_running.TryGetValue(mission.Id, out var cts))
            {
                TryCancel(cts);
                _logger.LogInformation("Pausing {FileName}.", mission.FileName);
            }

            return Task.CompletedTask;
        }

        public Task ResumeMissionAsync(DownloadMission mission, CancellationToken cancellationToken = default)
        {
            if (mission.IsDemo || !ActiveMissions.Contains(mission) || !mission.CanResume || _editing.Contains(mission.Id))
            {
                return Task.CompletedTask;
            }

            mission.NetworkWaitCount = 0;
            _logger.LogInformation("Resuming {FileName}.", mission.FileName);

            if (mission.State is not (MissionState.Queued or MissionState.Scheduled))
            {
                // Paused or failed: the mission rejoins the batch now. A mission that is still
                // queued was counted when it was created.
                _notifications.OnMissionStarted(mission);
            }

            mission.StartAt = null;
            mission.State = MissionState.Queued;
            RaiseMissionUpdated(mission);
            ScheduleQueuedMissions();
            return Task.CompletedTask;
        }

        public void ReorderMissions(IReadOnlyList<DownloadMission> missions, MissionPriority priority,
            DownloadMission? anchor = null, bool after = false)
        {
            if (MissionQueue.Reorder(ActiveMissions, missions, priority, anchor, after))
            {
                _ = _store.SaveActiveAsync(ActiveMissions, force: true);
                _logger.LogInformation("Reordered {Count} mission(s) at {Priority} priority.",
                    missions.Count, anchor?.Priority ?? priority);
            }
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

        /// <summary>
        /// Starts as many queued missions as the concurrency setting allows. Runs on the UI
        /// thread (it reads <see cref="ActiveMissions"/>), and <see cref="_running"/> is updated
        /// synchronously by <see cref="StartMission"/>, so one pass cannot over-fill the slots.
        /// </summary>
        private void ScheduleQueuedMissions()
        {
            ApplySchedules(DateTimeOffset.Now);
            var limit = _settings.Current.MaxConcurrentDownloads;
            if (limit <= 0)
            {
                limit = int.MaxValue;
            }

            foreach (var mission in ActiveMissions.ToList())
            {
                if (_running.Count >= limit)
                {
                    break;
                }

                if (mission.IsDemo || mission.State != MissionState.Queued || _running.ContainsKey(mission.Id) || _editing.Contains(mission.Id))
                {
                    continue;
                }

                StartMission(mission);
            }
        }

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
                mission.Sha256 = string.Empty;
                mission.State = MissionState.Downloading;
                mission.RetryAt = null;
                mission.FailureReason = string.Empty;
                mission.BytesPerSecond = 0;
                RaiseMissionUpdated(mission);

                var plan = await FetchAsync(mission, pump, token);
                token.ThrowIfCancellationRequested();
                CheckDestination(mission, plan, committing: true);
                await CommitAsync(mission, plan, token).ConfigureAwait(false);

                UiInvoke(() =>
                {
                    mission.ReceivedBytes = mission.TotalBytes;
                    mission.BytesPerSecond = 0;
                    mission.PauseAt = null;
                    mission.ProtectedHeaders = null;
                    mission.Manifest = string.Empty;
                    mission.Mirrors = [];
                    mission.ActiveMirror = null;
                    mission.BrowserCookie = null;
                    mission.State = MissionState.Completed;
                    mission.CompletedAt = DateTimeOffset.Now;
                    mission.ChunkSize = 0;
                    mission.ChunkDone = [];

                    ActiveMissions.Remove(mission);
                    CompletedMissions.Insert(0, mission);
                    RaiseMissionUpdated(mission);
                });

                _logger.LogInformation("Completed {FileName} -> {Path}.", mission.FileName, mission.TargetPath);

                // Announced after the file is committed, and only if the user wants toasts.
                _notifications.OnMissionFinished(mission, MissionOutcome.Succeeded);

                if (mission.ExpectedSha256.Length == 0)
                {
                    await TryHashCompletedFileAsync(mission).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // A mission that cannot resume has nothing to pause: a half-written file it can
                // never continue is reported as a failure instead.
                var asFailure = mission.CancelAsFailure;

                UiInvoke(() =>
                {
                    mission.BytesPerSecond = 0;
                    if (mission.SupportsResume)
                    {
                        mission.ReceivedBytes = CompletedBytes(mission, mission.TotalBytes);
                    }

                    mission.State = asFailure ? MissionState.Failed
                        : mission.SupportsResume ? MissionState.Paused : MissionState.Ready;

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
            catch (Exception ex) when (ex is SpaceException || ex is IOException && (ex.HResult & 0xffff) is 39 or 112)
            {
                UiInvoke(() =>
                {
                    mission.BytesPerSecond = 0;
                    mission.ReceivedBytes = CompletedBytes(mission, mission.TotalBytes);
                    mission.State = MissionState.InsufficientSpace;
                    mission.FailureReason = Loc.Get("Mission_SpaceHint");
                    RaiseMissionUpdated(mission);
                });
                _logger.LogWarning("Paused {FileName}: insufficient storage.", mission.FileName);
                _notifications.OnMissionFinished(mission, MissionOutcome.Cancelled);
            }
            catch (Exception ex) when (mission.SupportsResume && IsNetworkInterruption(ex) && !token.IsCancellationRequested)
            {
                UiInvoke(() => _ = WaitForNetworkAsync(mission));
            }
            catch (Exception ex)
            {
                UiInvoke(() =>
                {
                    mission.BytesPerSecond = 0;
                    if (mission.SupportsResume)
                    {
                        mission.ReceivedBytes = CompletedBytes(mission, mission.TotalBytes);
                    }

                    mission.State = MissionState.Failed;
                    if (ex is ChecksumMismatchException { PreserveCheckpoint: false })
                    {
                        // A retry must fetch fresh bytes, even when all ranges were marked done.
                        mission.ChunkDone = [];
                        mission.ReceivedBytes = 0;
                    }

                    mission.FailureReason = ex switch
                    {
                        HttpRequestException
                        {
                            StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                            or HttpStatusCode.Gone or HttpStatusCode.NotFound
                        } => Loc.Get("Fix_Link"),
                        BusyException => Loc.Get("Fix_Limited"),
                        _ when IsNetworkInterruption(ex) => Loc.Get("Fix_Network"),
                        ChecksumMismatchException => Loc.Get("Mission_HashMismatch"),
                        SourceChangedException => Loc.Get("Status_SourceChanged"),
                        _ => ex.Message,
                    };
                    RaiseMissionUpdated(mission);
                });

                _logger.LogError(ex, "Mission failed: {FileName}.", mission.FileName);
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
                UiInvoke(() =>
                {
                    mission.IsVerifying = false;
                    // A slot just freed up: the next queued mission can start now.
                    ScheduleQueuedMissions();
                    _ = _store.SaveActiveAsync(ActiveMissions.ToArray(), force: true);
                });
            }
        }

        /// <summary>
        /// Records the SHA-256 of a finished file for the details view. Runs after the mission is
        /// already marked completed; a read failure is logged and leaves the hash empty.
        /// </summary>
        private async Task TryHashCompletedFileAsync(DownloadMission mission)
        {
            try
            {
                var path = mission.TargetPath;
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    return;
                }

                var hex = await HashFileAsync(path, CancellationToken.None).ConfigureAwait(false);

                UiInvoke(() =>
                {
                    mission.Sha256 = hex;
                    _ = _store.SaveCompletedAsync(CompletedMissions.ToArray());
                });

                _logger.LogInformation("SHA-256 of {FileName}: {Sha256}", mission.FileName, hex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not compute the SHA-256 of {FileName}.", mission.FileName);
            }
        }

        /// <summary>
        /// One-byte range request: yields the total size and whether the server honours ranges.
        /// Retried on transient failures; a probe that dies on one reset would fail the mission for
        /// no reason.
        /// </summary>
        private Task<TransferPlan> ProbeAsync(
            HttpClient client,
            DownloadMission mission,
            CancellationToken token, string? mirror = null) =>
            WithRetryAsync(
                () => ProbeOnceAsync(client, mission, token, mirror),
                $"Probe for {mission.FileName}",
                ProbeAttempts,
                token, mission);

        private async Task<TransferPlan> ProbeOnceAsync(
            HttpClient client,
            DownloadMission mission,
            CancellationToken token,
            string? replacement = null, bool preview = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, replacement ?? mission.SourceUri);
            request.Headers.Range = new RangeHeaderValue(0, 0);

            using var response = await SendWithTimeoutAsync(client, request, token).ConfigureAwait(false);

            long total;
            bool supportsRange;

            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = response.Content.Headers.ContentRange;
                if (range is not { From: 0, To: 0, Length: > 0 })
                {
                    throw new InvalidDataException("Invalid range probe response.");
                }

                supportsRange = true;
                total = range.Length.Value;
            }
            else
            {
                EnsureTransferStatus(response);
                supportsRange = false;
                total = response.Content.Headers.ContentLength ?? 0;
            }

            var threads = Math.Clamp(_settings.Current.ThreadCount, 1, 32);
            var connections = supportsRange && total > 0
                ? (int)Math.Clamp(total / MinimumSegmentBytes, 1, threads)
                : 1;

            // Optional: keep the origin's timestamp instead of the download time.
            var lastModified = _settings.Current.UseServerLastModified
                ? response.Content.Headers.LastModified
                : null;

            return new TransferPlan(
                total,
                supportsRange,
                connections,
                preview ? string.Empty : ResolvePartPath(mission),
                lastModified,
                ReadSuggestedFileName(response),
                ReadValidator(response));
        }

        /// <summary>
        /// Fetches the file. Chunks are pulled from a shared queue rather than handed out as one
        /// range per connection: a connection that finishes early takes the next chunk, so the
        /// tail of a transfer is never gated on the slowest of the original splits.
        /// </summary>
        private async Task TransferAsync(
            HttpClient client,
            DownloadMission mission,
            TransferPlan plan,
            ProgressPump pump,
            CancellationToken token)
        {
            // One handle shared by every chunk: RandomAccess takes an explicit offset per call,
            // so concurrent writes to disjoint ranges need no locking.
            using var handle = File.OpenHandle(
                plan.PartPath,
                FileMode.OpenOrCreate,
                FileAccess.Write,
                FileShare.None,
                FileOptions.Asynchronous);

            if (plan.TotalBytes > 0)
            {
                // Pre-allocate so chunks never race to grow the file.
                RandomAccess.SetLength(handle, plan.TotalBytes);
            }

            var progress = new TransferProgress(CompletedBytes(mission, plan.TotalBytes));
            progress.Limiter.UpdateLimit(mission.SpeedLimitBytesPerSecond);

            void ReportActive(int count) => UiInvoke(() =>
            {
                mission.ActualConnections = count;
                if (count == 0)
                {
                    // A server-requested cooldown can last minutes without a progress tick.
                    mission.BytesPerSecond = 0;
                }
            });

            try
            {
                if (!plan.SupportsRange)
                {
                    ReportActive(1);
                    await DownloadWholeAsync(client, mission, plan, handle, pump, progress, token).ConfigureAwait(false);
                    return;
                }

                var done = mission.ChunkDone;
                var chunkSize = mission.ChunkSize;
                var resumed = done.Contains(true);
                var peakBlocks = 1;

                var sizing = new RangeSizing();
                async Task Download(int index, int count, CancellationToken workerToken)
                {
                    var from = index * chunkSize;
                    var to = Math.Min(from + count * chunkSize - 1, plan.TotalBytes - 1);
                    var started = Stopwatch.GetTimestamp();
                    var latency = await DownloadChunkAsync(client, mission, handle, pump, progress,
                        from, to, resumed, plan.Validator, workerToken).ConfigureAwait(false);
                    sizing.Record(to - from + 1, Stopwatch.GetElapsedTime(started), latency);
                }

                int BatchSize(int index)
                {
                    var count = RangeBatch(sizing.RequestBytes, chunkSize, done.Length - index, plan.Connections);
                    peakBlocks = Math.Max(peakBlocks, count);
                    return count;
                }

                await DispatchChunksAsync(done, plan.Connections, (i, ct) => Download(i, 1, ct), ReportActive,
                    _logger, mission.FileName, token,
                    BatchSize, Download, delay => ReportLimit(mission, delay), sizing.BackOff).ConfigureAwait(false);
                _logger.LogInformation("Adaptive requests for {Id}: up to {Blocks} blocks.", mission.Id, peakBlocks);
            }
            finally
            {
                ReportActive(0);
            }
        }

        internal static int RangeBatch(long rate, long block, int remaining, int connections)
        {
            var ceiling = Math.Min(MaximumChunkBytes / block, remaining / (2L * connections));
            return (int)Math.Clamp(rate / block, 1, Math.Max(1, ceiling));
        }

        private void PublishProgress(DownloadMission mission, ProgressPump pump, long received, int read)
        {
            var second = Environment.TickCount64 / 1000;
            App.Statistics?.AddBytes(read);
            mission.SpeedHistory.Record(read, second);
            TotalSpeed.Record(read, second);
            pump.Publish(mission, received);
        }

        /// <summary>One chunk of the file, written at its final offset.</summary>
        private async Task<TimeSpan> DownloadChunkAsync(
            HttpClient client,
            DownloadMission mission,
            SafeFileHandle handle,
            ProgressPump pump,
            TransferProgress progress,
            long from,
            long to,
            bool resumed,
            string? validator,
            CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, mission.ActiveMirror ?? mission.SourceUri);
            request.Headers.Range = new RangeHeaderValue(from, to);

            if (resumed && !string.IsNullOrEmpty(validator))
            {
                // If the file changed since the checkpoint, the server answers 200 with the whole
                // body instead of 206.
                if (RangeConditionHeaderValue.TryParse(validator, out var condition))
                {
                    request.Headers.IfRange = condition;
                }
            }

            var sent = Stopwatch.GetTimestamp();
            using var response = await SendWithTimeoutAsync(client, request, token).ConfigureAwait(false);
            var latency = Stopwatch.GetElapsedTime(sent);

            EnsureTransferStatus(response);
            var range = response.Content.Headers.ContentRange;
            if (response.StatusCode != HttpStatusCode.PartialContent
                || range?.From != from || range.To != to || range.Length != mission.TotalBytes
                || (validator is not null && ReadValidator(response) is { } current && current != validator))
            {
                if (resumed && !string.IsNullOrEmpty(validator))
                {
                    throw new SourceChangedException(mission.FileName);
                }

                // The probe negotiated ranges, so a 200 here means the server changed its mind.
                // Streaming that body from `from` would silently shift every byte.
                throw new HttpRequestException(
                    $"Range request for {mission.FileName} returned {(int)response.StatusCode} instead of 206.");
            }

            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);

            var buffer = new byte[_rateLimiter.BufferSize(BufferSize, mission.SegmentCount, progress.Limiter)];
            var position = from;
            var checkpoint = from;
            int read;

            using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
            try
            {
                while ((read = await ReadWithTimeoutAsync(source, buffer, idle, token).ConfigureAwait(false)) > 0)
                {
                    // Trim the last read: a server may stream past the requested range.
                    if (position + read > to + 1)
                    {
                        read = (int)(to + 1 - position);
                    }

                    if (read <= 0)
                    {
                        break;
                    }

                    await RandomAccess
                        .WriteAsync(handle, buffer.AsMemory(0, read), position, token)
                        .ConfigureAwait(false);

                    position += read;
                    // A batched HTTP request may span many checkpoint blocks. Publish each
                    // complete block after its write so an interrupted tail can be retried alone.
                    if (position - checkpoint >= mission.ChunkSize)
                    {
                        checkpoint = MarkWrittenBlocks(mission.ChunkDone, mission.ChunkSize, checkpoint, position);
                    }

                    PublishProgress(mission, pump, progress.Add(read), read);
                    await _rateLimiter.ThrottleAsync(read, token, progress.Limiter).ConfigureAwait(false);

                    if (position > to)
                    {
                        break;
                    }
                }

                if (position <= to)
                {
                    // A short response would leave a hole mid-file that no later read would notice,
                    // and the mission would still be reported as complete.
                    throw new HttpIOException(HttpRequestError.ResponseEnded,
                        $"The server returned {position - from} of {to - from + 1} bytes for {mission.FileName}.");
                }
            }
            catch
            {
                progress.Add(-(position - checkpoint));
                throw;
            }

            return latency;
        }

        internal static long MarkWrittenBlocks(bool[] done, long blockSize, long checkpoint, long position)
        {
            var count = (int)((position - checkpoint) / blockSize);
            Array.Fill(done, true, (int)(checkpoint / blockSize), count);
            return checkpoint + count * blockSize;
        }

        /// <summary>
        /// Server ignores ranges: one stream, always from zero. A failure can only be retried by
        /// starting the stream again, which is why the progress counter is rolled back first.
        /// </summary>
        private async Task DownloadWholeAsync(
            HttpClient client,
            DownloadMission mission,
            TransferPlan plan,
            SafeFileHandle handle,
            ProgressPump pump,
            TransferProgress progress,
            CancellationToken token)
        {
            var actual = await WithRetryAsync(
                () => DownloadWholeAttemptAsync(client, mission, plan, handle, pump, progress, token),
                $"Stream for {mission.FileName}", TransferAttempts, token, mission).ConfigureAwait(false);

            // A retry starts at offset zero and may return fewer bytes than the failed attempt.
            // Neither a preallocated length nor a previous partial file is evidence of success.
            RandomAccess.SetLength(handle, actual);
            UiInvoke(() =>
            {
                mission.TotalBytes = actual;
                mission.ReceivedBytes = actual;
            });
        }

        private async Task<long> DownloadWholeAttemptAsync(
            HttpClient client,
            DownloadMission mission,
            TransferPlan plan,
            SafeFileHandle handle,
            ProgressPump pump,
            TransferProgress progress,
            CancellationToken token)
        {
            progress.ResetTo(0);
            using var request = new HttpRequestMessage(HttpMethod.Get, mission.ActiveMirror ?? mission.SourceUri);
            using var response = await SendWithTimeoutAsync(client, request, token).ConfigureAwait(false);
            EnsureTransferStatus(response);

            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                throw new InvalidDataException("The server returned only part of the requested file.");
            }

            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
            var buffer = new byte[_rateLimiter.BufferSize(BufferSize, 1, progress.Limiter)];
            var position = 0L;
            int read;

            while ((read = await ReadWithTimeoutAsync(source, buffer, idle, token).ConfigureAwait(false)) > 0)
            {
                if (plan.TotalBytes <= 0)
                {
                    CheckWriteSpace(plan.PartPath, position);
                }

                await RandomAccess
                    .WriteAsync(handle, buffer.AsMemory(0, read), position, token)
                    .ConfigureAwait(false);

                position += read;
                PublishProgress(mission, pump, progress.Add(read), read);
                await _rateLimiter.ThrottleAsync(read, token, progress.Limiter).ConfigureAwait(false);
            }

            return ValidateStreamLength(plan.TotalBytes, response.Content.Headers.ContentLength, position);
        }

        internal static long ValidateStreamLength(long probed, long? advertised, long received)
        {
            if ((probed > 0 && received != probed) || (advertised.HasValue && received != advertised.Value))
            {
                throw new HttpIOException(HttpRequestError.ResponseEnded,
                    $"Received {received} bytes for a stream of {advertised ?? probed} bytes.");
            }

            return received;
        }

        /// <summary>
        /// Resuming needs both the original file on disk and the same remote representation.
        /// </summary>
        private static bool CheckpointMatches(DownloadMission mission, TransferPlan plan)
        {
            if (!plan.SupportsRange || plan.TotalBytes <= 0 || mission.TotalBytes != plan.TotalBytes)
            {
                return false;
            }

            var chunkSize = Math.Clamp(plan.TotalBytes / TargetChunkCount, MinimumChunkBytes, MaximumChunkBytes);
            var count = (int)((plan.TotalBytes + chunkSize - 1) / chunkSize);
            var part = new FileInfo(plan.PartPath);
            return CanReuseCheckpoint(mission, chunkSize, count, part.Exists && part.Length == plan.TotalBytes, plan.Validator);
        }

        private void PrepareChunkState(DownloadMission mission, TransferPlan plan)
        {
            // A signed URL can expire between validation and the next available queue slot.
            // Never discard completed chunks until the user explicitly confirms a restart.
            if (mission.ChunkDone.Contains(true))
            {
                if (!CheckpointMatches(mission, plan))
                {
                    throw new SourceChangedException(mission.FileName);
                }

                return;
            }

            if (!plan.SupportsRange || plan.TotalBytes <= 0)
            {
                // A single stream always restarts, so there is nothing to carry over.
                mission.ChunkSize = 0;
                mission.ChunkDone = [];
                mission.Validator = string.Empty;

                if (File.Exists(plan.PartPath))
                {
                    TryDeleteFile(plan.PartPath);
                }

                return;
            }

            var chunkSize = Math.Clamp(
                plan.TotalBytes / TargetChunkCount,
                MinimumChunkBytes,
                MaximumChunkBytes);

            var chunkCount = (int)((plan.TotalBytes + chunkSize - 1) / chunkSize);

            mission.ChunkSize = chunkSize;
            mission.ChunkDone = new bool[chunkCount];
            mission.Validator = plan.Validator ?? string.Empty;
        }

        /// <summary>
        /// A checkpoint can only be continued when it describes the same file: same chunking, the
        /// part file is still there, and the server still reports the same ETag or Last-Modified.
        /// </summary>
        internal static bool CanReuseCheckpoint(
            DownloadMission mission,
            long chunkSize,
            int chunkCount,
            bool partFileExists,
            string? validator) =>
            mission.ChunkSize == chunkSize
            && mission.ChunkDone.Length == chunkCount
            && partFileExists
            && string.Equals(mission.Validator, validator ?? string.Empty, StringComparison.Ordinal);

        /// <summary>Bytes the checkpoint says are already in the part file.</summary>
        private static long CompletedBytes(DownloadMission mission, long totalBytes)
        {
            if (mission.ChunkSize <= 0 || mission.ChunkDone.Length == 0)
            {
                return 0;
            }

            long bytes = 0;
            for (var i = 0; i < mission.ChunkDone.Length; i++)
            {
                if (mission.ChunkDone[i])
                {
                    bytes += Math.Min(mission.ChunkSize, totalBytes - i * mission.ChunkSize);
                }
            }

            return Math.Clamp(bytes, 0, totalBytes);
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

            string target;

            // A file can appear at the target while the transfer runs (the user, a sync client,
            // another mission), so the name is re-checked here. The move never overwrites: when
            // the race is lost it throws and the mission takes the next free name instead of
            // destroying whatever landed there first.
            for (var attempt = 0; ; attempt++)
            {
                target = EnsureFreeTarget(mission);

                try
                {
                    File.Move(plan.PartPath, target, overwrite: false);
                    break;
                }
                catch (IOException) when (attempt < 3 && File.Exists(target))
                {
                    _logger.LogInformation(
                        "{Path} appeared while finishing; choosing another name.",
                        target);
                }
            }

            if (plan.LastModified is { } modified)
            {
                // Cosmetic, so a failure must not fail the mission.
                try
                {
                    File.SetLastWriteTimeUtc(target, modified.UtcDateTime);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
                {
                    _logger.LogDebug(ex, "Could not stamp {Path} with the server timestamp.", target);
                }
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// Returns a path that does not exist yet, renaming the mission when the current target has
        /// been taken in the meantime.
        /// </summary>
        private string EnsureFreeTarget(DownloadMission mission)
        {
            var target = mission.TargetPath;

            for (var attempt = 0; attempt < 1000 && (File.Exists(target) || Directory.Exists(target)); attempt++)
            {
                var folder = Path.GetDirectoryName(target);
                if (string.IsNullOrEmpty(folder))
                {
                    break;
                }

                var unique = MakeUniquePath(folder, Path.GetFileName(target));

                _logger.LogInformation(
                    "{Path} already exists; saving {FileName} as {UniquePath} instead.",
                    target,
                    mission.FileName,
                    unique);

                target = unique;

                UiInvoke(() =>
                {
                    mission.FileName = Path.GetFileName(unique);
                    mission.TargetPath = unique;
                });
            }

            return target;
        }

        private async Task<HttpClient> CreateClientAsync(DownloadMission mission, bool mirror = false)
        {
            MissionHeaders? overrides = null;
            if (!mirror && !mission.FromBrowser && mission.ProtectedHeaders is { } blob)
            {
                try
                {
                    overrides = await MissionHeaders.RestoreAsync(blob);
                }
                catch (Exception)
                {
                    // Do not fall back to another account's global credentials.
                    throw new InvalidDataException(Loc.Get("Mission_HeadersUnavailable"));
                }
            }

            var settings = _settings.Current;

            var browserCookie = mission.FromBrowser && !mirror ? mission.BrowserCookie : null;
            var scoped = browserCookie is not null || overrides is not null || !mirror && !mission.FromBrowser &&
                (!string.IsNullOrWhiteSpace(settings.RequestCookie) || !string.IsNullOrWhiteSpace(settings.RequestAuthorization)
                || !string.IsNullOrWhiteSpace(settings.RequestReferer) || !string.IsNullOrWhiteSpace(settings.HostHeaderOverride));
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                ConnectTimeout = TimeSpan.FromSeconds(30),
                AllowAutoRedirect = !scoped,
                UseCookies = browserCookie is null,
            };

            switch (settings.ProxyMode)
            {
                case ProxyMode.None:
                    handler.UseProxy = false;
                    break;

                case ProxyMode.Custom when Uri.TryCreate(settings.ProxyAddress, UriKind.Absolute, out var proxyUri):
                    handler.UseProxy = true;

                    var proxy = new WebProxy(proxyUri);

                    // An empty user name means the proxy is open; otherwise answer its 407 with
                    // these credentials.
                    if (!string.IsNullOrEmpty(settings.ProxyUsername))
                    {
                        proxy.Credentials = new NetworkCredential(settings.ProxyUsername, settings.ProxyPassword);
                    }

                    handler.Proxy = proxy;
                    break;

                case ProxyMode.System:
                default:
                    handler.UseProxy = true;
                    handler.Proxy = null;
                    break;
            }

            var client = new HttpClient(!scoped
                ? handler
                : new MissionRedirectHandler(new Uri(mission.SourceUri), handler, browserCookie))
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

            // Browser rules can start a transfer without a manual review of its origin.
            // Keep it isolated from application secrets, including on resume after a restart.
            if (mirror || mission.FromBrowser)
            {
                return client;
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

            // Optional request headers for servers that only serve a request that carries a
            // session cookie, a Referer, or a bearer token. Empty fields send no header at all.
            AddOptionalHeader(client, "Referer", settings.RequestReferer);
            AddOptionalHeader(client, "Cookie", settings.RequestCookie);
            AddOptionalHeader(client, "Authorization", settings.RequestAuthorization);
            overrides?.Apply(client.DefaultRequestHeaders);

            return client;
        }

        private void AddOptionalHeader(HttpClient client, string name, string? value)
        {
            var trimmed = value?.Trim() ?? string.Empty;
            if (trimmed.Length == 0)
            {
                return;
            }

            if (!client.DefaultRequestHeaders.TryAddWithoutValidation(name, trimmed))
            {
                _logger.LogWarning("Ignoring the {Header} header: the value was rejected.", name);
                return;
            }

            // Not the value: a Cookie or Authorization header is a credential.
            _logger.LogInformation("Sending the custom {Header} header.", name);
        }

        // ---------------------------------------------------------------- helpers

        private void LoadPersistedMissions()
        {
            foreach (var mission in _store.LoadActive().OrderByDescending(m => m.Priority))
            {
                var restoredState = MissionQueue.RestoredState(mission);
                if (mission.State != restoredState)
                {
                    var oldState = mission.State;
                    mission.State = restoredState;
                    _logger.LogInformation(
                        "Restored \"{FileName}\" from {OldState} to {NewState} during load.",
                        mission.FileName,
                        oldState,
                        restoredState);
                }

                ActiveMissions.Add(mission);
                if (mission.State == MissionState.Scheduled)
                {
                    _notifications.OnMissionStarted(mission);
                }
            }

            foreach (var mission in _store.LoadCompleted())
            {
                CompletedMissions.Add(mission);
            }
        }

        /// <summary>
        /// Where in-flight bytes are written. Follows the download folder by default, so the part
        /// file sits on the same volume as its target: finishing is then a rename rather than a
        /// full copy, and a large transfer does not need room on the system drive as well.
        /// A configured path still wins, for users who want the scratch space elsewhere.
        /// </summary>
        private string ResolveTempDirectory(string? targetPath = null)
        {
            var configured = _settings.Current.TempPath;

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
                        "Temp path {Path} is unusable; using the download folder.",
                        configured);
                }
            }

            return Path.GetDirectoryName(targetPath) ?? ResolveDownloadsFolder();
        }

        /// <summary>
        /// Where a mission's bytes live while it is still downloading. The file keeps every byte
        /// at its final offset, so finishing is a rename; the single ".part" file also makes
        /// cleanup on delete unambiguous.
        /// </summary>
        private string ResolvePartPath(DownloadMission mission) =>
            ResolvePartPath(mission.TargetPath, mission.Id);

        private string ResolvePartPath(string targetPath, string missionId)
        {
            // Named after the target so a part file in the download folder is recognisable, with
            // a short mission id so two same-named targets cannot share one file.
            var tag = missionId.Length > 8 ? missionId[..8] : missionId;
            var name = $"{Path.GetFileName(targetPath)}.{tag}.part";
            return Path.Combine(ResolveTempDirectory(targetPath), name);
        }

        /// <summary>
        /// Renames a mission when the server knows a better name than the URL does. The usual case
        /// is an API endpoint (".../download?fileId=...") whose only real name is in
        /// Content-Disposition. Nothing is moved on disk: this runs before the part file exists,
        /// and a mission that already has bytes keeps the name it started with.
        /// </summary>
        private TransferPlan ApplyServerFileName(DownloadMission mission, TransferPlan plan)
        {
            if (mission.KeepFileName || mission.ChunkDone.Contains(true) || string.IsNullOrWhiteSpace(plan.SuggestedFileName))
            {
                return plan;
            }

            var suggested = SanitizeFileName(plan.SuggestedFileName);

            if (!DownloadOptions.IsValidFileName(suggested)
                || string.Equals(Path.GetFileName(mission.TargetPath), suggested, StringComparison.OrdinalIgnoreCase)
                || File.Exists(plan.PartPath))
            {
                return plan;
            }

            // A "(1)" suffix from the duplicate-name check is not a different file name, so the
            // same name must not trigger a rename (and the log line that goes with it).
            if (string.Equals(StripCopySuffix(Path.GetFileName(mission.TargetPath)), suggested, StringComparison.OrdinalIgnoreCase))
            {
                return plan;
            }

            var folder = mission.CategoryRoot is { } root
                ? new DownloadOptions(root, null, true).FolderFor(suggested)
                : Path.GetDirectoryName(mission.TargetPath);
            if (string.IsNullOrEmpty(folder))
            {
                return plan;
            }

            Directory.CreateDirectory(folder);
            var targetPath = MakeUniquePath(folder, suggested, path => _reservedEdits.Contains(path) || ActiveMissions.Any(other =>
                other != mission && string.Equals(other.TargetPath, path, StringComparison.OrdinalIgnoreCase)));

            if (string.Equals(targetPath, mission.TargetPath, StringComparison.OrdinalIgnoreCase))
            {
                return plan;
            }

            _logger.LogInformation(
                "Server named the file {FileName}; using it instead of {OldName}.",
                Path.GetFileName(targetPath),
                Path.GetFileName(mission.TargetPath));

            UiInvoke(() =>
            {
                mission.FileName = Path.GetFileName(targetPath);
                mission.TargetPath = targetPath;
            });

            return plan with { PartPath = ResolvePartPath(targetPath, mission.Id) };
        }

        /// <summary>
        /// Removes a duplicate-name suffix: "range (2).bin" becomes "range.bin", so a name only
        /// differing by that suffix compares equal to the base name the server reported.
        /// </summary>
        internal static string StripCopySuffix(string fileName)
        {
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);

            var match = Regex.Match(stem, @"^(?<stem>.*) \(\d+\)$");

            return match.Success ? match.Groups["stem"].Value + extension : fileName;
        }

        /// <summary>
        /// Identifies the version of the file being downloaded, so a resume can tell whether the
        /// bytes on disk still belong to what the server has.
        /// </summary>
        private static string? ReadValidator(HttpResponseMessage response) =>
            response.Headers.ETag?.ToString()
            ?? (response.Content.Headers.LastModified is { } modified ? modified.ToString("R") : null);

        /// <summary>
        /// Turns a server-supplied name into something safe to create: no path separators, no
        /// characters Windows rejects, no trailing dot or space, and short enough for MAX_PATH.
        /// </summary>
        internal static string SanitizeFileName(string candidate)
        {
            var name = Path.GetFileName(candidate).Trim();

            foreach (var invalid in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(invalid, '_');
            }

            name = name.TrimEnd('.', ' ');

            return name.Length > 180 ? name[..180] : name;
        }

        /// <summary>
        /// The name the server wants the file to have: Content-Disposition first (including the
        /// RFC 5987 form), then the URL a redirect landed on, which sometimes carries the real
        /// name when the original API URL does not.
        /// </summary>
        internal static string? ReadSuggestedFileName(HttpResponseMessage response)
        {
            var disposition = response.Content.Headers.ContentDisposition;
            var declared = disposition?.FileNameStar ?? disposition?.FileName;

            if (!string.IsNullOrWhiteSpace(declared))
            {
                return declared.Trim().Trim('"');
            }

            var finalPath = response.RequestMessage?.RequestUri?.AbsolutePath;
            if (string.IsNullOrEmpty(finalPath))
            {
                return null;
            }

            var fromPath = Path.GetFileName(finalPath);
            var extension = Path.GetExtension(fromPath);

            // A path with no real extension (".../download") says nothing about the file name.
            return extension.Length is > 1 and <= 10 && fromPath.Length > extension.Length
                ? fromPath
                : null;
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

        internal static string ResolveFileName(Uri uri)
        {
            var name = SanitizeFileName(uri.LocalPath);
            return DownloadOptions.IsValidFileName(name) ? name : $"download-{Guid.NewGuid():N}"[..16];
        }

        /// <summary>
        /// A free path for <paramref name="fileName"/>: "name (1).ext", "name (2).ext" and so on.
        /// <paramref name="isTaken"/> covers names that are not on disk yet — two missions created
        /// seconds apart would otherwise both pick the same target, and whichever finished second
        /// would replace the other's file.
        /// </summary>
        internal static string MakeUniquePath(string folder, string fileName, Func<string, bool>? isTaken = null)
        {
            bool Taken(string candidate) => File.Exists(candidate) || Directory.Exists(candidate) || (isTaken?.Invoke(candidate) ?? false);

            var path = Path.Combine(folder, fileName);
            if (!Taken(path))
            {
                return path;
            }

            var stem = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);

            for (var i = 1; i < 1000; i++)
            {
                var candidate = Path.Combine(folder, $"{stem} ({i}){extension}");
                if (!Taken(candidate))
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

        /// <summary>
        /// Runs <paramref name="action"/>, retrying transient network failures with exponential
        /// backoff. Permanent failures - a 404, a source that changed - surface on the first try,
        /// and cancelling the mission stops the retries as well.
        /// </summary>
        private static void ReportLimit(DownloadMission mission, TimeSpan delay) =>
            UiInvoke(() => mission.RetryAt = DateTimeOffset.Now + delay);

        private async Task<T> WithRetryAsync<T>(
            Func<Task<T>> action,
            string description,
            int attempts,
            CancellationToken token, DownloadMission mission)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await action().ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt < attempts && IsTransient(ex, token))
                {
                    var delay = RetryDelay(ex, attempt);

                    _logger.LogWarning(
                        "{Description} failed (attempt {Attempt}/{Attempts}); retrying in {Delay} ms: {Message}",
                        description,
                        attempt,
                        attempts,
                        (long)delay.TotalMilliseconds,
                        ex.Message);

                    if (ex is BusyException)
                    {
                        ReportLimit(mission, delay);
                    }

                    await DelayRetryAsync(delay, token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Whether another attempt could succeed: no response at all (DNS, connect, reset),
        /// a timeout, a throttling reply, a server error, or a local I/O hiccup. A status the
        /// server will keep returning is not worth retrying.
        /// </summary>
        internal static bool IsTransient(Exception exception, CancellationToken token)
        {
            if (token.IsCancellationRequested)
            {
                return false;
            }

            if (exception is HttpRequestException http)
            {
                if (http.StatusCode is null)
                {
                    return true;
                }

                return http.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
                       || (int)http.StatusCode >= 500;
            }

            // ERROR_HANDLE_DISK_FULL and ERROR_DISK_FULL need user action, not another request.
            if (exception is IOException io && (io.HResult & 0xFFFF) is 39 or 112)
            {
                return false;
            }

            return exception is IOException or TimeoutException;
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

        private void OnActiveMissionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            // A group reorder saves the final order once, including priority-only changes.
            if (e.Action != NotifyCollectionChangedAction.Move)
            {
                _ = _store.SaveActiveAsync(ActiveMissions, force: true);
            }
        }

        private void OnCompletedMissionsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
            _store.SaveCompletedAsync(CompletedMissions);

        private void RaiseMissionUpdated(DownloadMission mission) => MissionUpdated?.Invoke(this, mission);

        private sealed record TransferPlan(
            long TotalBytes,
            bool SupportsRange,
            int Connections,
            string PartPath,
            DateTimeOffset? LastModified,
            string? SuggestedFileName,
            string? Validator);

        /// <summary>
        /// The server no longer serves the bytes the checkpoint was built from. Not retryable: the
        /// chunk map describes a different file, so the mission has to start over.
        /// </summary>
        private sealed class SourceChangedException(string fileName)
            : Exception($"The source file changed on the server: {fileName}.");

        /// <summary>
        /// Bytes accounted for by the current run. Chunks are claimed from a shared queue, so the
        /// only shared state a worker needs is this counter.
        /// </summary>
        private sealed class TransferProgress
        {
            private long _received;

            public TransferProgress(long alreadyDone) => _received = alreadyDone;

            public RateLimiter Limiter { get; } = new();

            public long Add(long bytes) => Interlocked.Add(ref _received, bytes);

            /// <summary>Rolls the counter back to a checkpoint after an attempt is thrown away.</summary>
            public void ResetTo(long value) => Interlocked.Exchange(ref _received, value);
        }

        /// <summary>
        /// Per-mission progress coalescer: turns the byte counter the chunk workers add to into
        /// throttled, UI-thread property updates with a speed estimate.
        /// </summary>
        private sealed class ProgressPump
        {
            private long _lastTimestamp;
            private long _lastBytes;

            public void Publish(DownloadMission mission, long received)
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

                var previous = Interlocked.Exchange(ref _lastBytes, received);
                var elapsed = last == 0 ? 0 : (now - last) / (double)Stopwatch.Frequency;
                var speed = elapsed > 0.05 ? Math.Max(0, (received - previous) / elapsed) : 0;

                UiInvoke(() =>
                {
                    mission.ReceivedBytes = received;
                    mission.BytesPerSecond = speed;

                    if (mission.TransferStartedAt is { } started)
                    {
                        var seconds = (DateTimeOffset.Now - started).TotalSeconds;
                        if (seconds >= 0.5)
                        {
                            var thisRun = Math.Max(0, received - mission.TransferStartBytes);
                            mission.AverageBytesPerSecond = thisRun / seconds;
                        }
                    }
                });
            }
        }
    }
}
