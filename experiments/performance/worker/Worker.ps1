# Dot-source on the disposable runner after the optional Set-PanelTrace step.
function Set-WorkerTrial {
    param([Parameter(Mandatory)][string]$Base)
    $ErrorActionPreference = 'Stop'
    if ($env:GITHUB_ACTIONS -ne 'true' -or $env:DIMMER_RUNNER -ne 'github-hosted' -or
        $env:RUNNER_OS -ne 'Windows' -or !$env:GITHUB_WORKSPACE) { throw 'Hosted Windows only' }
    $workspace = (Get-Item -LiteralPath $env:GITHUB_WORKSPACE).FullName
    $src = Get-Item -LiteralPath (Join-Path $Base 'src')
    for ($dir = $src; $dir.FullName -ne $workspace; $dir = $dir.Parent) {
        if (!$dir -or $dir.LinkType) { throw 'Expected an isolated source folder within the checkout' }
    }
    $worker = Join-Path $src.FullName 'WorkerBrightness.cs'
    if (Test-Path -LiteralPath $worker) { throw 'Worker source already exists' }

    # All host edits are confined to the packaged background path. The native
    # layer checks, shortcuts and independent low-level mouse hook stay intact.
    $edits = @{
        'Brightness.cs' = @{
            'internal sealed class Brightness : IDisposable' = 'internal sealed partial class Brightness : IPanelBrightness'
        }
        'App.xaml.cs' = @{
            'private Brightness _brightness' = 'private IPanelBrightness _brightness'
            '_brightness = new Brightness();' = '_brightness = background ? new WorkerBrightness() : new Brightness();'
            '_input = new Shortcuts(Change);' = 'if (!background) _input = new Shortcuts(Change);'
            'Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,' = 'if (!background) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,'
            '_brightness.Prepare();' = '((Brightness)_brightness).Prepare();'
            '_panel!.ShortcutStatus(_input.KeyboardReady, _input.MouseReady);' = 'Configure();'
            '_panel.Open(foreground);' = '_panel!.Open(foreground);'
            '_input.Configure(_settings, _brightness.Paused);' = @'
if (_brightness is WorkerBrightness worker)
        {
            var (keys, wheel) = worker.Configure(_settings);
            _panel?.ShortcutStatus(keys, wheel);
            return;
        }
        _input.Configure(_settings, _brightness.Paused);
'@
        }
        'DimmerPanel.cs' = @{
            'readonly Brightness _brightness' = 'readonly IPanelBrightness _brightness'
            'DimmerPanel(Brightness brightness,' = 'DimmerPanel(IPanelBrightness brightness,'
            'const string saveError =' = @'
if (_brightness is WorkerBrightness worker && (cmd.action == "indicator" || cmd.action == "theme"))
            worker.Configure(_settings);
        const string saveError =
'@
        }
        'BasicPanel.cs' = @{
            'readonly Brightness _brightness' = 'readonly IPanelBrightness _brightness'
            'BasicPanel(Brightness brightness,' = 'BasicPanel(IPanelBrightness brightness,'
        }
    }
    $patched = @{}
    foreach ($file in $edits.Keys) {
        $item = Get-Item -LiteralPath (Join-Path $src.FullName $file)
        if ($item.LinkType) { throw "Linked worker source $file" }
        $code = Get-Content -LiteralPath $item.FullName -Raw -Encoding utf8
        foreach ($key in $edits[$file].Keys) {
            $first = $code.IndexOf($key, [StringComparison]::Ordinal)
            if ($first -lt 0 -or $first -ne $code.LastIndexOf($key, [StringComparison]::Ordinal)) {
                throw "Expected one worker trial anchor in $file for $key"
            }
            $code = $code.Replace($key, $edits[$file][$key])
        }
        if ($file -eq 'Brightness.cs') {
            # Only the successful Set path identifies one dirty target.
            # Pause, removal and reset must still publish full snapshots.
            $parts = [regex]::Split($code, [regex]::Escape('Changed?.Invoke();'))
            if ($parts.Length -ne 5 -or !$parts[0].Contains('public void Set(Target target, int value)') -or
                !$parts[1].Contains('private void Warn(string message)')) { throw 'Unexpected brightness notifications' }
            $code = $parts[0] + 'Notify(target);' + ($parts[1..4] -join 'Notify();')
        }
        $patched[$item.FullName] = $code
    }
    Copy-Item -LiteralPath "$PSScriptRoot\WorkerBrightness.cs" -Destination $worker
    foreach ($file in $patched.Keys) {
        Set-Content -LiteralPath $file -Value $patched[$file] -Encoding utf8 -NoNewline
    }
}
