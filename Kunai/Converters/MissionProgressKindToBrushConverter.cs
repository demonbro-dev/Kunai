using Kunai.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Kunai.Converters
{
    /// <summary>
    /// Maps a mission's resume capability to the progress bar colour:
    /// green when it can resume, amber when the server ignores ranges, red when it failed.
    ///
    /// The WinUI system brushes are preferred so the colours follow the light/dark theme; the
    /// hard-coded values are only a guard for the case where the theme dictionary has not been
    /// merged yet.
    /// </summary>
    public sealed class MissionProgressKindToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            var kind = value is MissionProgressKind typed ? typed : MissionProgressKind.Resumable;

            var key = kind switch
            {
                MissionProgressKind.Resumable => "SystemFillColorSuccessBrush",
                MissionProgressKind.NonResumable => "SystemFillColorCautionBrush",
                MissionProgressKind.Failed => "SystemFillColorCriticalBrush",
                _ => "AccentFillColorDefaultBrush",
            };

            if (Application.Current?.Resources.TryGetValue(key, out var resource) == true
                && resource is Brush themed)
            {
                return themed;
            }

            var fallback = kind switch
            {
                MissionProgressKind.Resumable => Color.FromArgb(255, 15, 123, 15),      // system green
                MissionProgressKind.NonResumable => Color.FromArgb(255, 157, 93, 0),   // system amber
                MissionProgressKind.Failed => Color.FromArgb(255, 196, 43, 28),        // system red
                _ => Color.FromArgb(255, 0, 95, 184),
            };

            return new SolidColorBrush(fallback);
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language) =>
            throw new NotSupportedException();
    }
}
