using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Threading;
using static WindowDimmer.Native;

namespace WindowDimmer;

// A precision wheel may split one notch into several small messages.
internal sealed class WheelSteps
{
    private Target _target;
    private int _delta;
    private long _last;
    public int Take(Target target, int delta, long? timestamp = null)
    {
        long now = timestamp ?? Environment.TickCount64;
        if (_target != target || Math.Sign(delta) != Math.Sign(_delta) || now - _last > 750) Clear();
        _last = now;
        _target = target;
        _delta += delta;
        int steps = _delta / 120;
        _delta %= 120;
        return steps;
    }

    public void Clear() => _delta = 0;
}

internal sealed class Shortcuts : IDisposable
{
    private const int FirstKey = 0x4d00;
    private static readonly uint[] VirtualKeys = [0x21, 0x22, 0x24]; // PageUp, PageDown, Home
    // A message-only HWND receives WM_HOTKEY without starting WPF's renderer.
    private sealed class Listener(Shortcuts owner) : NativeWindow
    {
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0312 && owner.OnHotKey(message.WParam, message.LParam)) return;
            base.WndProc(ref message);
        }
    }

    private readonly Listener _listener;
    private readonly Action<Target, int> _change;
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly Dispatcher _mouse;
    private readonly Thread _thread;
    private readonly MouseProc _mouseProc;
    private readonly WheelSteps _steps = new();
    private Mods _modifiers;
    private Mods _keys;
    private volatile int _revision;
    private nint _hook;
    private bool _middleDown;
    private volatile bool _enabled = true;
    public bool KeyboardReady { get; private set; }
    public bool MouseReady { get; private set; }

    public Shortcuts(Action<Target, int> change)
    {
        _change = change;
        _listener = new Listener(this);
        _listener.CreateHandle(new CreateParams { Parent = -3, Caption = "WindowDimmer.Input" });
        _mouseProc = OnMouse;
        // Keep the low-level mouse callback independent of WPF rendering and icon I/O.
        using var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;
        _thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Dimmer wheel" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait();
        _mouse = dispatcher!;
    }

    public void Configure(Settings settings, bool paused)
    {
        _enabled = !paused;
        _keys = paused ? Mods.None : settings.Keys;
        Unregister();
        KeyboardReady = true;
        if (!paused && settings.Keys != Mods.None)
        {
            for (int i = 0; i < VirtualKeys.Length; i++)
            {
                if (RegisterHotKey(_listener.Handle, FirstKey + i, (uint)settings.Keys, VirtualKeys[i])) continue;
                KeyboardReady = false;
                Unregister();
                break;
            }
        }
        MouseReady = _mouse.Invoke(() =>
        {
            _revision++;
            _modifiers = paused ? Mods.None : settings.Wheel;
            _steps.Clear();
            if (_modifiers == Mods.None)
            {
                StopMouse();
                return true;
            }
            if (_hook == 0) _hook = SetWindowsHookEx(14, _mouseProc, GetModuleHandle(null), 0);
            return _hook != 0;
        });
    }

    private void Unregister()
    {
        for (int i = 0; i < VirtualKeys.Length; i++) UnregisterHotKey(_listener.Handle, FirstKey + i);
    }

    private bool OnHotKey(nint w, nint l)
    {
        int index = (int)w - FirstKey;
        if (_enabled && KeyboardReady && _keys != Mods.None && (uint)index < VirtualKeys.Length
            && ((uint)l & 0xffff) == (uint)_keys && ((uint)l >> 16) == VirtualKeys[index])
        {
            var target = WindowCatalog.Identify(GetForegroundWindow());
            if (target != default) _change(target, index switch { 0 => 5, 1 => -5, _ => 0 });
            return true;
        }
        return false;
    }

    private static bool Pressed(int key) => GetAsyncKeyState(key) < 0;

    private static Mods Held()
    {
        if (Pressed(0x5b) || Pressed(0x5c)) return Mods.None;
        return (Pressed(0x12) ? Mods.Alt : 0) | (Pressed(0x11) ? Mods.Ctrl : 0) |
               (Pressed(0x10) ? Mods.Shift : 0);
    }

    private nint OnMouse(int code, nint message, nint data)
    {
        const int wheel = 0x020A, middleDown = 0x0207, middleUp = 0x0208;
        if (code >= 0 && message == middleUp && _middleDown)
        {
            _middleDown = false;
            return 1;
        }
        if (code >= 0 && _enabled && (message == wheel || message == middleDown))
        {
            if (_modifiers == Mods.None || Held() != _modifiers) _steps.Clear();
            else
            {
                var ev = Marshal.PtrToStructure<MouseEvent>(data);
                int delta = message == middleDown ? 0 : (short)(ev.Data >> 16);
                if (message == wheel && delta == 0) _steps.Clear();
                else if (AdjustAt(ev.Location, delta)) return 1;
            }
        }
        return CallNextHookEx(0, code, message, data);
    }

    internal bool AdjustAt(Point point, int wheelDelta)
    {
        if (!_enabled) return false;
        var target = WindowCatalog.Identify(GetAncestor(WindowFromPoint(point), 2));
        if (target == default) { _steps.Clear(); return false; }
        int delta = 0;
        if (wheelDelta == 0)
        {
            _middleDown = true;
            _steps.Clear();
        }
        else
        {
            delta = 5 * _steps.Take(target, wheelDelta);
            if (delta == 0) return true;
        }
        QueueChange(target, delta);
        return true;
    }

    // A precision wheel may send many fragments per step. Allocate the
    // captured callback only after a full step or middle click is ready.
    private void QueueChange(Target target, int delta)
    {
        int revision = _revision;
        // The hook has already received the wheel event. Queue the adjustment
        // asynchronously ahead of repeated magnifier paints. Never wait here.
        _ui.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            if (_enabled && revision == _revision && target.Alive) _change(target, delta);
        });
    }

    private void StopMouse()
    {
        if (_hook != 0) UnhookWindowsHookEx(_hook);
        _hook = 0;
        _middleDown = false;
    }

    public void Dispose()
    {
        _enabled = false;
        _mouse.Invoke(StopMouse);
        _mouse.BeginInvokeShutdown(DispatcherPriority.Send);
        _thread.Join(1000);
        Unregister();
        _listener.DestroyHandle();
    }
}
