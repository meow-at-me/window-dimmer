using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using static WindowDimmer.Native;

namespace WindowDimmer;

// A 1:1 color effect hosted inside the existing click-through layer. The display's
// brightness, gamma ramp and the target process are never changed.
internal sealed class Lightness : IDisposable
{
    [DllImport("Magnification.dll")] private static extern bool MagInitialize();
    [DllImport("Magnification.dll")] private static extern bool MagUninitialize();
    [DllImport("Magnification.dll")] private static extern bool MagSetWindowSource(nint window, Rect source);
    [DllImport("Magnification.dll")] private static extern bool MagSetColorEffect(nint window, [In] float[] matrix);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(nint window, nint rect, bool erase);

    private static int _users;
    private readonly nint _host;
    private readonly nint _control;
    private readonly DispatcherTimer _redraw = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(33) };
    private Rect _frame;
    private bool _disposed;

    public Lightness(nint host)
    {
        _host = host;
        if (_users == 0 && !MagInitialize()) throw new Win32Exception();
        _users++;
        try
        {
            _control = CreateWindowEx(0, "Magnifier", "", 0x50000000,
                0, 0, 1, 1, host, 0, GetModuleHandle(null), 0);
            // Blend the enhanced copy with the real window. Black and white stay
            // unchanged. Midtones get the largest lift, with no added white veil.
            float[] matrix = {
                2, 0, 0, 0, 0,
                0, 2, 0, 0, 0,
                0, 0, 2, 0, 0,
                0, 0, 0, 1, 0,
                0, 0, 0, 0, 1
            };
            if (_control == 0 || !MagSetColorEffect(_control, matrix)) throw new Win32Exception();
            _redraw.Tick += (_, _) =>
            {
                if (!IsWindowVisible(_host)) { _redraw.Stop(); return; }
                InvalidateRect(_control, 0, false);
            };
        }
        catch { Dispose(); throw; }
    }

    public bool Align(Rect frame)
    {
        if (_frame != frame || !_redraw.IsEnabled)
        {
            if (!SetWindowPos(_control, 0, 0, 0, frame.Width, frame.Height, NoZOrder | NoActivate) ||
                !MagSetWindowSource(_control, frame)) return false;
            _frame = frame;
            InvalidateRect(_control, 0, true);
            _redraw.Start();
        }
        return true;
    }

    public void Stop() => _redraw.Stop();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        if (_control != 0 && GetAncestor(_control, 1) == _host) DestroyWindow(_control);
        if (--_users == 0) MagUninitialize();
    }
}
