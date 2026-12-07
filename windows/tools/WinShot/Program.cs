using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

static class Program
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out RECT r, int size);
    [DllImport("user32.dll")] static extern bool MoveWindow(IntPtr hWnd, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);

    const uint MouseeventLeftDown = 0x0002;
    const uint MouseeventLeftUp = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    static int Main(string[] args)
    {
        if (args.Length >= 1 && args[0] == "--click")
        {
            if (args.Length < 4)
            {
                Console.Error.WriteLine("Usage: WinShot --click <processName> <xInWindow> <yInWindow>");
                return 1;
            }

            return ClickInWindow(args[1], int.Parse(args[2]), int.Parse(args[3]));
        }

        var name = args.Length > 0 ? args[0] : "OpenBoard.Win";
        var outPath = args.Length > 1
            ? args[1]
            : Path.Combine(Path.GetTempPath(), "OpenBoard-shots", $"openboard-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        int? resizeW = null;
        int? resizeH = null;
        for (var i = 2; i + 2 < args.Length; i++)
        {
            if (args[i] == "--size"
                && int.TryParse(args[i + 1], out var w)
                && int.TryParse(args[i + 2], out var h))
            {
                resizeW = w;
                resizeH = h;
                break;
            }
        }

        return Capture(name, outPath, resizeW, resizeH);
    }

    static int Capture(string name, string outPath, int? width, int? height)
    {
        var proc = FindWindowed(name);
        if (proc is null || proc.MainWindowHandle == IntPtr.Zero)
        {
            Console.Error.WriteLine($"No main window for process '{name}'.");
            return 1;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        SetForegroundWindow(proc.MainWindowHandle);
        Thread.Sleep(400);
        GetWindowRect(proc.MainWindowHandle, out var rect);
        if (width is > 0 && height is > 0)
        {
            MoveWindow(proc.MainWindowHandle, 60, 40, width.Value, height.Value, true);
            Thread.Sleep(500);
            GetWindowRect(proc.MainWindowHandle, out rect);
        }
        // The visible frame, without the invisible resize border GetWindowRect includes.
        if (DwmGetWindowAttribute(proc.MainWindowHandle, 9, out var visible, Marshal.SizeOf<RECT>()) == 0) rect = visible;
        int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
        using var bmp = new Bitmap(w, h);
        using (var g = Graphics.FromImage(bmp))
            g.CopyFromScreen(rect.Left, rect.Top, 0, 0, new Size(w, h));
        bmp.Save(outPath, ImageFormat.Png);
        Console.WriteLine(outPath);
        return 0;
    }

    // Skip instances with no window: a tray-minimised copy of the installed app often runs alongside a test build.
    static Process? FindWindowed(string name) =>
        Process.GetProcessesByName(name).FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);

    static int ClickInWindow(string name, int x, int y)
    {
        var proc = FindWindowed(name);
        if (proc is null || proc.MainWindowHandle == IntPtr.Zero)
        {
            Console.Error.WriteLine($"No main window for process '{name}'.");
            return 1;
        }

        SetForegroundWindow(proc.MainWindowHandle);
        Thread.Sleep(300);
        GetWindowRect(proc.MainWindowHandle, out var rect);
        int sx = rect.Left + x, sy = rect.Top + y;
        SetCursorPos(sx, sy);
        Thread.Sleep(50);
        mouse_event(MouseeventLeftDown, 0, 0, 0, UIntPtr.Zero);
        mouse_event(MouseeventLeftUp, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(400);
        return 0;
    }
}