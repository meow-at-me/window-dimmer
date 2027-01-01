# The test fixture owns this entire disposable desktop. Never run it on a user's session.
$ErrorActionPreference = 'Stop'
if ($env:DIMMER_RUNNER -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true') { throw 'Hosted Windows only' }
$variants = 'control','events','mag','pulse','dwm'
$bad = [Collections.Generic.HashSet[string]]::new()
$built = @{}
function New-RendererBuild([string] $variant) {
    $base = "artifacts/variants/$variant"
    foreach ($sub in 'src','tests','docs','ui/dist') {
        $dir = New-Item -ItemType Directory -Path "$base/$sub" -Force
        Get-ChildItem -LiteralPath $sub -File | Copy-Item -Destination $dir.FullName
    }
    if ($variant -eq 'events') {
        git apply --ignore-space-change --directory=$base experiments/events/restore.patch
        if ($LASTEXITCODE) { throw 'Patch did not match' }
    }
    if ($variant -in 'mag','dwm','pulse') {
        Copy-Item "experiments/graphics/$variant/Lightness.cs" "$base/src/" -Force
    }
    if ($variant -in 'mag','dwm') {
        $file = "$base/src/Shade.cs"
        $text = Get-Content $file -Raw
        $new = if ($variant -eq 'dwm') {
            $text.Replace('_lightness.Align(frame)', '_lightness.Align(target, frame)')
        } else {
            $text.Replace('_last = frame;', 'if (!visible) _lightness?.Present(); _last = frame;')
        }
        if ($new -eq $text) { throw 'Unexpected Shade API' }
        Set-Content $file $new
    }
    dotnet build "$base/tests" -c Release -v:q
    if ($LASTEXITCODE) { throw 'Compilation failed' }
    $built[$variant] = "$base/tests/bin/Release/net10.0-windows/WindowDimmer.Tests.dll"
    $size = (Get-ChildItem "$base/src/*.cs" | Measure-Object -Property Length -Sum).Sum
    Write-Host "SOURCE $variant $size bytes of C#"
}
function Invoke-RendererTrial($name, $pass, $test) {
    $log = "artifacts/variants/$name/$pass-$($test.Split(' ')[0]).log"
    Write-Host "TRIAL $name $pass $test"
    $proc = Start-Process dotnet -ArgumentList "$($built[$name]) $test" -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    try {
        $timeout = !$proc.WaitForExit(90000)
        if ($timeout) { $proc.Kill($true) }
        $proc.WaitForExit()
        Get-Content $log, "$log.err"
        if ($timeout) { throw '90 second timeout' }
        if ($proc.ExitCode) { throw "Exit code $($proc.ExitCode)" }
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
        $tests = if ($pass -eq 1) { '--probe --strict','--restore','--capture --text','--focus','--latency' }
                 else { '--probe --strict','--restore' }
        foreach ($test in $tests) {
            try { Invoke-RendererTrial $name $pass $test }
            catch { Write-Host "RESULT $name $pass $test REJECT $_"; [void] $bad.Add($name) }
        }
    }
}
foreach ($name in $variants) {
    if ($bad.Contains($name)) { Write-Host "VERDICT $name vetoed" }
    else { Write-Host "VERDICT $name passed these software tests only" }
}
# Vetoes are trial results. A successful experiment job means all comparisons ran.
if ($built.Count -ne $variants.Length) { throw 'Incomplete builds' }
exit 0
