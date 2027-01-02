# Dot-source after copying the source tree. Do not combine with Uncover's fixed filter flags.
function Set-DynamicFilter {
    param(
        [Parameter(Mandatory)][string] $Base,
        [Parameter(Mandatory)][ValidateSet('dynamic','prefilter','eventsfilter','eventpaint','atpaint')][string] $Variant
    )
    $ErrorActionPreference = 'Stop'
    if ($env:GITHUB_ACTIONS -ne 'true' -or $env:DIMMER_RUNNER -ne 'github-hosted' -or
        $env:RUNNER_OS -ne 'Windows' -or !$env:GITHUB_WORKSPACE) { throw 'Hosted Windows only' }
    $Variant = $Variant.ToLowerInvariant()
    $root = (Get-Item -LiteralPath $Base).FullName
    $expected = [IO.Path]::GetFullPath((Join-Path $env:GITHUB_WORKSPACE "artifacts/variants/$Variant"))
    if ($root -ne $expected) { throw 'Dynamic filters require an isolated variant copy' }
    foreach ($path in 'artifacts','artifacts/variants',"artifacts/variants/$Variant") {
        if ((Get-Item -LiteralPath (Join-Path $env:GITHUB_WORKSPACE $path)).LinkType) { throw 'Linked variant directory' }
    }
    foreach ($path in 'src','src/Lightness.cs','src/Shade.cs','src/Brightness.cs') {
        if ((Get-Item -LiteralPath (Join-Path $root $path)).LinkType) { throw 'Linked filter path' }
    }
    $once = {
        param([string]$Source, [string]$Needle, [string]$Value)
        $at = $Source.IndexOf($Needle, [StringComparison]::Ordinal)
        if ($at -lt 0 -or $at -ne $Source.LastIndexOf($Needle, [StringComparison]::Ordinal)) {
            throw "Expected one filter anchor: $Needle"
        }
        $Source.Replace($Needle, $Value)
    }
    $light = Get-Content -LiteralPath "$root/src/Lightness.cs" -Raw
    $shade = Get-Content -LiteralPath "$root/src/Shade.cs" -Raw
    $brightness = Get-Content -LiteralPath "$root/src/Brightness.cs" -Raw

    # Foreign moves are normally dropped by FindTarget. Coalesce them until the
    # existing redraw tick. Tracked restores and raises still run through Follow.
    $eventHook = @'
        if (Count == 0 || id != 0 || child != 0) return;
        if (!Paused) Lightness.WindowsChanged();
'@
    $brightness = & $once $brightness '        if (Count == 0 || id != 0 || child != 0) return;' $eventHook
    $shade = & $once $shade '_lightness.Align(frame)' '_lightness.Align(target, previous, frame, checkClip)'
    # The product wrapper is unused in historical comparison copies. Keep
    # its call valid when the unfiltered overload takes additional arguments.
    $light = & $once $light '&& Align(frame);' '&& Align(target, GetWindow(target, Prev), frame, true);'

    $overlap = ''
    if ($Variant -eq 'dynamic') {
        $overlap = @'
            if (!GetWindowRect(window, out var bounds)) continue;
            var overlap = bounds.Intersect(frame);
            if (overlap.Width <= 0 || overlap.Height <= 0) continue;
'@
    }
    $filter = @'
    [DllImport("Magnification.dll", SetLastError = true)]
    private static extern bool MagSetWindowFilterList(nint control, uint mode, int count, [In] nint[] windows);

    // All hooks and controls share the UI dispatcher. No scan or allocation in the hook.
    private static int _windowsVersion;
    internal static void WindowsChanged() => _windowsVersion = unchecked(_windowsVersion + 1);
    private int _seenVersion;
    private nint _target;
    private bool _filterFailed, _checkPlacement;
    private nint[] _installed = new nint[128], _candidate = new nint[128];
    private int _installedCount;

    private bool ApplyFilter(int count)
    {
        if (count == _installedCount &&
            _installed.AsSpan(0, count).SequenceEqual(_candidate.AsSpan(0, count))) return true;
        const uint exclude = 0;
        if (GetAncestor(_control, 1) != _host) return false;
        try
        {
            if (!MagSetWindowFilterList(_control, exclude, count, count == 0 ? Array.Empty<nint>() : _candidate))
                return false;
        }
        catch (EntryPointNotFoundException) { return false; }
        (_installed, _candidate) = (_candidate, _installed);
        _installedCount = count;
        return true;
    }

    private bool UpdateFilter(nint target, nint previous, Rect frame)
    {
        // Before SetWindowPos use the intended slot immediately above the target.
        // After placement the first predecessor is the host itself.
        int version = _windowsVersion, count = 0, visited = 0;
        for (nint window = previous; window != 0; window = GetWindow(window, Prev))
        {
            // A changing z-order can form a cycle. Never install a truncated list.
            if (++visited > 512 || window == target) return false;
            if (window == _host || window == _control || !IsWindowVisible(window) || IsIconic(window)) continue;
__OVERLAP__
            if (Cloaked(window)) continue;
            if (count == _candidate.Length) return false;
            _candidate[count++] = window;
        }
        if (!ApplyFilter(count)) return false;
        _seenVersion = version;
        _checkPlacement = previous != _host;
        return true;
    }

    public bool Align(nint target, nint previous, Rect frame, bool repair)
'@
    $light = & $once $light '    public bool Align(Rect frame)' ($filter.Replace('__OVERLAP__', $overlap))
    $align = @'
        bool moved = _frame != frame;
        if (_filterFailed) return false;
        if (repair || moved || _target != target || previous != _host || _checkPlacement ||
            _seenVersion != _windowsVersion)
        {
            if (!UpdateFilter(target, previous, frame)) return false;
            _target = target;
        }
'@
    $light = & $once $light '        bool moved = _frame != frame;' $align
    $tick = @'
                if (!IsWindowVisible(_host)) { Stop(); return; }
                if (_checkPlacement || _seenVersion != _windowsVersion)
                {
                    // If the slot changed, let Follow restore it before repainting.
                    if (GetWindow(_target, Prev) != _host) return;
                    if (!UpdateFilter(_target, _host, _frame))
                    {
                        _filterFailed = true;
                        Stop();
                        if (GetWindowThreadProcessId(_host, out uint owner) != 0 && owner == (uint)Environment.ProcessId)
                            ShowWindow(_host, 0);
                        return; // Next Follow retires this layer via the normal error path.
                    }
                }
'@
    $light = & $once $light '                if (!IsWindowVisible(_host)) { _redraw.Stop(); return; }' $tick
    $stop = @'
    public void Stop()
    {
        _redraw.Stop();
        _target = 0;
        _checkPlacement = false;
        if (!ApplyFilter(0)) _filterFailed = true;
    }
'@
    $light = & $once $light '    public void Stop() => _redraw.Stop();' $stop
    $light = & $once $light '        return SetWindowPos(_control, 0, 0, 0, 1, 1,' '        return !_filterFailed && SetWindowPos(_control, 0, 0, 0, 1, 1,'

    if ($Variant -eq 'atpaint') {
        # This trial also covers a paint that the control itself requested
        # between ticks. Never intercept a window owned by another process.
        $guard = @'
    private PaintObserver? _observer;
    private sealed class PaintObserver(Lightness owner) : System.Windows.Forms.NativeWindow
    {
        private bool _inside;
        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (!_inside && m.Msg == 15 && !owner._disposed && owner._target != 0 &&
                IsWindowVisible(owner._host) && GetWindow(owner._target, Prev) == owner._host)
            {
                _inside = true;
                try
                {
                    if (!owner.UpdateFilter(owner._target, owner._host, owner._frame))
                    {
                        owner._filterFailed = true;
                        owner.Stop();
                        ShowWindow(owner._host, 0);
                    }
                }
                finally { _inside = false; }
            }
            base.WndProc(ref m);
        }
    }

    public Lightness(nint host)
'@
        $light = & $once $light '    public Lightness(nint host)' $guard
        $light = & $once $light '            _redraw.Tick += (_, _) =>' @'
            _observer = new PaintObserver(this);
            _observer.AssignHandle(_control);
            _redraw.Tick += (_, _) =>
'@
        $light = & $once $light '        _disposed = true;' @'
        _disposed = true;
        if (_observer is { } observer && observer.Handle != 0) observer.ReleaseHandle();
'@
    }
    if ($Variant -in 'eventsfilter','eventpaint') {
        # Use the existing Render operation. A mixed batch must still run the
        # regular refresh, including any tracked restore or z-order repair.
        $brightness = & $once $brightness '    private bool _pending;' '    private bool _pending, _filtersOnly;'
        $batch = @'
        bool filtersOnly = false;
        if (type is 3 or 0x8004) target = default;
'@
        $brightness = & $once $brightness '        if (type is 3 or 0x8004) target = default;' $batch
        $foreign = @'
        else if (target == default)
        {
            // Minimize end, show, uncloak. The existing version bump covers
            // further events while a filter or full refresh is already queued.
            if (type is not (23 or 0x8002 or 0x8018) || (_pending && _pendingTarget == default) ||
                hwnd == 0 || GetAncestor(hwnd, 2) != hwnd) return;
            foreach (var layer in _shades.Values)
                if (layer.Level > 100) { filtersOnly = true; break; }
            if (!filtersOnly) return;
        }
'@
        $brightness = & $once $brightness '        else if (target == default) return;' $foreign
        $merge = @'
            _filtersOnly &= filtersOnly;
            if (_pendingTarget != target) _pendingTarget = default;
'@
        $brightness = & $once $brightness '            if (_pendingTarget != target) _pendingTarget = default;' $merge
        $queue = @'
        _filtersOnly = filtersOnly;
        _pendingTarget = target;
'@
        $brightness = & $once $brightness '        _pendingTarget = target;' $queue
        $dispatch = @'
            if (_filtersOnly)
            {
                foreach (var watched in _tracked ??= [.. _shades.Keys])
                    if (_shades.TryGetValue(watched, out var layer) && layer.Level > 100 && IsWindowVisible(layer.Handle))
                        RefreshOne(watched, false);
            }
            else if (_pendingTarget == default) Refresh(checkClip: false);
'@
        $brightness = & $once $brightness '            if (_pendingTarget == default) Refresh(checkClip: false);' $dispatch
    }
    if ($Variant -eq 'eventpaint') {
        # ApplyFilter swaps buffers only when a different list was accepted.
        # A move or first display already invalidates below. Tick and Stop are unchanged.
        $paint = @'
            var before = _installed;
            if (!UpdateFilter(target, previous, frame)) return false;
            if (before != _installed && !moved && _redraw.IsEnabled)
                InvalidateRect(_control, 0, false);
'@
        $light = & $once $light '            if (!UpdateFilter(target, previous, frame)) return false;' $paint
    }

    Set-Content -LiteralPath "$root/src/Lightness.cs" -Value $light -Encoding utf8 -NoNewline
    Set-Content -LiteralPath "$root/src/Shade.cs" -Value $shade -Encoding utf8 -NoNewline
    Set-Content -LiteralPath "$root/src/Brightness.cs" -Value $brightness -Encoding utf8 -NoNewline
}
