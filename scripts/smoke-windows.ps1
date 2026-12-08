# Installs the branded installer for the current user, checks the layout, runs egas and the app, then uninstalls.
# usage: smoke-windows.ps1 <GameAssetStudio-X.Y.Z-Windows-Setup.exe>
$ErrorActionPreference = "Stop"
$installer = $args[0]
if (-not $installer -or -not (Test-Path $installer)) { throw "usage: smoke-windows.ps1 <Setup.exe>" }

$local = [Environment]::GetFolderPath("LocalApplicationData")
$programs = [Environment]::GetFolderPath("Programs")
$destination = Join-Path $local "Programs\EliteLevelSoftware\GameAssetStudio"
$legacy = Join-Path $local "GameAssetStudio"
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\GameAssetStudio"
if ((Test-Path $destination) -or (Test-Path $legacy)) {
  throw "GameAssetStudio is already installed on this PC. Uninstall it first so the smoke test does not touch it."
}

function Assert-Path([string]$path) { if (-not (Test-Path $path)) { throw "missing $path" } }

$installed = $false
try {
  $proc = Start-Process -FilePath $installer -ArgumentList "--silent" -PassThru -Wait
  if ($proc.ExitCode -ne 0) { throw "installer exited $($proc.ExitCode)" }
  $installed = $true

  $app = Join-Path $destination "current\GameAssetStudio.exe"
  $egas = Join-Path $destination "current\egas.exe"
  Assert-Path $app
  Assert-Path $egas
  Assert-Path (Join-Path $destination "Update.exe")
  Assert-Path (Join-Path $destination "current\plugins\elitelevel.diablo3\plugin.json")
  Assert-Path (Join-Path $destination "current\plugins\elitelevel.eurocom\plugin.json")
  Assert-Path (Join-Path $destination "current\plugins\elitelevel.spiderwick\plugin.json")
  if (Test-Path $legacy) { throw "installed into the old per-app folder $legacy" }
  Assert-Path $uninstallKey
  $props = Get-ItemProperty $uninstallKey
  if ($props.InstallLocation -and ($props.InstallLocation -notlike "*EliteLevelSoftware*")) { throw "uninstall key points at $($props.InstallLocation)" }
  Write-Host "Publisher: $($props.Publisher)  Version: $($props.DisplayVersion)"
  $menu = Get-ChildItem $programs -Recurse -Filter "EliteLevel Game Asset Studio.lnk" -ErrorAction SilentlyContinue
  if (-not $menu) { throw "no Start Menu shortcut" }
  $menu | ForEach-Object { Write-Host "Shortcut: $($_.FullName)" }

  $version = (& $egas plugins list) -join "`n"
  Write-Host $version
  if ($version -notmatch "elitelevel.diablo3" -or $version -notmatch "elitelevel.eurocom" -or $version -notmatch "elitelevel.spiderwick") { throw "egas did not find the bundled plugins" }

  # A missing game file and a missing keys file both fail with a clear message. Native stderr is expected here.
  $ErrorActionPreference = "Continue"
  $err = & $egas detect (Join-Path $env:TEMP "No Such Game.iso") 2>&1 | Out-String
  if ($LASTEXITCODE -ne 2 -or $err -notmatch "No Such Game.iso") { throw "missing game file: exit $LASTEXITCODE, '$err'" }
  $err = & $egas detect $app --keys (Join-Path $env:TEMP "no-keys-here\prod.keys") 2>&1 | Out-String
  if ($LASTEXITCODE -ne 3 -or $err -notmatch "no-keys-here") { throw "missing keys file: exit $LASTEXITCODE, '$err'" }

  $ErrorActionPreference = "Stop"

  # The app starts, shows its window, and closes.
  $settings = Join-Path $env:TEMP "egas-smoke-settings.json"
  $env:EGAS_SETTINGS = $settings
  $run = Start-Process -FilePath $app -PassThru
  $title = ""
  for ($i = 0; $i -lt 40 -and -not $title; $i++) {
    Start-Sleep -Milliseconds 500
    $run.Refresh()
    if ($run.HasExited) { throw "the app exited with $($run.ExitCode)" }
    $title = $run.MainWindowTitle
  }
  Write-Host "Window title: $title"
  if ($title -notmatch "Game Asset Studio") { throw "unexpected window title '$title'" }
  $run.CloseMainWindow() | Out-Null
  if (-not $run.WaitForExit(10000)) { $run.Kill() }
  Remove-Item Env:EGAS_SETTINGS -ErrorAction SilentlyContinue
  Write-Host "Smoke test passed."
}
finally {
  if ($installed) {
    $update = Join-Path $destination "Update.exe"
    if (Test-Path $update) { Start-Process -FilePath $update -ArgumentList "--uninstall", "--silent" -Wait | Out-Null }
    if (Test-Path $destination) {
      for ($i = 0; $i -lt 8 -and (Test-Path $destination); $i++) {
        try { Remove-Item $destination -Recurse -Force -ErrorAction Stop } catch { Start-Sleep -Milliseconds 500 }
      }
    }
    if (Test-Path $uninstallKey) { Remove-Item $uninstallKey -Recurse -Force }
    Get-ChildItem $programs -Recurse -Filter "EliteLevel Game Asset Studio.lnk" -ErrorAction SilentlyContinue | Remove-Item -Force
    $desktopLink = Join-Path ([Environment]::GetFolderPath("Desktop")) "EliteLevel Game Asset Studio.lnk"
    if (Test-Path $desktopLink) { Remove-Item $desktopLink -Force }
  }
}

# The checks above signal failure by throwing. A native exit code left over from the expected-failure checks must not become the script's exit code.
exit 0
