[CmdletBinding()]
param(
    [string]$GameDir = $env:TFWR_GAME_DIR,
    [string]$Version = '1.0.0',
    [string]$OutputDir = 'artifacts',
    [string]$Configuration = 'Release',
    [string]$BepInExZip = ''
)

$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$GameRoot = $null
if (-not [string]::IsNullOrWhiteSpace($GameDir)) {
    $GameRoot = (Resolve-Path -LiteralPath $GameDir).Path
}
if ($null -eq $GameRoot) {
    throw 'Pass -GameDir "<game root>" or set TFWR_GAME_DIR.'
}

$PluginProject = Join-Path $Root 'mod\src\TFWR.Cli.GameRunTime\TFWR.Cli.GameRunTime.csproj'
$ModOutput = Join-Path $Root "mod\src\TFWR.Cli.GameRunTime\bin\$Configuration"
$CliExeDir = Join-Path $Root 'artifacts\cli-exe'
$CliExe = Join-Path $CliExeDir 'tfwr.exe'
$DocumentsRoot = Join-Path $Root 'documents'
$PackagingRoot = Join-Path $Root 'packaging'
$ArtifactsRoot = Join-Path $Root $OutputDir
$Stage = Join-Path $ArtifactsRoot "package\TFWR-cli-$Version"
$Payload = Join-Path $Stage 'payload'
$ZipPath = Join-Path $ArtifactsRoot "TFWR-cli-$Version.zip"

foreach ($path in @($PluginProject, $DocumentsRoot, $PackagingRoot)) {
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Required path was not found: $path"
    }
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'dotnet is required.'
}
if (-not (Get-Command uv -ErrorAction SilentlyContinue)) {
    throw 'uv is required.'
}

Write-Host '== build tfwr.exe ==' -ForegroundColor Cyan
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'scripts\build-cli-exe.ps1') -OutputDir 'artifacts/cli-exe' -Clean
if ($LASTEXITCODE -ne 0) {
    throw "build-cli-exe.ps1 failed with exit code $LASTEXITCODE."
}
if (-not (Test-Path -LiteralPath $CliExe -PathType Leaf)) {
    throw "tfwr.exe was not produced: $CliExe"
}
$cliVersion = (& $CliExe --version).Trim()
if ($cliVersion -ne "tfwr $Version") {
    throw "CLI version mismatch: expected 'tfwr $Version', got '$cliVersion'."
}

Write-Host '== build GameRunTime ==' -ForegroundColor Cyan
& dotnet build $PluginProject -c $Configuration -p:GameDir="$GameRoot" --nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE."
}

$pluginDll = Join-Path $ModOutput 'TFWR.Cli.GameRunTime.dll'
$coreDll = Join-Path $ModOutput 'TFWR.Cli.GameRunTime.Core.dll'
foreach ($path in @($pluginDll, $coreDll)) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Build output was not found: $path"
    }
}
$pluginVersion = (Get-Item -LiteralPath $pluginDll).VersionInfo.FileVersion
if ($pluginVersion -notlike "$Version.*") {
    throw "Plugin version mismatch: expected $Version.x, got $pluginVersion."
}

if ([string]::IsNullOrWhiteSpace($BepInExZip)) {
    $BepInExZip = @(& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'scripts\fetch-bepinex.ps1') -Destination '.tmp/bepinex')[-1]
}
if (-not (Test-Path -LiteralPath $BepInExZip -PathType Leaf)) {
    throw "BepInEx archive was not found: $BepInExZip"
}

Write-Host '== stage payload ==' -ForegroundColor Cyan
if (Test-Path -LiteralPath $Stage) {
    Remove-Item -LiteralPath $Stage -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $Payload | Out-Null
$bepInExPayload = Join-Path $Payload 'BepInEx'
$gameRuntimePayload = Join-Path $Payload 'GameRunTime'
$cliPayload = Join-Path $Payload 'Cli'
$documentsPayload = Join-Path $Payload 'Documents'
New-Item -ItemType Directory -Force -Path $bepInExPayload, $gameRuntimePayload, $cliPayload, $documentsPayload | Out-Null

$extractRoot = Join-Path $Root ".tmp\bepinex\extract-$Version"
if (Test-Path -LiteralPath $extractRoot) {
    Remove-Item -LiteralPath $extractRoot -Recurse -Force
}
Expand-Archive -LiteralPath $BepInExZip -DestinationPath $extractRoot -Force
foreach ($name in @('winhttp.dll', 'doorstop_config.ini', '.doorstop_version')) {
    $source = Join-Path $extractRoot $name
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
        throw "BepInEx payload file was not found: $source"
    }
    Copy-Item -LiteralPath $source -Destination $bepInExPayload -Force
}
$coreSource = Join-Path $extractRoot 'BepInEx\core'
if (-not (Test-Path -LiteralPath $coreSource -PathType Container)) {
    throw "BepInEx core directory was not found: $coreSource"
}
New-Item -ItemType Directory -Force -Path (Join-Path $bepInExPayload 'BepInEx\core') | Out-Null
Copy-Item -Path (Join-Path $coreSource '*') -Destination (Join-Path $bepInExPayload 'BepInEx\core') -Recurse -Force
if (-not (Test-Path -LiteralPath (Join-Path $bepInExPayload 'BepInEx\core\BepInEx.dll') -PathType Leaf)) {
    throw 'BepInEx payload is missing BepInEx/core/BepInEx.dll.'
}

Copy-Item -LiteralPath $pluginDll -Destination $gameRuntimePayload -Force
Copy-Item -LiteralPath $coreDll -Destination $gameRuntimePayload -Force
Copy-Item -LiteralPath $CliExe -Destination (Join-Path $cliPayload 'tfwr.exe') -Force
Copy-Item -Path (Join-Path $DocumentsRoot '*') -Destination $documentsPayload -Recurse -Force
[IO.File]::WriteAllText((Join-Path $Payload 'version.txt'), "$Version`n", (New-Object Text.UTF8Encoding($false)))

Copy-Item -LiteralPath (Join-Path $PackagingRoot 'README-install.md') -Destination (Join-Path $Stage 'README.md') -Force
foreach ($name in @('install.cmd', 'install.ps1', 'uninstall.cmd', 'uninstall.ps1', 'THIRD-PARTY-NOTICES.md')) {
    $source = Join-Path $PackagingRoot $name
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
        throw "Packaging file was not found: $source"
    }
    Copy-Item -LiteralPath $source -Destination $Stage -Force
}
Copy-Item -LiteralPath (Join-Path $Root 'LICENSE') -Destination $Stage -Force
Copy-Item -LiteralPath (Join-Path $PackagingRoot 'third-party') -Destination $Stage -Recurse -Force

$checksums = Join-Path $Stage 'SHA256SUMS.txt'
$lines = New-Object System.Collections.Generic.List[string]
Get-ChildItem -LiteralPath $Stage -Recurse -File | Where-Object { $_.FullName -ne $checksums } | Sort-Object FullName | ForEach-Object {
    $relative = $_.FullName.Substring($Stage.Length + 1) -replace '\\', '/'
    $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $lines.Add("$hash  $relative")
}
[IO.File]::WriteAllText($checksums, (($lines -join "`n") + "`n"), (New-Object Text.UTF8Encoding($false)))

Write-Host '== create zip ==' -ForegroundColor Cyan
if (Test-Path -LiteralPath $ZipPath) {
    Remove-Item -LiteralPath $ZipPath -Force
}
New-Item -ItemType Directory -Force -Path $ArtifactsRoot | Out-Null
Compress-Archive -Path (Join-Path $Stage '*') -DestinationPath $ZipPath -CompressionLevel Optimal
if (-not (Test-Path -LiteralPath $ZipPath -PathType Leaf)) {
    throw "Package zip was not created: $ZipPath"
}

$zipHash = (Get-FileHash -LiteralPath $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$ZipPath.sha256", "$zipHash  TFWR-cli-$Version.zip`n", (New-Object Text.UTF8Encoding($false)))

$size = (Get-Item -LiteralPath $ZipPath).Length
Write-Host ("Package: {0} ({1:N0} bytes)" -f $ZipPath, $size)
Write-Host ("SHA256:  {0}" -f $zipHash)
Write-Host ("Stage:   {0}" -f $Stage)