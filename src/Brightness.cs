using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Threading;
using static WindowDimmer.Native;

namespace WindowDimmer;

internal sealed class Brightness : IPanelBrightness
{
    internal const int Maximum = 150;
    private static readonly TimeSpan ActiveInterval = TimeSpan.FromMilliseconds(260);
    private readonly Dictionary<Target, Shade> _shades = new();
    private readonly Func<nint, bool> _exclude;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _repair;
    private DispatcherTimer? _retry;
    private readonly EventProc _callback;
    private readonly List<nint> _hooks = new();
    private bool _pending;
    private Target _pendingTarget;
    private Target[]? _tracked;
    private bool _keepReady;
    private Shade? _ready;
    public bool Paused { get; private set; }
    public int Count => _shades.Count;
    public event Action? Changed;
    public event Action<string>? Error;
    public string Warning { get; private set; } = "";

    public Brightness(Func<nint, bool>? exclude = null)
    {
        _exclude = exclude ?? ExcludeOwnLayer;
        _callback = OnWindowEvent;
        _repair = new DispatcherTimer(DispatcherPriority.Background) { Interval = ActiveInterval };
        _repair.Tick += (_, _) => Refresh(maintenance: true);
    }

    public int Level(Target target) => _shades.TryGetValue(target, out var shade) ? shade.Level : 100;
    internal event Action<Target>? WorkerChanged;

    private void Notify(Target edited = default)
    {
        WorkerChanged?.Invoke(edited);
        Changed?.Invoke();
    }

    internal void CopyLevels(Dictionary<Target, int> levels)
    {
        _dispatcher.VerifyAccess();
        levels.Clear();
        foreach (var (target, shade) in _shades) levels.Add(target, shade.Level);
    }
    internal nint Overlay(Target target) => _shades.TryGetValue(target, out var shade) ? shade.Handle : 0;

    // Creating the native color control can take several hundred milliseconds.
    // Prepare one hidden, untargeted instance when the UI thread becomes idle.
    internal void Prepare()
    {
        if (_keepReady) return;
        _keepReady = true;
        Shade? candidate = null;
        try
        {
            candidate = new Shade();
            candidate.Set(105);
            if (_exclude(candidate.Handle)) _ready = candidate;
        }
        catch (Exception error) when (error is Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        { /* A later adjustment can retry and report the failure in the panel. */ }
        finally { if (_ready == null) candidate?.Dispose(); }
    }

    private Shade Acquire(int level)
    {
        if (level > 100 && _ready is { } ready)
        {
            _ready = null;
            if (ready.Alive) return ready;
            ready.Dispose();
        }
        return new Shade();
    }

    private void Release(Shade shade)
    {
        if (_keepReady && _ready == null && shade.Level > 100 && shade.Alive && shade.Park())
            _ready = shade;
        else shade.Dispose();
    }

    public void Set(Target target, int value)
    {
        if (!target.Alive) { Remove(target); return; }
        int level = Math.Clamp(value, 10, Maximum);
        if (level == 100)
        {
            Remove(target);
            return;
        }
        try
        {
            if (!_shades.TryGetValue(target, out var shade))
            {
                _shades.Add(target, shade = Acquire(level));
                _tracked = null;
                if (Count == 1) StartTracking();
            }
            else if (!shade.Alive || (_keepReady && (shade.Level > 100) != (level > 100)))
            {
                Release(shade);
                _shades[target] = shade = Acquire(level);
            }
            if (shade.Level != level) shade.Set(level);
            if (!CheckExclusion(target, shade)) return;
            // A window can replace or empty its region without resizing.
            shade.Follow(target.Hwnd, Paused);
        }
        catch (Exception error) when (error is Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            Remove(target, reuse: false);
            Warn(level > 100 ? "Windows could not brighten this window. It stays at 100%." :
                "Could not dim this window. Try reopening it.");
            return;
        }
        if (Warning.Length != 0) Warn("");
        Notify(target);
    }

    private void Warn(string message)
    {
        Warning = message;
        Error?.Invoke(message);
    }

    private bool CheckExclusion(Target target, Shade shade)
    {
        // Never show a new layer before Windows has confirmed its exclusion.
        // Recheck on the repair timer and before restoring a hidden layer.
        if (_exclude(shade.Handle)) return true;
        Remove(target, reuse: false);
        Warn("Windows could not exclude the dimming layer from capture. This window stays at 100%.");
        return false;
    }

    public void SetPaused(bool value)
    {
        Paused = value;
        if (!value) _repair.Interval = ActiveInterval;
        Refresh();
        // While explicitly paused only missed destroy events need repair.
        // Resume always refreshes synchronously, including capture protection.
        if (Paused)
        {
            _repair.Interval = TimeSpan.FromSeconds(1);
            foreach (var layer in _shades.Values)
                if (IsWindowVisible(layer.Handle)) { _repair.Interval = ActiveInterval; break; }
        }
        Notify();
    }

    private void StartTracking()
    {
        // OUTOFCONTEXT | SKIPOWNPROCESS. All callbacks run on this dispatcher.
        void Watch(uint first, uint last)
        {
            nint hook = SetWinEventHook(first, last, 0, _callback, 0, 0, 2);
            if (hook != 0) _hooks.Add(hook);
        }
        Watch(3, 3);             // foreground
        Watch(10, 11);           // move/size start and end
        Watch(22, 23);           // minimize start and end
        Watch(0x8001, 0x8004);   // destroy, show, hide, reorder
        Watch(0x800B, 0x800B);   // location
        Watch(0x8017, 0x8018);   // cloak, uncloak
        _repair.Start();
    }

    private Target FindTarget(nint hwnd)
    {
        // Location events arrive for unrelated windows too. Avoid an allocation
        // per callback while a window is moving.
        foreach (var target in _shades.Keys)
            if (target.Hwnd == hwnd) return target;
        return default;
    }

    private void OnWindowEvent(nint hook, uint type, nint hwnd, int id, int child, uint thread, uint time)
    {
        if (Count == 0 || id != 0 || child != 0) return;
        if (type == 0x8001)
        {
            var dead = FindTarget(hwnd);
            if (dead != default) Remove(dead);
            return;
        }
        if (Paused) return;
        var target = FindTarget(hwnd);
        // Keep restoration out of the queue behind unrelated window events.
        // A late location event can be the first one with usable bounds.
        if (target != default && type is 23 or 0x8002 or 0x8018 or 0x800B or 3 &&
            _shades.TryGetValue(target, out var shade) && !IsWindowVisible(shade.Handle) &&
            IsWindowVisible(hwnd) && !IsIconic(hwnd))
            RefreshOne(target, false);

        // Reordering and foreground changes can affect multiple layers.
        if (type is 3 or 0x8004) target = default;
        else if (target == default) return;
        if (_pending)
        {
            if (_pendingTarget != target) _pendingTarget = default;
            return;
        }
        _pending = true;
        _pendingTarget = target;
        _dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _pending = false;
            if (Paused) return;
            if (_pendingTarget == default) Refresh(checkClip: false);
            else RefreshOne(_pendingTarget, false);
        });
    }

    internal void Refresh(bool checkClip = true, bool maintenance = false)
    {
        // The event stream and the repair timer share a stable snapshot.
        // A callback can drop a window while the loop is still running.
        foreach (var target in _tracked ??= [.. _shades.Keys])
        {
            // A repair can land in the same transient frame as a reorder.
            // Input, resume and direct target events never wait on this timer.
            if ((maintenance || !checkClip) && !Paused &&
                _shades.TryGetValue(target, out var layer) && layer.Level > 100 &&
                target.Alive && layer.Alive && layer.WaitForLocation(target.Hwnd))
            {
                // Windows can report temporary bounds for over 30 ms. A real
                // location event proceeds immediately and cancels that target.
                _retry ??= new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Render, RetryRestore, _dispatcher);
                if (!_retry.IsEnabled) _retry.Start();
                continue;
            }
            RefreshOne(target, checkClip);
        }
    }

    private void RetryRestore(object? sender, EventArgs e)
    {
        _retry!.Stop();
        if (Paused) return;
        foreach (var target in _tracked ??= [.. _shades.Keys])
            if (_shades.TryGetValue(target, out var layer) && layer.AwaitingLocation)
                RefreshOne(target, true);
    }

    private void RefreshOne(Target target, bool checkClip)
    {
        if (!_shades.TryGetValue(target, out var shade)) return;
        if (!target.Alive) { Remove(target); return; }
        if (!shade.Alive) { Set(target, shade.Level); return; }
        if (!Paused && (checkClip || !IsWindowVisible(shade.Handle)) && !CheckExclusion(target, shade))
            return;
        try { shade.Follow(target.Hwnd, Paused, checkClip); }
        catch (Win32Exception)
        {
            Remove(target, reuse: false);
            Warn("Windows could not refresh the brightness effect. This window is back at 100%.");
        }
    }

    private void Remove(Target target, bool reuse = true)
    {
        if (!_shades.Remove(target, out var shade)) return;
        _tracked = null;
        if (reuse) Release(shade);
        else shade.Dispose();
        if (Count == 0) StopTracking();
        Notify();
    }

    private void StopTracking()
    {
        _retry?.Stop();
        _repair.Stop();
        foreach (nint hook in _hooks) UnhookWinEvent(hook);
        _hooks.Clear();
    }

    public void Reset()
    {
        StopTracking();
        foreach (var shade in _shades.Values) Release(shade);
        _shades.Clear();
        _tracked = null;
        Paused = false;
        _repair.Interval = ActiveInterval;
        if (Warning.Length != 0) Warn("");
        Notify();
    }

    public void Dispose()
    {
        _keepReady = false;
        _ready?.Dispose();
        _ready = null;
        Reset();
    }
}
