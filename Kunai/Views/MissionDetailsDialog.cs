using Kunai.Localization;
using Kunai.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Kunai.Views
{
    /// <summary>
    /// Read-only details for one mission: where it comes from, where it goes, how far it got,
    /// the validator the checkpoint belongs to, and the SHA-256 of a finished file.
    /// </summary>
    internal static class MissionDetailsDialog
    {
        public static async Task ShowAsync(XamlRoot xamlRoot, DownloadMission mission)
        {
            var panel = new StackPanel { Spacing = 10 };

            var rows = new List<Action>();
            void AddRow(string labelKey, Func<string?> value, bool monospace = false)
            {
                var label = new TextBlock
                {
                    Text = Loc.Get(labelKey),
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Top,
                };

                var content = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    VerticalAlignment = VerticalAlignment.Top,
                };

                if (monospace)
                {
                    content.FontFamily = new FontFamily("Consolas");
                }

                var row = new Grid { ColumnSpacing = 16 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(label, 0);
                Grid.SetColumn(content, 1);
                row.Children.Add(label);
                row.Children.Add(content);
                panel.Children.Add(row);
                rows.Add(() =>
                {
                    var text = value();
                    text = string.IsNullOrWhiteSpace(text) ? "—" : text;
                    if (content.Text != text)
                    {
                        content.Text = text;
                    }
                });
            }

            if (mission.State != MissionState.Completed && !mission.IsDemo)
            {
                panel.Children.Add(new SpeedChart { History = mission.SpeedHistory });
                var map = new ChunkMap();
                panel.Children.Add(map);
                rows.Add(() => map.Refresh(mission));
            }

            AddRow("Details_FileName", () => mission.FileName);
            AddRow("Details_Url", () => mission.SourceUri);
            AddRow("Details_Path", () => mission.TargetPath);
            AddRow("Details_State", () => mission.StatusText);
            AddRow("Details_Progress", () => mission.SizeText);
            AddRow("Details_AverageSpeed", () => mission.AverageSpeedText);
            AddRow("Details_Chunks", () => mission.ChunkDone.Length == 0 ? null :
                Loc.Format("Details_ChunksValue", mission.ChunkDone.Count(done => done), mission.ChunkDone.Length));
            AddRow("Details_Validator", () => mission.Validator);
            if (mission.SpeedLimitBytesPerSecond > 0)
            {
                AddRow("Details_Limit", () => Loc.Format("Mission_Speed", DownloadMission.FormatBytes(mission.SpeedLimitBytesPerSecond)));
            }

            if (mission.StartAt.HasValue || mission.PauseAt.HasValue)
            {
                AddRow("Details_Schedule", () => $"{mission.StartAt?.ToLocalTime().ToString("g") ?? "—"} → {mission.PauseAt?.ToLocalTime().ToString("g") ?? "—"}");
            }

            if (mission.ExpectedSha256.Length > 0)
            {
                AddRow("Details_ExpectedHash", () => mission.ExpectedSha256, monospace: true);
                AddRow("Details_Verification", () => mission.Sha256.Length == 0 ? null :
                    Loc.Get(mission.Sha256.Equals(mission.ExpectedSha256, StringComparison.OrdinalIgnoreCase)
                        ? "Details_HashVerified" : "Mission_HashMismatch"));
            }

            AddRow("Details_Sha256", () => mission.State == MissionState.Completed && string.IsNullOrEmpty(mission.Sha256)
                ? Loc.Get("Details_ShaPending") : mission.Sha256, monospace: true);
            AddRow("Details_Failure", () => mission.FailureReason);
            AddRow("Details_CompletedAt", () => mission.CompletedAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? string.Empty);

            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = Loc.Get("Details_Title"),
                CloseButtonText = Loc.Get("Details_Close"),
                DefaultButton = ContentDialogButton.Close,
                Content = new ScrollViewer
                {
                    Content = panel,
                    MaxHeight = 520,
                    MaxWidth = 640,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    HorizontalScrollMode = ScrollMode.Disabled,
                },
            };

            rows.ForEach(refresh => refresh());
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) => rows.ForEach(refresh => refresh());
            timer.Start();
            try
            {
                await dialog.ShowAsync();
            }
            finally
            {
                timer.Stop();
            }
        }
    }
}
