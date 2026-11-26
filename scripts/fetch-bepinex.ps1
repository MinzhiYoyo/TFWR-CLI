[CmdletBinding()]
param(
    [string]$Version = '5.4.23.5',
    [string]$Destination = '.tmp/bepinex',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$CacheDir = Join-Path $Root $Destination
$Archive = Join-Path $CacheDir "BepInEx_win_x64_$Version.zip"
$Url = "https://github.com/BepInEx/BepInEx/releases/download/v$Version/BepInEx_win_x64_$Version.zip"

# SHA-256 of the official BepInEx_win_x64_5.4.23.5.zip release.
$ExpectedHashes = @{
    '5.4.23.5' = '82F9878551030F54657792C0740D9D51A09500EEAE1FBA21106B0C441E6732C4'
}

New-Item -ItemType Directory -Force -Path $CacheDir | Out-Null

if ($Force -or -not (Test-Path -LiteralPath $Archive -PathType Leaf)) {
    Write-Host "Downloading BepInEx $Version..."
    Invoke-WebRequest -Uri $Url -OutFile $Archive -UseBasicParsing
}

if (-not (Test-Path -LiteralPath $Archive -PathType Leaf)) {
    throw "BepInEx archive was not found: $Archive"
}

$hash = (Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash
if ($ExpectedHashes.ContainsKey($Version)) {
    $expected = $ExpectedHashes[$Version]
    if ($hash -ne $expected) {
        throw "BepInEx SHA256 mismatch for $Version. Expected $expected, got $hash."
    }
}
else {
    Write-Warning "No pinned SHA256 for BepInEx $Version; computed $hash."
}

Write-Host ("BepInEx archive: {0} ({1} bytes)" -f $Archive, (Get-Item -LiteralPath $Archive).Length)
Write-Output $Archive
