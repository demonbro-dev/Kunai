using System.Text.Json;
using System.Text.Json.Nodes;
using Kunai.Infrastructure;
using Kunai.Models;
using Microsoft.Extensions.Logging;

namespace Kunai.Services
{
    /// <summary>
    /// Persists <see cref="AppSettings"/> as JSON under the package's LocalState folder, so the
    /// values survive restarts and are removed together with the app.
    ///
    /// Packaged:  %LOCALAPPDATA%\Packages\<PackageFamilyName>\LocalState\settings.json
    /// Unpackaged: %LOCALAPPDATA%\Kunai\settings.json
    ///
    /// LocalState is used rather than LocalCache because the cache can be cleared by the system,
    /// which would silently reset every preference.
    /// </summary>
    public sealed class SettingsService : ISettingsService
    {
        private readonly ILogger<SettingsService> _logger;
        private readonly string _settingsPath;
        private SettingsCredentials _savedCredentials = new("", "", "");

        /// <summary>Serialises concurrent saves so two writes never race on the same file.</summary>
        private readonly SemaphoreSlim _writeGate = new(1, 1);

        public SettingsService(ILogger<SettingsService> logger, string? settingsPath = null)
        {
            _logger = logger;
            _settingsPath = settingsPath ?? AppPaths.SettingsFile;

            // The file is a few hundred bytes and every consumer (view models, the download
            // seed) reads Current straight after construction, so loading finishes here.
            Load();
        }

        public AppSettings Current { get; } = new();

        /// <summary>Absolute path of the backing file. Handy for diagnostics and support.</summary>
        public string SettingsPath => _settingsPath;

        public event EventHandler<AppSettings>? Changed;

        public Task LoadAsync(CancellationToken cancellationToken = default)
        {
            Load();
            return Task.CompletedTask;
        }

        public async Task SaveAsync(CancellationToken cancellationToken = default)
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                // Preserve an unreadable encrypted record on unrelated saves. This also avoids
                // invoking Windows data protection on each keystroke in unrelated controls.
                var credentials = SettingsCredentials.From(Current);
                if (credentials != _savedCredentials)
                {
                    try
                    {
                        Current.ProtectedCredentials = await credentials.ProtectAsync().ConfigureAwait(false);
                        _savedCredentials = credentials;
                    }
                    catch (Exception)
                    {
                        _logger.LogError("Could not protect credentials. The settings file was left unchanged.");
                        return;
                    }
                }

                var json = JsonSerializer.Serialize(Current, AppSettingsJsonContext.Default.AppSettings);

                // Write to a sibling file first, then swap: a crash mid-write cannot leave a
                // truncated settings.json behind.
                var tempPath = _settingsPath + ".tmp";
                await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
                File.Move(tempPath, _settingsPath, overwrite: true);

                _logger.LogInformation(
                    "Settings saved to {Path} (threads: {Threads}, speedLimit: {SpeedLimit} B/s, proxy: {ProxyMode}).",
                    _settingsPath,
                    Current.ThreadCount,
                    Current.SpeedLimitBytesPerSecond,
                    Current.ProxyMode);

                Changed?.Invoke(this, Current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger.LogError(ex, "Failed to save settings to {Path}.", _settingsPath);
            }
            finally
            {
                _writeGate.Release();
            }
        }

        /// <summary>
        /// Reads the file into <see cref="Current"/>. Damaged or unreadable files are logged and
        /// ignored - the app keeps working on defaults rather than failing to start.
        /// </summary>
        private void Load()
        {
            try
            {
                if (!File.Exists(_settingsPath))
                {
                    _logger.LogInformation("No settings file at {Path}; using defaults.", _settingsPath);
                    return;
                }

                var json = File.ReadAllText(_settingsPath);
                var loaded = JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.AppSettings);

                if (loaded is null)
                {
                    _logger.LogWarning("Settings file {Path} contained no data; using defaults.", _settingsPath);
                    return;
                }

                if (loaded.SchemaVersion > AppSettings.CurrentSchemaVersion)
                {
                    _logger.LogWarning(
                        "Settings schema {Found} is newer than the supported {Supported}; unknown values fall back to defaults.",
                        loaded.SchemaVersion,
                        AppSettings.CurrentSchemaVersion);
                }

                var ready = RestoreCredentials(loaded, json);
                Apply(loaded);
                _savedCredentials = SettingsCredentials.From(Current);
                if (ready)
                {
                    CompleteMissingValues(json);
                }

                _logger.LogInformation(
                    "Settings loaded from {Path} (threads: {Threads}, proxy: {ProxyMode}).",
                    _settingsPath,
                    Current.ThreadCount,
                    Current.ProxyMode);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger.LogError(ex, "Failed to load settings from {Path}; using defaults.", _settingsPath);
            }
        }

        private bool RestoreCredentials(AppSettings loaded, string json)
        {
            try
            {
                // Startup is synchronous on the UI thread. Run the WinRT operation on a
                // worker so completion never waits for that same dispatcher.
                if (loaded.ProtectedCredentials is { Length: > 0 } encrypted)
                {
                    var clear = Task.Run(() => UserDataProtection.RestoreAsync(encrypted)).GetAwaiter().GetResult();
                    SettingsCredentials.Read(clear).ApplyTo(loaded);
                }
                else
                {
                    var legacy = SettingsCredentials.Read(json);
                    loaded.ProtectedCredentials = Task.Run(legacy.ProtectAsync).GetAwaiter().GetResult();
                    legacy.ApplyTo(loaded);
                }

                return true;
            }
            catch (Exception)
            {
                _logger.LogWarning("Could not open or migrate credentials. They will not be used.");
                return false;
            }
        }

        /// <summary>
        /// Rewrites a settings file that is missing properties, filling each one with that
        /// property's default and leaving every value already in the file untouched. Missing keys
        /// are what a file written by an older build looks like; without this the file stays
        /// incomplete until the user happens to change something, and the defaults the app is
        /// actually running with never reach disk.
        ///
        /// A newer file keeps all unknown values, including when legacy secrets need migration.
        /// </summary>
        private void CompleteMissingValues(string json)
        {
            try
            {
                if (JsonNode.Parse(json) is not JsonObject file)
                {
                    return;
                }

                if (JsonSerializer.SerializeToNode(new AppSettings(), AppSettingsJsonContext.Default.AppSettings)
                    is not JsonObject defaults)
                {
                    return;
                }

                var known = defaults.Select(property => property.Key)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var migrated = file.Remove(nameof(AppSettings.ProxyPassword))
                    | file.Remove(nameof(AppSettings.RequestCookie))
                    | file.Remove(nameof(AppSettings.RequestAuthorization));
                if (migrated)
                {
                    file[nameof(AppSettings.ProtectedCredentials)] = Current.ProtectedCredentials;
                }

                var foreign = file.Select(property => property.Key)
                    .Where(key => !known.Contains(key))
                    .ToList();

                if (foreign.Count > 0 && !migrated)
                {
                    _logger.LogWarning(
                        "Settings file {Path} holds {Count} unknown setting(s); leaving it as it is.",
                        _settingsPath,
                        foreign.Count);
                    return;
                }

                var filled = new List<string>();

                foreach (var (name, value) in defaults)
                {
                    var present = file.Any(property =>
                        string.Equals(property.Key, name, StringComparison.OrdinalIgnoreCase));

                    if (present)
                    {
                        continue;
                    }

                    file[name] = value?.DeepClone();
                    filled.Add(name);
                }

                if (filled.Count == 0 && !migrated)
                {
                    return;
                }

                var completed = file.ToJsonString(AppSettingsJsonContext.Default.Options);

                // Same temp-then-swap as SaveAsync: a crash mid-write must not truncate the file.
                var tempPath = _settingsPath + ".tmp";
                File.WriteAllText(tempPath, completed);
                File.Move(tempPath, _settingsPath, overwrite: true);

                _logger.LogInformation(
                    "Filled {Count} missing setting(s) in {Path} with their defaults: {Keys}.",
                    filled.Count,
                    _settingsPath,
                    string.Join(", ", filled));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not complete the settings file {Path}.", _settingsPath);
            }
        }

        /// <summary>
        /// Copies validated values onto the live instance the rest of the app holds.
        ///
        /// Every property of <see cref="AppSettings"/> must be copied here. A field that is
        /// missing silently reverts to its default on the next launch even though it was saved
        /// correctly, which is easy to miss because saving looks fine.
        /// </summary>
        private void Apply(AppSettings loaded)
        {
            Current.SchemaVersion = AppSettings.CurrentSchemaVersion;
            Current.ThreadCount = loaded.ThreadCount > 0 ? loaded.ThreadCount : AppSettings.DefaultThreadCount;
            Current.SpeedLimitBytesPerSecond = Math.Max(0, loaded.SpeedLimitBytesPerSecond);
            Current.UserAgent = loaded.UserAgent ?? string.Empty;
            Current.TempPath = loaded.TempPath ?? string.Empty;
            Current.ProxyMode = Enum.IsDefined(loaded.ProxyMode) ? loaded.ProxyMode : ProxyMode.None;
            Current.ProxyAddress = loaded.ProxyAddress ?? string.Empty;
            Current.ProxyUsername = loaded.ProxyUsername ?? string.Empty;
            Current.ProxyPassword = loaded.ProxyPassword ?? string.Empty;
            Current.ProtectedCredentials = loaded.ProtectedCredentials;
            Current.HeaderPresets = loaded.HeaderPresets?.Where(preset =>
                preset is not null && !string.IsNullOrWhiteSpace(preset.Name)
                && preset.Origin is not null && !string.IsNullOrWhiteSpace(preset.ProtectedHeaders)).ToList() ?? [];
            Current.HostHeaderOverride = loaded.HostHeaderOverride ?? string.Empty;
            Current.NotifyOnDownloadCompleted = loaded.NotifyOnDownloadCompleted;
            Current.AggregateNotifications = loaded.AggregateNotifications;
            Current.PriorityNotifications = loaded.PriorityNotifications;
            Current.AppLanguage = loaded.AppLanguage ?? string.Empty;
            Current.AppTheme = Enum.IsDefined(loaded.AppTheme) ? loaded.AppTheme : AppTheme.System;
            Current.UseServerLastModified = loaded.UseServerLastModified;
            Current.ShowDemoTasks = loaded.ShowDemoTasks;
            Current.WatchClipboard = loaded.WatchClipboard;
            Current.BandwidthWindows = loaded.BandwidthWindows?.Where(w =>
                w is { KiB: > 0, Start: >= 0 and < 1440, End: >= 0 and < 1440 } && w.Start != w.End).ToList() ?? [];
            Current.SmartLimit = loaded.SmartLimit;
            Current.CheckUpdates = loaded.CheckUpdates;
            Current.DownloadRules = loaded.DownloadRules?.Where(r => r is
            { Host: not null, Extensions: not null, Preset: not null, Folder: not null, LimitKiB: >= 0 and <= int.MaxValue }).ToList() ?? [];
            Current.AutoPasteClipboard = loaded.AutoPasteClipboard;
            Current.DownloadPath = loaded.DownloadPath ?? string.Empty;
            Current.CategorizeDownloads = loaded.CategorizeDownloads;
            Current.MaxConcurrentDownloads = Math.Clamp(loaded.MaxConcurrentDownloads, 0, 32);
            Current.RequestReferer = loaded.RequestReferer ?? string.Empty;
            Current.RequestCookie = loaded.RequestCookie ?? string.Empty;
            Current.RequestAuthorization = loaded.RequestAuthorization ?? string.Empty;
            Current.AfterAllDownloads = Enum.IsDefined(loaded.AfterAllDownloads)
                ? loaded.AfterAllDownloads
                : CompletionAction.None;
            Current.CloseToTray = loaded.CloseToTray;
            Current.SearchBoxPlacement = Enum.IsDefined(loaded.SearchBoxPlacement)
                ? loaded.SearchBoxPlacement
                : SearchBoxPlacement.InPage;
        }
    }
}
