# Only transform the instrumented copy built in this matrix job.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:DIMMER_RUNNER -ne 'github-hosted' -or
    $env:RUNNER_OS -ne 'Windows' -or (Get-Location).Path -ne $env:GITHUB_WORKSPACE) {
    throw 'Hosted Windows checkout required'
}
function Set-TrialCode([string]$path, [Collections.IDictionary]$edits) {
    if ((Get-Item -LiteralPath $path).LinkType) { throw 'Expected an ordinary file' }
    $source = Get-Content -LiteralPath $path -Raw -Encoding utf8
    foreach ($key in $edits.Keys) {
        $pos = $source.IndexOf($key, [StringComparison]::Ordinal)
        if ($pos -lt 0 -or $pos -ne $source.LastIndexOf($key, [StringComparison]::Ordinal)) {
            throw "Missing or ambiguous trial anchor in $path ($key)"
        }
        $source = $source.Replace($key, $edits[$key])
    }
    Set-Content -LiteralPath $path -Value $source -Encoding utf8 -NoNewline
}
if ($env:DIMMER_BUILD -eq 'worker-guard') {
    # Wall-clock deadline only for a missed event. Direct callbacks remain immediate.
    Set-TrialCode src/Brightness.cs @{
        'new DispatcherTimer(TimeSpan.FromMilliseconds(8),' = 'new DispatcherTimer(TimeSpan.FromMilliseconds(40),'
    }
} elseif ($env:DIMMER_BUILD -like 'loader*') {
    # Only a static string lookup runs in the pool. Creation, control access,
    # callbacks and cleanup all stay on the panel's original WPF dispatcher.
    Set-TrialCode src/DimmerPanel.cs @{
        'private Task<CoreWebView2Environment>? _startupEnvironment;' = @'
private Task<CoreWebView2Environment>? _startupEnvironment;
    private Task? _loader;
'@
        'try { PanelTrace.Mark("env.begin"); _startupEnvironment = _environment(); PanelTrace.Mark("env.return"); }' = @'
try
            {
                _loader = Task.Run(() =>
                {
                    PanelTrace.Mark("loader.begin");
                    try { _ = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
                    catch (Exception e) when (e is not OutOfMemoryException) { PanelTrace.Mark("loader.missing"); }
                    PanelTrace.Mark("loader.return");
                });
            }
'@
        'if (_startupEnvironment == null) PanelTrace.Mark("env.begin");' = @'
if (_loader is { } loader)
            {
                await loader;
                if (attempt != _attempt) return;
                _loader = null;
            }
            if (_startupEnvironment == null) PanelTrace.Mark("env.begin");
'@
    }
} else { throw 'Unknown cold-start build' }
