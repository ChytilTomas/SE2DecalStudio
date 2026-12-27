# Looks at a finished ZIP the way a player gets it: extracts it into a new folder with an awkward name and an environment that knows
# nothing about this project. Never starts the game, writes nothing outside of its own temporary folder.
#   powershell -NoProfile -ExecutionPolicy Bypass -File tests\check-package.ps1 [-Zip dist\DecalStudio_v0.1.1.zip]
param([string]$Zip)
$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
if (-not $Zip) { $Zip = (Get-ChildItem (Join-Path $repo "dist") -Filter "DecalStudio_v*.zip" | Sort-Object LastWriteTime | Select-Object -Last 1).FullName }
$Zip = (Resolve-Path $Zip).Path
$script:bad = 0; $script:good = 0
function Check([string]$what, $ok, $detail = "") {
    if ($ok) { $script:good++; Write-Host "ok   $what" } else { $script:bad++; Write-Host "BAD  $what  $detail" -ForegroundColor Red }
}

$tmp = Join-Path ([IO.Path]::GetTempPath()) "ds-check-$PID"
$dir = Join-Path $tmp ("Nov" + [char]0xE1 + " slo" + [char]0x17E + "ka (DS & co)\Decal Studio")
New-Item -ItemType Directory -Force $dir, (Join-Path $tmp "work") | Out-Null
$game2 = [regex]::Match((Get-Content (Join-Path $repo "Game2Dir.local.props") -Raw), '<Game2Dir>([^<]+)</Game2Dir>').Groups[1].Value

# Runs launch.cmd in a cmd of its own. No variable of this window is passed on, only what Windows itself sets.
function Start-Launcher([string]$folder, [string]$more, [string]$local) {
    $i = New-Object Diagnostics.ProcessStartInfo "$env:SystemRoot\System32\cmd.exe", ('/d /c ""{0}" {1} <nul"' -f (Join-Path $folder "launch.cmd"), $more)
    $i.UseShellExecute = $false; $i.RedirectStandardOutput = $true; $i.RedirectStandardError = $true; $i.CreateNoWindow = $true
    $i.WorkingDirectory = Join-Path $tmp "work"
    $keep = "SystemRoot", "SystemDrive", "windir", "ComSpec", "PATHEXT", "ProgramFiles", "ProgramFiles(x86)", "ProgramData", "USERPROFILE", "APPDATA", "TEMP", "TMP"
    foreach ($k in @($i.EnvironmentVariables.Keys)) { if ($keep -notcontains $k) { $i.EnvironmentVariables.Remove($k) } }
    $i.EnvironmentVariables["PATH"] = "$env:SystemRoot\System32;$env:SystemRoot;$env:SystemRoot\System32\WindowsPowerShell\v1.0"
    $i.EnvironmentVariables["LOCALAPPDATA"] = Join-Path $tmp $local         # where the found Steam folder is remembered
    $p = [Diagnostics.Process]::Start($i)
    [pscustomobject]@{ Process = $p; Out = $p.StandardOutput.ReadToEndAsync(); Err = $p.StandardError.ReadToEndAsync() }
}
function Receive-Launcher($run) {
    $text = $run.Out.Result + $run.Err.Result
    $run.Process.WaitForExit()
    [pscustomobject]@{ Code = $run.Process.ExitCode; Text = ($text -replace '\s+', ' ') }
}
function Copy-Package([string]$to) { $d = Join-Path $tmp $to; New-Item -ItemType Directory -Force $d | Out-Null; Copy-Item (Join-Path $dir "*") $d; $d }

try {
    Write-Host "-- what is in it"
    $sum = ((Get-Content "$Zip.sha256" -Raw).Trim() -split '\s+')
    Check "the checksum beside the ZIP" ($sum[0] -eq (Get-FileHash $Zip -Algorithm SHA256).Hash -and $sum[1] -eq (Split-Path $Zip -Leaf))
    Expand-Archive -LiteralPath $Zip -DestinationPath $dir
    $files = @(Get-ChildItem $dir -Recurse -Force -File)
    $wanted = "0Harmony-LICENSE.txt", "0Harmony.dll", "Apache-2.0.txt", "built-for.txt", "CHANGELOG.md", "find-game.ps1", "icons-LICENSE.txt", "launch.cmd",
              "launch.ps1", "LICENSE", "MANUAL.md", "README.md", "SE2DecalStudio.dll", "SHA256SUMS.txt", "THIRD_PARTY_NOTICES.md"
    $diff = Compare-Object $wanted @($files | ForEach-Object { $_.FullName.Substring($dir.Length + 1) })
    Check "exactly the $($wanted.Count) files that belong there" (-not $diff) ($diff | Out-String)
    $sums = @(Get-Content (Join-Path $dir "SHA256SUMS.txt") | Where-Object { $_ })
    $wrong = $sums | Where-Object { $h, $f = $_ -split '\s+', 2; (Get-FileHash -LiteralPath (Join-Path $dir $f) -Algorithm SHA256).Hash -ne $h }
    Check "all checksums inside" ($sums.Count -eq $wanted.Count - 1 -and -not $wrong) $wrong
    $gameHashes = Get-ChildItem $game2 -Filter *.dll -File | Where-Object { $_.Length -in $files.Length } | ForEach-Object { (Get-FileHash $_.FullName).Hash }
    Check "no file of the game" (-not ($files | Where-Object { (Test-Path (Join-Path $game2 $_.Name)) -or $gameHashes -contains (Get-FileHash -LiteralPath $_.FullName).Hash }))
    Check "Harmony is the file from its package" ((Get-FileHash -LiteralPath (Join-Path $dir "0Harmony.dll")).Hash -eq (Get-FileHash "$env:USERPROFILE\.nuget\packages\lib.harmony\2.3.6\lib\net9.0\0Harmony.dll").Hash)
    $info = (Get-Item -LiteralPath (Join-Path $dir "SE2DecalStudio.dll")).VersionInfo
    $version = [regex]::Match((Split-Path $Zip -Leaf), 'v(\d+\.\d+\.\d+)').Groups[1].Value
    Check "the plugin says the same version as the ZIP: $($info.ProductVersion)" ($info.ProductVersion -like "$version+*" -and $info.FileVersion -like "$version*")
    Check "it was built from a commit of this repository" ((git -C $repo cat-file -t ($info.ProductVersion -split '\+')[1]) -eq "commit")

    Write-Host "-- nothing personal, nothing of this PC"
    $personal = @("Users\$env:USERNAME", "Users/$env:USERNAME", "source\repos", $env:COMPUTERNAME, (git -C $repo log -1 --format=%ae)) | Where-Object { $_ }
    foreach ($f in $files) {
        $bytes = [IO.File]::ReadAllBytes($f.FullName)
        $text = [Text.Encoding]::UTF8.GetString($bytes) + [Text.Encoding]::Unicode.GetString($bytes) + $(if ($bytes.Length -gt 1) { [Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1) })
        # Harmony is not ours: its author's own project folder is in it.
        $found = $personal | Where-Object { -not ($f.Name -eq "0Harmony.dll" -and $_ -eq "source\repos") } | Where-Object { $text.IndexOf($_, [StringComparison]::OrdinalIgnoreCase) -ge 0 }
        if ($found) { Check "$($f.Name)" $false "contains something personal" }
    }
    Check "no user name, PC name, e-mail or project folder in any file" ($script:bad -eq 0)
    $links = foreach ($f in $files | Where-Object Extension -eq ".md") { [regex]::Matches((Get-Content -LiteralPath $f.FullName -Raw), '\]\((?!https?://|#)([^)#]+)') | ForEach-Object { $_.Groups[1].Value } }
    Check "links in the documents lead to files in the package" (-not ($links | Where-Object { -not (Test-Path -LiteralPath (Join-Path $dir $_)) }))
    $fixed = $files | Where-Object { $_.Extension -in ".ps1", ".cmd" } | Select-String -Pattern '(?<![A-Z])[A-Z]:\\' | Where-Object { $_.Line -notmatch '^\s*#' }
    Check "no fixed drive in the scripts" (-not $fixed) $fixed

    Write-Host "-- everything the plugin needs is there"
    $refs = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $dir "SE2DecalStudio.dll"))).GetReferencedAssemblies()
    $net = Get-ChildItem "$env:ProgramFiles\dotnet\shared\Microsoft.NETCore.App" -Directory | Where-Object Name -like "9.*" | Select-Object -Last 1
    $missing = $refs | Where-Object { $n = "$($_.Name).dll"; -not ((Test-Path -LiteralPath (Join-Path $dir $n)) -or (Test-Path (Join-Path $game2 $n)) -or ($net -and (Test-Path (Join-Path $net.FullName $n)))) }
    Check "$($refs.Count) libraries: in the package, in the game or part of .NET 9" ($refs.Count -gt 10 -and -not $missing) $missing
    $compat = Join-Path $env:LOCALAPPDATA "prototype-engineers\compat-host\compat-host.exe"
    if (Test-Path $compat) {
        $lines = @(& $compat (Join-Path $dir "SE2DecalStudio.dll") $game2 2>&1 | ForEach-Object { "$_" })
        $ok = @($lines | Where-Object { $_ -like "OK|*" }).Count
        Check "the extracted plugin against the installed game: $ok features fit" ($ok -eq 11 -and -not ($lines | Where-Object { $_ -match '^(OFF|WARN)\|' })) ($lines -join " / ")
    } else { Check "the compat host" $false "missing, run compat-check once" }

    Write-Host "-- the launcher, in a new folder, without starting the game"
    $before = Get-FileHash (Join-Path $dir "*") | ForEach-Object Hash
    $older = Copy-Package "older"; Set-Content (Join-Path $older "built-for.txt") "99.0.0.0"
    $newer = Copy-Package "newer"; Set-Content (Join-Path $newer "built-for.txt") "1.0.0.0"
    $part = Copy-Package "part"; Remove-Item (Join-Path $part "0Harmony.dll")
    $one = Copy-Package "one"; Remove-Item (Join-Path $one "launch.ps1")
    New-Item -ItemType Directory -Force (Join-Path $tmp "Steam\steamapps") | Out-Null
    # A made-up Steam: the game lies in a second library with an awkward name, and is only two files. Steam writes UTF-8 without a mark at the start.
    $library = Join-Path $tmp ("Dal" + [char]0x161 + [char]0xED + " [hry]")
    $steam = Join-Path $tmp ("Steam " + [char]0x10D + " [1]")
    [void][IO.Directory]::CreateDirectory("$steam\steamapps"); [void][IO.Directory]::CreateDirectory("$library\steamapps\common\SpaceEngineers2\Game2")
    [IO.File]::WriteAllText("$steam\steamapps\libraryfolders.vdf", "`"libraryfolders`" { `"1`" { `"path`"  `"$($library.Replace('\', '\\'))`" } }")
    [IO.File]::WriteAllText("$library\steamapps\appmanifest_1133870.acf", '"AppState" { "installdir"  "SpaceEngineers2" }')
    foreach ($f in "SpaceEngineers2.exe", "Game2.Simulation.dll") { [IO.File]::Copy((Join-Path $dir "0Harmony.dll"), "$library\steamapps\common\SpaceEngineers2\Game2\$f") }
    # Side by side, each with a memory of its own.
    $cases = @(
        @("finds the game and passes this folder's plugin", $dir, "-Check", 0, '(?s)SpaceEngineers2\.exe" "-plugins:[^"]+Decal Studio\\SE2DecalStudio\.dll".*Nothing was started'),
        @("a game that is too old: says so", $older, "-Check", 1, "needs Space Engineers 2 99"),
        @("a newer game: a note, and it goes on", $newer, "-Check", 0, "Note: made for 1.*Nothing was started"),
        @("a file is missing: says which", $part, "-Check", 1, "0Harmony.dll is missing"),
        @("started from inside the ZIP: says to extract it", $one, "-Check", 1, "extract the whole ZIP"),
        @("a semicolon in the path: says so", (Copy-Package "semi;colon"), "-Check", 1, "semicolon"),
        @("a wrong Steam folder: says what to do", $dir, "-Check -SteamDir `"$tmp\work`"", 1, "Steam was not found"),
        @("a game in a Steam library with accents and brackets: found", $newer, "-Check -SteamDir `"$steam`"", 0, "\[hry\].*\(2\.3\.6.*Nothing was started"),
        @("Steam without the game: says so", $dir, "-Check -SteamDir `"$tmp\Steam`"", 1, "not installed"))
    $runs = for ($n = 0; $n -lt $cases.Count; $n++) { Start-Launcher $cases[$n][1] $cases[$n][2] "local-$n" }
    for ($n = 0; $n -lt $cases.Count; $n++) {
        $r = Receive-Launcher $runs[$n]
        Check $cases[$n][0] ($r.Code -eq $cases[$n][3] -and $r.Text -match $cases[$n][4]) "$($r.Code): $($r.Text)"
    }
    $again = [array]::IndexOf(@($cases | ForEach-Object { $_[1] + $_[2] }), "$newer-Check -SteamDir `"$steam`"")
    $r = Receive-Launcher (Start-Launcher $newer "-Check" "local-$again")
    Check "... and again without naming it" ($r.Code -eq 0 -and $r.Text -match "\[hry\]") $r.Text
    $r = Receive-Launcher (Start-Launcher $dir "-Check" "local-0")
    Check "a second time, with Steam remembered" ($r.Code -eq 0 -and (Test-Path (Join-Path $tmp "local-0\prototype-engineers\steam-path.txt"))) $r.Text
    Check "it changes nothing in its folder" (-not (Compare-Object $before (Get-FileHash (Join-Path $dir "*") | ForEach-Object Hash)))
} finally { Remove-Item -LiteralPath $tmp -Recurse -Force }
Write-Host ""
Write-Host "$script:good ok, $script:bad BAD"
exit $script:bad
