using System.Runtime.InteropServices;
using Kunai.Localization;

namespace Kunai.Infrastructure
{
    /// <summary>
    /// The notification-area icon. WinUI has no tray control, so this is the classic
    /// Shell_NotifyIcon on a hidden Win32 window owned by the UI thread. The window exists only
    /// to receive the icon's callback messages and the menu command results.
    /// </summary>
    internal sealed class TrayIcon : IDisposable
    {
        private const int WmApp = 0x8000;
        private const int WmTrayCallback = WmApp + 1;
        private const int IconIdShow = 1;
        private const int IconIdExit = 2;

        private const uint NifMessage = 0x00000001;
        private const uint NifIcon = 0x00000002;
        private const uint NifTip = 0x00000004;
        private const uint NifInfo = 0x00000010;
        private const uint NimAdd = 0x00000000;
        private const uint NimModify = 0x00000001;
        private const uint NimDelete = 0x00000002;

        private const uint ImageIcon = 1;
        private const uint LrLoadFromFile = 0x00000010;

        private const uint MfString = 0x00000000;
        private const uint TpmRightButton = 0x0002;
        private const uint TpmReturnCmd = 0x0100;

        private const int WmLButtonUp = 0x0202;
        private const int WmLButtonDblClk = 0x0203;
        private const int WmRButtonUp = 0x0205;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string? lpszMenuName;
            public string? lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATAW
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;

            public uint uTimeoutOrVersion;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;

            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        private delegate IntPtr WndProcCallback(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private readonly WndProcCallback _wndProc;
        private readonly Action _onShow;
        private readonly Action _onExit;
        private readonly IntPtr _hwnd;
        private readonly IntPtr _hIcon;
        private readonly NOTIFYICONDATAW _iconData;
        private bool _disposed;

        public TrayIcon(string iconPath, string tooltip, Action onShow, Action onExit)
        {
            _onShow = onShow;
            _onExit = onExit;
            _wndProc = WindowProc;

            var hInstance = GetModuleHandleW(null);
            var windowClass = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = hInstance,
                lpszClassName = "KunaiTrayIconWindow",
            };

            if (RegisterClassExW(ref windowClass) == 0)
            {
                throw new InvalidOperationException("RegisterClassEx failed: " + Marshal.GetLastWin32Error());
            }

            _hwnd = CreateWindowExW(0, "KunaiTrayIconWindow", "Kunai", 0, 0, 0, 0, 0,
                IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
            {
                throw new InvalidOperationException("CreateWindowEx failed: " + Marshal.GetLastWin32Error());
            }

            _hIcon = LoadImageW(IntPtr.Zero, iconPath, ImageIcon, 0, 0, LrLoadFromFile);

            _iconData = new NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                hWnd = _hwnd,
                uID = 1,
                uFlags = NifMessage | NifIcon | NifTip,
                uCallbackMessage = WmTrayCallback,
                hIcon = _hIcon,
                szTip = tooltip,
                szInfo = string.Empty,
                szInfoTitle = string.Empty,
            };

            if (!Shell_NotifyIconW(NimAdd, ref _iconData))
            {
                throw new InvalidOperationException("Shell_NotifyIcon failed: " + Marshal.GetLastWin32Error());
            }
        }

        /// <summary>Shows a balloon over the tray icon, e.g. when the window was hidden to it.</summary>
        public void ShowBalloon(string title, string text)
        {
            if (_disposed)
            {
                return;
            }

            var data = _iconData;
            data.uFlags = NifInfo;
            data.szInfoTitle = title;
            data.szInfo = text;
            data.dwInfoFlags = 0x1; // NIIF_INFO
            Shell_NotifyIconW(NimModify, ref data);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            var data = _iconData;
            Shell_NotifyIconW(NimDelete, ref data);
            DestroyWindow(_hwnd);

            if (_hIcon != IntPtr.Zero)
            {
                DestroyIcon(_hIcon);
            }
        }

        private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WmTrayCallback)
            {
                var mouseMessage = (int)(lParam.ToInt64() & 0xFFFF);

                if (mouseMessage is WmLButtonUp or WmLButtonDblClk)
                {
                    _onShow();
                }
                else if (mouseMessage == WmRButtonUp)
                {
                    ShowMenu();
                }

                return IntPtr.Zero;
            }

            return DefWindowProcW(hWnd, msg, wParam, lParam);
        }

        private void ShowMenu()
        {
            var menu = CreatePopupMenu();
            if (menu == IntPtr.Zero)
            {
                return;
            }

            try
            {
                AppendMenuW(menu, MfString, IconIdShow, Loc.Get("Tray_Show"));
                AppendMenuW(menu, MfString, IconIdExit, Loc.Get("Tray_Exit"));

                GetCursorPos(out var point);

                // Required so the menu closes when the user clicks elsewhere.
                SetForegroundWindow(_hwnd);

                var command = TrackPopupMenu(
                    menu, TpmRightButton | TpmReturnCmd, point.X, point.Y, 0, _hwnd, IntPtr.Zero);

                PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);

                if (command == IconIdShow)
                {
                    _onShow();
                }
                else if (command == IconIdExit)
                {
                    _onExit();
                }
            }
            finally
            {
                DestroyMenu(menu);
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowExW(
            uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
            int x, int y, int nWidth, int nHeight,
            IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadImageW(
            IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string lpNewItem);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool DestroyMenu(IntPtr hMenu);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint TrackPopupMenu(
            IntPtr hMenu, uint uFlags, int x, int y, int nReserved, IntPtr hWnd, IntPtr prcRect);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string? lpModuleName);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }
    }
}
