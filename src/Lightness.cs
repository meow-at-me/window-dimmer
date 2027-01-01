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
    [DllImport("user32.dll")] private static extern bool UpdateWindow(nint window);

    private static bool _initialized;
    private const uint SizeHidden = NoZOrder | NoActivate | 0x8; // SWP_NOREDRAW until source is bound
    private readonly nint _host;
    private readonly nint _control;
    private readonly DispatcherTimer _redraw = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(33) };
    private Rect _frame;
    private bool _disposed;

    // The magnification runtime belongs to the UI thread. Keep it initialized
    // between adjustments. Each control still dies as soon as its layer goes away.
    internal static bool Prepare()
    {
        if (_initialized) return true;
        try
        {
            if (!MagInitialize()) return false;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        { return false; }
        _initialized = true;
        Dispatcher.CurrentDispatcher.ShutdownStarted += (_, _) =>
        {
            MagUninitialize();
            _initialized = false;
        };
        return true;
    }

    public Lightness(nint host)
    {
        _host = host;
        if (!Prepare()) throw new Win32Exception();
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
        bool moved = _frame != frame;
        if (moved)
        {
            if ((_frame.Width != frame.Width || _frame.Height != frame.Height) &&
                !SetWindowPos(_control, 0, 0, 0, frame.Width, frame.Height, SizeHidden)) return false;
            if (!MagSetWindowSource(_control, frame)) return false;
            _frame = frame;
        }
        // Minimize stops repainting but keeps the control and source. Resume
        // without reallocating the surface when its geometry has not changed.
        if (moved || !_redraw.IsEnabled)
        {
            InvalidateRect(_control, 0, false);
            _redraw.Start();
        }
        return true;
    }

    // On restore the control was invalidated while its host was still hidden.
    // Paint the pending update before draining other window events.
    public void Present() => UpdateWindow(_control);

    public void Stop() => _redraw.Stop();

    internal bool ClearSource()
    {
        Stop();
        _frame = default;
        return SetWindowPos(_control, 0, 0, 0, 1, 1, SizeHidden) &&
            MagSetWindowSource(_control, new Rect(-32000, -32000, -31999, -31999));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        if (_control != 0 && GetAncestor(_control, 1) == _host) DestroyWindow(_control);
    }
}
