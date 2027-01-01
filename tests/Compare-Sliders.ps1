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
    $trial = @()
    if ($Stage -eq 'delay') {
        python tests/test_panel.py
        if ($LASTEXITCODE) { throw 'Original panel regression' }
        python tests/test_panel_delay.py | Tee-Object -Variable trial
    } else {
        if ($Stage -eq 'drag') {
            .\build.ps1 -UseBuiltPanel -SkipInstaller
            if ($LASTEXITCODE) { throw 'Package build failed' }
        }
        dotnet build tests -c Release
        if ($LASTEXITCODE) { throw 'Test harness build failed' }
        dotnet tests/bin/Release/net10.0-windows/WindowDimmer.Tests.dll "--panel-$Stage" | Tee-Object -Variable trial
    }
    $result = $LASTEXITCODE
    Write-Host "SLIDER $Stage $variant exit=$result"
    if ($result -eq 77) { Write-Host 'Unverified environment'; exit $result }
    # Tee stdout only. Keep native stderr visible and reject partial runs even
    # when the last completed case already demonstrated a control regression.
    $lines = @($trial)
    switch ($Stage) {
        'keys' {
            $rows = @($lines -match '^KEYS from=.* correct=(True|False)$')
            $failures = @($rows -match ' correct=False$').Count
            $complete = $rows.Count -eq 7
        }
        'drag' {
            $rows = @($lines -match '^PANEL \w+ \d+->\d+ .* stable-samples=([89]|[1-9]\d+) reverted=(True|False) focused=(True|False)$')
            $failures = @($rows -match ' reverted=True ').Count
            $complete = $rows.Count -eq 11
        }
        'delay' {
            $rows = @($lines -match '^DELAY [\w-]+ (PASS|FAIL) commands=\[\{')
            $failures = @($rows -match '^DELAY [\w-]+ FAIL ').Count
            $complete = $rows.Count -eq 7 -and ($lines -match "^DELAY passed=$(7 - $failures)/7 failed=")
        }
    }
    Write-Host "SLIDER $Stage $variant cases=$($rows.Count) failures=$failures complete=$complete"
    if ($complete -and !$result -and !$failures) { continue }
    if ($complete -and $variant -eq 'control' -and $result -eq 1 -and $failures) { continue }
    if ($result) { exit $result }
    throw "Incomplete or inconsistent slider results for $Stage $variant"
}
