using Kunai.Infrastructure;
using Kunai.Localization;
using Kunai.Models;
using Kunai.Services;
using Kunai.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Kunai.Views
{
    internal static class NewDownloadDialog
    {
        private static AppSettings Settings => App.Services.GetRequiredService<ISettingsService>().Current;

        private static string DefaultFolder => string.IsNullOrWhiteSpace(Settings.DownloadPath)
            ? AppPaths.DownloadsFolder
            : Environment.ExpandEnvironmentVariables(Settings.DownloadPath);

        public static async Task ShowAsync(XamlRoot root, DownloadingViewModel viewModel, string? initialLink = null)
        {
            var links = initialLink ?? (Settings.AutoPasteClipboard ? await ClipboardLinksAsync() : string.Empty);
            var form = new DownloadForm(root, links, DefaultFolder);
            while (await form.PromptAsync() is { } options)
            {
                if (await AddAsync(root, viewModel, form.Urls, options))
                {
                    break;
                }

                // A blocked or unavailable folder should not cost the user their pasted batch.
                form.ShowError("NewDialog_FolderError");
            }
        }

        internal static IEnumerable<string> ParseLinks(string input) =>
            input.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(line => Uri.TryCreate(line, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https");

        private static async Task<string> ClipboardLinksAsync()
        {
            try
            {
                var content = Clipboard.GetContent();
                if (content.Contains(StandardDataFormats.Text))
                {
                    var text = (await content.GetTextAsync()).Trim();
                    if (ParseLinks(text).Any())
                    {
                        return text;
                    }
                }
            }
            catch (Exception ex)
            {
                App.Services.GetRequiredService<ILogger<DownloadingPage>>()
                    .LogDebug(ex, "Could not read the clipboard for auto-paste.");
            }

            return string.Empty;
        }

        /// <summary>Shared by the dialog and window drops. A false result allows a folder correction.</summary>
        public static async Task<bool> AddAsync(
            XamlRoot root, DownloadingViewModel viewModel, IReadOnlyList<string> links, DownloadOptions? options = null)
        {
            var downloads = App.Services.GetRequiredService<IDownloadService>();
            var existing = downloads.ActiveMissions.Concat(downloads.CompletedMissions).ToList();
            var fromDrop = options is null;
            try
            {
                options ??= new DownloadOptions(DefaultFolder, null, Settings.CategorizeDownloads);
                options = options with { Folder = Path.GetFullPath(options.Folder) };

                // A redirected Downloads folder can be a slow network share.
                var batch = await Task.Run(() => DownloadBatch.Check(links, options, existing));
                var selected = batch.Links;
                if (batch.Conflicts.Count > 0)
                {
                    var choice = await ConfirmDuplicatesAsync(root, batch, downloads);
                    if (choice == ContentDialogResult.None)
                    {
                        return true;
                    }

                    if (choice == ContentDialogResult.Primary)
                    {
                        options = options with { AllowDuplicates = true };
                    }
                    else
                    {
                        selected = batch.NewLinks;
                    }
                }

                await viewModel.AddMissionsAsync(selected, options, links.Count - selected.Count);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                LogFailure(ex);
                if (fromDrop)
                {
                    viewModel.StatusMessage = Loc.Get("NewDialog_FolderError");
                    viewModel.IsStatusVisible = true;
                }

                return false;
            }
        }

        private static async Task<ContentDialogResult> ConfirmDuplicatesAsync(
            XamlRoot root, DownloadBatch batch, IDownloadService downloads)
        {
            var single = batch.Links.Count == 1 ? batch.Conflicts[0].SameSource : null;
            var resume = single?.CanResume == true && single.State != MissionState.Queued;
            var reveal = single is { State: MissionState.Completed, IsFileMissing: false };
            var secondary = single switch
            {
                null when batch.NewLinks.Count > 0 => Loc.Get("NewDialog_Skip"),
                null => string.Empty,
                _ when reveal => Loc.Get("Menu_OpenFolder"),
                { State: MissionState.Failed } => Loc.Get("Menu_Start"),
                _ when resume => Loc.Get("NewDialog_Resume"),
                _ => Loc.Get("Menu_Details"),
            };

            var body = new StackPanel { Spacing = 12 };
            body.Children.Add(new TextBlock
            {
                Text = Loc.Format("NewDialog_DuplicateHint", batch.Conflicts.Count),
                TextWrapping = TextWrapping.Wrap,
            });

            foreach (var conflict in batch.Conflicts.Take(4))
            {
                var entry = new StackPanel { Spacing = 2 };
                entry.Children.Add(new TextBlock
                {
                    Text = Loc.Get(conflict.SameSource is null ? "NewDialog_SameName" : "NewDialog_SameLink"),
                    Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                });
                entry.Children.Add(new TextBlock
                {
                    Text = conflict.Path,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                });
                body.Children.Add(entry);
            }

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = Loc.Get("NewDialog_DuplicateTitle"),
                Content = new ScrollViewer { Content = body, MaxHeight = 360 },
                PrimaryButtonText = Loc.Get("NewDialog_Keep"),
                SecondaryButtonText = secondary,
                CloseButtonText = Loc.Get("NewDialog_Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Secondary && single is not null)
            {
                if (resume && single.CanResume && downloads.ActiveMissions.Contains(single))
                {
                    await downloads.ResumeMissionAsync(single);
                }
                else if (reveal && File.Exists(single.TargetPath))
                {
                    await downloads.RevealCompletedFileAsync(single);
                }
                else
                {
                    await MissionDetailsDialog.ShowAsync(root, single);
                }

                return ContentDialogResult.None;
            }

            return result;
        }

        private static void LogFailure(Exception ex) =>
            App.Services.GetRequiredService<ILogger<DownloadingPage>>()
                .LogWarning(ex, "Could not use the selected download folder.");
    }
}
