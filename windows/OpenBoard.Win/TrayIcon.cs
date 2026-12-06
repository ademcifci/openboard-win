using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace OpenBoard_Win;

/// <summary>The per-user Run entry that launches OpenBoard hidden in the tray at sign-in. The registry is the source of truth.</summary>
internal static class StartWithWindows
{
    public const string MinimizedArg = "--minimized";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "OpenBoard";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void Set(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on)
        {
            key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" {MinimizedArg}");
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}

/// <summary>Notification-area icon: click or "Open" shows the window, "Quit" closes it. Re-adds itself when Explorer restarts. Must be created on the UI thread.</summary>
internal sealed class TrayIcon : IDisposable
{
    private const uint CallbackMessage = 0x8001; // WM_APP + 1
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint NIM_ADD = 0, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    private const uint IMAGE_ICON = 1, LR_LOADFROMFILE = 0x10;
    private const uint TPM_RIGHTBUTTON = 0x2, TPM_RETURNCMD = 0x100;
    private const int OpenCommand = 1, QuitCommand = 2;
    private const uint WM_QUERYENDSESSION = 0x11, WM_ENDSESSION = 0x16, WM_CONTEXTMENU = 0x7B, WM_NULL = 0;
    private const int SM_CXSMICON = 49;

    private delegate nint WndProc(nint hwnd, uint message, nint wParam, nint lParam);

    private readonly WndProc _proc; // held so the native window never calls a collected delegate
    private readonly Action _open;
    private readonly Action _quit;
    private readonly nint _hwnd;
    private readonly nint _icon;
    private readonly uint _taskbarCreated;

    public TrayIcon(Action open, Action quit)
    {
        _open = open;
        _quit = quit;
        _proc = OnMessage;
        var instance = GetModuleHandleW(null);
        var className = "OpenBoardTray";
        var wndClass = new WNDCLASSW
        {
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = instance,
            lpszClassName = className,
        };
        RegisterClassW(ref wndClass);
        _hwnd = CreateWindowExW(0, className, string.Empty, 0, 0, 0, 0, 0, 0, 0, instance, 0); // a hidden top-level window, not message-only: only those get TaskbarCreated and session-end messages
        _icon = LoadImageW(0, Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"), IMAGE_ICON, GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CXSMICON), LR_LOADFROMFILE);
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        Add();
    }

    /// <summary>False if Windows refused the icon; callers must not hide the window to a tray they cannot reach.</summary>
    public bool Added { get; private set; }

    private void Add()
    {
        var data = NewData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _icon;
        data.szTip = "OpenBoard";
        Added = Shell_NotifyIconW(NIM_ADD, ref data);
    }

    public void Dispose()
    {
        var data = NewData();
        Shell_NotifyIconW(NIM_DELETE, ref data);
        DestroyWindow(_hwnd);
    }

    private NOTIFYICONDATAW NewData() =>
        new() { cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(), hWnd = _hwnd, uID = 1 };

    private nint OnMessage(nint hwnd, uint message, nint wParam, nint lParam)
    {
        if (message == CallbackMessage)
        {
            var mouse = (uint)(lParam & 0xFFFF);
            if (mouse == WM_LBUTTONUP)
            {
                _open();
            }
            else if (mouse == WM_RBUTTONUP)
            {
                ShowMenu();
            }

            return 0;
        }

        if (message == WM_QUERYENDSESSION)
        {
            return 1; // agree: Windows Update, installers and sign-out should be able to close us
        }

        if (message == WM_ENDSESSION)
        {
            if (wParam != 0) _quit();
            return 0;
        }

        if (message == WM_CONTEXTMENU)
        {
            ShowMenu();
            return 0;
        }

        if (message == _taskbarCreated)
        {
            Add(); // Explorer restarted and dropped every tray icon
            return 0;
        }

        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        AppendMenuW(menu, 0, OpenCommand, "Open OpenBoard");
        AppendMenuW(menu, 0, QuitCommand, "Quit");
        GetCursorPos(out var point);
        SetForegroundWindow(_hwnd); // without this the menu will not close when you click elsewhere
        var command = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, point.X, point.Y, 0, _hwnd, 0);
        DestroyMenu(menu);
        PostMessageW(_hwnd, WM_NULL, 0, 0); // lets the menu close when you click elsewhere
        if (command == OpenCommand) _open();
        else if (command == QuitCommand) _quit();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSW
    {
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassW(ref WNDCLASSW wndClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint DefWindowProcW(nint hwnd, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadImageW(nint instance, string name, uint type, int width, int height, uint flags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(nint menu, uint flags, nuint id, string text);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint menu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);
}
