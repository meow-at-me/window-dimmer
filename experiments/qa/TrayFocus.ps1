# Dot-source only on a disposable runner. Never publish the instrumented EXE.
function Get-TrayTrialRoot([string]$Base) {
    if ($env:GITHUB_ACTIONS -ne 'true' -or $env:DIMMER_RUNNER -ne 'github-hosted' -or
        $env:RUNNER_OS -ne 'Windows' -or !$env:GITHUB_WORKSPACE) { throw 'Hosted Windows only' }
    $root = Get-Item -LiteralPath $Base -ErrorAction Stop
    $workspace = (Get-Item -LiteralPath $env:GITHUB_WORKSPACE -ErrorAction Stop).FullName
    if ($root.FullName -ne $workspace -or $root.LinkType) { throw 'Expected the disposable checkout' }
    $root.FullName
}

function Set-TrayFocusProbe {
    param([Parameter(Mandatory)][string]$Base)
    $ErrorActionPreference = 'Stop'
    $root = Get-TrayTrialRoot $Base
    $extra = Join-Path $root 'tests/TrayFocus.cs'
    if (Test-Path -LiteralPath $extra) { throw 'Tray probe already installed' }
    function Replace-TrayAnchor([string]$Text, [string]$Anchor, [string]$Replacement) {
        $pos = $Text.IndexOf($Anchor, [StringComparison]::Ordinal)
        if ($pos -lt 0 -or $pos -ne $Text.LastIndexOf($Anchor, [StringComparison]::Ordinal)) {
            throw "Expected one tray anchor for $Anchor"
        }
        $Text.Replace($Anchor, $Replacement)
    }
    $app, $panel, $entry = foreach ($name in 'src/App.xaml.cs','src/DimmerPanel.cs','tests/Program.cs') {
        $item = Get-Item -LiteralPath (Join-Path $root $name)
        if ($item.LinkType -or $item.Directory.LinkType) { throw "Linked source $name" }
        $item
    }
    # Replace only the test activation route. The real OpenPanel and ActivateFromTray
    # run unchanged. A second signal exits cleanly after the assertions.
    $route = @'
if (!_exiting)
{
    if (TrayProbe == null) OpenPanel();
    else if (_panel != null) Quit();
    else
    {
        OpenPanel(fromTray: true);
        using var opened = EventWaitHandle.OpenExisting(TrayProbe + ".opened");
        opened.Set();
    }
}
'@
    $barrier = @'
internal static string? TrayProbe =>
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
        Environment.GetEnvironmentVariable("DIMMER_RUNNER") == "github-hosted" &&
        Environment.GetEnvironmentVariable("RUNNER_OS") == "Windows" &&
        Guid.TryParseExact(Environment.GetEnvironmentVariable("DIMMER_TRAY_TOKEN"), "N", out var token)
            ? @"Local\WindowDimmer.TrayQA." + token.ToString("N") : null;

    private void CreatePanel()
    {
        if (TrayProbe is string probe)
        {
            using var entered = EventWaitHandle.OpenExisting(probe + ".entered");
            using var resume = EventWaitHandle.OpenExisting(probe + ".resume");
            entered.Set();
            if (!resume.WaitOne(10000)) throw new TimeoutException("Tray fixture did not resume creation.");
        }
'@
    $hostCode = (Get-Content -LiteralPath $app.FullName -Raw -Encoding utf8).ReplaceLineEndings([string][char]10)
    $hostCode = Replace-TrayAnchor $hostCode 'if (!_exiting) OpenPanel();' $route
    $hostCode = Replace-TrayAnchor $hostCode ("private void CreatePanel()" + [char]10 + '    {') $barrier
    $registered = @'
if (!background) OpenPanel();
        else if (TrayProbe is string channel)
        {
            using var registered = EventWaitHandle.OpenExisting(channel + ".registered");
            registered.Set();
        }
'@
    $hostCode = Replace-TrayAnchor $hostCode 'if (!background) OpenPanel();' $registered
    $ready = @'
_ready = true;
            Push();
            if (App.TrayProbe is string probe)
            {
                using var confirmed = System.Threading.EventWaitHandle.OpenExisting(probe + ".ready");
                confirmed.Set();
            }
'@
    $panelCode = (Get-Content -LiteralPath $panel.FullName -Raw -Encoding utf8).ReplaceLineEndings([string][char]10)
    $panelCode = Replace-TrayAnchor $panelCode ('_ready = true;' + [char]10 + '            Push();') $ready
    $start = 'if (args.Contains("--latency-target"))'
    $testCode = Replace-TrayAnchor (Get-Content -LiteralPath $entry.FullName -Raw -Encoding utf8) $start (
        'if (args.Length == 2 && args[0] == "--tray-focus") { TrayFocus(args[1]); return 0; } ' + $start)
    Copy-Item -LiteralPath "$PSScriptRoot/TrayFocus.cs" -Destination $extra
    Set-Content -LiteralPath $app.FullName -Value $hostCode -NoNewline -Encoding utf8
    Set-Content -LiteralPath $panel.FullName -Value $panelCode -NoNewline -Encoding utf8
    Set-Content -LiteralPath $entry.FullName -Value $testCode -NoNewline -Encoding utf8
}

function Invoke-TrayFocusTrial {
    param([Parameter(Mandatory)][string]$Base,
          [Parameter(Mandatory)][ValidateSet('control','fixed')][string]$Variant)
    $ErrorActionPreference = 'Stop'
    $root = Get-TrayTrialRoot $Base
    Push-Location -LiteralPath $root
    try {
        $log = @(dotnet tests/bin/Release/net10.0-windows/WindowDimmer.Tests.dll --tray-focus $Variant)
        $result = $LASTEXITCODE
        $log
        if ($result -or $log -notcontains "TRAY-FOCUS SUMMARY variant=$Variant matched=2/2") {
            throw "Incomplete tray focus $Variant trial, exit $result"
        }
    } finally { Pop-Location }
}
