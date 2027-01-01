using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static WindowDimmer.Native;

namespace WindowDimmer;

// Experiment only. DWM owns the live thumbnail. The process never reads a pixel.
// Test whether a window wrapper includes that thumbnail in its composition tree.
internal sealed class Lightness : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)] // dwmapi.h uses pshpack1.h
    private struct Thumbnail
    {
        public uint Flags;
        public Rect Destination, Source;
        public byte Opacity;
        public int Visible, ClientOnly;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(nint thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out Point size);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(nint thumbnail, in Thumbnail properties);
    [DllImport("dcomp.dll")] private static extern int DCompositionCreateDevice3(nint renderer, in Guid iid, out nint device);

    private readonly nint _host;
    private readonly Target _proxy;
    private nint _device, _destination, _thumbnail, _source;
    private Rect _frame;
    private bool _showing;
    private const uint Passive = NoActivate | NoOwnerZOrder | NoSendChanging;
    private const int Cloak = 13, IsCloaked = 14;

    public Lightness(nint host)
    {
        _host = host;
        const uint layered = 0x80000, transparent = 0x20, popupBlackRect = 0x80000004;
        nint hwnd = CreateWindowEx(ExToolWindow | ExNoActivate | layered | transparent,
            "Static", "", popupBlackRect, 0, 0, 1, 1, 0, 0, GetModuleHandle(null), 0);
        if (hwnd == 0) throw new Win32Exception();
        _proxy = new Target(hwnd, (uint)Environment.ProcessId, GetWindowThreadProcessId(hwnd, out _));
        try
        {
            if (!SetLayeredWindowAttributes(hwnd, 0, 255, 2) || !ExcludeOwnLayer(hwnd))
                throw new Win32Exception();
            int yes = 1;
            Check(DwmSetWindowAttribute(hwnd, 3, ref yes, sizeof(int))); // no transitions
            Check(DwmSetWindowAttribute(hwnd, Cloak, ref yes, sizeof(int)));
            var desktop = new Guid("5F4633FE-1E08-4CB8-8C75-CE24333F5602");
            Check(DCompositionCreateDevice3(0, desktop, out _device));
        }
        catch { Dispose(); throw; }
    }

    private bool ProtectedProxy() =>
        _proxy.Alive && GetWindowDisplayAffinity(_proxy.Hwnd, out uint affinity) && affinity == ExcludeFromCapture &&
        DwmGetWindowAttribute(_proxy.Hwnd, IsCloaked, out int reason, sizeof(int)) == 0 && (reason & 1) != 0;

    public bool Align(nint target, Rect frame)
    {
        if (!_proxy.Alive || !GetWindowDisplayAffinity(target, out uint affinity) || affinity != 0)
            return Reject("Source unavailable or protected");
        if (_source != 0 && target != _source && !ClearSource()) return false;

        if (!_showing || _frame != frame)
        {
            // HWND_BOTTOM for our cloaked proxy only. Shade still controls the
            // visible host, including clipping, input, z-order and exclusion.
            if (!SetWindowPos(_proxy.Hwnd, 1, frame.Left, frame.Top, frame.Width, frame.Height,
                Passive | Show)) return Reject("Could not place proxy");
            _showing = true;
        }
        if (!ProtectedProxy()) return Reject("Proxy cloak or capture protection unavailable");

        if (_thumbnail == 0)
        {
            Check(DwmRegisterThumbnail(_proxy.Hwnd, target, out _thumbnail));
            _source = target;
        }
        if (_frame != frame)
        {
            Check(DwmQueryThumbnailSourceSize(_thumbnail, out Point size));
            Rect destination = new(0, 0, frame.Width, frame.Height);
            Rect source = destination;
            if (size.X != frame.Width || size.Y != frame.Height)
            {
                // Map the extended frame within the raw window. Never stretch
                // rasterized text or guess how to crop a different aspect ratio.
                if (!GetWindowRect(target, out Rect raw) || raw.Width != size.X || raw.Height != size.Y ||
                    raw.Intersect(frame) != frame) return Reject("Thumbnail is not a 1:1 source");
                source = new Rect(frame.Left - raw.Left, frame.Top - raw.Top,
                    frame.Right - raw.Left, frame.Bottom - raw.Top);
            }
            var properties = new Thumbnail { Flags = 0x1f, Destination = destination, Source = source,
                Visible = 1, Opacity = 255, ClientOnly = 0 };
            Check(DwmUpdateThumbnailProperties(_thumbnail, properties));
            _frame = frame;
        }
        if (_destination == 0) Attach();
        return true;
    }

    // dcomp.h ABI. IDCompositionDesktopDevice and IDCompositionDevice3 both
    // derive from IDCompositionDevice2, whose last slot is 23 (CreateAnimation).
    // Use only the documented methods. No unsafe build flag or graphics package.
    private delegate int Create(nint self, out nint result);
    private delegate int CreateTarget(nint self, nint hwnd, int topmost, out nint result);
    private delegate int Wrap(nint self, nint hwnd, out nint result);
    private delegate int SetObject(nint self, nint value);
    private delegate int SetMatrix(nint self, [In] float[] values);
    private delegate int SetClamp(nint self, int value);
    private delegate int Commit(nint self);

    private static T Method<T>(nint self, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), slot * IntPtr.Size));

    private void Attach()
    {
        nint effects = 0, visual = 0, surface = 0, matrix = 0;
        try
        {
            var iid = new Guid("0987CB06-F916-48BF-8D35-CE7641781BD9"); // IDCompositionDevice3
            Check(Marshal.QueryInterface(_device, ref iid, out effects));
            Check(Method<CreateTarget>(_device, 24)(_device, _host, 1, out _destination));
            Check(Method<Create>(_device, 6)(_device, out visual)); // CreateVisual
            Check(Method<Wrap>(_device, 26)(_device, _proxy.Hwnd, out surface)); // CreateSurfaceFromHwnd
            Check(Method<Create>(effects, 26)(effects, out matrix)); // CreateColorMatrixEffect
            // D2D1_MATRIX_5X4_F, row major. The host blends this clamped
            // result with the actual target at Shade.Alpha(level).
            Check(Method<SetMatrix>(matrix, 4)(matrix, [
                2, 0, 0, 0,
                0, 2, 0, 0,
                0, 0, 2, 0,
                0, 0, 0, 1,
                0, 0, 0, 0
            ]));
            Check(Method<SetClamp>(matrix, 8)(matrix, 1)); // SetClampOutput
            Check(Method<SetObject>(visual, 15)(visual, surface)); // SetContent
            Check(Method<SetObject>(visual, 10)(visual, matrix)); // SetEffect
            Check(Method<SetObject>(_destination, 3)(_destination, visual)); // SetRoot
            Check(Method<Commit>(_device, 3)(_device));
        }
        finally
        {
            Release(ref matrix);
            Release(ref surface);
            Release(ref visual);
            Release(ref effects);
        }
    }

    private static void Release(ref nint pointer)
    {
        if (pointer == 0) return;
        Marshal.Release(pointer);
        pointer = 0;
    }

    private static void Check(int hr, [CallerArgumentExpression(nameof(hr))] string? operation = null)
    {
        if (hr >= 0) return;
        Console.Error.WriteLine($"DWM experiment {operation} failed 0x{hr:X8}");
        throw new Win32Exception(hr, operation);
    }

    private static bool Reject(string reason)
    {
        Console.Error.WriteLine($"DWM experiment stopped. {reason}.");
        return false;
    }

    public void Stop()
    {
        if (_showing && _proxy.Alive) ShowWindow(_proxy.Hwnd, 0);
        _showing = false;
    }

    internal bool ClearSource()
    {
        Stop();
        if (_thumbnail != 0 && DwmUnregisterThumbnail(_thumbnail) < 0) return false;
        _thumbnail = _source = 0;
        _frame = default;
        return _proxy.Alive && SetWindowPos(_proxy.Hwnd, 0, 0, 0, 1, 1, Passive | NoZOrder);
    }

    public void Dispose()
    {
        Stop();
        if (_thumbnail != 0) DwmUnregisterThumbnail(_thumbnail);
        _thumbnail = _source = 0;
        Release(ref _destination);
        Release(ref _device);
        if (_proxy.Alive) DestroyWindow(_proxy.Hwnd);
    }
}
