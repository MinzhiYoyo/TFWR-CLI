[CmdletBinding()]
param(
    [string]$GameDir = '',
    [string]$InstallRoot = '',
    [switch]$NoPrompt,
    [switch]$SkipGameCheck
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
& (Join-Path $ScriptDir 'install.ps1') -Uninstall -GameDir $GameDir -InstallRoot $InstallRoot -NoPrompt:$NoPrompt -SkipGameCheck:$SkipGameCheck
exit $LASTEXITCODE
