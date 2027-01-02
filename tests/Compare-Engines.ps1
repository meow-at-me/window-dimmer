# The test fixture owns this entire disposable desktop. Never run it on a user's session.
param([switch] $Tuning, [switch] $Repaint, [switch] $Observe, [switch] $Stamp, [switch] $Reapply,
      [switch] $Keyed, [switch] $Paint, [switch] $Present, [switch] $Dynamic, [switch] $QuickCover,
      [switch] $Indicator, [switch] $FastFilter, [switch] $NativeClock, [switch] $ShiftPaint,
      [switch] $MultiClock, [switch] $IdleCost, [switch] $AtPaint)
$ErrorActionPreference = 'Stop'
if ($env:DIMMER_RUNNER -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true') { throw 'Hosted Windows only' }
$variants = 'control','events','mag','pulse','dwm'
if ($Tuning) { $variants = 'control','sized','reverse','slow','automatic' }
if ($Repaint) { $variants = 'control','pulse','deferred' }
if ($Observe) { $variants = 'control','pulse','single','deferred' }
if ($Stamp) { $variants = 'control','nexttick','pulse' }
if ($ShiftPaint) { $variants = 'control','shiftpaint' }
if ($IdleCost) { $variants = 'baseline','current' }
if ($Present) { $variants = 'control','invalidate','synchronous','queued' }
if ($Reapply) { $variants = 'control','bounded' }
if ($Keyed) { $variants = 'control','keyed' }
if ($Paint) {
    . ./experiments/graphics/paint/Trace.ps1
    $variants = 'painted','clipped','noerase','dormant'
}
if ($Dynamic) {
    . ./experiments/graphics/filter/Dynamic.ps1
    $variants = 'control','dynamic','prefilter'
    if ($QuickCover) { $variants += 'known' }
    if ($FastFilter) { $variants = 'control','prefilter','eventsfilter','eventpaint','late' }
    if ($AtPaint) { $variants = 'control','prefilter','atpaint' }
}
if ($Indicator) {
    . ./experiments/performance/indicator/Timer.ps1
    $variants = 'control','deadline','draw','combined'
    $reference = @{}
}
if ($NativeClock -or $MultiClock) {
    . ./experiments/performance/redraw/Timer.ps1
    $variants = 'control','nativeclock'
    if ($MultiClock) {
        . ./experiments/performance/redraw/Shared.ps1
        $variants += 'sharedclock'
    }
    if ($env:DIMMER_PHASE -notin 'cost','pixels') { throw 'Unknown timer comparison phase' }
}
$bad = [Collections.Generic.HashSet[string]]::new()
$incomplete = [Collections.Generic.List[string]]::new()
$built = @{}
function New-RendererBuild([string] $variant) {
    $base = "artifacts/variants/$variant"
    foreach ($sub in 'src','tests','docs','ui/dist') {
        $dir = New-Item -ItemType Directory -Path "$base/$sub" -Force
        $sourceDir = if ($IdleCost -and $variant -eq 'baseline' -and $sub -eq 'src') { 'previous/src' } else { $sub }
        Get-ChildItem -LiteralPath $sourceDir -File | Copy-Item -Destination $dir.FullName
    }
    # Older renderer comparisons use the original unfiltered Align overload.
    # Keep their control and each alternative on the same paint path.
    if ($Dynamic -or $variant -in 'mag','pulse','single','deferred') {
        $file = "$base/src/Shade.cs"
        $before = Get-Content -LiteralPath $file -Raw
        $after = $before.Replace('_lightness.Align(target, frame)', '_lightness.Align(frame)')
        if ($after -eq $before) { throw 'Missing unfiltered comparison path' }
        Set-Content -LiteralPath $file -Value $after
    }
    if ($variant -in 'events','nexttick','bounded') {
        $patch = if ($variant -eq 'events') { 'experiments/events/restore.patch' }
                 elseif ($variant -eq 'bounded') { 'experiments/performance/bounded/boost.patch' }
                 else { 'experiments/graphics/nexttick/restore.patch' }
        git apply --ignore-space-change --directory=$base $patch
        if ($LASTEXITCODE) { throw 'Patch did not match' }
    }
    if ($variant -in 'mag','dwm','pulse') {
        Copy-Item "experiments/graphics/$variant/Lightness.cs" "$base/src/" -Force
    }
    if ($variant -eq 'keyed') {
        # If the magnifier returned black for an occluded source, leave
        # the actual window visible at that pixel. Never key the dimming brush.
        $file = "$base/src/Shade.cs"
        $old = Get-Content $file -Raw
        $new = $old.Replace('Alpha(level), 2)', 'Alpha(level), level > 100 ? 3u : 2u)')
        if ($old -eq $new) { throw 'Layer opacity call changed' }
        Set-Content $file $new
    }
    if ($variant -eq 'deferred') {
        Copy-Item 'experiments/graphics/pulse/Lightness.cs' "$base/src/" -Force
        git apply --ignore-space-change --directory=$base experiments/graphics/deferred/timer.patch
        if ($LASTEXITCODE) { throw 'Timer patch did not match' }
    }
    if ($variant -eq 'single') {
        $pulse = Get-Content 'experiments/graphics/pulse/Lightness.cs' -Raw
        $single = $pulse.Replace('Arm(++_generation, 0)', 'Arm(++_generation, 2)')
        if ($single -eq $pulse) { throw 'Pulse schedule has changed' }
        Set-Content "$base/src/Lightness.cs" $single
    }
    if ($variant -eq 'shiftpaint') {
        # Move the existing request across the show call on unchanged geometry only.
        # The first binding, resize, timer interval and capture checks stay intact.
        $light = "$base/src/Lightness.cs"
        $shade = "$base/src/Shade.cs"
        $before = (Get-Content $light -Raw).ReplaceLineEndings()
        $action = @'
            _onShow = !moved && !IsWindowVisible(_host);
            if (!_onShow) InvalidateRect(_control, 0, false);
            _redraw.Start();
'@
        $after = $before.Replace('            InvalidateRect(_control, 0, false);' + [Environment]::NewLine + '            _redraw.Start();', $action)
        if ($after -eq $before) { throw 'No restore request found' }
        $present = @'
    private bool _onShow;
    internal void Present()
    {
        if (!_onShow) return;
        _onShow = false;
        if (!InvalidateRect(_control, 0, false)) throw new Win32Exception();
    }
    public void Stop() { _onShow = false; _redraw.Stop(); }
'@
        $after = $after.Replace('    public void Stop() => _redraw.Stop();', $present)
        Set-Content $light $after
        $before = Get-Content $shade -Raw
        $after = $before.Replace('_last = frame;', 'if (!visible) _lightness?.Present(); _last = frame;')
        if ($after -eq $before) { throw 'Missing show path' }
        Set-Content $shade $after
    }
    if ($variant -in 'invalidate','synchronous','queued') {
        # Keep the previous source binding. Compare exactly one extra request
        # at show time with one after the dispatcher has serviced higher priorities.
        $file = "$base/src/Lightness.cs"
        $old = Get-Content $file -Raw
        $action = switch ($variant) {
            'invalidate' { 'InvalidateRect(_control, 0, false);' }
            'synchronous' { 'if (!RedrawWindow(_control, 0, 0, 0x121)) throw new Win32Exception();' }
            'queued' { 'Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!_disposed && _redraw.IsEnabled && IsWindowVisible(_host)) InvalidateRect(_control, 0, false);
        });' }
        }
        $method = @"
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RedrawWindow(nint window, nint rect, nint region, uint flags);
    public void Present() { $action }

"@
        $anchor = '    public void Stop()'
        if (!$action -or !$old.Contains($anchor)) { throw 'Missing show-time action' }
        Set-Content $file $old.Replace($anchor, $method + $anchor)
    }
    if ($variant -in 'mag','deferred','invalidate','synchronous','queued') {
        $file = "$base/src/Shade.cs"
        $text = Get-Content $file -Raw
        $new = $text.Replace('_last = frame;', 'if (!visible) _lightness?.Present(); _last = frame;')
        if ($new -eq $text) { throw 'Unexpected Shade API' }
        Set-Content $file $new
    }
    if ($variant -in 'sized','reverse','slow','automatic') {
        $file = "$base/src/Lightness.cs"
        $old = (Get-Content $file -Raw).Replace("`r`n", "`n")
        $new = switch ($variant) {
            'sized' {
                # Keep the dimensions only. Always unbind the old source on reset.
                $clear = @'
        _frame = default;
        return SetWindowPos(_control, 0, 0, 0, 1, 1, NoZOrder | NoActivate) &&
            MagSetWindowSource(_control, new Rect(-32000, -32000, -31999, -31999));
'@
                $preserve = @'
        _frame = new Rect(-32000, -32000, -32000 + Math.Max(1, _frame.Width), -32000 + Math.Max(1, _frame.Height));
        return MagSetWindowSource(_control, _frame);
'@
                $old.Replace($clear.ReplaceLineEndings("`n"), $preserve.ReplaceLineEndings("`n"))
            }
            'reverse' {
                $line = '            if (!MagSetWindowSource(_control, frame)) return false;'
                $size = '            if ((_frame.Width != frame.Width'
                $old.Replace($line, '').Replace($size, "$line`n$size")
            }
            'slow' { $old.Replace('TimeSpan.FromMilliseconds(33)', 'TimeSpan.FromMilliseconds(66)') }
            # Keep the same enabled/disabled transitions but suppress periodic paints in this trial.
            'automatic' { $old.Replace('TimeSpan.FromMilliseconds(33)', 'TimeSpan.FromHours(1)') }
        }
        if (!$new -or $new -eq $old) { throw 'Unexpected Lightness API' }
        Set-Content $file $new
    }
    if ($Paint) { Set-PaintProbe -Base $base -Variant $variant }
    if ($variant -in 'dynamic','prefilter','eventsfilter','eventpaint','atpaint') { Set-DynamicFilter -Base $base -Variant $variant }
    if ($Indicator) {
        Copy-Item experiments/qa/IndicatorTrial.cs "$base/tests/"
        $file = "$base/tests/Program.cs"
        $source = Get-Content $file -Raw
        $entry = 'if (args.Contains("--latency-target"))'
        if (!$source.Contains($entry)) { throw 'Test entry point changed' }
        Set-Content $file $source.Replace($entry, 'if (args.Contains("--indicator-trial")) { IndicatorTrial(); return 0; } ' + $entry)
        if ($variant -ne 'combined') { Set-IndicatorTrial -Base $base -Variant $variant }
    }
    if ($IdleCost -and $variant -eq 'baseline') {
        Copy-Item previous/tests/Edges.cs "$base/tests/" -Force
    }
    if ($NativeClock -or $MultiClock -or $IdleCost) {
        $fixture = if ($MultiClock) { 'MultiClock' } elseif ($IdleCost) { 'IdleCost' } else { 'RedrawCost' }
        $flag = if ($MultiClock) { '--multiclock' } elseif ($IdleCost) { '--idle-cost' } else { '--redraw-cost' }
        Copy-Item "experiments/qa/$fixture.cs" "$base/tests/"
        $file = "$base/tests/Program.cs"
        $source = Get-Content $file -Raw
        $entry = 'if (args.Contains("--latency-target"))'
        if ($IdleCost) {
            Copy-Item experiments/qa/PanelKeys.cs "$base/tests/"
            $source = $source.Replace($entry, 'if (args.Contains("--panel-keys")) { PanelKeys(); return 0; } ' + $entry)
        }
        if ([regex]::Matches($source, [regex]::Escape($entry)).Count -ne 1) { throw 'Test entry point changed' }
        Set-Content $file $source.Replace($entry, ('if (args.Contains("{0}")) {{ {1}(); return 0; }} ' -f $flag, $fixture) + $entry)
        if ($variant -eq 'nativeclock') { Set-RedrawTimer -Base $base }
        if ($variant -eq 'sharedclock') { Set-SharedTimer -Base $base }
    }
    dotnet build "$base/tests" -c Release -v:q
    if ($LASTEXITCODE) { throw 'Compilation failed' }
    $built[$variant] = "$base/tests/bin/Release/net10.0-windows/WindowDimmer.Tests.dll"
    $size = (Get-ChildItem "$base/src/*.cs" | Measure-Object -Property Length -Sum).Sum
    Write-Host "SOURCE $variant $size bytes of C#"
}
function Invoke-RendererTrial($name, $pass, $test) {
    $log = "artifacts/variants/$name/$pass-$($test.Replace(' ', '_')).log"
    Write-Host "TRIAL $name $pass $test"
    $proc = Start-Process dotnet -ArgumentList "$($built[$name]) $test" -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    try {
        $limit = if ($test -like '--uncover*') { 150000 } elseif ($Indicator -or $NativeClock) { 120000 } else { 90000 }
        $timeout = !$proc.WaitForExit($limit)
        if ($timeout) { $proc.Kill($true) }
        $proc.WaitForExit()
        $lines = @(Get-Content $log, "$log.err")
        $lines
        if ($timeout) { throw "Timeout after $limit ms" }
        if (!$lines.Count -or ($lines -match '^UNVERIFIED ')) { throw 'Missing or unverified result' }
        # A full set of negative observations is a valid comparison. A failed
        # calibration, exception or missing group is an incomplete experiment.
        $verdict = switch -Wildcard ($test) {
            '--uncover --quick-cover*' {
                if (@($lines -match '^QUICK-COVER SUMMARY groups=30/30 failed=(True|False) incomplete=False$').Count -ne 1) {
                    throw 'Missing quick cover trials'
                }
                'no quick cover errors or capture leaks'
            }
            '--uncover --cover-history --strict' {
                if (@($lines -match '^COVER-HISTORY SUMMARY ').Count -ne 15) { throw 'Missing cover history trials' }
                'no incorrect first colors, lost markers or regressions on uncover'
            }
            '--uncover --strict' {
                if (@($lines -match '^UNCOVER .* n=10/10 ').Count -ne 9 -or
                    @($lines -match '^UNCOVER .* n=2/2 ').Count -ne 6) { throw 'Missing uncover trials' }
                'no incorrect first colors, lost markers or regressions on uncover'
            }
            '--probe --stamp*' {
                if (@($lines -match '^STAMP .* n=30/30 ').Count -ne 3) { throw 'Missing stamp trials' }
                'all first stamps correct without regression or lost markers'
            }
            '--probe --strict' {
                if (@($lines -match '^PROBE .*inconclusive=0 of 30').Count -ne 4) { throw 'Missing first colors' }
                'no early original, stale color, regression or lost marker'
            }
            '--reapply*' {
                if (@($lines -match '^REAPPLY .* n=(5|10) ').Count -ne 7) { throw 'Missing reapplications' }
                'all reapply trials correct'
            }
        }
        if ($proc.ExitCode) {
            if ($proc.ExitCode -ne 1 -or !$verdict -or
                !($lines -match [regex]::Escape("FAILED: $verdict"))) { throw "Exit code $($proc.ExitCode)" }
            [void] $bad.Add($name)
            Write-Host "RESULT $name $pass $test REJECT $verdict"
            return
        }
        if ($verdict -and $lines -notcontains "PASS $verdict") { throw 'No final verdict' }
        if ($test -eq '--redraw-cost' -and ($lines -notcontains 'REDRAW-COST COMPLETE' -or
            @($lines -match '^REDRAW-COST phase=').Count -ne 8)) { throw 'Incomplete timer measurement' }
        if ($test -eq '--multiclock' -and ($lines -notcontains 'MULTICLOCK COMPLETE' -or
            @($lines -match '^MULTICLOCK phase=').Count -ne 12)) { throw 'Incomplete multi-window test' }
        if ($test -eq '--idle-cost' -and ($lines -notcontains 'IDLE-COST COMPLETE' -or
            @($lines -match '^IDLE-COST (pause|wheel|closed) ').Count -ne 6)) { throw 'Incomplete input and pause test' }
        if ($test -like '--panel-keys*' -and @($lines -match '^LIFECYCLE reopens=12 .* lists=12 ').Count -ne 2) {
            throw 'Missing reopen sequence'
        }
        if ($Indicator) {
            $images = @($lines -match '^INDICATOR RENDER ' | Sort-Object -Unique)
            if ($images.Count -ne 6 -or !($lines -match '^INDICATOR HIDE ') -or !($lines -match '^INDICATOR BENCH ')) {
                throw 'Incomplete indicator trial'
            }
            if ($pass -eq 1 -and $name -eq 'control') { $reference.images = $images }
            if (!$reference.images -or (Compare-Object $reference.images $images -CaseSensitive)) {
                throw 'Indicator pixels differ from control'
            }
        }
        Write-Host "RESULT $name $pass $test OK"
    } finally { $proc.Dispose() }
}
foreach ($name in $variants) {
    try { New-RendererBuild $name }
    catch { Write-Host "BUILD REJECT $name $_"; [void] $bad.Add($name) }
}
foreach ($pass in 1,2) {
    if ($pass -eq 2) { [array]::Reverse($variants) }
    foreach ($name in $variants) {
        if (!$built.ContainsKey($name)) { continue }
        $tests = if ($Indicator) { '--indicator-trial' }
                 elseif ($IdleCost) { '--idle-cost','--panel-keys --lifecycle' }
                 elseif ($NativeClock -and $env:DIMMER_PHASE -eq 'cost') { '--redraw-cost' }
                 elseif ($MultiClock -and $env:DIMMER_PHASE -eq 'cost') { '--multiclock' }
                 elseif ($NativeClock -or $MultiClock) { '--redraw','--restore','--probe --stamp --strict','--capture --text' }
                 elseif ($ShiftPaint -and $env:DIMMER_PHASE -eq 'source') { '--probe --stamp --strict --await-paint','--probe --stamp --strict' }
                 elseif ($ShiftPaint) { '--restore','--probe --stamp --strict','--capture --text' }
                 elseif ($AtPaint -and $env:DIMMER_PHASE -eq 'age') { '--uncover --cover-history --strict' }
                 elseif ($AtPaint -and $env:DIMMER_PHASE -eq 'timing') { '--restore','--latency','--capture --text' }
                 elseif ($QuickCover) {
                    $option = if ($name -eq 'known') { ' --filter' }
                              elseif ($name -eq 'late') { ' --filter-late' } else { '' }
                    "--uncover --quick-cover --strict$option"
                 }
                 elseif ($Dynamic) { '--uncover --strict','--capture --text','--probe --stamp --strict','--power' }
                 elseif ($Paint) { '--uncover --strict','--capture --text' }
                 elseif ($Keyed) { '--uncover --strict','--capture --text','--probe --stamp --strict' }
                 elseif ($Reapply) {
                    $option = if ($name -eq 'bounded') { ' --bounded' } else { '' }
                    "--reapply$option","--reapply --colors$option",'--latency','--capture --text','--probe --stamp --strict'
                 }
                 elseif ($Stamp -or $Present) { '--probe --stamp --strict','--observe','--capture --text' }
                 elseif ($Observe) { '--observe','--probe --strict' }
                 elseif ($Repaint -and $pass -eq 1) { '--probe --strict','--restore','--redraw','--capture --text','--focus','--backlog' }
                 elseif ($Repaint) { '--probe --strict','--restore','--latency' }
                 elseif ($Tuning -and $pass -eq 1) { '--redraw','--latency','--capture --text','--power' }
                 elseif ($Tuning) { '--latency','--redraw','--probe --strict' }
                 elseif ($pass -eq 1) { '--probe --strict','--restore','--capture --text','--focus','--latency' }
                 else { '--probe --strict','--restore' }
        foreach ($test in $tests) {
            try { Invoke-RendererTrial $name $pass $test }
            catch {
                Write-Host "RESULT $name $pass $test INCOMPLETE $_"
                $incomplete.Add("$name/$pass/$test")
                [void] $bad.Add($name)
            }
        }
    }
}
foreach ($name in $variants) {
    if ($bad.Contains($name)) { Write-Host "VERDICT $name vetoed" }
    else { Write-Host "VERDICT $name passed these software tests only" }
}
# Vetoes are trial results. A successful experiment job means all comparisons ran.
if ($built.Count -ne $variants.Length) { throw 'Incomplete builds' }
if ($incomplete.Count) { throw "Incomplete trials: $($incomplete -join ', ')" }
exit 0
