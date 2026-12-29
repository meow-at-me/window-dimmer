[CmdletBinding()]
param(
    [switch] $SkipInstaller,
    [switch] $UseBuiltPanel,
    [switch] $DesktopTests
)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    if ($env:OS -ne 'Windows_NT' -or -not [Environment]::Is64BitOperatingSystem) {
        throw 'Window Dimmer requires 64-bit Windows.'
    }

    function Invoke-DimmerDotnet {
        & dotnet @args
        if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed ($LASTEXITCODE)" }
    }

    if (-not $UseBuiltPanel) {
        Push-Location 'ui'
        try {
            npm.cmd ci --no-audit --no-fund
            if ($LASTEXITCODE -ne 0) { throw 'npm ci failed' }
            npm.cmd run build
            if ($LASTEXITCODE -ne 0) { throw 'Panel build failed' }
        }
        finally {
            Pop-Location
        }
    }
    $testArgs = @('run', '--project', 'tests', '-c', 'Release')
    if ($DesktopTests) { $testArgs += @('--', '--desktop', '--input', '--preview', '--catalog') }
    Invoke-DimmerDotnet @testArgs

    # File-backed runtime pages stay shareable. Compress the installer instead.
    Invoke-DimmerDotnet publish src -c Release -r win-x64 --self-contained true `
        '-p:PublishSingleFile=true' '-p:EnableCompressionInSingleFile=false' `
        '-p:PublishReadyToRun=true' '-p:PublishReadyToRunComposite=false' `
        '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:DebugType=None' `
        '-p:DebugSymbols=false' -o artifacts\portable

    $out = New-Item -ItemType Directory -Force -Path 'artifacts\release'
    $files = @('WindowDimmer.exe')
    Copy-Item -LiteralPath 'artifacts\portable\WindowDimmer.exe' -Destination $out.FullName -Force
    if (-not $SkipInstaller) {
        Invoke-DimmerDotnet build setup -c Release -o artifacts\msi
        $files += 'WindowDimmer-Setup-x64.msi'
        Copy-Item -LiteralPath 'artifacts\msi\WindowDimmer-Setup-x64.msi' -Destination $out.FullName -Force
    }

    $hashes = foreach ($file in $files) {
        $hash = Get-FileHash -LiteralPath (Join-Path $out.FullName $file) -Algorithm SHA256
        "$($hash.Hash.ToLowerInvariant())  $file"
    }
    $hashes | Set-Content -LiteralPath (Join-Path $out.FullName 'SHA256SUMS.txt') -Encoding Ascii
    Write-Host "Release files: $($out.FullName)"
}
finally {
    Pop-Location
}
