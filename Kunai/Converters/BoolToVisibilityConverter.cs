using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;

namespace Kunai.Converters
{
    /// <summary>
    /// Maps <see cref="bool"/> to <see cref="Visibility"/>. Used inside data templates, where
    /// an x:Bind function cannot reach the page's code-behind.
    /// </summary>
    public sealed class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) =>
            value is true ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, string language) =>
            value is Visibility.Visible;
    }
}
