using Kunai.Infrastructure;
using Kunai.Localization;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Kunai.Views
{
    public sealed partial class DownloadingPage
    {
        private void OnMultiSelectSizeChanged(object sender, SizeChangedEventArgs args)
        {
            QueueMenu.Height = args.NewSize.Height;
        }

        private async void OnTransferQueue(object sender, RoutedEventArgs args)
        {
            if (_isDialogOpen || XamlRoot is null)
            {
                return;
            }

            var export = sender is MenuFlyoutItem { Tag: "export" };
            _isDialogOpen = true;
            try
            {
                if (export)
                {
                    await ExportQueueAsync();
                }
                else
                {
                    await ImportQueueAsync();
                }
            }
            catch (Exception)
            {
                ReportTransfer(Loc.Get(export ? "Queue_ExportError" : "Queue_ImportError"));
            }
            finally
            {
                _isDialogOpen = false;
            }
        }

        private async Task ExportQueueAsync()
        {
            var selected = ViewModel.Targets.ToHashSet();
            var missions = ViewModel.Missions.Where(m => !m.IsDemo && (selected.Count == 0 || selected.Contains(m))).ToList();
            var queue = PortableQueue.Capture(missions);
            if (queue.Tasks.Count == 0)
            {
                ReportTransfer(Loc.Get("Queue_NoExport"));
                return;
            }

            var message = Loc.Format("Queue_ExportHint", queue.Tasks.Count, missions.Count - queue.Tasks.Count);
            if (!await QueueTransferPrompt.ConfirmAsync(XamlRoot, queue, "Queue_Export", message))
            {
                return;
            }

            var bytes = queue.Serialize();
            var picker = new FileSavePicker
            {
                SuggestedFileName = "Kunai-Queue",
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            };
            picker.FileTypeChoices.Add(Loc.Get("Queue_File"), new List<string> { ".kunai" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
            if (await picker.PickSaveFileAsync() is { } file)
            {
                await Windows.Storage.FileIO.WriteBytesAsync(file, bytes);
                ReportTransfer(Loc.Format("Queue_Exported", queue.Tasks.Count));
            }
        }

        private async Task ImportQueueAsync()
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".kunai");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
            if (await picker.PickSingleFileAsync() is not { } file)
            {
                return;
            }

            using var stream = await file.OpenStreamForReadAsync();
            if (stream.Length > PortableQueue.MaximumBytes)
            {
                throw new InvalidDataException();
            }

            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes);
            var queue = await Task.Run(() => PortableQueue.Parse(bytes));
            var message = Loc.Format("Queue_ImportHint", queue.Tasks.Count);
            if (!await QueueTransferPrompt.ConfirmAsync(XamlRoot, queue, "Queue_Import", message))
            {
                return;
            }

            var folders = WinUIEx.WindowExtensions.CreateFolderPicker(App.Window);
            folders.FileTypeFilter.Add("*");
            if (await folders.PickSingleFolderAsync() is not { } folder)
            {
                return;
            }

            var downloads = App.Services.GetRequiredService<IDownloadService>();
            var added = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < queue.Tasks.Count; i++)
            {
                if (i > 0 && i % 32 == 0)
                {
                    await Task.Yield();
                }

                var task = queue.Tasks[i];
                if (!seen.Add(DownloadOptions.SourceKey(task.Url)))
                {
                    continue;
                }

                try
                {
                    var created = await downloads.CreateMissionsAsync([task.Url], task.AtDestination(folder.Path));
                    if (created.Count != 0)
                    {
                        added++;
                        if (task.Priority != MissionPriority.Normal)
                        {
                            ViewModel.SetPriority(created, task.Priority);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    // Preserve the number already accepted if the selected drive becomes unavailable.
                    break;
                }
            }

            ReportTransfer(Loc.Format("Queue_Imported", added, queue.Tasks.Count - added));
        }

        private void ReportTransfer(string message)
        {
            ViewModel.StatusMessage = message;
            ViewModel.IsStatusVisible = true;
        }
    }
}
