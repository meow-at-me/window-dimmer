using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static WindowDimmer.Native;

namespace WindowDimmer;

// Magnification reads a desktop rectangle. Without exclusions its next image
// can still contain a foreground window that has just moved away. Observe
// paints of our own child control only. Never subclass the source window.
internal sealed class OcclusionFilter(nint host) : NativeWindow, IDisposable
{
    [DllImport("Magnification.dll")]
    private static extern bool MagSetWindowFilterList(nint control, uint mode, int count, [In] nint[] windows);

    private nint[] _installed = [];
    private int _count;
    private nint _source;
    private bool _updating, _failed;
    internal bool Failed => _failed;

    internal bool Bind(nint source, nint control)
    {
        if (_failed || GetAncestor(control, 1) != host) return false;
        if (Handle == 0) AssignHandle(control);
        if (_source == source) return true;
        _source = source;
        _updating = true;
        try
        {
            _failed = !Update();
            return !_failed;
        }
        finally { _updating = false; }
    }

    private bool Update()
    {
        // Keep the common case allocation-free. A changing z-order can form
        // a cycle, so never install a partial list or follow links forever.
        Span<nint> windows = stackalloc nint[128];
        int count = 0, visited = 0;
        for (nint h = GetWindow(_source, Prev); h != 0; h = GetWindow(h, Prev))
        {
            if (h == _source || ++visited > 512) return false;
            if (h == host || !IsWindowVisible(h) || IsIconic(h) || Cloaked(h)) continue;
            if (count == windows.Length) return false;
            windows[count++] = h;
        }
        var active = windows[..count];
        if (active.SequenceEqual(_installed.AsSpan(0, _count))) return true;
        if (_installed.Length < count) _installed = new nint[Math.Max(8, count)];
        active.CopyTo(_installed);
        const uint exclude = 0;
        try
        {
            if (!MagSetWindowFilterList(Handle, exclude, count, _installed)) return false;
        }
        catch (EntryPointNotFoundException) { return false; }
        _count = count;
        return true;
    }

    protected override void WndProc(ref Message m)
    {
        const int paint = 0x000F;
        if (m.Msg == paint && !_updating && !_failed && _source != 0 &&
            IsWindowVisible(host) && GetWindow(_source, Prev) == host)
        {
            _updating = true;
            try
            {
                if (!Update())
                {
                    // Follow will retire this layer through its normal error path.
                    _failed = true;
                    ShowWindow(host, 0);
                }
            }
            finally { _updating = false; }
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Handle != 0) ReleaseHandle();
    }
}
