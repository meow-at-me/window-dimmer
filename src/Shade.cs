using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using static WindowDimmer.Native;

namespace WindowDimmer;

// A click-through window immediately above its target in the same z-order band.
// No ownership relationship with a different process, no modification of the target.
internal sealed class Shade : IDisposable
{
    private const string ClassName = "WindowDimmer.Shade";
    private static readonly WindowProc Procedure = WndProc;
    private static ushort _class;
    private static readonly nint Module = GetModuleHandle(null);
    private const uint Passive = NoActivate | NoOwnerZOrder | NoSendChanging;
    private Rect _last;
    private bool _square;
    private uint _dpi;
    private Lightness? _lightness;
    private readonly Target _identity;
    public nint Handle { get; private set; }
    public bool Alive => Handle != 0 && _identity.Alive;
    internal bool AwaitingLocation { get; private set; }
    public int Level { get; private set; } = 100;

    private static nint WndProc(nint hwnd, uint message, nint w, nint l) => message switch
    {
        0x0084 => -1, // WM_NCHITTEST, HTTRANSPARENT
        0x0021 => 3,  // WM_MOUSEACTIVATE, MA_NOACTIVATE
        _ => DefWindowProc(hwnd, message, w, l)
    };

    public Shade()
    {
        if (_class == 0)
        {
            var wc = new WindowClass
            {
                Procedure = Procedure, Name = ClassName, Instance = Module,
                Background = GetStockObject(4) // BLACK_BRUSH
            };
            _class = RegisterClass(ref wc);
            if (_class == 0) throw new Win32Exception();
        }
        const uint layered = 0x80000, transparent = 0x20, popup = 0x80000000;
        Handle = CreateWindowEx(ExToolWindow | ExNoActivate | layered | transparent,
            ClassName, "", popup, 0, 0, 1, 1, 0, 0, Module, 0);
        if (Handle == 0) throw new Win32Exception();
        _identity = new Target(Handle, (uint)Environment.ProcessId, GetWindowThreadProcessId(Handle, out _));
        int disableTransitions = 1;
        DwmSetWindowAttribute(Handle, 3, ref disableTransitions, sizeof(int));
    }

    public static byte Alpha(int level) => (byte)((Math.Abs(100 - Math.Clamp(level, 10, Brightness.Maximum)) * 255 + 50) / 100);

    public void Set(int level)
    {
        if ((level > 100) != (_lightness != null)) Hide();
        if (level > 100)
            _lightness ??= new Lightness(Handle);
        else if (_lightness != null)
        {
            _lightness.Dispose();
            _lightness = null;
        }
        if (!SetLayeredWindowAttributes(Handle, 0, Alpha(level), 2)) throw new Win32Exception();
        Level = level;
    }

    public void Hide()
    {
        AwaitingLocation = false;
        _lightness?.Stop();
        if (IsWindowVisible(Handle)) ShowWindow(Handle, 0);
    }

    internal bool Park()
    {
        Hide();
        _last = default;
        return !IsWindowVisible(Handle) && _lightness?.ClearSource() == true &&
            SetWindowPos(Handle, NotTopmost, 0, 0, 1, 1, Passive);
    }

    // A reorder can precede a restored window's actual position. Avoid
    // rebinding the magnifier to a transient rectangle in that narrow gap.
    internal bool WaitForLocation(nint target)
    {
        if (_lightness == null || _last == default || IsWindowVisible(Handle) ||
            !IsWindowVisible(target) || IsIconic(target) || Cloaked(target) || Frame(target) == _last)
            return false;
        AwaitingLocation = true;
        return true;
    }

    public void Follow(nint target, bool paused, bool checkClip = true)
    {
        AwaitingLocation = false;
        if (paused || !IsWindowVisible(target) || IsIconic(target) || Cloaked(target))
        {
            Hide();
            return;
        }

        Rect frame = Frame(target);
        var monitor = MonitorFromWindow(target, 0);
        if (frame.Width < 1 || frame.Height < 1 || monitor == 0)
        {
            Hide();
            return;
        }

        bool isTop = (ExStyle(target) & ExTopmost) != 0;
        bool bandChanged = isTop != ((ExStyle(Handle) & ExTopmost) != 0);
        if (bandChanged)
        {
            // Never promote an ordinary app to topmost, even indirectly.
            if (!SetWindowPos(Handle, isTop ? Topmost : NotTopmost, 0, 0, 0, 0, Passive | NoSize | NoMove))
            {
                Hide();
                return;
            }
        }

        nint previous = GetWindow(target, Prev);
        uint dpi = GetDpiForWindow(Handle);
        bool square = IsZoomed(target) || frame == Monitor(monitor).Bounds;
        bool visible = IsWindowVisible(Handle);
        bool resize = _last.Width != frame.Width || _last.Height != frame.Height;
        if (checkClip || resize || !visible || square != _square || dpi != _dpi)
            Clip(target, frame, square, dpi);
        if (_lightness != null && !_lightness.Align(target, frame))
        {
            Hide();
            throw new Win32Exception();
        }
        if (visible && previous == Handle && frame == _last && square == _square && dpi == _dpi) return;

        uint flags = Passive;
        if (previous == Handle) flags |= NoZOrder;
        else if (previous == 0 || !isTop && (ExStyle(previous) & ExTopmost) != 0)
            previous = isTop ? Topmost : Top;
        if (!visible) flags |= Show;
        if (!SetWindowPos(Handle, previous, frame.Left, frame.Top, frame.Width, frame.Height, flags))
        {
            Hide();
            return;
        }
        _last = frame;
        _square = square;
        _dpi = dpi;
    }

    private void Clip(nint target, Rect rect, bool square, uint dpi)
    {
        nint region = CreateRectRgn(0, 0, 0, 0);
        // NULLREGION (1) represents an explicitly empty window. Only ERROR (0)
        // means there is no custom region and regular frame clipping should apply.
        if (region != 0 && GetWindowRgn(target, region) != 0 && GetWindowRect(target, out var raw))
        {
            OffsetRgn(region, raw.Left - rect.Left, raw.Top - rect.Top);
        }
        else
        {
            if (region != 0) DeleteObject(region);
            region = 0;
            if (!square && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                DwmGetWindowAttribute(target, 33, out int corner, sizeof(int));
                if (corner != 1)
                {
                    int diameter = (int)((corner == 3 ? 8 : 16) * dpi / 96);
                    region = CreateRoundRectRgn(0, 0, rect.Width + 1, rect.Height + 1, diameter, diameter);
                }
            }
        }
        // Shape can change without a resize. Avoid invalidating the layer each
        // heartbeat when the desired and current shapes already match.
        nint current = CreateRectRgn(0, 0, 0, 0);
        if (current != 0)
        {
            bool has = GetWindowRgn(Handle, current) != 0;
            bool same = region == 0 ? !has : has && EqualRgn(region, current);
            DeleteObject(current);
            if (same)
            {
                if (region != 0) DeleteObject(region);
                return;
            }
        }
        // USER32 takes ownership only on success.
        if (SetWindowRgn(Handle, region, true) == 0 && region != 0) DeleteObject(region);
    }

    public void Dispose()
    {
        _lightness?.Dispose();
        if (Alive) DestroyWindow(Handle);
        Handle = 0;
    }
}
