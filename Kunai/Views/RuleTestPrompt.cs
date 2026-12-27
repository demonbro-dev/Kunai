using Kunai.Localization;
using Kunai.Models;
using Kunai.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Kunai.Views
{
    internal static class RuleTestPrompt
    {
        internal static async Task ShowAsync(XamlRoot root, AppSettings settings)
        {
            var link = new TextBox
            {
                Header = Loc.Get("RuleTest_Link"),
                PlaceholderText = "https://example.org/file.zip",
                IsSpellCheckEnabled = false,
            };
            AutomationProperties.SetAutomationId(link, "RuleTestLink");
            var size = new TextBox
            {
                Header = Loc.Get("RuleTest_Size"),
                InputScope = new Microsoft.UI.Xaml.Input.InputScope
                {
                    Names = { new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.Number) },
                },
            };
            AutomationProperties.SetAutomationId(size, "RuleTestSize");
            var name = new TextBox
            {
                Header = Loc.Get("RuleTest_Name"),
            };
            var result = new InfoBar
            {
                IsClosable = false,
            };
            var panel = new StackPanel
            {
                Width = 430,
                Spacing = 12,
                Children = { link, name, size, result },
            };
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = Loc.Get("RuleTest_Title"),
                PrimaryButtonText = Loc.Get("RuleTest_Run"),
                CloseButtonText = Loc.Get("NewDialog_Cancel"),
                Content = new ScrollViewer
                {
                    MaxHeight = 420,
                    Content = panel,
                },
            };
            dialog.PrimaryButtonClick += (_, args) =>
            {
                args.Cancel = true;
                result.IsOpen = true;
                result.Severity = InfoBarSeverity.Error;
                result.Title = Loc.Get("RuleTest_Invalid");
                result.Message = string.Empty;
                long bytes = 0;
                if (!Uri.TryCreate(link.Text.Trim(), UriKind.Absolute, out var uri)
                    || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0
                    || (size.Text.Trim().Length > 0 && (!long.TryParse(size.Text, out bytes) || bytes < 0)))
                {
                    return;
                }

                var file = string.IsNullOrWhiteSpace(name.Text) ? DownloadService.ResolveFileName(uri) : name.Text.Trim();
                var matches = settings.DownloadRules.Select((rule, index) => (rule, number: index + 1))
                    .Where(item => item.rule.Matches(uri, file, bytes)).ToList();
                result.Severity = InfoBarSeverity.Informational;
                result.Title = Loc.Get("RuleTest_None");
                if (matches.Count > 0)
                {
                    var (winner, number) = matches[0];
                    var details = new List<string>();
                    result.Title = Loc.Format("RuleTest_Match", number);
                    if (matches.Count > 1)
                    {
                        result.Severity = InfoBarSeverity.Warning;
                        details.Add(Loc.Format("RuleTest_Conflict", string.Join(", ", matches.Skip(1).Select(m => m.number))));
                    }

                    if (winner.Folder.Length > 0)
                    {
                        details.Add(Environment.ExpandEnvironmentVariables(winner.Folder));
                    }

                    if (winner.LimitKiB > 0)
                    {
                        details.Add(winner.LimitText);
                    }

                    if (winner.Preset.Length > 0)
                    {
                        details.Add(winner.Headers(settings, uri) is null
                            ? Loc.Get("RuleTest_Skipped") : Loc.Format("Form_AutoPreset", winner.Preset));
                    }

                    result.Message = string.Join(Environment.NewLine, details);
                }

                result.StartBringIntoView();
            };
            await dialog.ShowAsync();
        }
    }
}
