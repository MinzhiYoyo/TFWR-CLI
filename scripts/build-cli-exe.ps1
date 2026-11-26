[CmdletBinding()]
param(
    [string]$OutputDir = 'artifacts/cli-exe',
    [string]$WorkDir = '.tmp/cli-exe',
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$Spec = Join-Path $Root 'packaging/tfwr.spec'
$Dist = Join-Path $Root $OutputDir
$Work = Join-Path $Root $WorkDir

if (-not (Test-Path -LiteralPath $Spec -PathType Leaf)) {
    throw "PyInstaller spec was not found: $Spec"
}
if (-not (Get-Command uv -ErrorAction SilentlyContinue)) {
    throw 'uv is required to build tfwr.exe.'
}

if ($Clean) {
    foreach ($path in @($Dist, $Work)) {
        if (Test-Path -LiteralPath $path) {
            Remove-Item -LiteralPath $path -Recurse -Force
        }
    }
}
New-Item -ItemType Directory -Force -Path $Dist, $Work | Out-Null

Push-Location $Root
try {
    & uv run --project cli --group build pyinstaller `
        --noconfirm --clean `
        --distpath $Dist `
        --workpath $Work `
        $Spec
    if ($LASTEXITCODE -ne 0) {
        throw "PyInstaller failed with exit code $LASTEXITCODE."
    }
}
finally {
    Pop-Location
}

$Exe = Join-Path $Dist 'tfwr.exe'
if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) {
    throw "tfwr.exe was not produced: $Exe"
}

& $Exe --version
if ($LASTEXITCODE -ne 0) {
    throw "tfwr.exe --version failed with exit code $LASTEXITCODE."
}

$Size = (Get-Item -LiteralPath $Exe).Length
Write-Host ("Built: {0} ({1:N0} bytes)" -f $Exe, $Size)
