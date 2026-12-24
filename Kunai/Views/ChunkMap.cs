using Kunai.Localization;
using Kunai.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Kunai.Views
{
    // Bound the number of XAML elements even for multi-terabyte downloads. Each tile
    // covers consecutive chunks and fills in proportion to the completed ranges.
    internal sealed partial class ChunkMap : Grid
    {
        private const int Columns = 32;
        private const int Capacity = Columns * 8;
        private readonly List<Rectangle> _tiles = [];
        private int _count;

        public ChunkMap()
        {
            AutomationProperties.SetAutomationId(this, "DownloadChunkMap");
            AutomationProperties.SetName(this, Loc.Get("Details_Chunks"));
            ColumnSpacing = 2;
            RowSpacing = 2;
            IsHitTestVisible = false;
        }

        public void Refresh(DownloadMission mission)
        {
            var chunks = mission.ChunkDone;
            Visibility = chunks.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (chunks.Length == 0)
            {
                return;
            }

            if (_count != chunks.Length)
            {
                _count = chunks.Length;
                Children.Clear();
                ColumnDefinitions.Clear();
                RowDefinitions.Clear();
                _tiles.Clear();
                int count = Math.Min(Capacity, _count);
                var brush = Application.Current.Resources.TryGetValue("AccentTextFillColorPrimaryBrush", out var accent)
                    && accent is Brush themed ? themed : new SolidColorBrush(Microsoft.UI.Colors.DodgerBlue);
                for (int i = 0; i < Math.Min(Columns, count); i++)
                {
                    ColumnDefinitions.Add(new ColumnDefinition());
                }

                for (int i = 0; i < count; i++)
                {
                    if (i % Columns == 0)
                    {
                        RowDefinitions.Add(new RowDefinition { Height = new GridLength(7) });
                    }

                    var tile = new Rectangle
                    {
                        RadiusX = 1.5,
                        RadiusY = 1.5,
                        Fill = brush,
                    };
                    SetRow(tile, i / Columns);
                    SetColumn(tile, i % Columns);
                    _tiles.Add(tile);
                    Children.Add(tile);
                }
            }

            for (int i = 0; i < _tiles.Count; i++)
            {
                var first = (int)((long)i * _count / _tiles.Count);
                var end = (int)((long)(i + 1) * _count / _tiles.Count);
                int done = 0;
                for (int j = first; j < end; j++)
                {
                    if (chunks[j])
                    {
                        done++;
                    }
                }

                _tiles[i].Opacity = 0.16 + 0.84 * done / (end - first);
            }
        }
    }
}
