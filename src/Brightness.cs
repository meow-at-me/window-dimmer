using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Threading;
using static WindowDimmer.Native;

namespace WindowDimmer;

internal sealed class Brightness : IDisposable
{
    internal const int Maximum = 150;
    private readonly Dictionary<Target, Shade> _shades = new();
    private readonly Func<nint, bool> _exclude;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _repair;
    private readonly EventProc _callback;
    private readonly List<nint> _hooks = new();
    private bool _pending;
    public bool Paused { get; private set; }
    public int Count => _shades.Count;
    public event Action? Changed;
    public event Action<string>? Error;
    public string Warning { get; private set; } = "";

    public Brightness(Func<nint, bool>? exclude = null)
    {
        _exclude = exclude ?? ExcludeOwnLayer;
        _callback = OnWindowEvent;
        _repair = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(260) };
        _repair.Tick += (_, _) => Refresh();
    }

    public int Level(Target target) => _shades.TryGetValue(target, out var shade) ? shade.Level : 100;
    internal nint Overlay(Target target) => _shades.TryGetValue(target, out var shade) ? shade.Handle : 0;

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
                _shades.Add(target, shade = new Shade());
                if (Count == 1) StartTracking();
            }
            else if (!shade.Alive)
            {
                shade.Dispose();
                _shades[target] = shade = new Shade();
            }
            if (shade.Level != level) shade.Set(level);
            if (!CheckExclusion(target, shade)) return;
            shade.Follow(target.Hwnd, Paused);
        }
        catch (Exception error) when (error is Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            Remove(target);
            Warn(level > 100 ? "Windows could not brighten this window. It stays at 100%." :
                "Could not dim this window. Try reopening it.");
            return;
        }
        if (Warning.Length != 0) Warn("");
        Changed?.Invoke();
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
        Remove(target);
        Warn("Windows could not exclude the dimming layer from capture. This window stays at 100%.");
        return false;
    }

    public void SetPaused(bool value)
    {
        Paused = value;
        Refresh();
        Changed?.Invoke();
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

    private void OnWindowEvent(nint hook, uint type, nint hwnd, int id, int child, uint thread, uint time)
    {
        if (Count == 0 || id != 0 || child != 0) return;
        if (type == 0x8001)
        {
            var dead = _shades.Keys.FirstOrDefault(t => t.Hwnd == hwnd);
            if (dead != default) Remove(dead);
            return;
        }
        if (_pending || Paused) return;
        if (type == 0x800B && !_shades.Keys.Any(t => t.Hwnd == hwnd)) return;
        _pending = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            _pending = false;
            Refresh(checkClip: false);
        });
    }

    internal void Refresh(bool checkClip = true)
    {
        foreach (var pair in _shades.ToArray())
        {
            if (!pair.Key.Alive) Remove(pair.Key);
            else if (!pair.Value.Alive) Set(pair.Key, pair.Value.Level);
            else
            {
                if (!Paused && (checkClip || !IsWindowVisible(pair.Value.Handle)) && !CheckExclusion(pair.Key, pair.Value))
                    continue;
                try { pair.Value.Follow(pair.Key.Hwnd, Paused, checkClip); }
                catch (Win32Exception)
                {
                    Remove(pair.Key);
                    Warn("Windows could not refresh the brightness effect. This window is back at 100%.");
                }
            }
        }
    }

    private void Remove(Target target)
    {
        if (!_shades.Remove(target, out var shade)) return;
        shade.Dispose();
        if (Count == 0) StopTracking();
        Changed?.Invoke();
    }

    private void StopTracking()
    {
        _repair.Stop();
        foreach (nint hook in _hooks) UnhookWinEvent(hook);
        _hooks.Clear();
    }

    public void Reset()
    {
        StopTracking();
        foreach (var shade in _shades.Values) shade.Dispose();
        _shades.Clear();
        Paused = false;
        if (Warning.Length != 0) Warn("");
        Changed?.Invoke();
    }

    public void Dispose() => Reset();
}
