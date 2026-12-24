using Kunai.Infrastructure;
using Kunai.Localization;
using Kunai.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Kunai.Views
{
    internal static class HeaderPresetDialog
    {
        internal static async Task<HeaderPreset?> EditAsync(XamlRoot root, HeaderPreset? current,
            IReadOnlyList<HeaderPreset> presets)
        {
            var name = new TextBox
            {
                Header = Loc.Get("Preset_Name"),
                Text = current?.Name ?? string.Empty,
                MaxLength = 64,
            };
            var origin = new TextBox
            {
                Header = Loc.Get("Preset_Origin"),
                PlaceholderText = "https://example.com",
                Text = current?.Origin ?? string.Empty,
            };
            var input = new TextBox
            {
                Header = Loc.Get("Preset_Headers"),
                PlaceholderText = Loc.Get("NewDialog_HeadersExample"),
                Text = current is null ? string.Empty : await current.ReadAsync(),
                AcceptsReturn = true,
                IsSpellCheckEnabled = false,
                IsTextPredictionEnabled = false,
                Height = 116,
                TextWrapping = TextWrapping.Wrap,
            };
            AutomationProperties.SetAutomationId(name, "HeaderPresetName");
            AutomationProperties.SetAutomationId(origin, "HeaderPresetOrigin");
            AutomationProperties.SetAutomationId(input, "HeaderPresetHeaders");

            var error = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(name);
            panel.Children.Add(origin);
            panel.Children.Add(new TextBlock
            {
                Text = Loc.Get("Preset_OriginHint"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            });
            panel.Children.Add(input);
            panel.Children.Add(error);
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = Loc.Get(current is null ? "Preset_NewTitle" : "Preset_EditTitle"),
                Content = new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    HorizontalScrollMode = ScrollMode.Disabled,
                    Content = panel,
                },
                PrimaryButtonText = Loc.Get("Preset_Save"),
                CloseButtonText = Loc.Get("NewDialog_Cancel"),
            };

            void ShowError(string reason)
            {
                error.Message = reason;
                error.IsOpen = true;
                error.StartBringIntoView();
            }

            MissionHeaders headers = new();
            var normalized = string.Empty;
            dialog.PrimaryButtonClick += (_, args) =>
            {
                args.Cancel = true;
                if (string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(input.Text))
                {
                    ShowError(Loc.Get("Preset_Required"));
                }
                else if (!HeaderPreset.TryNormalizeOrigin(origin.Text, out normalized))
                {
                    ShowError(Loc.Get("Preset_InvalidOrigin"));
                }
                else if (presets.Any(p => p != current &&
                    (string.Equals(p.Name, name.Text.Trim(), StringComparison.OrdinalIgnoreCase)
                     || (normalized.Length > 0 && string.Equals(p.Origin, normalized, StringComparison.OrdinalIgnoreCase)))))
                {
                    ShowError(Loc.Get("Preset_Duplicate"));
                }
                else if (!MissionHeaders.TryParse(input.Text, out headers, out var line))
                {
                    ShowError(Loc.Format("NewDialog_HeadersInvalid", line));
                }
                else
                {
                    args.Cancel = false;
                }
            };

            while (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                try
                {
                    return new HeaderPreset
                    {
                        Name = name.Text.Trim(),
                        Origin = normalized,
                        ProtectedHeaders = await headers.ProtectAsync() ?? throw new InvalidDataException(),
                    };
                }
                catch (Exception)
                {
                    ShowError(Loc.Get("NewDialog_HeadersProtectionFailed"));
                }
            }

            return null;
        }
    }
}
