using Kunai.Infrastructure;
using Kunai.Localization;
using Microsoft.UI.Xaml;

namespace Kunai.Views
{
    public sealed partial class SettingsPage
    {
        private async void OnBridgeLoaded(object sender, RoutedEventArgs args)
        {
            if (!BridgeMaintenance.Startup.IsCompleted)
            {
                ShowBridgeProgress("Bridge_Updating");
                await BridgeMaintenance.Startup;
            }

            RefreshBridge();
        }

        private void RefreshBridge(string? message = null)
        {
            BridgeState state;
            try
            {
                state = BridgeMaintenance.GetState();
            }
            catch (Exception)
            {
                state = BridgeState.Partial;
            }

            var installed = state == BridgeState.Installed;
            var absent = state == BridgeState.Absent;
            var version = BridgeMaintenance.InstalledVersion;
            var status = message ?? BridgeMaintenance.Failure;

            BridgeVersion.Visibility = version == null ? Visibility.Collapsed : Visibility.Visible;
            if (version != null)
            {
                BridgeVersion.Text = FormatBridgeVersion(version, installed ? BridgeMaintenance.BundledVersion : null);
            }

            BridgeStatus.Visibility = installed && version != null && status == null
                ? Visibility.Collapsed : Visibility.Visible;
            BridgeStatus.Text = Loc.Get("Bridge_" + (status ?? state.ToString()));
            BridgeInstall.Content = Loc.Get(absent ? "Bridge_Install" : "Bridge_Repair");
            BridgeRemove.Visibility = absent ? Visibility.Collapsed : Visibility.Visible;
            BridgeTest.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
            BridgeInstall.IsEnabled = BridgeRemove.IsEnabled = BridgeTest.IsEnabled = true;
        }

        private static string FormatBridgeVersion(Version version, Version? bundled)
        {
            if (bundled == null)
            {
                return string.Format(Loc.Get("Bridge_Version"), version.ToString(3));
            }

            var resource = version.CompareTo(bundled) switch
            {
                < 0 => "Bridge_Outdated",
                > 0 => "Bridge_Newer",
                _ => "Bridge_Current"
            };
            return string.Format(Loc.Get(resource), version.ToString(3), bundled.ToString(3));
        }

        private void ShowBridgeProgress(string resource)
        {
            BridgeInstall.IsEnabled = BridgeRemove.IsEnabled = BridgeTest.IsEnabled = false;
            BridgeStatus.Visibility = Visibility.Visible;
            BridgeStatus.Text = Loc.Get(resource);
        }

        private async void OnBridgeInstall(object sender, RoutedEventArgs args) => await ConfigureBridgeAsync(false);

        private async void OnBridgeRemove(object sender, RoutedEventArgs args) => await ConfigureBridgeAsync(true);

        private async Task ConfigureBridgeAsync(bool remove)
        {
            ShowBridgeProgress("Bridge_Busy");
            try
            {
                await BridgeMaintenance.ConfigureAsync(remove);
                await BrowserBridge.RestartAsync();
                RefreshBridge();
            }
            catch (Exception)
            {
                RefreshBridge("Error");
            }
        }

        private async void OnBridgeTest(object sender, RoutedEventArgs args)
        {
            ShowBridgeProgress("Bridge_Busy");
            try
            {
                var connected = await BrowserBridge.TestConnectionAsync();
                RefreshBridge(connected ? "Connected" : "Offline");
            }
            catch (Exception)
            {
                RefreshBridge("Offline");
            }
        }
    }
}
