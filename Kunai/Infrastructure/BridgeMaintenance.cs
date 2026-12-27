using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace Kunai.Infrastructure
{
    internal enum BridgeState
    {
        Absent,
        Partial,
        Installed
    }

    internal static class BridgeMaintenance
    {
        private const string BrowserHost = "dev.skarledd.kunai";
        private const string BrowserOrigin = "chrome-extension://phdbcghlejcoenoobgjimaaalimhocna/";
        private const string HostFile = "Kunai.BrowserHost.exe";

        private static string Managed => Path.Combine(AppPaths.DataDirectory, "BrowserBridge");
        private static string Legacy => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Kunai", "BrowserBridge");

        internal static string Folder => File.Exists(Path.Combine(Managed, "channel.txt")) || !File.Exists(Path.Combine(Legacy, "channel.txt"))
            ? Managed : Legacy;

        internal static Task Startup { get; private set; } = Task.CompletedTask;
        internal static string? Failure { get; private set; }

        internal static Version? InstalledVersion => ReadVersion(Folder);

        internal static Version? BundledVersion => ReadVersion(Path.Combine(AppContext.BaseDirectory, "Browser"));

        internal static BridgeState GetState()
        {
            var folder = Folder;
            var file = Path.Combine(folder, BrowserHost + ".json");
            var executable = Path.Combine(folder, HostFile);
            var channel = Path.Combine(folder, "channel.txt");
            var registered = 0;
            foreach (var browser in new[] { @"Google\Chrome", @"Microsoft\Edge" })
            {
                using var key = Registry.CurrentUser.OpenSubKey($@"Software\{browser}\NativeMessagingHosts\{BrowserHost}");
                if (string.Equals(key?.GetValue("") as string, file, StringComparison.OrdinalIgnoreCase))
                {
                    registered++;
                }
            }

            if (registered == 0 && !File.Exists(channel) && !File.Exists(executable) && !File.Exists(file))
            {
                return BridgeState.Absent;
            }

            if (registered != 2 || !File.Exists(executable) || !File.Exists(channel) || !File.Exists(file)
                || !Guid.TryParseExact(File.ReadAllText(channel), "N", out _))
            {
                return BridgeState.Partial;
            }

            using var data = JsonDocument.Parse(File.ReadAllText(file));
            var root = data.RootElement;
            return root.GetProperty("name").GetString() == BrowserHost
                && root.GetProperty("type").GetString() == "stdio"
                && root.GetProperty("allowed_origins").GetArrayLength() == 1
                && root.GetProperty("allowed_origins")[0].GetString() == BrowserOrigin
                && string.Equals(root.GetProperty("path").GetString(), executable, StringComparison.OrdinalIgnoreCase)
                ? BridgeState.Installed : BridgeState.Partial;
        }

        private static Version? ReadVersion(string folder)
        {
            try
            {
                var path = Path.Combine(folder, HostFile);
                return File.Exists(path) ? System.Reflection.AssemblyName.GetAssemblyName(path).Version : null;
            }
            catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        internal static bool NeedsUpdate(Version? installed, Version? available, bool managed)
        {
            return installed != null && available != null
                && (installed < available || (!managed && installed == available));
        }

        private static bool IsCleanupRegistered()
        {
            var marker = Path.Combine(Managed, "cleanup.txt");
            return File.Exists(marker) && File.ReadAllText(marker) == Windows.ApplicationModel.Package.Current.Id.FullName;
        }

        internal static void Start(ILogger? logger)
        {
            Startup = UpdateAsync(logger);
        }

        private static async Task UpdateAsync(ILogger? logger)
        {
            try
            {
                if (Windows.ApplicationModel.Package.Current.Id.FamilyName != "Skarledd.Kunai_t05qxqj0r0xz2"
                    || GetState() != BridgeState.Installed)
                {
                    return;
                }

                if (!NeedsUpdate(InstalledVersion, BundledVersion, IsCleanupRegistered()))
                {
                    return;
                }

                logger?.LogInformation("Updating BrowserBridge to {Version}.", BundledVersion);
                await ConfigureAsync(false);
                logger?.LogInformation("BrowserBridge updated. Cleanup registered: {Linked}", IsCleanupRegistered());
            }
            catch (Exception ex)
            {
                Failure = "UpdateFailed";
                logger?.LogWarning(ex, "BrowserBridge maintenance failed.");
            }
        }

        internal static async Task ConfigureAsync(bool remove)
        {
            var setup = Path.Combine(AppContext.BaseDirectory, "Browser", "Kunai.BridgeSetup.exe");
            // Explorer launches the helper outside the MSIX container so the browsers see its registry writes.
            using var identity = WindowsIdentity.GetCurrent();
            var name = "Kunai.BridgeSetup." + identity.User!.Value;
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                ArgumentList = { setup },
                UseShellExecute = false,
            }) ?? throw new InvalidOperationException();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await pipe.WaitForConnectionAsync(timeout.Token);
            await pipe.WriteAsync(new byte[] { remove ? (byte)1 : (byte)0 }, timeout.Token);
            var reply = new byte[1];
            await pipe.ReadExactlyAsync(reply, timeout.Token);
            if (reply[0] != 1 || GetState() != (remove ? BridgeState.Absent : BridgeState.Installed))
            {
                throw new IOException("BrowserBridge configuration failed.");
            }

            Failure = !remove && !IsCleanupRegistered() ? "Unlinked" : null;
        }
    }
}
