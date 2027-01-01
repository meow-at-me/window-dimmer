# Default to reading a running app without opening a panel or changing focus.
# -Automate is for the dedicated test desktop. It launches and closes the app.
param(
    [string] $File = '.\artifacts\release\WindowDimmer.exe',
    [ValidateRange(4,120)][int] $Wait = 50,
    [ValidateRange(1,20)][int] $Cycles = 1,
    [switch] $Startup,
    [switch] $CheckNative,
    [switch] $CheckIdle,
    [switch] $Automate
)

$ErrorActionPreference='Stop'
if (($CheckNative -or $CheckIdle) -and ($env:GITHUB_ACTIONS -ne 'true' -or $env:DIMMER_RUNNER -ne 'github-hosted')) {
    throw 'The native settings test requires a disposable hosted runner.'
}
function Get-DimmerMemory([string]$phase) {
    $app.Refresh()
    if($app.HasExited){ throw "App exited $($app.ExitCode)" }
    $all = @(Get-CimInstance Win32_PerfRawData_PerfProc_Process -Filter "Name like 'WindowDimmer%' OR Name like 'msedgewebview2%'" -Property Name,IDProcess,CreatingProcessID,WorkingSetPrivate,PrivateBytes)
    # Walk the parent links so unrelated Edge processes never enter the totals.
    $tracked=@{ $app.Id = $true }
    do{
        $before=$tracked.Count
        foreach($process in $all) {
            if($tracked.ContainsKey([int]$process.CreatingProcessID)) { $tracked[[int]$process.IDProcess]=$true }
        }
    } while ($before -ne $tracked.Count)
    $group=@($all | Where-Object { $tracked.ContainsKey([int]$_.IDProcess) })
    $hostProcess=$group|Where-Object IDProcess -eq $app.Id
    if (!$hostProcess) {throw 'Missing app process'}
    $privateWS=($group|Measure-Object WorkingSetPrivate -Sum).Sum
    $committed=($group|Measure-Object PrivateBytes -Sum).Sum
    '{0,-20} {1,2} processes  {2,6:N1} MiB private WS ({3,6:N1} host)   {4,6:N1} MiB committed ({5,6:N1} host)' -f $phase,$group.Count,($privateWS/1MB),($hostProcess.WorkingSetPrivate/1MB),($committed/1MB),($hostProcess.PrivateBytes/1MB)
}

$running = @(Get-Process -Name WindowDimmer -ErrorAction SilentlyContinue)
if (!$Automate) {
    if (!$running.Count) { Write-Host 'Window Dimmer is not running.' }
    foreach ($app in $running) { Get-DimmerMemory 'Current' }
    return
}
if ($running.Count) { throw 'Close the running app before automated measurement.' }
$exe=(Resolve-Path -LiteralPath $File).Path
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$root=[System.Windows.Automation.AutomationElement]::RootElement
if ($CheckIdle -and !('DimmerPanelProbe' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class DimmerPanelProbe {
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
}
'@
}

function Find-DimmerControl([string]$name) {
    $query=if ($name -eq 'Slider') {
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Slider)
    } else {
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$name)
    }
    $rootQuery=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$app.Id)
    $deadline=[DateTime]::UtcNow.AddSeconds(20)
    while ([DateTime]::UtcNow -lt $deadline -and !$app.HasExited) {
        try {
            $windows=$root.FindAll([System.Windows.Automation.TreeScope]::Children,$rootQuery)
            foreach ($win in $windows) {
                if ($win.Current.Name -eq 'Window Dimmer' -and $win.Current.BoundingRectangle.Width -gt 100) {
                    foreach ($control in $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,$query)) {
                        if ($CheckIdle -and $name -eq 'Slider' -and $control.Current.Name -notlike '*Panel benchmark*') { continue }
                        if ($control.Current.IsEnabled -and !$control.Current.IsOffscreen -and
                            $control.Current.BoundingRectangle.Width -gt 0) {
                            if ($CheckIdle) { $script:panelHandle = [IntPtr]$win.Current.NativeWindowHandle }
                            return $control
                        }
                    }
                }
            }
        } catch [System.Runtime.InteropServices.COMException], [System.Windows.Automation.ElementNotAvailableException] {
            # UI Automation can lose a provider during WebView initialization.
            $root=[System.Windows.Automation.AutomationElement]::RootElement
        }
        Start-Sleep -Milliseconds 40
    }
    throw "Control missing: $name"
}

function Invoke-DimmerButton($button){
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Test-DimmerLevel([int]$set = 0) {
    $slider = Find-DimmerControl 'Slider'
    $value = $slider.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern)
    if ($set) {
        $value.SetValue($set)
        Start-Sleep -Milliseconds 300
    }
    $expected = if ($set) { $set } else { 125 }
    if ($value.Current.Value -ne $expected) { throw 'Adjusted fixture lost its level' }
    $app.Refresh()
    if (![DimmerPanelProbe]::IsWindowVisible($script:panelHandle)) { throw 'Missing visible panel handle' }
    Write-Host "RETAINED level=$expected handles=$($app.HandleCount) panel=$script:panelHandle"
}

function Show-DimmerPanel {
    $watch=[System.Diagnostics.Stopwatch]::StartNew()
    $trigger=[System.Threading.EventWaitHandle]::OpenExisting('Local\WindowDimmer.Open.v1')
    try { $null=$trigger.Set() } finally { $trigger.Dispose() }
    $null=Find-DimmerControl 'Slider'
    Write-Host "Reopen to visible enabled slider $($watch.ElapsedMilliseconds) ms"
    return (Find-DimmerControl 'Hide to tray')
}

if ($Startup) {
    # A normal launch, with an existing window to adjust. Do not touch its level.
    for ($trial=1; $trial -le $Cycles; $trial++) {
        $watch=[System.Diagnostics.Stopwatch]::StartNew()
        $app=Start-Process -FilePath $exe -PassThru -WindowStyle Hidden
        try {
            $null=Find-DimmerControl 'Slider'
            "Launch $trial to visible enabled slider $($watch.ElapsedMilliseconds) ms"
            Invoke-DimmerButton (Find-DimmerControl 'Quit Window Dimmer')
            if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) {throw 'Quit failed'}
        } finally {
            if (!$app.HasExited) { $app.Kill(); $app.WaitForExit() }
            $app.Dispose()
        }
    }
    return
}

$app=Start-Process -FilePath $exe -ArgumentList '--background' -PassThru -WindowStyle Hidden
try {
    $warm=[System.Diagnostics.Stopwatch]::StartNew()
    $ready=$null
    while (!$app.HasExited -and $warm.Elapsed.TotalSeconds -lt 60 -and $null -eq $ready) {
        try { $ready=[System.Threading.EventWaitHandle]::OpenExisting('Local\WindowDimmer.Open.v1') }
        catch [System.Threading.WaitHandleCannotBeOpenedException] {Start-Sleep -Milliseconds 150}
    }
    if ($null -eq $ready) { throw 'Failed to start' }
    $ready.Dispose()
    Start-Sleep -Seconds 6
    Get-DimmerMemory 'Tray'
    for ($i=1;$i -le $Cycles;$i++){
        $hide=Show-DimmerPanel
        if ($CheckIdle) {
            if ($i -eq 1) { Test-DimmerLevel 125 } else { Test-DimmerLevel }
        }
        Start-Sleep -Seconds 1
        Get-DimmerMemory "Open $i"
        Invoke-DimmerButton $hide
        $hide=$null
        Start-Sleep -Seconds 3
        Get-DimmerMemory "Hidden 3s"
        Start-Sleep -Seconds ($Wait - 3)
        Get-DimmerMemory "Hidden $($Wait)s"
        if ($CheckIdle) {
            $alive = [DimmerPanelProbe]::IsWindow($script:panelHandle)
            Write-Host "NATIVE hidden hwnd=$script:panelHandle alive=$alive"
            if ($alive -eq ($exe -like '*\dispose\WindowDimmer.exe')) { throw 'Unexpected hidden window lifetime' }
        }
    }
    $last=Show-DimmerPanel
    if ($CheckIdle) { Test-DimmerLevel }
    Invoke-DimmerButton $last
    Start-Sleep -Milliseconds 400
    Write-Host 'Quick reopen'
    $null=Show-DimmerPanel
    if ($CheckIdle) { Test-DimmerLevel; Test-DimmerLevel 100 }
    if ($CheckNative) {
        $startupLink = Join-Path ([Environment]::GetFolderPath('Startup')) 'Window Dimmer.lnk'
        $startupBefore = Test-Path -LiteralPath $startupLink
        $range = (Find-DimmerControl 'Slider').GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern)
        foreach ($value in 50,125,100) {
            $range.SetValue($value)
            Start-Sleep -Milliseconds 250
            if ($range.Current.Value -ne $value) { throw "Native slider value failed $value" }
            Write-Host "NATIVE slider $value%"
        }
        foreach ($control in 'Pause dimming','Resume dimming','Settings') {
            Invoke-DimmerButton (Find-DimmerControl $control)
        }
        foreach ($name in 'Appearance, Light','Appearance, Dark','Mouse wheel, Off','Keyboard, Ctrl + Shift') {
            $pattern = (Find-DimmerControl $name).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
            $pattern.Select()
            Start-Sleep -Milliseconds 120
            if (!$pattern.Current.IsSelected) { throw "Native selection failed $name" }
            Write-Host "NATIVE selected $name"
        }
        $toggle = (Find-DimmerControl 'Show brightness indicator').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        $toggle.Toggle()
        Start-Sleep -Milliseconds 180
        $saved = Get-Content (Join-Path $env:LOCALAPPDATA 'WindowDimmer\settings.json') -Raw | ConvertFrom-Json
        Write-Host "NATIVE saved theme=$($saved.Theme) wheel=$($saved.Wheel) keyboard=$($saved.Keys) indicator=$($saved.ShowLevel)"
        if ($startupBefore -ne (Test-Path -LiteralPath $startupLink)) { throw 'Unexpected login setting change' }
        if ($saved.Theme -ne 2 -or $saved.Wheel -ne 0 -or $saved.Keys -ne 6 -or $saved.ShowLevel -ne $false) {
            throw 'Unexpected settings on disk'
        }
        Invoke-DimmerButton (Find-DimmerControl 'Back')
        $null=Find-DimmerControl 'Slider'
        Write-Host 'NATIVE settings persisted and returned to the window list'
    }
    Invoke-DimmerButton (Find-DimmerControl 'Quit Window Dimmer')
    if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) {throw 'Quit failed'}
} finally {
    if (!$app.HasExited) { $app.Kill(); $app.WaitForExit() }
    $app.Dispose()
}
