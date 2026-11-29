[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$artifacts = @(
    @{ Path = (Join-Path $root 'dist\payload\SplitRoute.exe'); Name = 'SplitRoute.exe' },
    @{ Path = (Join-Path $root 'dist\payload\service\SplitRoute.Service.exe'); Name = 'service/SplitRoute.Service.exe' },
    @{ Path = (Join-Path $root 'dist\SplitRoute-update.zip'); Name = 'SplitRoute-update.zip' },
    @{ Path = (Join-Path $root 'installer\Setup.exe'); Name = 'Setup.exe' }
)
$missing = $artifacts | Where-Object { -not (Test-Path $_.Path) }
if ($missing) { throw "File release belum ada: $($missing.Path -join ', ')" }

$lines = foreach ($item in $artifacts) {
    $hash = (Get-FileHash $item.Path -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($item.Name)"
}
$out = Join-Path $root 'SHA256SUMS.txt'
$lines | Set-Content $out -Encoding ASCII
Write-Output ("HASHES=" + $out)
$lines
