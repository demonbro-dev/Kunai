using Kunai.Localization;
using Kunai.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Kunai.Views
{
    internal static class RuleDialog
    {
        public static async Task<DownloadRule?> EditAsync(
            XamlRoot xamlRoot,
            DownloadRule? existing,
            IReadOnlyList<HeaderPreset> presets)
        {
            var rule = existing ?? new DownloadRule();
            var host = CreateField("Domain", rule.Host);
            var types = CreateField("Types", rule.Extensions);
            var minimum = CreateField("Min", rule.MinimumMiB.ToString());
            var maximum = CreateField("Max", rule.MaximumMiB.ToString());
            var folder = CreateField("Folder", rule.Folder);
            var speed = CreateField("Speed", rule.LimitKiB.ToString());

            var sizes = new Grid { ColumnSpacing = 16 };
            sizes.ColumnDefinitions.Add(new ColumnDefinition());
            sizes.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(maximum, 1);
            sizes.Children.Add(minimum);
            sizes.Children.Add(maximum);

            var picker = new ComboBox
            {
                Header = Loc.Get("Rule_Headers"),
                Description = Loc.Get("Rule_HeadersHint"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            picker.Items.Add(Loc.Get("Rule_None"));
            picker.SelectedIndex = 0;

            foreach (var preset in presets)
            {
                picker.Items.Add(preset.Name);
                if (preset.Name == rule.Preset)
                {
                    picker.SelectedIndex = picker.Items.Count - 1;
                }
            }

            var error = new InfoBar
            {
                Severity = InfoBarSeverity.Error,
                IsClosable = false,
                Message = Loc.Get("Rule_Invalid"),
            };
            var panel = new StackPanel { Width = 460, Spacing = 12 };
            panel.Children.Add(host);
            panel.Children.Add(types);
            panel.Children.Add(sizes);
            panel.Children.Add(folder);
            panel.Children.Add(speed);
            panel.Children.Add(picker);
            panel.Children.Add(error);

            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = Loc.Get("Rule_Title"),
                Content = new ScrollViewer { Content = panel, MaxHeight = 450 },
                PrimaryButtonText = Loc.Get("Form_Save"),
                CloseButtonText = Loc.Get("NewDialog_Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };

            DownloadRule? result = null;
            dialog.PrimaryButtonClick += (_, args) =>
            {
                var domain = host.Text.Trim();
                var destination = folder.Text.Trim();
                var validDomain = Uri.TryCreate("https://" + domain, UriKind.Absolute, out var normalized)
                    && domain.Length > 0 && Uri.CheckHostName(domain) != UriHostNameType.Unknown;
                var hasPreset = picker.SelectedIndex > 0;
                var hasFolder = destination.Length > 0;
                var validFolder = !hasFolder || Path.IsPathFullyQualified(Environment.ExpandEnvironmentVariables(destination));

                if (!int.TryParse(minimum.Text, out var min) || min < 0
                    || !int.TryParse(maximum.Text, out var max) || (max != 0 && max < min)
                    || !int.TryParse(speed.Text, out var limit) || limit < 0
                    || !validFolder
                    || ((domain.Length > 0 || hasPreset) && !validDomain)
                    || (!hasFolder && limit == 0 && !hasPreset))
                {
                    args.Cancel = true;
                    error.IsOpen = true;
                    error.StartBringIntoView();
                    return;
                }

                result = new DownloadRule
                {
                    Host = domain.Length == 0 ? string.Empty : normalized!.IdnHost,
                    Extensions = types.Text.Trim(),
                    MinimumMiB = min,
                    MaximumMiB = max,
                    Folder = destination,
                    LimitKiB = limit,
                    Preset = hasPreset ? presets[picker.SelectedIndex - 1].Name : string.Empty,
                };
            };

            return await dialog.ShowAsync() == ContentDialogResult.Primary ? result : null;
        }

        private static TextBox CreateField(string key, string value)
        {
            var field = new TextBox
            {
                Header = Loc.Get("Rule_" + key),
                Text = value,
                IsSpellCheckEnabled = false,
            };
            AutomationProperties.SetAutomationId(field, "Rule" + key);
            return field;
        }
    }
}
