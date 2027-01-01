# Run in pwsh on a clean hosted desktop after preparing the two packaged builds.
using namespace System.Windows.Automation
using namespace System.Windows.Forms
using namespace System.Diagnostics
param([ValidateSet('previous','release')][string[]]$Builds = @('previous','release'),
    [switch]$DuringLoad, [switch]$RestoreDuringLoad)

$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:DIMMER_RUNNER -ne 'github-hosted' -or
    $env:RUNNER_OS -ne 'Windows' -or ![Environment]::UserInteractive) { throw 'Hosted Windows desktop only' }
$traceRestores = $RestoreDuringLoad -and $env:DIMMER_RESTORES -eq 'true'

# Import the read-only path of the existing process-tree sampler.
. "$PSScriptRoot\..\..\tests\Measure-Memory.ps1" 6>$null
if ($running.Count) { throw 'Expected a clean desktop' }
Add-Type -AssemblyName System.Windows.Forms, UIAutomationClient, UIAutomationTypes
if (!('PanelMemoryProbe' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class PanelMemoryProbe {
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out Rect frame, int bytes);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(IntPtr h, StringBuilder text, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr prev, string cls, string title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint command);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr h, out uint affinity);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr h, out uint color, out byte alpha, out uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int command);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(long point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();

    static bool Owned(IntPtr h, int pid) => GetWindowThreadProcessId(h, out int owner) != 0 && owner == pid;
    public static IntPtr Panel(int pid) {
        IntPtr h = IntPtr.Zero;
        while ((h = FindWindowEx(IntPtr.Zero, h, null, "Window Dimmer")) != IntPtr.Zero)
            if (Owned(h, pid) && IsWindowVisible(h)) return h;
        return IntPtr.Zero;
    }
    public static void RequireForeground(IntPtr fixture) {
        if (!Owned(fixture, Environment.ProcessId) || GetForegroundWindow() != fixture)
            throw new InvalidOperationException("Fixture changed or lost focus.");
    }
    public static void Step(int pid, IntPtr fixture, int direction) {
        // Exercise Shortcuts.OnHotKey on this app only. No system-wide key injection.
        IntPtr listener = FindWindowEx((IntPtr)(-3), IntPtr.Zero, null, "WindowDimmer.Input");
        int index = direction > 0 ? 0 : 1;
        RequireForeground(fixture);
        if (!Owned(listener, pid) ||
            !PostMessage(listener, 0x0312, (IntPtr)(0x4d00 + index), (IntPtr)(((0x21 + index) << 16) | 3)))
            throw new InvalidOperationException("The app hotkey listener is unavailable.");
    }
    static Rect restoreBounds;
    public static long HideTick, StartTick, ReturnTick, FrameTick, ObserverTick;
    public static IntPtr RestoreLayer(int pid, IntPtr fixture) {
        if (!Adjusted(pid, fixture, 125) || DwmGetWindowAttribute(fixture, 9, out restoreBounds, 16) != 0)
            throw new InvalidOperationException("Missing 125% layer");
        FlushAndCheck(fixture);
        return GetWindow(fixture, 3);
    }
    public static void ShowFixture(IntPtr fixture, bool restore) {
        if (!Owned(fixture, Environment.ProcessId) || IsIconic(fixture) != restore)
            throw new InvalidOperationException("Unexpected restore fixture");
        if (restore) {
            FrameTick = ObserverTick = 0;
            StartTick = System.Diagnostics.Stopwatch.GetTimestamp();
        } else HideTick = System.Diagnostics.Stopwatch.GetTimestamp();
        ShowWindow(fixture, restore ? 4 : 7); // Never activate or change the focus target.
        if (restore) ReturnTick = System.Diagnostics.Stopwatch.GetTimestamp();
    }
    public static bool BackAtOriginalFrame(IntPtr h) {
        bool reached = !IsIconic(h) && IsWindowVisible(h) &&
            DwmGetWindowAttribute(h, 9, out Rect r, 16) == 0 && r.Equals(restoreBounds);
        if (reached && FrameTick == 0)
            System.Threading.Interlocked.CompareExchange(ref FrameTick, System.Diagnostics.Stopwatch.GetTimestamp(), 0);
        return reached;
    }
    // Observe on another thread. The fixture's own message pump can be busy
    // repainting after ShowWindow. Keep the full UI-side checks as well.
    public static System.Threading.Tasks.Task<long> ObserveRestore(int pid, IntPtr h, IntPtr layer,
        System.Diagnostics.Stopwatch clock) {
        if (!Reached(pid, h, layer, false)) throw new InvalidOperationException("Expected a hidden layer");
        using var ready = new System.Threading.ManualResetEventSlim();
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        var sample = System.Threading.Tasks.Task.Run(() => {
            ready.Set();
            while (System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalSeconds < 6) {
                if (clock.IsRunning && IsWindowVisible(layer) && Reached(pid, h, layer, true)) {
                    ObserverTick = System.Diagnostics.Stopwatch.GetTimestamp();
                    return clock.ElapsedMilliseconds;
                }
                System.Threading.Thread.Sleep(1);
            }
            return -1L;
        });
        if (!ready.Wait(2000)) throw new TimeoutException("Independent observer did not start");
        return sample;
    }
    public static bool Reached(int pid, IntPtr h, IntPtr layer, bool restore) {
        if (!Owned(h, Environment.ProcessId) || !Owned(layer, pid) ||
            !GetWindowDisplayAffinity(layer, out var affinity) || affinity != 0x11)
            throw new InvalidOperationException("Lost layer or capture exclusion");
        if (!restore) return IsIconic(h) && !IsWindowVisible(layer);
        return BackAtOriginalFrame(h) && GetWindow(h, 3) == layer && Adjusted(pid, h, 125);
    }
    public static void FlushAndCheck(IntPtr h) {
        Marshal.ThrowExceptionForHR(DwmFlush());
        Marshal.ThrowExceptionForHR(DwmGetWindowAttribute(h, 9, out Rect r, 16));
        long middle = (uint)((r.Left + r.Right) / 2) | ((long)((r.Top + r.Bottom) / 2) << 32);
        var hit = GetAncestor(WindowFromPoint(middle), 2);
        if (hit != h) {
            var name = new StringBuilder(64);
            GetClassName(hit, name, name.Capacity);
            throw new InvalidOperationException($"Covered fixture ({r.Left},{r.Top},{r.Right},{r.Bottom}), " +
                $"original={r.Equals(restoreBounds)} hit={name} sameProcess={Owned(hit, Environment.ProcessId)}");
        }
    }
    public static bool Adjusted(int pid, IntPtr fixture, int level) {
        IntPtr shade = GetWindow(fixture, 3); // GW_HWNDPREV
        if (!Owned(fixture, Environment.ProcessId) || !IsWindowVisible(fixture) ||
            !Owned(shade, pid) || !IsWindowVisible(shade)) return false;
        var name = new StringBuilder(64);
        IntPtr magnifier = FindWindowEx(shade, IntPtr.Zero, "Magnifier", null);
        // DWM reports both frames in physical pixels. Opposite steps have identical alpha.
        return GetClassName(shade, name, name.Capacity) != 0 && name.ToString() == "WindowDimmer.Shade"
            && DwmGetWindowAttribute(fixture, 9, out Rect frame, 16) == 0
            && DwmGetWindowAttribute(shade, 9, out Rect bounds, 16) == 0
            && frame.Right > frame.Left && frame.Bottom > frame.Top && frame.Equals(bounds)
            && GetWindowDisplayAffinity(fixture, out uint source) && source == 0
            && GetWindowDisplayAffinity(shade, out uint mask) && mask == 0x11
            && GetLayeredWindowAttributes(shade, out _, out byte alpha, out uint flags) && (flags & 2) != 0
            && alpha == (Math.Abs(level - 100) * 255 + 50) / 100
            && (level > 100 ? Owned(magnifier, pid) && IsWindowVisible(magnifier) : magnifier == IntPtr.Zero);
    }
}
'@
}

function Wait-Fixture([int]$ms) {
    $clock = [Stopwatch]::StartNew()
    do {
        [Application]::DoEvents()
        [Threading.Thread]::Sleep(20)
    } while ($clock.ElapsedMilliseconds -lt $ms)
}

function Wait-Probe([string]$description, [scriptblock]$check) {
    $deadline = [Stopwatch]::StartNew()
    while (!$app.HasExited -and $deadline.Elapsed.TotalSeconds -lt 25) {
        try {
            $result = & $check
            if ($result) { return $result }
        } catch [Runtime.InteropServices.COMException], [ElementNotAvailableException] {
            # WebView2 may replace its accessibility provider during startup.
        }
        Wait-Fixture 40
    }
    Write-Host "PROBE-MISS build=$build wait-ms=$($deadline.ElapsedMilliseconds) exited=$($app.HasExited)"
    if (!$app.HasExited -and $description -like 'both visible*') {
        try {
            $h = [PanelMemoryProbe]::Panel($app.Id)
            foreach ($form in $forms) {
                $valid = [PanelMemoryProbe]::Adjusted($app.Id, $form.Handle, $form.Tag)
                Write-Host "PROBE-MISS panel-visible=$($h -ne [IntPtr]::Zero) expected=$($form.Tag) layer-valid=$valid"
            }
            if ($h -ne [IntPtr]::Zero) {
                $root = [AutomationElement]::FromHandle($h)
                $retry = [PropertyCondition]::new([AutomationElement]::NameProperty, 'Retry panel')
                $basic = $root.FindFirst([TreeScope]::Descendants, $retry)
                $doc = $root.FindFirst([TreeScope]::Descendants, $documentQuery)
                $sliders = $root.FindAll([TreeScope]::Descendants, $sliderQuery)
                Write-Host "PROBE-MISS document=$([bool]$doc) recovery=$([bool]$basic) sliders=$($sliders.Count)"
                foreach ($slider in $sliders) {
                    $s = $slider.Current
                    $range = $null
                    $value = if ($slider.TryGetCurrentPattern([RangeValuePattern]::Pattern, [ref]$range)) { $range.Current.Value }
                    Write-Host "PROBE-MISS expected=$($levels[$s.Name]) actual=$value enabled=$($s.IsEnabled) offscreen=$($s.IsOffscreen) width=$($s.BoundingRectangle.Width)"
                }
            }
        } catch { Write-Host "PROBE-MISS diagnostic failed $($_.Exception.GetType().Name)" }
    }
    throw "Missing $description for $build"
}

function Measure-Pair([string]$phase, [bool]$visible) {
    if (([PanelMemoryProbe]::Panel($app.Id) -ne [IntPtr]::Zero) -ne $visible) { throw "Panel visibility changed during $phase" }
    foreach ($form in $forms) {
        if (![PanelMemoryProbe]::Adjusted($app.Id, $form.Handle, $form.Tag)) { throw "Invalid layer on $($form.Text) during $phase" }
    }
    $sample = Get-DimmerMemory "$build $phase"
    if ($visible -and $sample -match '\s1 processes\s') { throw 'Missing WebView2 descendants' }
    Write-Host $sample
}

function Measure-LoadingInput([Stopwatch]$clock) {
    # Wait before attaching UI Automation. In the meantime, adjust the
    # already brightened editor without activating the new panel.
    $fixture = $forms[1].Handle
    $samples = @()
    for ($i = 0; $i -lt 40; $i++) {
        $due = 80 + 250 * $i
        while ($clock.ElapsedMilliseconds -lt $due) { Wait-Fixture 10 }
        $up = ($i % 2) -eq 0
        $expected = if ($up) { 130 } else { 125 }
        $start = $clock.ElapsedMilliseconds
        $step = [Stopwatch]::StartNew()
        [PanelMemoryProbe]::Step($app.Id, $fixture, $(if ($up) { 1 } else { -1 }))
        do {
            [Application]::DoEvents()
            [PanelMemoryProbe]::RequireForeground($fixture)
            if ([PanelMemoryProbe]::Adjusted($app.Id, $fixture, $expected)) { break }
            if ($step.Elapsed.TotalSeconds -gt 5) { throw "Missing active level $expected during startup" }
            [Threading.Thread]::Sleep(1)
        } while ($true)
        $samples += $step.ElapsedMilliseconds
        Write-Host "FIRST-STEP start_ms=$start applied_ms=$($samples[-1]) level=$expected"
    }
    $sorted = @($samples | Sort-Object)
    Write-Host "FIRST-INPUT n=$($samples.Count) first=$($samples[0]) p50=$($sorted[19]) p95=$($sorted[37]) max=$($sorted[39])"
    while ($clock.ElapsedMilliseconds -lt 12000) { Wait-Fixture 20 }
}

function Write-RestoreTrace([int]$appPid) {
    # Read only after a successful application exit. The native controller, UI
    # and independent observer use the same machine-wide performance counter.
    $dir = [IO.Path]::GetTempPath()
    $rows = @(Import-Csv (Join-Path $dir "DimmerRestore-$appPid.tsv") -Delimiter ([char]9))
    $stages = @(Import-Csv (Join-Path $dir 'DimmerPanel-Trace.tsv') -Delimiter ([char]9))
    if (!$rows.Count -or $rows[0].route -eq 'overflow' -or $restoreSteps.Count -ne 40 -or
        !$stages.Count -or [int]$stages[0].pid -ne $appPid) { throw 'Incomplete restore trace' }
    $scale = 1000.0 / [Stopwatch]::Frequency
    function Get-RestoreOffset([long]$tick) {
        if (!$tick) { return '-' }
        return [Math]::Round(($tick - $step.Request) * $scale, 3)
    }
    Write-Host "RESTORE-CLOCK pid=$appPid frequency=$([Stopwatch]::Frequency) rows=$($rows.Count)"
    foreach ($stage in $stages) {
        if ($stage.open -eq '1') { Write-Host "RESTORE-HOST tick=$($stage.ticks) stage=$($stage.stage)" }
    }
    # Include the preceding minimize (negative offsets), late callbacks and
    # overlapping Follow calls. The last trial ends before the UIA checks.
    $index = 0
    for ($i = 0; $i -lt $restoreSteps.Count; $i++) {
        $step = $restoreSteps[$i]
        $until = if ($i + 1 -lt $restoreSteps.Count) { $restoreSteps[$i + 1].Hide } else { $step.Done + [Stopwatch]::Frequency / 20 }
        $detail = [Collections.Generic.List[string]]::new()
        $shows = [Collections.Generic.List[string]]::new()
        while ($index -lt $rows.Count -and [long]$rows[$index].tick -lt $until) {
            $row = $rows[$index]
            $index++
            if ([long]$row.tick -lt $step.Hide -and [long]$row.end -lt $step.Hide) { continue }
            $at = Get-RestoreOffset $row.tick
            if ($row.route -in 'event','ignored') {
                $detail.Add("$($row.route).0x$($row.kind)@$at/age=$($row.age)")
                continue
            }
            $path = $row.route
            if ($row.kind -ne '0') { $path += ".0x$($row.kind)" }
            $begin = Get-RestoreOffset $row.begin
            $end = Get-RestoreOffset $row.end
            $detail.Add("$path@$at[$begin,$end,$($row.was)>$($row.now)]")
            if ([long]$row.end -ge $step.Request -and $row.was -eq '0' -and $row.now -eq '1') {
                $shows.Add("$path@$end")
            }
        }
        $cause = if ($shows.Count) { $shows -join ',' } else { 'unknown' }
        Write-Host "RESTORE-PATH i=$i start_tick=$($step.Request) hide_ms=$(Get-RestoreOffset $step.Hide) return_ms=$(Get-RestoreOffset $step.Returned) frame_ms=$(Get-RestoreOffset $step.Frame) observer_ms=$(Get-RestoreOffset $step.Observer) ui_ms=$(Get-RestoreOffset $step.Aligned) dwm_ms=$(Get-RestoreOffset $step.Done) show=$cause trace=$($detail -join ' ')"
    }
}

function Measure-LoadingRestores([Stopwatch]$clock, [IntPtr]$layer) {
    $focus = $forms[0].Handle
    $fixture = $forms[1].Handle
    $hide = @()
    $show = @()
    $visible = @()
    $additional = @()
    $observer = @()
    $align = @()
    $flush = @()
    $due = 80L
    for ($i = 0; $i -lt 40; $i++) {
        # The first minimize occurs before the panel starts, so a blocked
        # dispatcher cannot hide a slow first restore in the minimize time.
        foreach ($restore in $false, $true) {
            if (!$restore -and !$i) { continue }
            $at = if ($restore) { $due } else { $due - 85 }
            while ($clock.ElapsedMilliseconds -lt $at) { Wait-Fixture 10 }
            [PanelMemoryProbe]::RequireForeground($focus)
            $watch = [Stopwatch]::new()
            if ($restore) { $sample = [PanelMemoryProbe]::ObserveRestore($app.Id, $fixture, $layer, $watch) }
            $start = $clock.ElapsedMilliseconds
            $watch.Start()
            [PanelMemoryProbe]::ShowFixture($fixture, $restore)
            $returned = $watch.ElapsedMilliseconds
            $normal = -1L
            do {
                if ($restore -and $normal -lt 0 -and [PanelMemoryProbe]::BackAtOriginalFrame($fixture)) {
                    $normal = $watch.ElapsedMilliseconds
                }
                [Application]::DoEvents()
                [PanelMemoryProbe]::RequireForeground($focus)
                if ([PanelMemoryProbe]::Reached($app.Id, $fixture, $layer, $restore)) { break }
                if ($watch.ElapsedMilliseconds -gt 5000) { throw "Layer timeout, restore=$restore" }
                [Threading.Thread]::Sleep(1)
            } while ($true)
            if (!$restore) { $hide += $watch.ElapsedMilliseconds; continue }
            $alignTick = [Stopwatch]::GetTimestamp()
            $align += $watch.ElapsedMilliseconds
            if ($normal -lt 0) { $normal = $align[-1] }
            $show += $returned
            $visible += $normal
            $additional += $align[-1] - $normal
            [PanelMemoryProbe]::FlushAndCheck($fixture)
            $doneTick = [Stopwatch]::GetTimestamp()
            $flush += $watch.ElapsedMilliseconds
            [PanelMemoryProbe]::RequireForeground($focus)
            if (![PanelMemoryProbe]::Reached($app.Id, $fixture, $layer, $true)) { throw 'Layer changed during composition' }
            $observed = $sample.GetAwaiter().GetResult()
            if ($observed -lt 0) { throw 'Observer did not confirm the protected restore' }
            $observer += $observed
            if ($traceRestores) {
                $restoreSteps.Add([pscustomobject]@{
                    Hide = [PanelMemoryProbe]::HideTick; Request = [PanelMemoryProbe]::StartTick
                    Returned = [PanelMemoryProbe]::ReturnTick; Frame = [PanelMemoryProbe]::FrameTick
                    Observer = [PanelMemoryProbe]::ObserverTick; Aligned = $alignTick; Done = $doneTick
                })
            }
            Write-Host "RESTORE-STEP start_ms=$start show_ms=$returned visible_ms=$normal observer_ms=$observed align_ms=$($align[-1]) dwm_ms=$($flush[-1])"
            # Keep slow trials in the results. Don't try to catch up by
            # minimizing and restoring again within the same compositor frame.
            $due = [Math]::Max($due + 250, $clock.ElapsedMilliseconds + 165)
        }
    }
    foreach ($name in 'hide','show','visible','additional','observer','align','flush') {
        $samples = Get-Variable -Name $name -ValueOnly
        $sorted = @($samples | Sort-Object)
        $n = $sorted.Count
        $p95 = [int][Math]::Ceiling($n * 0.95) - 1
        Write-Host "RESTORE-LOAD $name n=$n first=$($samples[0]) p50=$($sorted[19]) p95=$($sorted[$p95]) max=$($sorted[-1])"
    }
    while ($clock.ElapsedMilliseconds -lt 12000) { Wait-Fixture 20 }
}

function Open-Pair([string]$phase, [long]$hiddenMs = 0) {
    $restoreTrial = $RestoreDuringLoad -and $phase -eq 'first'
    if ($restoreTrial) {
        $forms[0].Activate()
        Wait-Fixture 150
        [PanelMemoryProbe]::RequireForeground($forms[0].Handle)
        $layer = [PanelMemoryProbe]::RestoreLayer($app.Id, $forms[1].Handle)
        [PanelMemoryProbe]::ShowFixture($forms[1].Handle, $false)
        $null = Wait-Probe 'pre-minimized layer' {
            [PanelMemoryProbe]::Reached($app.Id, $forms[1].Handle, $layer, $false)
        }
    }
    $clock = [Stopwatch]::StartNew()
    if (!$signal.Set()) { throw 'Activation failed' }
    $late = ($DuringLoad -or $RestoreDuringLoad) -and $phase -eq 'first'
    if ($restoreTrial) { Measure-LoadingRestores $clock $layer }
    elseif ($late) { Measure-LoadingInput $clock }
    $slidersReady = {
        $h = [PanelMemoryProbe]::Panel($app.Id)
        if ($h -eq [IntPtr]::Zero) { return }
        $doc = [AutomationElement]::FromHandle($h).FindFirst([TreeScope]::Descendants, $documentQuery)
        if (!$doc) { return }
        $found = @{}
        foreach ($slider in $doc.FindAll([TreeScope]::Descendants, $sliderQuery)) {
            $s = $slider.Current
            if (!$levels.ContainsKey($s.Name) -or !$s.IsEnabled -or $s.IsOffscreen -or $s.BoundingRectangle.Width -le 0) { continue }
            $range = $null
            if ($slider.TryGetCurrentPattern([RangeValuePattern]::Pattern, [ref]$range) -and $range.Current.Value -eq $levels[$s.Name]) {
                $found[$s.Name] = $true
            }
        }
        if ($found.Count -eq 2) { return $h }
    }
    $panel = Wait-Probe 'both visible and enabled WebView2 sliders at 50% and 125%' $slidersReady
    $clock.Stop()
    if ($late) { Write-Host "PAIR first observed after deferred UI Automation" }
    else { Write-Host "PAIR build=$build phase=$phase hidden_ms=$hiddenMs interactive_ms=$($clock.ElapsedMilliseconds)" }
    Wait-Fixture 1000
    Measure-Pair $phase $true
    if ($late -and $DuringLoad) {
        # The 40 timed messages finish at the starting level. Require a
        # nonmatching value in each direction after the timed observation.
        $active = $forms[1]
        $name = "$processName $([char]0x2014) $($active.Text)"
        if ($levels[$name] -ne 125) { throw 'Expected the active slider at 125%' }
        foreach ($expected in 130,135,130,125) {
            $step = if ($expected -gt $levels[$name]) { 1 } else { -1 }
            $levels[$name] = $expected
            [PanelMemoryProbe]::Step($app.Id, $active.Handle, $step)
            $null = Wait-Probe "both visible sliders and layer at $expected%" {
                [PanelMemoryProbe]::RequireForeground($active.Handle)
                if ([PanelMemoryProbe]::Adjusted($app.Id, $active.Handle, $expected) -and
                    [PanelMemoryProbe]::Adjusted($app.Id, $forms[0].Handle, 50) -and
                    (& $slidersReady) -eq $panel) { return $true }
            }
            Write-Host "PAIR-CONFIRM both sliders and protected layers at 50% and $expected%"
        }
    }
    return $panel
}

function Invoke-PanelAction([IntPtr]$panel, [string]$action) {
    $query = [PropertyCondition]::new([AutomationElement]::NameProperty, $action)
    $button = [AutomationElement]::FromHandle($panel).FindFirst([TreeScope]::Descendants, $query)
    $invoke = $button.GetCurrentPattern([InvokePattern]::Pattern)
    if ($app.HasExited -or [PanelMemoryProbe]::Panel($app.Id) -ne $panel) { throw "Panel changed before $action" }
    $invoke.Invoke()
}

$documentQuery = [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::Document)
$sliderQuery = [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::Slider)
$forms = @()
$levels = [hashtable]::new([StringComparer]::Ordinal)
$processName = [Process]::GetCurrentProcess().ProcessName
try {
    foreach ($level in 50,125) {
        $form = [Form]::new()
        $forms += $form
        $form.Tag = $level
        $form.Text = "Panel memory $level%"
        $form.StartPosition = 'Manual'
        # The application anchors to the bottom right of the monitor.
        $form.SetBounds(20, 20 + ($forms.Count - 1) * 210, 280, 190)
        $label = [Label]::new()
        $label.Dock = 'Fill'
        $label.TextAlign = 'MiddleCenter'
        $label.Text = "Keep this window at $level% while the panel is hidden."
        $form.Controls.Add($label)
        $form.Show()
        # ui/main.tsx builds the slider name from WindowCatalog's app name and the title.
        $levels["$processName $([char]0x2014) $($form.Text)"] = $level
    }
    foreach ($build in $Builds) {
        $exe = (Resolve-Path "$PSScriptRoot\..\..\artifacts\$build\WindowDimmer.exe").Path
        $signal = $null
        $options = @{}
        if ($traceRestores) {
            $restoreSteps = [Collections.Generic.List[object]]::new(40)
            $options.Environment = @{ DIMMER_RESTORE_HWND = $forms[1].Handle.ToInt64().ToString() }
        }
        $app = Start-Process -FilePath $exe -ArgumentList '--background' -PassThru -WindowStyle Hidden @options
        try {
            $signal = Wait-Probe 'activation signal' {
                try { [Threading.EventWaitHandle]::OpenExisting('Local\WindowDimmer.Open.v1') }
                catch [Threading.WaitHandleCannotBeOpenedException] {}
            }
            Wait-Fixture 6000
            Get-DimmerMemory "$build tray"
            foreach ($form in $forms) {
                $fixture = $form.Handle
                $form.Activate()
                Wait-Fixture 100
                $delta = if ($form.Tag -gt 100) { 5 } else { -5 }
                $next = 100
                while ($next -ne $form.Tag) {
                    $next += $delta
                    [PanelMemoryProbe]::Step($app.Id, $fixture, $delta)
                    $null = Wait-Probe "$($form.Text) at $next%" {
                        if ($form.Handle -ne $fixture) { throw 'Fixture HWND changed' }
                        [PanelMemoryProbe]::RequireForeground($fixture)
                        [PanelMemoryProbe]::Adjusted($app.Id, $fixture, $next)
                    }
                }
            }
            Wait-Fixture 1500
            Measure-Pair 'adjusted' $false
            $panel = Open-Pair 'first'
            foreach ($seconds in 3,50) {
                Invoke-PanelAction $panel 'Hide to tray'
                $null = Wait-Probe 'hidden panel' { [PanelMemoryProbe]::Panel($app.Id) -eq [IntPtr]::Zero }
                $hidden = [Stopwatch]::StartNew()
                Wait-Fixture ($seconds * 1000)
                Measure-Pair "hidden $($seconds)s" $false
                $phase = if ($seconds -eq 3) { 'hot' } else { 'idle' }
                $panel = Open-Pair $phase $hidden.ElapsedMilliseconds
            }
            Invoke-PanelAction $panel 'Quit Window Dimmer'
            if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw "Quit failed for $build" }
            if ($traceRestores) { Write-RestoreTrace $app.Id }
        } finally {
            if ($signal) { $signal.Dispose() }
            if (!$app.HasExited) { $app.Kill(); $app.WaitForExit() }
            $app.Dispose()
        }
    }
} finally {
    foreach ($form in $forms) { $form.Dispose() }
}
