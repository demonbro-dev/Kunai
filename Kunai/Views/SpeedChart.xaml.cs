using Kunai.Localization;
using Kunai.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Kunai.Views
{
    public sealed partial class SpeedChart : UserControl
    {
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

        internal SpeedHistory? History { get; set; }

        public SpeedChart()
        {
            InitializeComponent();
            _timer.Tick += (_, _) => Refresh();
            Loaded += (_, _) =>
            {
                Refresh();
                _timer.Start();
            };
            Unloaded += (_, _) => _timer.Stop();
            Plot.SizeChanged += (_, _) => Refresh();
        }

        private void Refresh()
        {
            if (History is null || Plot.ActualWidth < 3 || Plot.ActualHeight < 3)
            {
                return;
            }

            var values = History.Snapshot(Environment.TickCount64 / 1000);
            var peak = values.Max();
            Heading.Text = Loc.Format("SpeedChart_Peak", DownloadMission.FormatBytes(peak));
            Current.Text = Loc.Format("Mission_Speed", DownloadMission.FormatBytes(values[^1]));

            var bottom = Plot.ActualHeight - 1;
            var right = Plot.ActualWidth - 1;
            var points = new PointCollection();
            var fill = new PointCollection { new Point(1, bottom) };
            for (var i = 0; i < values.Length; i++)
            {
                var point = new Point(1 + (right - 1) * i / (values.Length - 1),
                    bottom - (bottom - 1) * values[i] / Math.Max(1, peak));
                points.Add(point);
                fill.Add(point);
            }

            fill.Add(new Point(right, bottom));
            Line.Points = points;
            Area.Points = fill;
        }
    }
}
