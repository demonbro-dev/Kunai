using Kunai.Infrastructure;
using Kunai.Localization;
using Kunai.Models;
using Kunai.Services;
using Kunai.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace Kunai.Views
{
    internal static class NewDownloadDialog
    {
        private static AppSettings Settings => App.Services.GetRequiredService<ISettingsService>().Current;

        private static string DefaultFolder => string.IsNullOrWhiteSpace(Settings.DownloadPath)
            ? AppPaths.DownloadsFolder
            : Environment.ExpandEnvironmentVariables(Settings.DownloadPath);

        public static async Task ShowAsync(XamlRoot root, DownloadingViewModel viewModel)
        {
            var links = new TextBox
            {
                Header = Loc.Get("NewDialog_Hint"),
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Height = 108,
                PlaceholderText = Loc.Get("NewDialog_Placeholder"),
                Text = Settings.AutoPasteClipboard ? await ClipboardLinksAsync() : string.Empty,
            };
            AutomationProperties.SetAutomationId(links, "NewUrisBox");

            var name = new TextBox { Header = Loc.Get("Details_FileName") };
            AutomationProperties.SetAutomationId(name, "NewFileName");
            var folder = new TextBox { Header = Loc.Get("Details_Path"), Text = DefaultFolder };
            AutomationProperties.SetAutomationId(folder, "NewFolder");
            var browse = new Button
            {
                Content = Loc.Get("NewDialog_Browse"),
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            var destination = new Grid { ColumnSpacing = 8 };
            destination.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            destination.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(browse, 1);
            destination.Children.Add(folder);
            destination.Children.Add(browse);

            var categorize = new CheckBox
            {
                IsChecked = Settings.CategorizeDownloads,
            };
            var headerText = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Height = 100,
                IsSpellCheckEnabled = false,
                IsTextPredictionEnabled = false,
                PlaceholderText = Loc.Get("NewDialog_HeadersExample"),
            };
            AutomationProperties.SetAutomationId(headerText, "NewHeaders");
            AutomationProperties.SetName(headerText, Loc.Get("NewDialog_Headers"));
            var headerPanel = new StackPanel { Spacing = 8 };
            headerPanel.Children.Add(new TextBlock
            {
                Text = Loc.Get("NewDialog_HeadersHint"),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
            });
            headerPanel.Children.Add(headerText);
            var expander = new Expander
            {
                Header = Loc.Get("NewDialog_Headers"),
                Content = headerPanel,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetAutomationId(expander, "NewHeadersExpander");

            var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(links);
            panel.Children.Add(name);
            panel.Children.Add(destination);
            panel.Children.Add(categorize);
            panel.Children.Add(expander);
            panel.Children.Add(error);

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = Loc.Get("NewDialog_Title"),
                PrimaryButtonText = Loc.Get("NewDialog_Start"),
                CloseButtonText = Loc.Get("NewDialog_Cancel"),
                DefaultButton = ContentDialogButton.Primary,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new ScrollViewer
                {
                    Content = panel,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    HorizontalScrollMode = ScrollMode.Disabled,
                },
            };

            void ShowError(string key)
            {
                error.Message = Loc.Get(key);
                error.IsOpen = true;
                error.StartBringIntoView();
            }

            // Only explicit edits override a later Content-Disposition suggestion.
            string? suggestedName = null;
            void RefreshName()
            {
                var valid = ParseLinks(links.Text).Take(2).ToList();
                name.Visibility = valid.Count > 1 ? Visibility.Collapsed : Visibility.Visible;
                var uri = valid.Count == 1 ? new Uri(valid[0]) : null;
                suggestedName = uri is null ? null : DownloadService.SanitizeFileName(uri.LocalPath);
                name.PlaceholderText = suggestedName is not null && DownloadOptions.IsValidFileName(suggestedName)
                    ? suggestedName : Loc.Get("NewDialog_AutoName");
                RefreshCategory();
            }

            void RefreshCategory()
            {
                var label = Loc.Get("NewDialog_Categorize");
                var fileName = name.Text.Length == 0 ? suggestedName : name.Text;
                if (name.Visibility == Visibility.Visible && !string.IsNullOrEmpty(fileName)
                    && DownloadOptions.CategoryFor(fileName) is { } category)
                {
                    label += $" ({category})";
                }

                categorize.Content = label;
            }

            RefreshName();
            links.TextChanged += (_, _) => RefreshName();
            name.TextChanged += (_, _) => RefreshCategory();
            browse.Click += async (_, _) =>
            {
                try
                {
                    var picker = WinUIEx.WindowExtensions.CreateFolderPicker(App.Window);
                    picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
                    picker.FileTypeFilter.Add("*");
                    if (await picker.PickSingleFolderAsync() is { } picked)
                    {
                        folder.Text = picked.Path;
                        error.IsOpen = false;
                    }
                }
                catch (Exception ex)
                {
                    LogFailure(ex);
                    ShowError("NewDialog_FolderError");
                }
            };

            expander.Expanding += (_, _) => links.Height = 70;
            expander.Collapsed += (_, _) => links.Height = 108;
            headerText.TextChanged += (_, _) => error.IsOpen = false;

            MissionHeaders headers = new();
            DownloadOptions? options = null;
            List<string> urls = [];
            dialog.PrimaryButtonClick += (_, e) =>
            {
                e.Cancel = true;
                urls = ParseLinks(links.Text).ToList();
                if (urls.Count == 0)
                {
                    ShowError("Status_NoValidUrls");
                    return;
                }

                string? custom = urls.Count == 1 && name.Text.Length > 0 ? name.Text : null;
                if (custom is not null && !DownloadOptions.IsValidFileName(custom))
                {
                    ShowError("NewDialog_NameError");
                    return;
                }

                var path = Environment.ExpandEnvironmentVariables(folder.Text.Trim());
                if (!Path.IsPathFullyQualified(path))
                {
                    ShowError("NewDialog_FolderError");
                    return;
                }

                if (!MissionHeaders.TryParse(headerText.Text, out headers, out var line))
                {
                    expander.IsExpanded = true;
                    error.Message = Loc.Format("NewDialog_HeadersInvalid", line);
                    error.IsOpen = true;
                    error.StartBringIntoView();
                    return;
                }

                options = new DownloadOptions(path, custom, categorize.IsChecked == true);
                e.Cancel = false;
            };

            while (await dialog.ShowAsync() == ContentDialogResult.Primary && options is not null)
            {
                try
                {
                    options = options with { ProtectedHeaders = await headers.ProtectAsync() };
                }
                catch (Exception)
                {
                    ShowError("NewDialog_HeadersProtectionFailed");
                    continue;
                }

                if (await AddAsync(root, viewModel, urls, options))
                {
                    break;
                }

                // A blocked or unavailable folder should not cost the user their pasted batch.
                ShowError("NewDialog_FolderError");
            }
        }

        private static IEnumerable<string> ParseLinks(string input) =>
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

            var examples = batch.Conflicts.Take(4).Select(c =>
                Loc.Format(c.SameSource is null ? "NewDialog_SameName" : "NewDialog_SameLink", c.Path));
            var body = Loc.Format("NewDialog_DuplicateHint", batch.Conflicts.Count)
                + "\n\n" + string.Join("\n", examples);
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = Loc.Get("NewDialog_DuplicateTitle"),
                Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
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
