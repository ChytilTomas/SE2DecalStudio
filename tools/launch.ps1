# Starts Space Engineers 2 (retail, Steam) with the SE2DecalStudio.dll next to this script.
#   -Check          only show what would be started
#   -SteamDir       the folder with steam.exe, if Steam is not found by itself; remembered for the next time
param([switch]$Check, [string]$SteamDir)
$ErrorActionPreference = "Stop"

function Stop-Launch([string]$why) {
    Write-Host ""
    Write-Host "NOT STARTED: $why" -ForegroundColor Yellow
    Write-Host ""
    exit 1
}

$plugin = Join-Path $PSScriptRoot "SE2DecalStudio.dll"
foreach ($f in "SE2DecalStudio.dll", "0Harmony.dll", "find-game.ps1", "built-for.txt") {
    if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot $f))) { Stop-Launch "$f is missing. Extract the whole ZIP into one folder." }
}
# The game takes everything after a semicolon for another plugin.
if ($plugin.Contains(";")) { Stop-Launch "this folder has a semicolon in its path. Move it to another one: $PSScriptRoot" }

$find = @{}
if ($SteamDir) { $find.SteamDir = $SteamDir }
$line = & (Join-Path $PSScriptRoot "find-game.ps1") @find | Select-Object -First 1
if ($line -match '^STEAM NOT FOUND') { Stop-Launch "Steam was not found. Open a command window in this folder and run:  launch.cmd -SteamDir `"<the folder with steam.exe>`"" }
if ($line -notmatch '^Steam\|') { Stop-Launch "Space Engineers 2 is not installed in any Steam library on this PC." }
$p = $line -split '\|'
$gameDir = $p[1]

$needed = $version = [version]"0.0"
[void][version]::TryParse((Get-Content -LiteralPath (Join-Path $PSScriptRoot "built-for.txt") -Raw).Trim(), [ref]$needed)
[void][version]::TryParse($p[2], [ref]$version)

$exe = Join-Path $gameDir "SpaceEngineers2.exe"
$argument = '"-plugins:{0}"' -f $plugin
Write-Host "Game:    $exe ($version)"
Write-Host "Plugin:  $plugin"
Write-Host "Log:     $env:APPDATA\SpaceEngineers2\DecalStudio\"
if ($version -lt $needed) { Stop-Launch "this plugin needs Space Engineers 2 $needed, installed is $version. Update the game in Steam." }
if ($version -gt $needed) { Write-Host "Note: made for $needed. Parts that do not fit this newer version switch themselves off." -ForegroundColor Yellow }
if ($Check) {
    Write-Host "Command: `"$exe`" $argument"
    Write-Host "OK. Nothing was started."
    exit 0
}
if (Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue) { Stop-Launch "the game is running already. Close it first." }
if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { Stop-Launch "Steam is not running. Start Steam, then try again." }

# Tells the game that it comes from Steam. Otherwise it starts itself again with the Launch Options set there.
$env:SteamAppId = "1133870"
$env:SteamGameId = "1133870"
Start-Process $exe -WorkingDirectory $gameDir -ArgumentList $argument
Write-Host "Starting ..."
