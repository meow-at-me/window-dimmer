using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using static WindowDimmer.Native;

namespace WindowDimmer;

// Experiment only. Use a cloaked host to prepare the first visible paint.
// Keep the same source geometry, host alpha, color curve and steady-state timer.
internal sealed class Lightness : IDisposable
{
    [DllImport("Magnification.dll")] private static extern bool MagInitialize();
    [DllImport("Magnification.dll")] private static extern bool MagUninitialize();
    [DllImport("Magnification.dll")] private static extern bool MagSetWindowSource(nint window, Rect source);
    [DllImport("Magnification.dll")] private static extern bool MagSetColorEffect(nint window, [In] float[] matrix);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(nint window, nint rect, bool erase);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RedrawWindow(nint window, nint rect, nint region, uint flags);

    private static bool _initialized;
    private static readonly Rect EmptySource = new(-32000, -32000, -31999, -31999);
    private readonly nint _host;
    private readonly nint _control;
    private readonly DispatcherTimer _redraw = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(33) };
    private Rect _frame;
    private bool _staged;
    private bool _disposed;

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

    private bool SetCloak(int value)
    {
        const int dwmwaCloak = 13;
        if (DwmSetWindowAttribute(_host, dwmwaCloak, ref value, sizeof(int)) != 0) return false;
        _staged = value != 0;
        return true;
    }

    public bool Align(Rect frame)
    {
        bool moved = _frame != frame;
        if (!_redraw.IsEnabled && !_staged && !IsWindowVisible(_host))
        {
            if (!SetCloak(1)) return false;
            // Drop the binding while the old host is still hidden. Reuse the
            // full-size control even if the underlying app changed its content.
            if (_frame != default && !MagSetWindowSource(_control, EmptySource)) return false;
        }
        if (moved)
        {
            if ((_frame.Width != frame.Width || _frame.Height != frame.Height) &&
                !SetWindowPos(_control, 0, 0, 0, frame.Width, frame.Height, NoZOrder | NoActivate)) return false;
            if (!_staged && !MagSetWindowSource(_control, frame)) return false;
            _frame = frame;
        }
        if (!_staged && (moved || !_redraw.IsEnabled))
        {
            InvalidateRect(_control, 0, false);
            _redraw.Start();
        }
        return true;
    }

    // Shade calls this immediately after placing and showing its own host.
    // The child now has a visible parent and final bounds. Ask for a fresh
    // paint even when USER discarded the invalidation posted while hidden.
    public void Present()
    {
        if (!_staged) return;
        const uint invalidate = 1, noErase = 0x20, updateNow = 0x100;
        if (!MagSetWindowSource(_control, _frame) ||
            !RedrawWindow(_control, 0, 0, invalidate | noErase | updateNow) ||
            !SetCloak(0)) throw new Win32Exception();
        _redraw.Start();
    }

    public void Stop()
    {
        _redraw.Stop();
        if (!_staged || _control == 0 || GetAncestor(_control, 1) != _host) return;
        // A failed placement must never expose an unfinished paint.
        if (IsWindowVisible(_host)) ShowWindow(_host, 0);
        SetCloak(0);
    }

    internal bool ClearSource()
    {
        Stop();
        _frame = default;
        return !_staged && SetWindowPos(_control, 0, 0, 0, 1, 1, NoZOrder | NoActivate) &&
            MagSetWindowSource(_control, EmptySource);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        if (_control != 0 && GetAncestor(_control, 1) == _host) DestroyWindow(_control);
    }
}
