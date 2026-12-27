using Kunai.Localization;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kunai.Views
{
    public sealed partial class SettingsPage
    {
        private async void OnTestRules(object sender, RoutedEventArgs args)
        {
            await RuleTestPrompt.ShowAsync(XamlRoot, App.Services.GetRequiredService<ISettingsService>().Current);
        }

        private async void OnCheckUpdates(object sender, RoutedEventArgs args)
        {
            CheckNow.IsEnabled = false;
            UpdateResult.Visibility = Visibility.Visible;
            UpdateResult.Text = Loc.Get("Update_Checking");
            try
            {
                UpdateResult.Text = await ((MainWindow)App.Window).CheckUpdatesAsync(automatic: false);
            }
            finally
            {
                CheckNow.IsEnabled = true;
            }
        }

        private void OnStatisticsExpanding(Expander sender, ExpanderExpandingEventArgs args)
        {
            App.Statistics.Tick();
            var totals = App.Statistics.Totals;
            var today = DateOnly.FromDateTime(DateTime.Now);
            var attempts = totals.Succeeded + totals.Failed;
            TotalBytesText.Text = DownloadMission.FormatBytes(totals.Bytes);
            OutcomesText.Text = Loc.Format("Stats_Outcomes", totals.Succeeded, totals.Failed);
            SuccessText.Text = attempts == 0 ? "—" : ((double)totals.Succeeded / attempts).ToString("P1");
            DailyBytes.ItemsSource = Enumerable.Range(0, 7).Select(offset =>
            {
                var date = today.AddDays(-offset);
                return new DailyTraffic(date.ToString("d"), DownloadMission.FormatBytes(totals.Days.GetValueOrDefault(date.DayNumber)));
            }).ToList();
        }
    }

    public sealed record DailyTraffic(string Day, string Amount);
}
