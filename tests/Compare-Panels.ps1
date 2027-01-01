# Build two disposable copies of the same host on the isolated Windows runner.
# The WPF copy opens BasicPanel directly. Do not charge it a WebView failure.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:DIMMER_RUNNER -ne 'github-hosted') {
    throw 'Use the panels suite on a GitHub-hosted Windows worker.'
}
$folder = New-Item -Path 'native-panel' -ItemType Directory
Get-ChildItem -LiteralPath src -File | Copy-Item -Destination $folder
function Set-FixtureText($file, $before, $after) {
    $path = Join-Path $folder $file
    $source = Get-Content -LiteralPath $path -Raw
    if (!$source.Contains($before)) { throw "Update the panel fixture in $file" }
    $source.Replace($before, $after) | Set-Content -LiteralPath $path -Encoding utf8
}
Set-FixtureText 'App.xaml.cs' 'openAtStartup: true' 'openAtStartup: false'
Set-FixtureText 'DimmerPanel.cs' '        LoadBrowser();' '        if (_basic == null) UseBasicPanel(_attempt);'
Set-FixtureText 'BasicPanel.xaml' 'x:Name="Quit" Content="Quit"' 'x:Name="Quit" Content="Quit" AutomationProperties.Name="Quit Window Dimmer"'
foreach ($project in 'src', 'native-panel','native-full') {
    $source = if ($project -eq 'native-full') { 'experiments/panel' } else { $project }
    dotnet publish $source -c Release -r win-x64 --self-contained true `
        '-p:PublishSingleFile=true' '-p:EnableCompressionInSingleFile=false' `
        '-p:PublishReadyToRun=true' '-p:PublishReadyToRunComposite=false' `
        '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:DebugType=None' `
        '-p:DebugSymbols=false' -o "artifacts/$project"
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    $mb = (Get-Item "artifacts/$project/WindowDimmer.exe").Length / 1MB
    Write-Host ("UI {0} executable {1:F2} MiB" -f $project,$mb)
}
Add-Type -AssemblyName System.Windows.Forms
$fixture = [System.Windows.Forms.Form]::new()
$fixture.Text = 'Panel benchmark'
$fixture.Show()
try {
    foreach ($name in 'src','native-panel','native-full','native-panel','native-full','src','native-full','src','native-panel') {
        Write-Host "UI $name"
        .\tests\Measure-Memory.ps1 -File ".\artifacts\$name\WindowDimmer.exe" -Startup -Automate
    }
    foreach ($name in 'native-panel','src','native-full') {
        Write-Host "UI $name"
        .\tests\Measure-Memory.ps1 -File ".\artifacts\$name\WindowDimmer.exe" -Automate -CheckNative:($name -eq 'native-full')
    }
} finally { $fixture.Dispose() }
