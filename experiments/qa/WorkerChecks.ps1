# Apply after Set-WorkerTrial in a separate test checkout. Never publish this build.
function Get-WorkerCheckRoot([string]$Base) {
    if ($env:GITHUB_ACTIONS -ne 'true' -or $env:DIMMER_RUNNER -ne 'github-hosted' -or
        $env:RUNNER_OS -ne 'Windows' -or !$env:GITHUB_WORKSPACE) { throw 'Hosted Windows only' }
    $root = Get-Item -LiteralPath $Base -ErrorAction Stop
    $workspace = (Get-Item -LiteralPath $env:GITHUB_WORKSPACE -ErrorAction Stop).FullName
    for ($dir = $root; $dir; $dir = $dir.Parent) {
        if ($dir.LinkType) { throw 'Linked checkout' }
        if ($dir.FullName -eq $workspace) { return $root.FullName }
    }
    throw 'Expected a disposable source tree in the checkout'
}

function Set-WorkerChecks {
    param([Parameter(Mandatory)][string]$Base)
    $ErrorActionPreference = 'Stop'
    $root = Get-WorkerCheckRoot $Base
    $worker = Get-Item -LiteralPath (Join-Path $root 'src/WorkerBrightness.cs')
    $tests = Get-Item -LiteralPath (Join-Path $root 'tests/Latency.cs')
    $extra = Join-Path $root 'tests/WorkerChecks.cs'
    if ($worker.LinkType -or $worker.Directory.LinkType -or $tests.LinkType -or
        $tests.Directory.LinkType -or (Test-Path -LiteralPath $extra)) { throw 'Expected clean worker trial sources' }
    function Replace-WorkerAnchor([string]$Text, [string]$Key, [string]$New) {
        $at = $Text.IndexOf($Key, [StringComparison]::Ordinal)
        if ($at -lt 0 -or $at -ne $Text.LastIndexOf($Key, [StringComparison]::Ordinal)) {
            throw "Expected a single worker anchor for $Key"
        }
        $Text.Replace($Key, $New)
    }
    # Use Brightness's existing injection point. Leave scheduling and delivery intact.
    $code = Get-Content -LiteralPath $worker.FullName -Raw -Encoding utf8
    $code = Replace-WorkerAnchor $code 'internal WorkerBrightness()' 'internal WorkerBrightness(Func<nint, bool>? exclude = null)'
    $code = Replace-WorkerAnchor $code '_engine = new Brightness();' '_engine = new Brightness(exclude);'
    $entry = Get-Content -LiteralPath $tests.FullName -Raw -Encoding utf8
    $guard = 'if (args.Contains("--uncover")) RequireHostedUncover();'
    $route = 'if (args.Contains("--uncover")) { Uncover(target, p); return; }'
    $entry = Replace-WorkerAnchor $entry $guard ('if (args.Contains("--worker-checks")) RequireWorkerChecks(); ' + $guard)
    $entry = Replace-WorkerAnchor $entry $route ('if (args.Contains("--worker-checks")) { WorkerChecks(target, p); return; } ' + $route)
    Copy-Item -LiteralPath "$PSScriptRoot/WorkerChecks.cs" -Destination $extra
    Set-Content -LiteralPath $worker.FullName -Value $code -Encoding utf8 -NoNewline
    Set-Content -LiteralPath $tests.FullName -Value $entry -Encoding utf8 -NoNewline
}

function Invoke-WorkerChecks {
    param([Parameter(Mandatory)][string]$Base)
    $ErrorActionPreference = 'Stop'
    $root = Get-WorkerCheckRoot $Base
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet', 'tests/bin/Release/net10.0-windows/WindowDimmer.Tests.dll --latency --worker-checks')
    $start.WorkingDirectory = $root
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $proc = [Diagnostics.Process]::Start($start)
    try {
        $output = $proc.StandardOutput.ReadToEndAsync()
        $timeout = !$proc.WaitForExit(120000)
        if ($timeout) { $proc.Kill($true) }
        if (!$output.Wait(5000)) { throw 'Worker test did not release stdout' }
        $output.Result
        if ($timeout -or $proc.ExitCode -or !$output.Result.Contains('WORKER-CHECKS COMPLETE')) {
            throw 'Worker checks failed or did not exit normally'
        }
    } finally { $proc.Dispose() }
}
