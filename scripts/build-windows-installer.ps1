# Builds the Windows installer: publish the app and egas, pack with Velopack, then wrap Velopack's
# Setup.exe in the Elite Level Installer so it installs under %LocalAppData%\Programs\EliteLevelSoftware.
# Run from anywhere. Needs the .NET SDK and the Discfolio submodule (git submodule update --init).
# The installer sources come from the pinned Discfolio checkout and are copied, so the submodule is never edited.
param(
  [string]$Version,
  [string]$Output = "artifacts"
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

if (-not $Version) {
  $Version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
}
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$') { throw "bad version '$Version'" }
$track = if ($Version.Contains("-")) { "prerelease" } else { "stable" }
$disc = Join-Path $root "external/EliteLevelDiscfolio"
if (-not (Test-Path (Join-Path $disc "src/EliteLevel.Installer"))) {
  throw "The Discfolio submodule is missing. Run: git submodule update --init"
}

$out = Join-Path $root $Output
$pack = Join-Path $out "pack"
$velopack = Join-Path $out "velopack"
$stage = Join-Path $out "installer-src"
$publish = Join-Path $out "installer"
foreach ($dir in @($pack, $velopack, $stage, $publish)) {
  if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
}
New-Item -ItemType Directory -Force $out, $velopack | Out-Null

# Release notes: the CHANGELOG section for this version.
$notes = New-Object System.Collections.Generic.List[string]
$found = $false
foreach ($line in Get-Content CHANGELOG.md) {
  if ($line -eq "## $Version" -or $line.StartsWith("## $Version - ")) { $found = $true; continue }
  if ($found -and $line -like "## *") { break }
  if ($found) { $notes.Add($line) }
}
if (-not ($notes | Where-Object { $_.Trim() })) { throw "CHANGELOG.md has no notes for $Version" }
$notesFile = Join-Path $out "release-notes.md"
Set-Content -Path $notesFile -Value $notes -Encoding utf8

dotnet publish src/EliteLevel.AssetStudio.App/EliteLevel.AssetStudio.App.csproj -c Release -r win-x64 --self-contained true -o $pack
if ($LASTEXITCODE -ne 0) { throw "app publish failed" }
dotnet publish src/EliteLevel.AssetStudio.Cli/EliteLevel.AssetStudio.Cli.csproj -c Release -r win-x64 --self-contained true -o $pack
if ($LASTEXITCODE -ne 0) { throw "egas publish failed" }

if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) {
  dotnet tool install --global vpk --version 1.2.161
  $env:PATH += ";$env:USERPROFILE\.dotnet\tools"
}
vpk --yes pack --packId GameAssetStudio --packVersion $Version --packDir $pack --mainExe GameAssetStudio.exe `
  --packTitle "EliteLevel Game Asset Studio" --packAuthors "Elite Level Software" `
  --icon (Join-Path $root "build/icons/game-asset-studio.ico") --channel "win-x64-$track" `
  --shortcuts StartMenu,Desktop --delta none --noPortable --releaseNotes $notesFile --outputDir $velopack
if ($LASTEXITCODE -ne 0) { throw "vpk pack failed" }
$setup = Get-ChildItem $velopack -Filter *Setup.exe | Select-Object -First 1
if (-not $setup) { throw "Setup.exe was not packed" }

# Stage the installer project beside its libraries, with this product's profile and icon.
New-Item -ItemType Directory -Force (Join-Path $stage "src/EliteLevel.Disc.App/Assets") | Out-Null
Copy-Item (Join-Path $root "Directory.Build.props"), (Join-Path $root "global.json"), (Join-Path $root "nuget.config") $stage
foreach ($project in "EliteLevel.Installer", "EliteLevel.Install", "EliteLevel.Updates", "EliteLevel.Avalonia", "EliteLevel.Paths") {
  robocopy (Join-Path $disc "src/$project") (Join-Path $stage "src/$project") /E /XD bin obj /NFL /NDL /NJH /NJS /NP | Out-Null
  if ($LASTEXITCODE -ge 8) { throw "could not copy $project" }
}
Copy-Item (Join-Path $root "packaging/installer.json") (Join-Path $stage "src/EliteLevel.Installer/installer.json") -Force
Copy-Item (Join-Path $root "build/icons/game-asset-studio.ico") (Join-Path $stage "src/EliteLevel.Disc.App/Assets/icon.ico") -Force

dotnet publish (Join-Path $stage "src/EliteLevel.Installer/EliteLevel.Installer.csproj") -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true "-p:SetupExe=$($setup.FullName)" -o $publish
if ($LASTEXITCODE -ne 0) { throw "installer publish failed" }
$final = Join-Path $out "GameAssetStudio-$Version-Windows-Setup.exe"
Copy-Item (Join-Path $publish "EliteLevel.Installer.exe") $final -Force
$hash = (Get-FileHash $final -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Host "Built $final"
Write-Host "SHA-256 $hash"