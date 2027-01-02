# Only disposable Windows desktops. Build into a private copy, without changing
# the ordinary harness, product, installed SDK or the user's transparency policy.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:DIMMER_RUNNER -ne 'github-hosted') { throw 'Hosted runner required' }
$mode = $env:DIMMER_BRUSH
if ($mode -notin 'thumbnail','host') { throw 'Unknown backdrop brush' }
$base = "artifacts/variants/backdrop-$mode"
foreach ($sub in 'src','tests','docs','ui/dist') {
    $dir = New-Item -ItemType Directory -Path "$base/$sub" -Force
    Get-ChildItem -LiteralPath $sub -File | Copy-Item -Destination $dir.FullName
}
Copy-Item "$PSScriptRoot/Lightness.cs" "$base/src/" -Force
Copy-Item "$PSScriptRoot/Calibration.cs" "$base/tests/"
function Set-TrialLine($file, $old, $new) {
    $text = Get-Content -LiteralPath "$base/$file" -Raw
    if (!$text.Contains($old)) { throw "Unexpected $file" }
    Set-Content -LiteralPath "$base/$file" -Value $text.Replace($old, $new)
}
Set-TrialLine 'src/Shade.cs' '_lightness.Align(frame)' '_lightness.Align(target, frame)'
Set-TrialLine 'tests/Latency.cs' 'CreateWindowEx(ExTopmost,' 'CreateWindowEx(BrushFixtureStyle | (uint)ExTopmost,'
Set-TrialLine 'tests/TextTest.cs' 'CreateWindowEx(ExTopmost | ExToolWindow,' 'CreateWindowEx(BrushFixtureStyle | (uint)(ExTopmost | ExToolWindow),'
Set-TrialLine 'tests/Latency.cs' 'ShowWindow(window, 4);' 'PrepareBrushFixture(window); ShowWindow(window, 4);'
Set-TrialLine 'tests/TextTest.cs' 'ShowWindow(handle, 4);' 'PrepareBrushFixture(handle); ShowWindow(handle, 4);'
$entry = 'if (args.Contains("--uncover")) { Uncover'
Set-TrialLine 'tests/Latency.cs' $entry ('if (args.Contains("--calibrate")) { CalibrateBrush(target, p); return; } ' + $entry)
dotnet build "$base/tests" -c Release
if ($LASTEXITCODE) { throw 'Could not build test harness copy' }
$bin = "$base/tests/bin/Release/net10.0-windows"
$vs = & "$([Environment]::GetFolderPath('ProgramFilesX86'))\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Missing Visual C++ tools' }
Import-Module "$vs\Common7\Tools\Microsoft.VisualStudio.DevShell.dll"
Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation -DevCmdArguments '-arch=x64 -host_arch=x64' | Out-Null
Push-Location -LiteralPath $bin
try {
    & cl.exe /nologo /std:c++20 /EHsc /permissive- /O2 /MT /LD /DUNICODE /D_UNICODE "$PSScriptRoot/BrushTrial.cpp" /link /OUT:BrushTrial.dll windowsapp.lib CoreMessaging.lib dwmapi.lib user32.lib d2d1.lib dxguid.lib
    if ($LASTEXITCODE) { throw 'Could not build the SDK brush helper' }
} finally { Pop-Location }

$test = "$bin/WindowDimmer.Tests.dll"
$transparency = Get-ItemPropertyValue -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize' -Name EnableTransparency -ErrorAction SilentlyContinue
Write-Host "BRUSH mode=$mode os=$([Environment]::OSVersion.Version) EnableTransparency=$transparency"
$env:DIMMER_LAYERED_FIXTURE = '0'
$rows = dotnet $test --probe --calibrate | ForEach-Object { Write-Host $_; $_ }
if (!$LASTEXITCODE -and $rows -contains 'CALIBRATE ordinary affinity unavailable') {
    Write-Host "BRUSH ordinary unsupported. Starting separate opaque layered fixture."
    $env:DIMMER_LAYERED_FIXTURE = '1'
    $rows = dotnet $test --probe --calibrate | ForEach-Object { Write-Host $_; $_ }
}
if ($LASTEXITCODE -or !($rows -match '^CALIBRATE complete samples=10 misses=\d+$')) {
    throw "BRUSH $mode calibration could not complete"
}
if (!($rows -contains 'CALIBRATE complete samples=10 misses=0')) {
    Write-Host "VERDICT $mode REJECT calibration"
    # Trace a fixed input through exactly the same matrix and layer. Repeat
    # without the thumbnail to distinguish a hidden sprite from a bad effect.
    foreach ($check in "$mode-control",'standalone-control') {
        $env:DIMMER_BRUSH = $check
        Write-Host "CONTROL $check constant=64 expected-black=32 expected-white=223"
        $samples = dotnet $test --probe --calibrate | ForEach-Object { Write-Host $_; $_ }
        if ($LASTEXITCODE) { throw "Could not measure $check" }
        $pass = $samples -contains 'CALIBRATE complete samples=10 misses=0'
        Write-Host "CONTROL $check matched=$pass"
    }
    $env:DIMMER_BRUSH = $mode
    return
}
$failed = @()
foreach ($trial in 'stamp','black','gray','text','restore') {
    Write-Host "BRUSH mode=$mode test=$trial"
    if ($trial -eq 'stamp') { dotnet $test --probe --stamp --strict }
    elseif ($trial -in 'black','gray') {
        $env:DIMMER_COVER = $trial
        dotnet $test --uncover --strict
    }
    else { dotnet $test "--$trial" }
    if ($LASTEXITCODE) { $failed += $trial }
}
if ($failed.Count) { throw "VERDICT $mode REJECT check logs for $failed" }
Write-Host "VERDICT $mode PASS synthetic screening"
