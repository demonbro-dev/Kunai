using Kunai.Localization;
using Kunai.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kunai.Views
{
    /// <summary>
    /// Confirmation shown before a mission leaves the list, with an opt-in to delete the payload
    /// as well. The dialog defaults to Cancel because removing a record and deleting a user's
    /// file are different consequences.
    ///
    /// The checkbox is pre-ticked for an in-flight download: it always leaves a half-written
    /// .part behind, and keeping that is rarely what the user means.
    /// </summary>
    internal static class DeletionPrompt
    {
        public static async Task<(bool Confirmed, bool DeleteFile)> ShowAsync(
            XamlRoot xamlRoot,
            DownloadMission mission)
        {
            var deleteFile = new CheckBox
            {
                Content = Loc.Get("DeletePrompt_DeleteFile"),
                IsChecked = mission.State == MissionState.Downloading,
            };

            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock
            {
                Text = Loc.Format("DeletePrompt_Body", mission.FileName),
                TextWrapping = TextWrapping.Wrap,
            });
            content.Children.Add(deleteFile);

            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = Loc.Get("DeletePrompt_Title"),
                PrimaryButtonText = Loc.Get("DeletePrompt_Delete"),
                CloseButtonText = Loc.Get("NewDialog_Cancel"),
                DefaultButton = ContentDialogButton.Close,
                Content = content,
            };

            var result = await dialog.ShowAsync();
            return (result == ContentDialogResult.Primary, deleteFile.IsChecked == true);
        }
    }
}
