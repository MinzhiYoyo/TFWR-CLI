[CmdletBinding()]
param(
    [string]$GameDir = '',
    [string]$InstallRoot = '',
    [switch]$NoPath,
    [switch]$NoPrompt,
    [switch]$SkipGameCheck,
    [switch]$Uninstall
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$PayloadDir = Join-Path $ScriptDir 'payload'
$VersionFile = Join-Path $PayloadDir 'version.txt'
if ([string]::IsNullOrWhiteSpace($InstallRoot)) {
    $InstallRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'tfwr'
}
else {
    $InstallRoot = [IO.Path]::GetFullPath($InstallRoot)
}
$LogDir = Join-Path $InstallRoot 'logs'
$LogPath = Join-Path $LogDir 'install.log'

function Write-Log {
    param(
        [Parameter(Mandatory = $true)][string]$Message,
        [ValidateSet('INFO', 'WARN', 'ERROR')][string]$Level = 'INFO'
    )
    $line = '{0} [{1}] {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Level, $Message
    Write-Host $line
    New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
    Add-Content -LiteralPath $LogPath -Value $line -Encoding UTF8
}

function Fail {
    param([Parameter(Mandatory = $true)][string]$Message)
    throw $Message
}

function Test-GameDir {
    param([Parameter(Mandatory = $true)][string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) {
        return $false
    }
    $exe = Join-Path $Path 'TheFarmerWasReplaced.exe'
    $core = Join-Path $Path 'TheFarmerWasReplaced_Data\Managed\Core.dll'
    return (Test-Path -LiteralPath $exe -PathType Leaf) -and (Test-Path -LiteralPath $core -PathType Leaf)
}

function Get-SteamLibraryPaths {
    $paths = New-Object System.Collections.Generic.List[string]
    $steamPath = $null

    $steam = Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -Name SteamPath -ErrorAction SilentlyContinue
    if ($null -ne $steam -and $steam.PSObject.Properties.Name -contains 'SteamPath') {
        $steamPath = [string]$steam.SteamPath
    }
    if ([string]::IsNullOrWhiteSpace($steamPath)) {
        $steam = Get-ItemProperty -Path 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam' -Name InstallPath -ErrorAction SilentlyContinue
        if ($null -ne $steam -and $steam.PSObject.Properties.Name -contains 'InstallPath') {
            $steamPath = [string]$steam.InstallPath
        }
    }

    foreach ($candidate in @(
            $steamPath,
            (Join-Path ${env:ProgramFiles(x86)} 'Steam'),
            (Join-Path $env:ProgramFiles 'Steam')
        )) {
        if ([string]::IsNullOrWhiteSpace($candidate)) {
            continue
        }
        $candidate = $candidate.TrimEnd('\')
        if (Test-Path -LiteralPath $candidate -PathType Container) {
            $paths.Add($candidate)
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($steamPath)) {
        $vdf = Join-Path $steamPath 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf -PathType Leaf) {
            $content = Get-Content -LiteralPath $vdf -Raw
            foreach ($match in [regex]::Matches($content, '"path"\s+"([^"]+)"')) {
                $library = $match.Groups[1].Value -replace '\\\\', '\'
                if (Test-Path -LiteralPath $library -PathType Container) {
                    $paths.Add($library)
                }
            }
        }
    }

    return ($paths | Select-Object -Unique)
}

function Find-GameDir {
    $libraries = @(Get-SteamLibraryPaths)
    foreach ($library in $libraries) {
        $manifest = Join-Path $library 'steamapps\appmanifest_2060160.acf'
        if (Test-Path -LiteralPath $manifest -PathType Leaf) {
            $content = Get-Content -LiteralPath $manifest -Raw
            $match = [regex]::Match($content, '"installdir"\s+"([^"]+)"')
            if ($match.Success) {
                $candidate = Join-Path $library ('steamapps\common\' + $match.Groups[1].Value)
                if (Test-GameDir $candidate) {
                    return $candidate
                }
            }
        }
        $candidate = Join-Path $library 'steamapps\common\The Farmer Was Replaced'
        if (Test-GameDir $candidate) {
            return $candidate
        }
    }

    foreach ($candidate in @(
            (Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\The Farmer Was Replaced'),
            (Join-Path $env:ProgramFiles 'Steam\steamapps\common\The Farmer Was Replaced')
        )) {
        if (Test-GameDir $candidate) {
            return $candidate
        }
    }
    return $null
}

function Resolve-GameDir {
    param([string]$Requested)

    if (-not [string]::IsNullOrWhiteSpace($Requested)) {
        $candidate = [IO.Path]::GetFullPath($Requested.Trim('"'))
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            $candidate = Split-Path -Parent $candidate
        }
        if (Test-GameDir $candidate) {
            return $candidate.TrimEnd('\')
        }
        Fail "Not a valid game directory: $Requested"
    }

    $detected = Find-GameDir
    if ($null -ne $detected) {
        Write-Log "Detected game directory: $detected"
        return $detected
    }

    if ($NoPrompt) {
        Fail 'The game directory was not found. Pass -GameDir "<game root>".'
    }

    Write-Host 'Could not find The Farmer Was Replaced automatically.'
    while ($true) {
        $answer = Read-Host 'Enter the game directory (the folder containing TheFarmerWasReplaced.exe)'
        if ([string]::IsNullOrWhiteSpace($answer)) {
            continue
        }
        $candidate = [IO.Path]::GetFullPath($answer.Trim('"'))
        if (Test-GameDir $candidate) {
            return $candidate.TrimEnd('\')
        }
        Write-Host "Invalid directory: $candidate"
    }
}

function Copy-Tree {
    param(
        [Parameter(Mandatory = $true)][string]$Source,
        [Parameter(Mandatory = $true)][string]$Destination
    )
    if (-not (Test-Path -LiteralPath $Source -PathType Container)) {
        Fail "Payload directory is missing: $Source"
    }
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    Copy-Item -Path (Join-Path $Source '*') -Destination $Destination -Recurse -Force
}

function Add-UserPath {
    param([Parameter(Mandatory = $true)][string]$Directory)
    $current = [Environment]::GetEnvironmentVariable('Path', 'User')
    $parts = @()
    if (-not [string]::IsNullOrWhiteSpace($current)) {
        $parts = @($current -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    }
    $without = @($parts | Where-Object { $_ -ne $Directory })
    $newPath = (@($Directory) + $without) -join ';'
    if ($newPath -ne $current) {
        [Environment]::SetEnvironmentVariable('Path', $newPath, 'User')
    }
    # Put the installed bin directory first in this process too, so an older
    # tfwr from another tool does not shadow the freshly installed version.
    $envParts = @($env:Path -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and $_ -ne $Directory })
    $env:Path = (@($Directory) + $envParts) -join ';'
    Write-Log "Put first in user PATH: $Directory"
}

function Remove-UserPath {
    param([Parameter(Mandatory = $true)][string]$Directory)
    $current = [Environment]::GetEnvironmentVariable('Path', 'User')
    if ([string]::IsNullOrWhiteSpace($current)) {
        return
    }
    $parts = @($current -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    $kept = @($parts | Where-Object { $_ -ne $Directory })
    if ($kept.Count -ne $parts.Count) {
        [Environment]::SetEnvironmentVariable('Path', ($kept -join ';'), 'User')
        Write-Log "Removed from user PATH: $Directory"
    }
}

function Assert-GameClosed {
    if ($SkipGameCheck) {
        Write-Log 'Skipping game process check (-SkipGameCheck).' 'WARN'
        return
    }
    $process = Get-Process -Name 'TheFarmerWasReplaced' -ErrorAction SilentlyContinue
    if ($null -ne $process) {
        Fail 'The game is running. Close it, then run the installer again.'
    }
}

function Backup-Path {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$BackupRoot
    )
    if (-not (Test-Path -LiteralPath $Path)) {
        return
    }
    New-Item -ItemType Directory -Force -Path $BackupRoot | Out-Null
    $target = Join-Path $BackupRoot (Split-Path -Leaf $Path)
    if (Test-Path -LiteralPath $target) {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
    Move-Item -LiteralPath $Path -Destination $target -Force
    Write-Log "Backed up $Path -> $target" 'WARN'
}

function Install-Tfwr {
    if (-not (Test-Path -LiteralPath $PayloadDir -PathType Container)) {
        Fail "Payload directory is missing: $PayloadDir"
    }
    $cliSource = Join-Path $PayloadDir 'Cli\tfwr.exe'
    $pluginSource = Join-Path $PayloadDir 'GameRunTime'
    $docsSource = Join-Path $PayloadDir 'Documents'
    $bepinexSource = Join-Path $PayloadDir 'BepInEx'
    foreach ($required in @($cliSource, $pluginSource, $docsSource, $bepinexSource)) {
        if (-not (Test-Path -LiteralPath $required)) {
            Fail "Payload entry is missing: $required"
        }
    }

    $version = '1.0.0'
    if (Test-Path -LiteralPath $VersionFile -PathType Leaf) {
        $version = (Get-Content -LiteralPath $VersionFile -Raw).Trim()
    }

    $game = Resolve-GameDir $GameDir
    Write-Log "Installing TFWR-cli $version"
    Write-Log "Game directory: $game"
    Assert-GameClosed

    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $backupRoot = Join-Path $game "TFWR-cli-backup-$stamp"
    $bepinexDir = Join-Path $game 'BepInEx'
    $bepinexDll = Join-Path $bepinexDir 'core\BepInEx.dll'
    $bepinexInstalledByUs = $false
    $bepinexReused = $false
    $bepinexBackup = $null

    if (Test-Path -LiteralPath $bepinexDir -PathType Container) {
        if (Test-Path -LiteralPath $bepinexDll -PathType Leaf) {
            $bepinexVersion = (Get-Item -LiteralPath $bepinexDll).VersionInfo.FileVersion
            if ($bepinexVersion -like '6.*') {
                Fail "BepInEx $bepinexVersion was detected. This package requires BepInEx 5.x; remove BepInEx 6 first."
            }
            $bepinexComplete = (Test-Path -LiteralPath (Join-Path $game 'winhttp.dll') -PathType Leaf) -and
                (Test-Path -LiteralPath (Join-Path $game 'doorstop_config.ini') -PathType Leaf) -and
                (Test-Path -LiteralPath (Join-Path $game '.doorstop_version') -PathType Leaf)
            if ($bepinexVersion -eq '5.4.23.5' -and $bepinexComplete) {
                $bepinexReused = $true
                Write-Log "Reusing existing BepInEx $bepinexVersion"
            }
            else {
                $bepinexInstalledByUs = $true
                $bepinexBackup = $backupRoot
                Backup-Path $bepinexDir $backupRoot
                Backup-Path (Join-Path $game 'winhttp.dll') $backupRoot
                Backup-Path (Join-Path $game 'doorstop_config.ini') $backupRoot
                Backup-Path (Join-Path $game '.doorstop_version') $backupRoot
            }
        }
        else {
            $bepinexInstalledByUs = $true
            $bepinexBackup = $backupRoot
            Backup-Path $bepinexDir $backupRoot
            Backup-Path (Join-Path $game 'winhttp.dll') $backupRoot
            Backup-Path (Join-Path $game 'doorstop_config.ini') $backupRoot
            Backup-Path (Join-Path $game '.doorstop_version') $backupRoot
        }
    }
    else {
        $bepinexInstalledByUs = $true
    }

    if (-not $bepinexReused) {
        Write-Log 'Installing bundled BepInEx 5.4.23.5'
        Copy-Item -Path (Join-Path $bepinexSource '*') -Destination $game -Recurse -Force
    }

    $pluginTarget = Join-Path $game 'BepInEx\plugins\TFWR.Cli.GameRunTime'
    if (Test-Path -LiteralPath $pluginTarget -PathType Container) {
        $pluginBackup = Join-Path $backupRoot 'plugins\TFWR.Cli.GameRunTime'
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $pluginBackup) | Out-Null
        Copy-Item -LiteralPath $pluginTarget -Destination $pluginBackup -Recurse -Force
        Write-Log "Backed up existing GameRunTime plugin to $pluginBackup" 'WARN'
    }
    New-Item -ItemType Directory -Force -Path $pluginTarget | Out-Null
    Copy-Item -Path (Join-Path $pluginSource '*.dll') -Destination $pluginTarget -Force
    Write-Log 'Installed GameRunTime plugin'

    $binDir = Join-Path $InstallRoot 'bin'
    $docsDir = Join-Path $InstallRoot 'documents'
    $payloadCopy = Join-Path $InstallRoot 'payload'
    New-Item -ItemType Directory -Force -Path $binDir, $docsDir, $payloadCopy | Out-Null
    Copy-Item -LiteralPath $cliSource -Destination (Join-Path $binDir 'tfwr.exe') -Force
    Copy-Tree $docsSource $docsDir
    Copy-Tree $bepinexSource (Join-Path $payloadCopy 'BepInEx')
    Copy-Tree $pluginSource (Join-Path $payloadCopy 'GameRunTime')
    Copy-Item -LiteralPath (Join-Path $ScriptDir 'install.ps1') -Destination (Join-Path $InstallRoot 'install.ps1') -Force
    Copy-Item -LiteralPath (Join-Path $ScriptDir 'uninstall.ps1') -Destination (Join-Path $InstallRoot 'uninstall.ps1') -Force
    Copy-Item -LiteralPath (Join-Path $ScriptDir 'uninstall.cmd') -Destination (Join-Path $InstallRoot 'uninstall.cmd') -Force
    Write-Log "Installed CLI and Documents under $InstallRoot"

    $manifest = [ordered]@{
        schema                   = 1
        cli_version              = $version
        installed_at             = (Get-Date).ToString('o')
        game_dir                 = $game
        bepinex_dir              = $bepinexDir
        plugin_dir               = $pluginTarget
        cli_path                 = (Join-Path $binDir 'tfwr.exe')
        documents_dir            = $docsDir
        payload_dir              = $payloadCopy
        bepinex_installed_by_us  = $bepinexInstalledByUs
        bepinex_reused           = $bepinexReused
        bepinex_backup           = $bepinexBackup
    }
    $manifestPath = Join-Path $InstallRoot 'install.json'
    [IO.File]::WriteAllText(
        $manifestPath,
        ($manifest | ConvertTo-Json -Depth 5),
        (New-Object Text.UTF8Encoding($false))
    )
    Write-Log "Wrote install manifest: $manifestPath"

    $cli = Join-Path $binDir 'tfwr.exe'
    if (-not $NoPath) {
        Add-UserPath $binDir
        $existing = Get-Command tfwr -ErrorAction SilentlyContinue
        if ($null -ne $existing -and $existing.Source -ne $cli) {
            Write-Log "Another tfwr is earlier in PATH: $($existing.Source). Use $cli or remove the old tool." 'WARN'
            Write-Host ''
            Write-Host ("Warning: another tfwr is earlier in PATH: " + $existing.Source) -ForegroundColor Yellow
            Write-Host ("Use the installed CLI directly: " + $cli) -ForegroundColor Yellow
        }
    }

    Write-Log 'Running installation check'
    $checkOutput = & $cli doctor --installation-only --json --cache-dir $InstallRoot 2>&1
    $checkCode = $LASTEXITCODE
    foreach ($line in @($checkOutput)) {
        Write-Log ([string]$line)
    }
    if ($checkCode -ne 0) {
        Fail "Installation check failed. See $LogPath"
    }

    Write-Host ''
    Write-Host 'TFWR-cli installed.' -ForegroundColor Green
    Write-Host ''
    Write-Host 'Next steps:'
    Write-Host '  1. Start The Farmer Was Replaced.'
    Write-Host '  2. Load a save manually. The CLI cannot click through the menu.'
    Write-Host '  3. Run: tfwr doctor'
    Write-Host '  4. Read: '
    Write-Host ("     " + (Join-Path $docsDir 'SKILL.md'))
    if ($NoPath) {
        Write-Host ''
        Write-Host ("tfwr.exe: " + $cli)
    }
}

function Uninstall-Tfwr {
    $manifestPath = Join-Path $InstallRoot 'install.json'
    $manifest = $null
    if (Test-Path -LiteralPath $manifestPath -PathType Leaf) {
        $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    }

    $game = $null
    if ($null -ne $manifest -and $manifest.PSObject.Properties.Name -contains 'game_dir') {
        $game = [string]$manifest.game_dir
    }
    if ([string]::IsNullOrWhiteSpace($game)) {
        $game = Resolve-GameDir $GameDir
    }
    Assert-GameClosed
    Write-Log "Uninstalling TFWR-cli from $game"

    $pluginTarget = Join-Path $game 'BepInEx\plugins\TFWR.Cli.GameRunTime'
    if (Test-Path -LiteralPath $pluginTarget) {
        Remove-Item -LiteralPath $pluginTarget -Recurse -Force
        Write-Log 'Removed GameRunTime plugin'
    }

    $binDir = Join-Path $InstallRoot 'bin'
    Remove-UserPath $binDir
    foreach ($target in @(
            (Join-Path $InstallRoot 'bin'),
            (Join-Path $InstallRoot 'documents'),
            (Join-Path $InstallRoot 'payload')
        )) {
        if (Test-Path -LiteralPath $target) {
            Remove-Item -LiteralPath $target -Recurse -Force
            Write-Log "Removed $target"
        }
    }
    foreach ($target in @(
            (Join-Path $InstallRoot 'install.ps1'),
            (Join-Path $InstallRoot 'uninstall.ps1'),
            (Join-Path $InstallRoot 'uninstall.cmd'),
            $manifestPath
        )) {
        if (Test-Path -LiteralPath $target) {
            Remove-Item -LiteralPath $target -Force -ErrorAction SilentlyContinue
            Write-Log "Removed $target"
        }
    }

    if ($null -ne $manifest -and $manifest.PSObject.Properties.Name -contains 'bepinex_installed_by_us' -and [bool]$manifest.bepinex_installed_by_us) {
        $backup = $null
        if ($manifest.PSObject.Properties.Name -contains 'bepinex_backup') {
            $backup = [string]$manifest.bepinex_backup
        }
        if (-not [string]::IsNullOrWhiteSpace($backup) -and (Test-Path -LiteralPath $backup -PathType Container)) {
            foreach ($target in @(
                    (Join-Path $game 'BepInEx'),
                    (Join-Path $game 'winhttp.dll'),
                    (Join-Path $game 'doorstop_config.ini'),
                    (Join-Path $game '.doorstop_version')
                )) {
                if (Test-Path -LiteralPath $target) {
                    Remove-Item -LiteralPath $target -Recurse -Force
                }
            }
            Copy-Item -Path (Join-Path $backup '*') -Destination $game -Recurse -Force
            Write-Log "Restored previous BepInEx from $backup"
        }
        else {
            $pluginsDir = Join-Path $game 'BepInEx\plugins'
            $remaining = @()
            if (Test-Path -LiteralPath $pluginsDir -PathType Container) {
                $remaining = @(Get-ChildItem -LiteralPath $pluginsDir -Force | Where-Object {
                        $_.Name -ne 'TFWR.Cli.GameRunTime'
                    })
            }
            if ($remaining.Count -eq 0) {
                foreach ($target in @(
                        (Join-Path $game 'BepInEx'),
                        (Join-Path $game 'winhttp.dll'),
                        (Join-Path $game 'doorstop_config.ini'),
                        (Join-Path $game '.doorstop_version')
                    )) {
                    if (Test-Path -LiteralPath $target) {
                        Remove-Item -LiteralPath $target -Recurse -Force
                        Write-Log "Removed $target"
                    }
                }
            }
            else {
                Write-Log 'Kept BepInEx because other plugins are installed.' 'WARN'
            }
        }
    }

    Write-Host ''
    Write-Host 'TFWR-cli uninstalled.' -ForegroundColor Green
    Write-Host 'Save files and game progress were not modified.'
}

try {
    New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
    Write-Log "TFWR-cli installer started (payload: $PayloadDir)"
    if ($Uninstall) {
        Uninstall-Tfwr
    }
    else {
        Install-Tfwr
    }
    exit 0
}
catch {
    Write-Log ("ERROR: " + $_.Exception.Message) 'ERROR'
    Write-Host ''
    Write-Host 'Installation failed.' -ForegroundColor Red
    Write-Host $_.Exception.Message
    Write-Host ("Log: " + $LogPath)
    exit 1
}
