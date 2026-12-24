using Kunai.Localization;
using Kunai.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Kunai.Views
{
    internal static class BandwidthWindowPrompt
    {
        public static async Task<BandwidthWindow?> ShowAsync(XamlRoot xamlRoot, BandwidthWindow? current)
        {
            var days = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            days.Items.Add(Loc.Get("Time_Weekday"));
            days.Items.Add(Loc.Get("Time_Weekend"));
            days.SelectedIndex = current?.Weekend == true ? 1 : 0;

            var start = CreateField("Start", FormatMinute(current?.Start ?? 540));
            var end = CreateField("End", FormatMinute(current?.End ?? 1080));
            var speed = CreateField("Cap", (current?.KiB ?? 1024).ToString());
            var error = new InfoBar
            {
                Severity = InfoBarSeverity.Error,
                Message = Loc.Get("Time_Invalid"),
                IsClosable = false,
            };

            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(days);
            content.Children.Add(start);
            content.Children.Add(end);
            content.Children.Add(speed);
            content.Children.Add(error);

            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = Loc.Get("Time_Name"),
                PrimaryButtonText = Loc.Get("Form_Save"),
                CloseButtonText = Loc.Get("NewDialog_Cancel"),
                DefaultButton = ContentDialogButton.Primary,
                Content = new ScrollViewer { Content = content, MaxHeight = 420 },
            };

            BandwidthWindow? result = null;
            dialog.PrimaryButtonClick += (_, args) =>
            {
                if (!BandwidthWindow.TryMinute(start.Text, out var from)
                    || !BandwidthWindow.TryMinute(end.Text, out var to)
                    || from == to
                    || !int.TryParse(speed.Text, out var cap)
                    || cap < 1)
                {
                    args.Cancel = true;
                    error.IsOpen = true;
                    error.StartBringIntoView();
                    return;
                }

                result = new BandwidthWindow(days.SelectedIndex == 1, from, to, cap);
            };

            return await dialog.ShowAsync() == ContentDialogResult.Primary ? result : null;
        }

        private static TextBox CreateField(string name, string text)
        {
            var input = new TextBox
            {
                Header = Loc.Get("Time_" + name),
                Text = text,
            };
            AutomationProperties.SetAutomationId(input, "Time" + name);
            return input;
        }

        private static string FormatMinute(int value) => $"{value / 60:00}:{value % 60:00}";
    }
}
