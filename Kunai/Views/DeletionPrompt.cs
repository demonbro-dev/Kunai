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
            IReadOnlyList<DownloadMission> missions)
        {
            // Pre-tick when any target is still transferring: those leave a half-written .part
            // behind, which is rarely something the user means to keep.
            var anyInFlight = missions.Any(mission => mission.State == MissionState.Downloading);

            var deleteFile = new CheckBox
            {
                Content = Loc.Get("DeletePrompt_DeleteFile"),
                IsChecked = anyInFlight,
            };

            var body = missions.Count == 1
                ? Loc.Format("DeletePrompt_Body", missions[0].FileName)
                : Loc.Format("DeletePrompt_BodyMany", missions.Count);

            var content = new StackPanel { Spacing = 12 };
            content.Children.Add(new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap });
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
