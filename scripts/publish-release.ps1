<#
.SYNOPSIS
    Builds clean local win-x64 release packages for DepotTithe (WPF desktop app + CLI) and generates SHA256SUMS.txt.
#>
[CmdletBinding()]
param(
    [string]$Version = '0.1.0',
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$outRoot = Join-Path $repoRoot "artifacts\release\v$Version"
$appStage = Join-Path $outRoot 'stage-app'
$cliStage = Join-Path $outRoot 'stage-cli'

if (Test-Path $outRoot) {
    Remove-Item -Recurse -Force $outRoot
}
New-Item -ItemType Directory -Force -Path $appStage, $cliStage | Out-Null

$scFlag = if ($SelfContained) { 'true' } else { 'false' }
$flavor = if ($SelfContained) { 'self-contained' } else { 'framework-dependent' }

Write-Host "Running Release test suite before packaging..." -ForegroundColor Cyan
dotnet test (Join-Path $repoRoot 'DepotTithe.sln') --configuration Release --nologo
if ($LASTEXITCODE -ne 0) { throw "Tests failed; aborting release packaging." }

Write-Host "Publishing DepotTithe.App ($flavor, win-x64)..." -ForegroundColor Cyan
dotnet publish (Join-Path $repoRoot 'src\DepotTithe.App\DepotTithe.App.csproj') `
    --configuration Release `
    --runtime win-x64 `
    --self-contained $scFlag `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:Version=$Version `
    --output $appStage
if ($LASTEXITCODE -ne 0) { throw "DepotTithe.App publish failed." }

Write-Host "Publishing DepotTithe.Cli ($flavor, win-x64)..." -ForegroundColor Cyan
dotnet publish (Join-Path $repoRoot 'src\DepotTithe.Cli\DepotTithe.Cli.csproj') `
    --configuration Release `
    --runtime win-x64 `
    --self-contained $scFlag `
    -p:PublishSingleFile=true `
    -p:Version=$Version `
    --output $cliStage
if ($LASTEXITCODE -ne 0) { throw "DepotTithe.Cli publish failed." }

Copy-Item (Join-Path $repoRoot 'LICENSE') $appStage
Copy-Item (Join-Path $repoRoot 'README.md') $appStage
Copy-Item (Join-Path $repoRoot 'LICENSE') $cliStage
Copy-Item (Join-Path $repoRoot 'README.md') $cliStage

$appZip = Join-Path $outRoot "DepotTithe-$Version-win-x64-$flavor.zip"
$cliZip = Join-Path $outRoot "DepotTithe-Cli-$Version-win-x64-$flavor.zip"

Compress-Archive -Path (Join-Path $appStage '*') -DestinationPath $appZip -Force
Compress-Archive -Path (Join-Path $cliStage '*') -DestinationPath $cliZip -Force

$sumsPath = Join-Path $outRoot 'SHA256SUMS.txt'
$lines = foreach ($zip in @($appZip, $cliZip)) {
    $hash = (Get-FileHash -Algorithm SHA256 -Path $zip).Hash.ToLowerInvariant()
    "$hash  $(Split-Path -Leaf $zip)"
}
Set-Content -Path $sumsPath -Value $lines -Encoding ASCII

Remove-Item -Recurse -Force $appStage, $cliStage

Write-Host "`nRelease artifacts ready in: $outRoot" -ForegroundColor Green
Get-Content $sumsPath
