# EBikeStudio build helper (no admin rights required).
# Finds a .NET 8 SDK (portable %USERPROFILE%\.dotnet8 or a system-wide install)
# and runs build / test / publish / run / smoke against it.
#
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\EBikeStudio\build.ps1 -Action all
#   tools\EBikeStudio\build.cmd test
param(
    [ValidateSet('build', 'test', 'publish', 'run', 'smoke', 'all')]
    [string]$Action = 'all',
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

function Find-DotNetSdk {
    $candidates = @(
        $env:DOTNET_ROOT,
        (Join-Path $env:USERPROFILE '.dotnet8'),
        'C:\Program Files\dotnet'
    )
    foreach ($dir in $candidates) {
        if (-not $dir) { continue }
        $exe = Join-Path $dir 'dotnet.exe'
        if (-not (Test-Path $exe)) { continue }
        $sdks = & $exe --list-sdks 2>$null
        if ($sdks -and ($sdks -match '^\d+\.')) { return $dir }
    }
    throw 'No .NET SDK found. Install the .NET 8 SDK (https://dot.net/download) or extract it to %USERPROFILE%\.dotnet8.'
}

$sdkRoot = Find-DotNetSdk
$env:DOTNET_ROOT = $sdkRoot
$env:PATH = "$sdkRoot;$env:PATH"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
Write-Host "SDK: $sdkRoot"

$solution = Join-Path $root 'EBikeStudio.sln'
$appProj = Join-Path $root 'src\EBike.App\EBike.App.csproj'
$publishDir = Join-Path $root 'publish\win-x64'

function Invoke-Build {
    & dotnet build $solution -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw "build failed ($LASTEXITCODE)" }
}

function Invoke-Test {
    & dotnet test $solution -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw "tests failed ($LASTEXITCODE)" }
}

function Invoke-Publish {
    & dotnet publish $appProj -c Release --no-self-contained `
        -p:DebugType=none -p:DebugSymbols=false -o $publishDir --nologo
    if ($LASTEXITCODE -ne 0) { throw "publish failed ($LASTEXITCODE)" }

    $files = Get-ChildItem $publishDir -File
    $total = ($files | Measure-Object Length -Sum).Sum
    Write-Host ("Published {0} files, {1:N0} bytes -> {2}" -f $files.Count, $total, $publishDir)
}

function Invoke-Run {
    $exe = Join-Path $publishDir 'EBikeStudio.exe'
    if (-not (Test-Path $exe)) { Invoke-Publish }
    Start-Process -FilePath $exe
}

switch ($Action) {
    'build'   { Invoke-Build }
    'test'    { Invoke-Test }
    'publish' { Invoke-Publish }
    'run'     { Invoke-Run }
    'smoke'   { & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'scripts\smoke_ui.ps1'); if ($LASTEXITCODE -ne 0) { throw "smoke test failed ($LASTEXITCODE)" } }
    'all'     { Invoke-Build; Invoke-Test; Invoke-Publish }
}
