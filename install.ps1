# Dirt Town Minimap: one-command install and start.
#
#   irm https://raw.githubusercontent.com/rcoan/dirt-town-minimap/main/install.ps1 | iex
#
# It downloads the source, builds it with the C# compiler that ships with Windows, puts the program in
# %LOCALAPPDATA%\DirtTownMinimap with a Start Menu shortcut, starts it, and starts Dirt Town through Steam.
# Nothing in the game's folders is changed. Run it again to update.
#
# With options (the script has to be fetched as a block to take them):
#   & ([scriptblock]::Create((irm https://raw.githubusercontent.com/rcoan/dirt-town-minimap/main/install.ps1))) -NoGame
#   ... -Uninstall     removes the program and its shortcuts
#   ... -Startup       also starts the minimap when you sign in to Windows
#   ... -NoGame        does not start Dirt Town
#   ... -NoRun         installs only

param(
    [switch]$Uninstall,
    [switch]$Startup,
    [switch]$NoGame,
    [switch]$NoRun,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'DirtTownMinimap'),
    [string]$Branch = 'main'
)

$ErrorActionPreference = 'Stop'
$repo = 'rcoan/dirt-town-minimap'
$exe = Join-Path $InstallDir 'DirtTownMinimap.exe'
$startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Dirt Town Minimap.lnk'
$startupLnk = Join-Path ([Environment]::GetFolderPath('Startup')) 'Dirt Town Minimap.lnk'

function Stop-Minimap {
    # only the copy installed here, never another program of the same name
    Get-Process -Name 'DirtTownMinimap' -ErrorAction SilentlyContinue | Where-Object {
        try { $_.Path -eq $exe } catch { $false }
    } | ForEach-Object { $_ | Stop-Process -Force; $_.WaitForExit(5000) | Out-Null }
}

function New-Shortcut([string]$path) {
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($path)
    $link.TargetPath = $exe
    $link.WorkingDirectory = $InstallDir
    $link.Description = 'Minimap overlay for Dirt Town'
    $link.Save()
}

if ($Uninstall) {
    Stop-Minimap
    foreach ($f in @($startMenu, $startupLnk)) { if (Test-Path $f) { Remove-Item $f -Force } }
    if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
    Write-Host 'Dirt Town Minimap was removed.'
    return
}

[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
New-Item -ItemType Directory -Force $InstallDir | Out-Null
$src = Join-Path $InstallDir 'Minimap.cs'
$new = Join-Path $InstallDir 'DirtTownMinimap.new.exe'
if (Test-Path $new) { Remove-Item $new -Force }

Write-Host 'Downloading the source...'
Invoke-WebRequest -UseBasicParsing "https://raw.githubusercontent.com/$repo/$Branch/Minimap.cs" -OutFile $src

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$built = $false
if (Test-Path $csc) {
    Write-Host 'Building...'
    $log = & $csc /nologo /target:winexe /platform:x64 /optimize+ "/out:$new" /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll $src 2>&1
    $built = ($LASTEXITCODE -eq 0) -and (Test-Path $new)
    if (-not $built) { Write-Host ($log | Out-String) }
}
if (-not $built) {
    Write-Host 'Could not build here, downloading the released program instead...'
    Invoke-WebRequest -UseBasicParsing "https://github.com/$repo/releases/latest/download/DirtTownMinimap.exe" -OutFile $new
}

Stop-Minimap
Move-Item $new $exe -Force
New-Shortcut $startMenu
if ($Startup) { New-Shortcut $startupLnk }
Write-Host "Installed in $InstallDir"

if (-not $NoRun) {
    Start-Process $exe -WorkingDirectory $InstallDir
    Write-Host 'The minimap is running: look for its icon in the tray, near the clock.'
    if (-not $NoGame) {
        if (Get-Process -Name 'dirttown' -ErrorAction SilentlyContinue) { Write-Host 'Dirt Town is already running.' }
        else { Write-Host 'Starting Dirt Town through Steam...'; Start-Process 'steam://rungameid/5275590' }
    }
    Write-Host 'In the game: M opens the large map. To quit the minimap, right-click its tray icon.'
}
