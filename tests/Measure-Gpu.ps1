param([switch] $Cover)
# The Windows runner may report synthetic GPU instances or no matching rows.
# Preserve missing data. Do not translate these readings into power or wattage.
$ErrorActionPreference = 'Stop'
if ($env:DIMMER_RUNNER -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true') { throw 'Hosted runner required' }
$counter = 'Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine'
function Write-EngineReadings($label, $rows) {
    $rows = @($rows)
    if (!$rows.Count) { Write-Host "ENGINE $label unavailable"; return }
    $result = $rows | Measure-Object -Average -Maximum
    Write-Host ("ENGINE {0} n={1} mean-busiest={2:F2}% peak={3:F2}%" -f $label,$result.Count,$result.Average,$result.Maximum)
}
function Get-EngineReading($samples, $processId) {
    $found = @($samples | Where-Object { $_.Name -like "pid_$($processId)_*" -and $null -ne $_.UtilizationPercentage })
    if ($found.Count) { return ($found | Measure-Object -Property UtilizationPercentage -Maximum).Maximum }
}
$i=0
$projects = if ($Cover) { 'tests','tests' } else { 'previous/tests','tests','tests','previous/tests' }
foreach ($project in $projects) {
    $i++
    Write-Host "DEVICE trial=$i project=$project"
    $log = Join-Path $env:RUNNER_TEMP "power-$i.log"
    $test = "$project/bin/Release/net10.0-windows/WindowDimmer.Tests.dll"
    $flags = '--power'
    if ($Cover) { $flags += ' --cover'; if ($i -eq 2) { $flags += ' --reverse' } }
    $p = Start-Process dotnet -ArgumentList "$test $flags" -PassThru -WindowStyle Hidden -RedirectStandardOutput $log
    try {
        $dwm = Get-Process -Name dwm | Where-Object SessionId -eq $p.SessionId | Select-Object -First 1
        $data = @{}
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while (!$p.HasExited -and $clock.Elapsed.TotalSeconds -lt 100) {
            Start-Sleep -Milliseconds 580
            $start = Get-Content -LiteralPath $log -Tail 1
            if ([string]::IsNullOrWhiteSpace($start)) { continue }
            if (!$start.StartsWith('MEASURE ')) { continue }
            $phase = $start.Substring(8).Trim()
            $rows = @(Get-CimInstance $counter -Property Name,UtilizationPercentage -ErrorAction SilentlyContinue)
            if ((Get-Content -LiteralPath $log -Tail 1) -ne $start) { continue }
            if (!$data.ContainsKey($phase)) { $data[$phase] = @{ app=@(); dwm=@(); skip=2 } }
            # Exclude two samples near the transition to limit window overlap.
            if ($data[$phase].skip -gt 0) { $data[$phase].skip--; continue }
            $appReading = Get-EngineReading $rows $p.Id
            $desktopReading = Get-EngineReading $rows $dwm.Id
            if ($null -ne $appReading) { $data[$phase].app += $appReading }
            if ($null -ne $desktopReading) { $data[$phase].dwm += $desktopReading }
        }
        if (!$p.HasExited) { $p.Kill($true); throw 'Power trial timed out' }
        $p.WaitForExit()
        Get-Content $log
        if ($p.ExitCode) { throw 'Power test failed' }
        $states = if ($Cover) {
            foreach ($percent in 0,50,100) { foreach ($level in 100,50,125) { "level$level-cover$percent" } }
        } else { 'ready','dim','boost','minimized','paused','reset' }
        foreach ($state in $states) {
            foreach ($who in 'app','dwm') {
                if (!$data.ContainsKey($state)) { Write-Host "ENGINE $state $who unavailable"; continue }
                Write-EngineReadings "$state $who" $data[$state][$who]
            }
        }
    } finally {
        if (!$p.HasExited) { $p.Kill($true); $p.WaitForExit() }
        $p.Dispose()
    }
}
