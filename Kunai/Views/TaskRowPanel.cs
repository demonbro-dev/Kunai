using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Kunai.Views
{
    // The available size depends on pane placement, DPI and localization. Measure the
    // actual labels so a longer command can flow to a second row without clipping.
    public sealed partial class TaskRowPanel : Panel
    {
        public double Spacing { get; set; } = 8;

        protected override Size MeasureOverride(Size availableSize) => LayoutRows(availableSize.Width, false);

        protected override Size ArrangeOverride(Size finalSize)
        {
            LayoutRows(finalSize.Width, true);
            return finalSize;
        }

        private Size LayoutRows(double width, bool arrange)
        {
            double x = 0, y = 0, height = 0, used = 0;
            foreach (var child in Children)
            {
                if (child.Visibility == Visibility.Collapsed)
                {
                    continue;
                }

                if (!arrange)
                {
                    child.Measure(new Size(width, double.PositiveInfinity));
                }

                var search = child is AutoSuggestBox;
                var required = search ? Math.Min(180, width) : child.DesiredSize.Width;
                if (x > 0 && x + required > width)
                {
                    x = 0;
                    y += height + 4;
                    height = 0;
                }

                var itemWidth = search && double.IsFinite(width) ? width - x : required;
                if (arrange)
                {
                    child.Arrange(new Rect(x, y, itemWidth, child.DesiredSize.Height));
                }

                height = Math.Max(height, child.DesiredSize.Height);
                used = Math.Max(used, x + itemWidth);
                x += itemWidth + Spacing;
            }

            return new Size(used, y + height);
        }
    }
}
