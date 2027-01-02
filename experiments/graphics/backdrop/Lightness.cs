using System;
using System.Runtime.InteropServices;
using static WindowDimmer.Native;

namespace WindowDimmer;

// Fixed-size synthetic sources only. Never linked into a distributable.
internal sealed class Lightness(nint host) : IDisposable
{
    [DllImport("BrushTrial.dll")]
    private static extern int AttachBrush(nint host, nint source, int width, int height, int mode,
        out nint probe, out int stage);
    [DllImport("BrushTrial.dll")]
    private static extern void DetachBrush(nint probe);

    private nint _source, _probe;
    private Rect _frame;

    public bool Align(nint source, Rect frame)
    {
        if (!GetWindowDisplayAffinity(source, out uint mode) || mode != 0) return false;
        if (_probe != 0) return source == _source && frame == _frame;
        var name = new char[64];
        string kind = new(name, 0, GetClassName(source, name, name.Length));
        if (kind is not ("WindowDimmer.LatencyFixture" or "WindowDimmer.TextFixture") ||
            Environment.GetEnvironmentVariable("DIMMER_RUNNER") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            return false;
        int brush = Environment.GetEnvironmentVariable("DIMMER_BRUSH") switch
        {
            "thumbnail" => 0,
            "host" => 1,
            "thumbnail-control" => 2,
            "host-control" => 3,
            "standalone-control" => 4,
            _ => throw new InvalidOperationException("Unknown brush trial")
        };
        int hr = AttachBrush(host, source, frame.Width, frame.Height, brush, out _probe, out int stage);
        if (hr < 0 || _probe == 0)
            throw new InvalidOperationException($"BACKDROP attach stage={stage} HRESULT=0x{hr:X8}");
        _frame = frame;
        _source = source;
        return true;
    }

    public void Stop() { } // No periodic work. The visual belongs to the hidden layer.
    public bool ClearSource() { Dispose(); return true; }
    public void Dispose()
    {
        if (_probe != 0) DetachBrush(_probe);
        _source = _probe = 0;
    }
}
