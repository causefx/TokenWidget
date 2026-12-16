# Puts the Claude usage widget on the Windows 11 Widgets board (Win+W).
# The board only lists widgets from apps with a package identity, so this registers a small sparse
# package (Package\AppxManifest.xml) that points at the installed TokenWidget.exe. Nothing is copied.
#
# Usage: tools/register-widget.ps1              stage the package files and register (run ./build.ps1 first)
#        tools/register-widget.ps1 -Unregister  remove the package; TokenWidget keeps working in the tray
#
# Needs Developer Mode (Settings > System > For developers), which lets Windows register a package
# from a folder without a signature. A signed .msix for other PCs is the distribute skill's job.
param([switch]$Unregister)
$ErrorActionPreference = 'Stop'
$name = 'TokenWidget'
$root = Split-Path $PSScriptRoot -Parent
$install = Join-Path $env:LOCALAPPDATA "Programs\$name"
$pkg = Join-Path $install 'Package'

if ($Unregister) {
    Get-AppxPackage -Name $name | Remove-AppxPackage
    Write-Output "unregistered $name; the widget is gone from the board"
    exit 0
}

if (-not (Test-Path (Join-Path $install "$name.exe"))) { Write-Output "not installed: run ./build.ps1 first"; exit 1 }

$dev = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock' -ErrorAction SilentlyContinue
if ($dev.AllowDevelopmentWithoutDevLicense -ne 1) {
    Write-Output 'Developer Mode is off. Turn it on in Settings > System > For developers, then run this again.'
    Write-Output 'Opening that page now.'
    Start-Process 'ms-settings:developers'
    exit 2
}

# Stage the package folder next to the exe. build.ps1 leaves it alone (robocopy /XD).
& "$PSScriptRoot\stage-widget-package.ps1" -Out $pkg -App $install
if ($LASTEXITCODE) { exit 1 }

# A running copy has no identity yet: close it, register, and start it again.
Get-Process -Name $name -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300
Add-AppxPackage -Register (Join-Path $pkg 'AppxManifest.xml') -ExternalLocation $install -ForceApplicationShutdown -ForceUpdateFromAnyVersion
$package = Get-AppxPackage -Name $name
if (-not $package) { Write-Output 'FAIL: the package did not register'; exit 1 }
Write-Output "registered $($package.PackageFullName)"
Start-Process (Join-Path $install "$name.exe") -ArgumentList '--login'
Write-Output 'TokenWidget is running in the tray. Press Win+W, choose + (Add widgets), then TokenWidget.'
exit 0
