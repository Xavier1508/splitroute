[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$env:DOTNET_ROOT = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

$src = $PSScriptRoot
$appRoot = Split-Path $src -Parent
$dist = Join-Path $appRoot 'dist'
$payload = Join-Path $dist 'payload'
$setupOut = Join-Path $dist 'setup'
$zip = Join-Path $src 'SplitRoute.Setup\payload.zip'

Write-Host "== Clean" -ForegroundColor Cyan
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }
New-Item -ItemType Directory -Force -Path $payload, $setupOut | Out-Null

Write-Host "== Publish app (self-contained single file)" -ForegroundColor Cyan
& dotnet publish (Join-Path $src 'SplitRoute.App\SplitRoute.App.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -p:DebugSymbols=false -o $payload
if ($LASTEXITCODE -ne 0) { throw "App publish failed" }

Write-Host "== Publish service (self-contained single file)" -ForegroundColor Cyan
& dotnet publish (Join-Path $src 'SplitRoute.Service\SplitRoute.Service.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -p:DebugSymbols=false -o (Join-Path $payload 'service')
if ($LASTEXITCODE -ne 0) { throw "Service publish failed" }

Write-Host "== Publish updater (self-contained single file)" -ForegroundColor Cyan
& dotnet publish (Join-Path $src 'SplitRoute.Updater\SplitRoute.Updater.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -p:DebugSymbols=false -o $payload
if ($LASTEXITCODE -ne 0) { throw "Updater publish failed" }

foreach ($doc in @('README.md', 'LICENSE', 'SECURITY.md')) {
    $srcDoc = Join-Path $appRoot $doc
    if (Test-Path $srcDoc) { Copy-Item $srcDoc (Join-Path $payload $doc) -Force }
}
Get-ChildItem $payload -Recurse -Include *.pdb,*.xml -File | Remove-Item -Force -ErrorAction SilentlyContinue
Get-ChildItem $payload -Recurse -Directory -Filter data | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "== Create payload.zip" -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $payload '*') -DestinationPath $zip -CompressionLevel Optimal
Write-Host ("Payload: " + [Math]::Round((Get-Item $zip).Length / 1MB, 1) + " MB")

Write-Host "== Create update package" -ForegroundColor Cyan
$updateDir = Join-Path $dist 'update'
New-Item -ItemType Directory -Force -Path $updateDir | Out-Null
Copy-Item (Join-Path $payload 'SplitRoute.exe') (Join-Path $updateDir 'SplitRoute.exe') -Force
Copy-Item (Join-Path $payload 'SplitRoute.Updater.exe') (Join-Path $updateDir 'SplitRoute.Updater.exe') -Force
Copy-Item (Join-Path $payload 'service') (Join-Path $updateDir 'service') -Recurse -Force
Compress-Archive -Path (Join-Path $updateDir '*') -DestinationPath (Join-Path $dist 'SplitRoute-update.zip') -CompressionLevel Optimal
Write-Host ("Update: " + [Math]::Round((Get-Item (Join-Path $dist 'SplitRoute-update.zip')).Length / 1MB, 1) + " MB")

Write-Host "== Publish setup (self-contained single file)" -ForegroundColor Cyan
& dotnet publish (Join-Path $src 'SplitRoute.Setup\SplitRoute.Setup.csproj') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -p:DebugSymbols=false -o $setupOut
if ($LASTEXITCODE -ne 0) { throw "Setup publish failed" }

$setupExe = Join-Path $setupOut 'SplitRoute.Setup.exe'
if (-not (Test-Path $setupExe)) { throw "Setup exe tidak ditemukan" }
$installerDir = Join-Path $appRoot 'installer'
New-Item -ItemType Directory -Force -Path $installerDir | Out-Null
Copy-Item $setupExe (Join-Path $dist 'Setup.exe') -Force
Copy-Item $setupExe (Join-Path $installerDir 'Setup.exe') -Force
$oldRootSetup = Join-Path $appRoot 'Setup.exe'
if (Test-Path $oldRootSetup) { Remove-Item $oldRootSetup -Force -ErrorAction SilentlyContinue }

Write-Host ""
Write-Host "SELESAI" -ForegroundColor Green
Write-Host ("Setup : " + (Join-Path $installerDir 'Setup.exe') + " (" + [Math]::Round((Get-Item $setupExe).Length / 1MB, 1) + " MB)")
Write-Host ("App   : " + (Join-Path $payload 'SplitRoute.exe'))
Write-Host ("Svc   : " + (Join-Path $payload 'service\SplitRoute.Service.exe'))
