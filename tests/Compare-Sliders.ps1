param([Parameter(Mandatory)][ValidateSet('keys','drag','delay')][string] $Stage)
$ErrorActionPreference = 'Stop'
if ($env:DIMMER_RUNNER -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true') { throw 'Hosted Windows only' }
$patch = 'experiments/panel/ack/slider.patch'
if ($Stage -eq 'delay') {
    # Optional browser tests use the Edge installation on this runner.
    python -m pip install --disable-pip-version-check --only-binary=:all: 'playwright==1.56.0'
    if ($LASTEXITCODE) { throw 'Playwright installation failed' }
} else {
    $file = if ($Stage -eq 'keys') { 'PanelKeys' } else { 'PanelDrag' }
    $call = if ($Stage -eq 'keys') { '{ PanelKeys(); return 0; }' } else { 'return PanelDrag();' }
    Copy-Item "experiments/qa/$file.cs" tests
    $entry = 'if (args.Contains("--latency-target"))'
    $code = Get-Content tests/Program.cs -Raw
    if (!$code.Contains($entry)) { throw 'Test entry point changed' }
    $code.Replace($entry, 'if (args.Contains("--panel-' + $Stage + '")) ' + $call + ' ' + $entry) | Set-Content tests/Program.cs
}
# Reconstruct the previous panel in this disposable checkout. Restore the
# integrated sources from HEAD before exercising the version under test.
foreach ($variant in 'control','ack') {
    Write-Host "SLIDER $Stage $variant"
    if ($variant -eq 'control') {
        git apply --reverse --ignore-space-change $patch
    } else {
        git apply --ignore-space-change $patch
        if ($LASTEXITCODE) { throw 'Unable to restore the integrated panel' }
        git diff --exit-code -- src/DimmerPanel.cs ui/main.tsx
    }
    if ($LASTEXITCODE) { throw 'Unexpected slider source' }
    npm.cmd --prefix ui run build
    if ($LASTEXITCODE) { throw 'UI build failed' }
    if ($Stage -eq 'delay') {
        python tests/test_panel.py
        if ($LASTEXITCODE) { throw 'Original panel regression' }
        python tests/test_panel_delay.py
    } else {
        if ($Stage -eq 'drag') {
            .\build.ps1 -UseBuiltPanel -SkipInstaller
            if ($LASTEXITCODE) { throw 'Package build failed' }
        }
        dotnet build tests -c Release
        if ($LASTEXITCODE) { throw 'Test harness build failed' }
        dotnet tests/bin/Release/net10.0-windows/WindowDimmer.Tests.dll "--panel-$Stage"
    }
    $result = $LASTEXITCODE
    Write-Host "SLIDER $Stage $variant exit=$result"
    if ($result -eq 77) { throw 'Unverified environment' }
    if ($variant -eq 'ack' -and $result) { throw "Candidate failed $Stage" }
}
