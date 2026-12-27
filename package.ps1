# Builds the ZIP for players: dist\DecalStudio_v<version>.zip and its .sha256. Publishes nothing, starts nothing.
# Everything comes from one git commit (default HEAD, which must be clean). The DLL is built twice from clean copies of that commit
# in two different folders and must come out the same. The version is the one in the .csproj.
# Afterwards: tests\check-package.ps1 looks at the finished ZIP as a player gets it.
param([string]$Ref = "HEAD")
$ErrorActionPreference = "Stop"
$repo = $PSScriptRoot
$name = "SE2DecalStudio"
$commit = "$(git -C $repo rev-parse --verify "$Ref^{commit}")".Trim()
if (-not $commit) { throw "No such commit: $Ref" }
if ($Ref -eq "HEAD" -and (git -C $repo status --porcelain)) { throw "There are changes that are not committed." }

$game2 = [regex]::Match((Get-Content (Join-Path $repo "Game2Dir.local.props") -Raw), '<Game2Dir>([^<]+)</Game2Dir>').Groups[1].Value
if (-not (Test-Path (Join-Path $game2 "Game2.Simulation.dll"))) { throw "Game not found: $game2" }
$gameVersion = (Get-Item (Join-Path $game2 "Game2.Simulation.dll")).VersionInfo.FileVersion

$tmp = Join-Path ([IO.Path]::GetTempPath()) "decalstudio-package-$PID"
New-Item -ItemType Directory -Force $tmp | Out-Null
try {
    $hashes = foreach ($tag in "a", "b") {
        $src = Join-Path $tmp "src-$tag"
        New-Item -ItemType Directory $src | Out-Null
        git -C $repo archive --format=tar -o "$src.tar" $commit
        if ($LASTEXITCODE -ne 0) { throw "git archive failed" }
        & "$env:SystemRoot\System32\tar.exe" -xf "$src.tar" -C $src
        if ($LASTEXITCODE -ne 0) { throw "tar failed" }
        dotnet build (Join-Path $src "$name.csproj") -c Release "-p:Game2Dir=$game2" -p:ContinuousIntegrationBuild=true "-p:SourceRevisionId=$commit" --nologo -v q | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "The build failed." }
        (Get-FileHash (Join-Path $src "bin\Release\$name.dll") -Algorithm SHA256).Hash
    }
    if ($hashes[0] -ne $hashes[1]) { throw "Two builds of the same commit differ: $($hashes -join ', ')" }

    # Only what is named here gets into the package.
    $src = Join-Path $tmp "src-a"
    $version = [regex]::Match((Get-Content (Join-Path $src "$name.csproj") -Raw), '<Version>([^<]+)</Version>').Groups[1].Value
    if (-not $version) { throw "No <Version> in the .csproj" }
    $stage = Join-Path $tmp "stage"
    New-Item -ItemType Directory $stage | Out-Null
    foreach ($f in "bin\Release\$name.dll", "bin\Release\0Harmony.dll", "tools\launch.cmd", "tools\launch.ps1", "tools\find-game.ps1",
                   "README.md", "MANUAL.md", "CHANGELOG.md", "LICENSE", "THIRD_PARTY_NOTICES.md",
                   "tools\0Harmony-LICENSE.txt", "Assets\icons-LICENSE.txt", "licenses\Apache-2.0.txt") {
        Copy-Item -LiteralPath (Join-Path $src $f) $stage
    }
    # The pictures of the README are only on GitHub.
    $readme = Join-Path $stage "README.md"
    [IO.File]::WriteAllText($readme, [IO.File]::ReadAllText($readme).Replace("](docs/images/", "](https://raw.githubusercontent.com/ChytilTomas/SE2DecalStudio/v$version/docs/images/"))
    Set-Content (Join-Path $stage "built-for.txt") $gameVersion -Encoding ascii
    $sums = Get-ChildItem $stage -File | Sort-Object Name | ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name }
    [IO.File]::WriteAllText((Join-Path $stage "SHA256SUMS.txt"), ($sums -join "`n") + "`n")

    $dist = Join-Path $repo "dist"
    New-Item -ItemType Directory -Force $dist | Out-Null
    $zip = Join-Path $dist "DecalStudio_v$version.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::Open($zip, "Create")
    try {
        foreach ($f in Get-ChildItem $stage -File | Sort-Object Name) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $f.FullName, $f.Name, [IO.Compression.CompressionLevel]::Optimal)
        }
    } finally { $archive.Dispose() }
    $zipHash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
    [IO.File]::WriteAllText("$zip.sha256", "$zipHash  $(Split-Path $zip -Leaf)`n")
} finally { Remove-Item $tmp -Recurse -Force }

Write-Host "Commit:  $commit"
Write-Host "Game:    $gameVersion"
Write-Host "DLL:     $($hashes[0].ToLower()) (two builds, the same)"
Write-Host "Package: $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB)"
Write-Host "ZIP:     $zipHash"
