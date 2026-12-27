using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using System.Security.Principal;
using Kunai.Infrastructure;
using Kunai.Localization;
using Microsoft.UI.Xaml;
using Microsoft.Win32;

namespace Kunai.Views
{
    public sealed partial class SettingsPage
    {
        private const string BrowserHost = "dev.skarledd.kunai";
        private const string BrowserOrigin = "chrome-extension://phdbcghlejcoenoobgjimaaalimhocna/";

        private void OnBridgeLoaded(object sender, RoutedEventArgs args) => RefreshBridge();

        private static string BridgeState()
        {
            var folder = BrowserBridge.Folder;
            var file = Path.Combine(folder, BrowserHost + ".json");
            var executable = Path.Combine(folder, "Kunai.BrowserHost.exe");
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
                return "Absent";
            }

            if (registered != 2 || !File.Exists(executable) || !File.Exists(channel) || !File.Exists(file)
                || !Guid.TryParseExact(File.ReadAllText(channel), "N", out _))
            {
                return "Partial";
            }

            using var data = JsonDocument.Parse(File.ReadAllText(file));
            var root = data.RootElement;
            return root.GetProperty("name").GetString() == BrowserHost
                && root.GetProperty("type").GetString() == "stdio"
                && root.GetProperty("allowed_origins").GetArrayLength() == 1
                && root.GetProperty("allowed_origins")[0].GetString() == BrowserOrigin
                && string.Equals(root.GetProperty("path").GetString(), executable, StringComparison.OrdinalIgnoreCase)
                ? "Installed" : "Partial";
        }

        private void RefreshBridge(string? message = null)
        {
            string state;
            try
            {
                state = BridgeState();
            }
            catch (Exception)
            {
                state = "Partial";
            }

            BridgeStatus.Text = Loc.Get("Bridge_" + (message ?? state));
            BridgeInstall.Content = Loc.Get(state == "Absent" ? "Bridge_Install" : "Bridge_Repair");
            BridgeRemove.Visibility = state == "Absent" ? Visibility.Collapsed : Visibility.Visible;
            BridgeTest.IsEnabled = state == "Installed";
            BridgeInstall.IsEnabled = BridgeRemove.IsEnabled = true;
        }

        private async void OnBridgeInstall(object sender, RoutedEventArgs args) => await ConfigureBridgeAsync(false);

        private async void OnBridgeRemove(object sender, RoutedEventArgs args) => await ConfigureBridgeAsync(true);

        private async Task ConfigureBridgeAsync(bool remove)
        {
            BridgeInstall.IsEnabled = BridgeRemove.IsEnabled = BridgeTest.IsEnabled = false;
            BridgeStatus.Text = Loc.Get("Bridge_Busy");
            try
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
                await BrowserBridge.RestartAsync();
                RefreshBridge(reply[0] == 1 && BridgeState() == (remove ? "Absent" : "Installed") ? null : "Error");
            }
            catch (Exception)
            {
                RefreshBridge("Error");
            }
        }

        private async void OnBridgeTest(object sender, RoutedEventArgs args)
        {
            BridgeInstall.IsEnabled = BridgeRemove.IsEnabled = BridgeTest.IsEnabled = false;
            BridgeStatus.Text = Loc.Get("Bridge_Busy");
            try
            {
                var channel = Guid.ParseExact(File.ReadAllText(Path.Combine(BrowserBridge.Folder, "channel.txt")), "N");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                var token = timeout.Token;
                using var pipe = new NamedPipeClientStream(".", $"Kunai.Browser.{channel:N}",
                    PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(token);
                var ping = JsonSerializer.SerializeToUtf8Bytes(new BrowserRequest { Ping = true }, BrowserJsonContext.Default.BrowserRequest);
                await pipe.WriteAsync(BitConverter.GetBytes(ping.Length), token);
                await pipe.WriteAsync(ping, token);
                var reply = new byte[1];
                await pipe.ReadExactlyAsync(reply, token);
                RefreshBridge(reply[0] == 1 ? "Connected" : "Offline");
            }
            catch (Exception)
            {
                RefreshBridge("Offline");
            }
        }
    }
}
