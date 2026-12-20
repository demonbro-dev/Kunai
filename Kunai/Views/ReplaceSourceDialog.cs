using Kunai.Localization;
using Kunai.Models;
using Kunai.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Kunai.Views
{
    internal static class ReplaceSourceDialog
    {
        internal static async Task ShowAsync(XamlRoot root, DownloadMission mission, IDownloadService service)
        {
            using var cancellation = new CancellationTokenSource();
            var url = new TextBox
            {
                Header = Loc.Get("Details_Url"),
                Text = mission.SourceUri,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 150,
            };
            AutomationProperties.SetAutomationId(url, "ReplacementUrl");
            var message = new InfoBar { IsClosable = false };
            var busy = new ProgressBar { IsIndeterminate = true, Visibility = Visibility.Collapsed };
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock
            {
                Text = mission.FileName,
                TextWrapping = TextWrapping.Wrap,
            });
            panel.Children.Add(url);
            panel.Children.Add(busy);
            panel.Children.Add(message);
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = Loc.Get("Replace_Title"),
                Content = panel,
                PrimaryButtonText = Loc.Get("Replace_Check"),
                CloseButtonText = Loc.Get("NewDialog_Cancel"),
            };

            var restart = false;
            url.TextChanged += (_, _) =>
            {
                restart = false;
                message.IsOpen = false;
                dialog.PrimaryButtonText = Loc.Get("Replace_Check");
            };
            dialog.Closing += (_, _) => cancellation.Cancel();
            dialog.PrimaryButtonClick += async (_, args) =>
            {
                args.Cancel = true;
                dialog.IsPrimaryButtonEnabled = false;
                busy.Visibility = Visibility.Visible;
                url.IsReadOnly = true;
                message.IsOpen = false;
                try
                {
                    var result = await service.ReplaceSourceAsync(mission, url.Text.Trim(), restart, cancellation.Token);
                    if (result == ReplacementResult.Started)
                    {
                        dialog.Hide();
                        return;
                    }

                    restart = result == ReplacementResult.RestartRequired;
                    message.Severity = restart ? InfoBarSeverity.Warning : InfoBarSeverity.Error;
                    message.Message = Loc.Get(result switch
                    {
                        ReplacementResult.RestartRequired => "Replace_Mismatch",
                        ReplacementResult.Unavailable => "Replace_Unavailable",
                        _ => "Replace_Invalid",
                    });
                    dialog.PrimaryButtonText = Loc.Get(restart ? "Replace_Restart" : "Replace_Check");
                    message.IsOpen = true;
                }
                catch (Exception)
                {
                    if (cancellation.IsCancellationRequested)
                    {
                        return;
                    }

                    message.Severity = InfoBarSeverity.Error;
                    message.Message = Loc.Get("Replace_Error");
                    message.IsOpen = true;
                }
                finally
                {
                    busy.Visibility = Visibility.Collapsed;
                    dialog.IsPrimaryButtonEnabled = true;
                    url.IsReadOnly = false;
                }
            };
            await dialog.ShowAsync();
        }
    }
}
