using System;
using System.Runtime.InteropServices;
using System.Text;

namespace WindowDimmer;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Point(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Rect(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;

        public Rect Intersect(Rect other) => new(Math.Max(Left, other.Left), Math.Max(Top, other.Top),
            Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MonitorInfo
    {
        public int Size;
        public Rect Bounds, Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WindowClass
    {
        public uint Style;
        public WindowProc Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background, Menu;
        public string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseEvent
    {
        public Point Location;
        public uint Data, Flags, Time;
        public nuint ExtraInfo;
    }

    public delegate nint WindowProc(nint window, uint message, nint wParam, nint lParam);
    public delegate bool EnumProc(nint window, nint state);
    public delegate nint MouseProc(int code, nint message, nint data);
    public delegate void EventProc(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time);

    public const uint NoSize = 1, NoMove = 2, NoZOrder = 4, NoActivate = 0x10,
        Show = 0x40, NoOwnerZOrder = 0x200, NoSendChanging = 0x400;
    public const int ExToolWindow = 0x80, ExAppWindow = 0x40000, ExTopmost = 8, ExNoActivate = 0x08000000;
    public const uint Prev = 3;
    public static readonly nint Top = 0, Topmost = -1, NotTopmost = -2;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern nint GetModuleHandle(string? module);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClass(ref WindowClass wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint CreateWindowEx(uint styleEx, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint DefWindowProc(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] public static extern bool ShowWindow(nint window, int cmd);
    [DllImport("user32.dll")] public static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] public static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern nint WindowFromPoint(Point pt);
    [DllImport("user32.dll")] public static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] public static extern nint GetWindow(nint window, uint kind);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    public static int ExStyle(nint hwnd) => (int)GetWindowLongPtr(hwnd, -20);
    public static void MakePassive(nint hwnd) => SetWindowLongPtr(hwnd, -20, ExStyle(hwnd) | ExToolWindow | ExNoActivate | 0x20);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc proc, nint state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint FindWindowEx(nint parent, nint after, string name, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(nint window, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(nint window, [Out] char[] text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(nint window, StringBuilder text, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextLength(nint window);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] public static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] public static extern nint MonitorFromPoint(Point pt, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint SendMessage(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetLayeredWindowAttributes(nint window, uint color, byte alpha, uint flags);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool GetWindowDisplayAffinity(nint hwnd, out uint affinity);
    internal const uint ExcludeFromCapture = 0x11;

    // This applies only to Window Dimmer's own overlay and status popup. On older
    // Windows builds the same value could cause a black rectangle in recordings.
    internal static bool ExcludeOwnLayer(nint hwnd)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) || hwnd == 0) return false;
        if (GetWindowDisplayAffinity(hwnd, out var value) && value == ExcludeFromCapture) return true;
        return SetWindowDisplayAffinity(hwnd, ExcludeFromCapture) &&
            GetWindowDisplayAffinity(hwnd, out value) && value == ExcludeFromCapture;
    }
    [DllImport("user32.dll")] public static extern int SetWindowRgn(nint window, nint region, bool redraw);
    [DllImport("user32.dll")] public static extern int GetWindowRgn(nint window, nint region);
    [DllImport("gdi32.dll")] public static extern nint GetStockObject(int kind);
    [DllImport("gdi32.dll")] public static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll")] public static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] public static extern int OffsetRgn(nint region, int dx, int dy);
    [DllImport("gdi32.dll")] public static extern bool EqualRgn(nint first, nint second);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(nint obj);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out Rect value, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll", SetLastError = true)] public static extern nint SetWinEventHook(uint min, uint max, nint module, EventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(nint hwnd, int id, uint mods, uint key);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern nint SetWindowsHookEx(int type, MouseProc proc, nint module, uint thread);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] public static extern nint CallNextHookEx(nint hook, int code, nint w, nint l);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);

    public static MonitorInfo Monitor(nint handle)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(handle, ref info);
        return info;
    }

    public static bool Cloaked(nint hwnd) =>
        DwmGetWindowAttribute(hwnd, 14, out int value, sizeof(int)) == 0 && value != 0;

    public static Rect Frame(nint hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, 9, out Rect rect, Marshal.SizeOf<Rect>()) != 0)
            GetWindowRect(hwnd, out rect);
        return rect;
    }
}
