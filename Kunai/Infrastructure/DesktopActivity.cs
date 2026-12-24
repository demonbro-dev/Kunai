using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Kunai.Infrastructure
{
    internal static class DesktopActivity
    {
        [DllImport("user32.dll")]
        internal static extern uint GetClipboardSequenceNumber();

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int state);

        [DllImport("user32.dll")]
        private static extern nint GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(nint window, out int process);

        internal static bool IsBusy()
        {
            // Windows reports exclusive Direct3D games and presentation mode without inspecting windows.
            if (SHQueryUserNotificationState(out var state) == 0 && state is 3 or 4)
            {
                return true;
            }

            GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
            if (pid <= 0 || pid == Environment.ProcessId)
            {
                return false;
            }

            try
            {
                using var process = Process.GetProcessById(pid);
                return process.ProcessName.ToLowerInvariant() is "zoom" or "teams" or "ms-teams"
                    or "wemeetapp" or "webex" or "ciscocollabhost";
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }

        internal static long Limit(long global, bool busy) =>
            busy ? Math.Min(global > 0 ? global : long.MaxValue, 524288) : global;
    }
}
