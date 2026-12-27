using Kunai.Infrastructure;
using Kunai.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kunai.Views
{
    internal static class QueueTransferPrompt
    {
        public static async Task<bool> ConfirmAsync(XamlRoot root, PortableQueue queue, string title, string message)
        {
            var panel = new StackPanel
            {
                Width = 440,
                Spacing = 12,
            };
            panel.Children.Add(new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
            });

            // Display every address before writing it to disk or allowing it to start a download.
            panel.Children.Add(new TextBox
            {
                Text = string.Join(Environment.NewLine, queue.Tasks.Select(t => t.Name is null
                    ? t.Url : $"{t.Name}\n{t.Url}")),
                AcceptsReturn = true,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 260,
            });

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = Loc.Get(title),
                Content = panel,
                PrimaryButtonText = Loc.Get("Queue_Continue"),
                CloseButtonText = Loc.Get("NewDialog_Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
    }
}
