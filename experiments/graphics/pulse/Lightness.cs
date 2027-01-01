using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;
using static WindowDimmer.Native;

namespace WindowDimmer;

// Keep the normal first invalidation. Request up to three more paints during
// the first few milliseconds after restoring the same target. Do not wait for
// the source process, block the input dispatcher, or read any screen pixels.
internal sealed class Lightness : IDisposable
{
    [DllImport("Magnification.dll")] private static extern bool MagInitialize();
    [DllImport("Magnification.dll")] private static extern bool MagUninitialize();
    [DllImport("Magnification.dll")] private static extern bool MagSetWindowSource(nint window, Rect source);
    [DllImport("Magnification.dll")] private static extern bool MagSetColorEffect(nint window, [In] float[] matrix);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(nint window, nint rect, bool erase);
    [DllImport("user32.dll")] private static extern bool GetUpdateRect(nint window, nint rect, bool erase);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);
    [DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(SafeWaitHandle timer, in long due,
        int period, nint callback, nint state, bool resume);
    [DllImport("kernel32.dll")] private static extern bool CancelWaitableTimer(SafeWaitHandle timer);

    private sealed class PulseTimer : WaitHandle
    {
        // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, SYNCHRONIZE | TIMER_MODIFY_STATE.
        // This is an unnamed auto-reset timer. No global clock changes.
        public PulseTimer() => SafeWaitHandle = CreateWaitableTimerExW(0, 0, 2, 0x100002);
    }

    private static bool _initialized;
    private readonly nint _host, _control;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _redraw = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly PulseTimer _timer = new();
    private RegisteredWaitHandle? _wait;
    private int _generation;
    private Rect _frame;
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
        try
        {
            if (!Prepare()) throw new Win32Exception();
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
                if (!IsWindowVisible(_host)) { Stop(); return; }
                InvalidateRect(_control, 0, false);
            };
        }
        catch { Dispose(); throw; }
    }

    public bool Align(Rect frame)
    {
        bool restoring = !_redraw.IsEnabled && _frame != default;
        bool moved = _frame != frame;
        if (moved)
        {
            if ((_frame.Width != frame.Width || _frame.Height != frame.Height) &&
                !SetWindowPos(_control, 0, 0, 0, frame.Width, frame.Height, NoZOrder | NoActivate)) return false;
            if (!MagSetWindowSource(_control, frame)) return false;
            _frame = frame;
        }
        if (moved || !_redraw.IsEnabled)
        {
            InvalidateRect(_control, 0, false);
            _redraw.Start();
            if (restoring && !_timer.SafeWaitHandle.IsInvalid) Arm(++_generation, 0);
        }
        return true;
    }

    private void Arm(int generation, int attempt)
    {
        // Relative units are 100 ns. Nominal offsets from resume are
        // 0.5, 2 and 6 ms. No periodic wakeups or queued bursts.
        long due = attempt switch { 0 => -5_000, 1 => -15_000, _ => -40_000 };
        if (!SetWaitableTimer(_timer.SafeWaitHandle, due, 0, 0, 0, false)) return;
        _wait = ThreadPool.RegisterWaitForSingleObject(_timer, (_, _) =>
        {
            if (!_dispatcher.HasShutdownStarted)
                _dispatcher.BeginInvoke(DispatcherPriority.Background, () => Refresh(generation, attempt));
        }, null, Timeout.Infinite, executeOnlyOnce: true);
    }

    private void Refresh(int generation, int attempt)
    {
        if (_disposed || generation != _generation) return;
        _wait = null;
        if (!_redraw.IsEnabled || !IsWindowVisible(_host) || GetAncestor(_control, 1) != _host) return;

        // Read only the update-region flag of the immediately underlying
        // window, after Shade has positioned the host. An empty update region
        // can also mean BeginPaint has started, so allow a second attempt.
        nint below = GetWindow(_host, 2); // GW_HWNDNEXT
        if (below == 0 || Frame(below) != _frame || IsIconic(below)) return;
        if (attempt == 2 || !GetUpdateRect(below, 0, false)) InvalidateRect(_control, 0, false);
        if (attempt < 2) Arm(generation, attempt + 1);
    }

    public void Stop()
    {
        _redraw.Stop();
        ++_generation;
        if (_wait == null) return;
        CancelWaitableTimer(_timer.SafeWaitHandle);
        _wait.Unregister(null);
        _wait = null;
    }

    internal bool ClearSource()
    {
        Stop();
        _frame = default;
        return SetWindowPos(_control, 0, 0, 0, 1, 1, NoZOrder | NoActivate) &&
            MagSetWindowSource(_control, new Rect(-32000, -32000, -31999, -31999));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _timer.Dispose();
        if (_control != 0 && GetAncestor(_control, 1) == _host) DestroyWindow(_control);
    }
}
