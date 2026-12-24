using System.Runtime.InteropServices;
using Kunai.Models;
using Microsoft.Extensions.Logging;

namespace Kunai.Infrastructure
{
    internal enum TaskbarState { None = 0, Indeterminate = 1, Normal = 2, Error = 4, Paused = 8 }

    internal sealed class TaskbarProgress(nint window, ILogger? logger)
    {
        private ITaskbarList3? _shell;
        private TaskbarState _lastState;
        private bool _unavailable;

        internal static (TaskbarState State, ulong Value) Measure(IEnumerable<DownloadMission> missions)
        {
            decimal total = 0, received = 0;
            bool failed = false, paused = false;
            foreach (var mission in missions)
            {
                if (mission.IsDemo)
                {
                    continue;
                }

                switch (mission.State)
                {
                    case MissionState.Downloading:
                        if (mission.TotalBytes <= 0 || mission.IsVerifying)
                        {
                            return (TaskbarState.Indeterminate, 0);
                        }

                        total += mission.TotalBytes;
                        received += Math.Clamp(mission.ReceivedBytes, 0, mission.TotalBytes);
                        break;
                    case MissionState.Failed:
                        failed = true;
                        break;
                    case MissionState.Paused or MissionState.WaitingForNetwork or MissionState.InsufficientSpace:
                        paused = true;
                        break;
                }
            }

            if (total > 0)
            {
                return (TaskbarState.Normal, Math.Max(1UL, (ulong)(received * 1000 / total)));
            }

            return failed ? (TaskbarState.Error, 1000UL) :
                paused ? (TaskbarState.Paused, 1000UL) : (TaskbarState.None, 0UL);
        }

        public void Update(IEnumerable<DownloadMission> missions)
        {
            var (state, value) = Measure(missions);
            if (_unavailable || state == TaskbarState.None && _lastState == state)
            {
                return;
            }

            try
            {
                if (_shell is null)
                {
                    _shell = (ITaskbarList3)new TaskbarList();
                    _shell.HrInit();
                }

                _shell.SetProgressState(window, state);
                if (value != 0)
                {
                    _shell.SetProgressValue(window, value, 1000);
                }

                if (state != _lastState)
                {
                    logger?.LogInformation("Taskbar progress: {State}.", state);
                    _lastState = state;
                }
            }
            catch (Exception ex)
            {
                _unavailable = true;
                logger?.LogWarning(ex, "Taskbar progress is unavailable.");
            }
        }

        [ComImport, Guid("56FDF344-FD6D-11D0-958A-006097C9A090")]
        private class TaskbarList { }

        // The inherited ITaskbarList and ITaskbarList2 slots precede the progress calls.
        [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList3
        {
            void HrInit();
            void AddTab(nint hwnd);
            void DeleteTab(nint hwnd);
            void ActivateTab(nint hwnd);
            void SetActiveAlt(nint hwnd);
            void MarkFullscreenWindow(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
            void SetProgressValue(nint hwnd, ulong completed, ulong total);
            void SetProgressState(nint hwnd, TaskbarState state);
        }
    }
}
