# Dot-source after Compare-Engines has copied the original sources.
function Set-RedrawTimer {
    param([Parameter(Mandatory)][string]$Base)
    $ErrorActionPreference = 'Stop'
    if ($env:GITHUB_ACTIONS -ne 'true' -or $env:DIMMER_RUNNER -ne 'github-hosted' -or
        $env:RUNNER_OS -ne 'Windows' -or !$env:GITHUB_WORKSPACE) { throw 'Hosted Windows only' }
    $workspace = (Get-Item -LiteralPath $env:GITHUB_WORKSPACE).FullName
    $root = (Get-Item -LiteralPath $Base).FullName
    if ($root -ne [IO.Path]::GetFullPath((Join-Path $workspace 'artifacts/variants/nativeclock'))) {
        throw 'Expected the isolated nativeclock variant'
    }
    $src = Get-Item -LiteralPath (Join-Path $root 'src')
    for ($dir = $src; $dir; $dir = $dir.Parent) {
        if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked timer directory' }
        if ($dir.FullName -eq $workspace) { break }
    }
    if (!$dir) { throw 'Timer sources must be inside the workspace' }
    $light = Get-Item -LiteralPath (Join-Path $src.FullName 'Lightness.cs')
    $shade = Get-Item -LiteralPath (Join-Path $src.FullName 'Shade.cs')
    if ($light.LinkType -or $shade.LinkType) { throw 'Linked timer source' }

    function Edit-TimerAnchor([string]$text, [string]$old, [string]$new) {
        $old = $old.ReplaceLineEndings([string][char]10)
        $at = $text.IndexOf($old, [StringComparison]::Ordinal)
        if ($at -lt 0 -or $at -ne $text.LastIndexOf($old, [StringComparison]::Ordinal)) {
            throw "Expected one redraw timer anchor for $old"
        }
        return $text.Replace($old, $new.ReplaceLineEndings([string][char]10))
    }
    $code = (Get-Content -LiteralPath $light.FullName -Raw -Encoding utf8).ReplaceLineEndings([string][char]10)
    $proc = (Get-Content -LiteralPath $shade.FullName -Raw -Encoding utf8).ReplaceLineEndings([string][char]10)
    $fields = @'
    private readonly DispatcherTimer _redraw = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(33) };
'@
    $timer = @'
    [DllImport("user32.dll")] private static extern nuint SetTimer(nint window, nuint id, uint ms, nint callback);
    [DllImport("user32.dll")] private static extern bool KillTimer(nint window, nuint id);
    [ThreadStatic] private static System.Collections.Generic.Dictionary<nint, Lightness>? _running;
    private static long _sequence = 0x57440000;
    private readonly Target _owner;
    private nuint _timer;
    private bool _failed;

    // The shade's sole child is the magnifier created by this instance.
    private bool CurrentChild => _control != 0 && _owner.Alive && GetWindow(_host, 5) == _control &&
        GetAncestor(_control, 1) == _host &&
        GetWindowThreadProcessId(_control, out uint pid) == _owner.ThreadId && pid == _owner.Pid;

    private bool Start()
    {
        if (_timer != 0) return true;
        // KillTimer leaves previously posted messages in the queue. A new
        // generation on every start keeps those out of a restored or reused layer.
        nuint id = (nuint)System.Threading.Interlocked.Increment(ref _sequence);
        if (id == 0 || _host == 0 || !(_running ??= new()).TryAdd(_host, this)) return false;
        if (SetTimer(_host, id, 33, 0) == 0)
        {
            _running.Remove(_host);
            return false;
        }
        _timer = id;
        return true;
    }

    public void Stop()
    {
        nuint id = _timer;
        _timer = 0;
        if (id == 0 || _running == null || !_running.TryGetValue(_host, out var active) || active != this) return;
        _running.Remove(_host);
        if (_owner.Alive && !KillTimer(_host, id)) _failed = true;
    }

    internal static bool Tick(nint host, nuint id)
    {
        if (id == 0 || _running == null || !_running.TryGetValue(host, out var layer) || layer._timer != id)
            return false;
        if (layer._disposed || !IsWindowVisible(host)) layer.Stop();
        else if (!layer.CurrentChild || !IsWindowVisible(layer._control) || !InvalidateRect(layer._control, 0, false))
        {
            layer._failed = true;
            layer.Stop();
        }
        return true;
    }

    internal static nint Destroying(nint host, nint w, nint l)
    {
        if (_running != null && _running.TryGetValue(host, out var layer)) layer.Stop();
        return DefWindowProc(host, 0x0082, w, l);
    }
'@
    $code = Edit-TimerAnchor $code $fields $timer
    $hostInit = @'
        _host = host;
        _owner = new Target(host, (uint)Environment.ProcessId, GetWindowThreadProcessId(host, out _));
        if (!_owner.Alive) throw new Win32Exception();
'@
    $code = Edit-TimerAnchor $code '        _host = host;' $hostInit
    $tick = @'
            _redraw.Tick += (_, _) =>
            {
                if (!IsWindowVisible(_host)) { _redraw.Stop(); return; }
                InvalidateRect(_control, 0, false);
            };
'@
    $code = Edit-TimerAnchor $code $tick ''
    $code = Edit-TimerAnchor $code '    public void Stop() => _redraw.Stop();' ''
    $code = Edit-TimerAnchor $code 'bool moved = _frame != frame;' 'if (_disposed || _failed || !CurrentChild) return false;
        bool moved = _frame != frame;'
    $before = @'
        if (moved || !_redraw.IsEnabled)
        {
            InvalidateRect(_control, 0, false);
            _redraw.Start();
        }
'@
    $after = @'
        if ((moved || _timer == 0) && (!CurrentChild || !InvalidateRect(_control, 0, false) || !Start()))
            return false;
'@
    $code = Edit-TimerAnchor $code $before $after
    $code = Edit-TimerAnchor $code '        _frame = default;' '        if (_disposed || _failed || !CurrentChild) return false;
        _frame = default;'
    $code = Edit-TimerAnchor $code 'if (_control != 0 && GetAncestor(_control, 1) == _host)' 'if (CurrentChild)'
    $messages = @'
        0x0113 when l == 0 && Lightness.Tick(hwnd, (nuint)w) => 0, // WM_TIMER
        0x0082 => Lightness.Destroying(hwnd, w, l), // WM_NCDESTROY
        0x0084 => -1, // WM_NCHITTEST, HTTRANSPARENT
'@
    $proc = Edit-TimerAnchor $proc '        0x0084 => -1, // WM_NCHITTEST, HTTRANSPARENT' $messages
    if ($code.Contains('_redraw')) { throw 'Mixed timer implementations' }
    Set-Content -LiteralPath $light.FullName -Value $code -Encoding utf8 -NoNewline
    Set-Content -LiteralPath $shade.FullName -Value $proc -Encoding utf8 -NoNewline
}
