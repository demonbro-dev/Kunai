using Kunai.Localization;
using Kunai.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace Kunai.Views
{
    public sealed partial class DownloadingPage
    {
        private DownloadMission[] _draggedMissions = [];
        private Border? _dropMarker;

        private MenuFlyoutSubItem CreatePriorityMenu(DownloadMission[] targets)
        {
            var menu = new MenuFlyoutSubItem
            {
                Text = Loc.Get("QueuePriority_Menu"),
                Icon = new FontIcon { Glyph = "\uE8CB" },
                IsEnabled = targets.Length > 0 && !targets.Any(m => m.IsDemo),
            };

            foreach (var priority in new[] { MissionPriority.High, MissionPriority.Normal, MissionPriority.Low })
            {
                var item = new RadioMenuFlyoutItem
                {
                    GroupName = "QueuePriority",
                    Text = Loc.Get($"QueuePriority_{priority}"),
                    IsChecked = targets.All(m => m.Priority == priority),
                };
                item.Click += (_, _) => ViewModel.SetPriority(targets, priority);
                menu.Items.Add(item);
            }

            return menu;
        }

        private void OnQueueDragStarting(object sender, DragItemsStartingEventArgs e)
        {
            var rows = e.Items.OfType<DownloadMission>().ToArray();
            if (rows.Length == 0 || rows.Any(m => m.IsDemo))
            {
                e.Cancel = true;
                return;
            }

            // Keep the selection in-process. A drag outside the app must not share a link.
            _draggedMissions = rows;
            e.Data.RequestedOperation = DataPackageOperation.Move;
            e.Data.SetData("Kunai.Queue", "Move");
        }

        private void OnQueueDragOver(object sender, DragEventArgs e) => HandleQueueDrag(e, drop: false);

        private void OnQueueDrop(object sender, DragEventArgs e) => HandleQueueDrag(e, drop: true);

        private void HandleQueueDrag(DragEventArgs e, bool drop)
        {
            // Browser link drops still bubble to the window. A native ListView reorder
            // would only move rows in VisibleMissions, which may be filtered.
            if (_draggedMissions.Length == 0)
            {
                return;
            }

            e.Handled = true;
            ClearDropMarker();
            // AllowDrop belongs to the list, so the routed source can be the whole
            // control instead of a child of the hovered row.
            var item = FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)
                ?? VisualTreeHelper.FindElementsInHostCoordinates(e.GetPosition(null), MissionsList)
                    .OfType<ListViewItem>().FirstOrDefault();
            if (item?.Content is not DownloadMission anchor || anchor.IsDemo || _draggedMissions.Contains(anchor))
            {
                e.AcceptedOperation = DataPackageOperation.None;
                return;
            }

            e.AcceptedOperation = DataPackageOperation.Move;
            var after = e.GetPosition(item).Y >= item.ActualHeight / 2;
            if (drop)
            {
                ViewModel.MoveBeside(_draggedMissions, anchor, after);
                return;
            }

            if (item.ContentTemplateRoot is FrameworkElement root
                && root.FindName("QueueInsertionMarker") is Border marker)
            {
                _dropMarker = marker;
                marker.VerticalAlignment = after ? VerticalAlignment.Bottom : VerticalAlignment.Top;
                marker.Visibility = Visibility.Visible;
            }

            if (e.DragUIOverride is { } dragUI)
            {
                dragUI.Caption = Loc.Format(after ? "QueueDrop_After" : "QueueDrop_Before", anchor.PriorityText);
                dragUI.IsCaptionVisible = true;
            }
        }

        private void OnQueueDragLeave(object sender, DragEventArgs e) => ClearDropMarker();

        private void OnQueueDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs e)
        {
            _draggedMissions = [];
            ClearDropMarker();
        }

        private void ClearDropMarker()
        {
            if (_dropMarker is not null)
            {
                _dropMarker.Visibility = Visibility.Collapsed;
                _dropMarker = null;
            }
        }
    }
}
