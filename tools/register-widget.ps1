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
New-Item -ItemType Directory -Force $pkg, "$pkg\Assets", "$pkg\ProviderAssets", "$pkg\Public" | Out-Null
$arch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' }
$manifest = [IO.File]::ReadAllText((Join-Path $root 'Package\AppxManifest.xml')).Replace('__ARCH__', $arch)
[IO.File]::WriteAllText((Join-Path $pkg 'AppxManifest.xml'), $manifest, (New-Object Text.UTF8Encoding $false))

Add-Type -AssemblyName System.Drawing
$icon = [Drawing.Image]::FromFile((Join-Path $root "src\$name\Assets\AppIcon.png"))
function Save-Logo([string]$Path, [int]$Size) {
    $bmp = New-Object Drawing.Bitmap $Size, $Size
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.SmoothingMode = 'HighQuality'; $g.PixelOffsetMode = 'HighQuality'
    $g.DrawImage($icon, 0, 0, $Size, $Size)
    $g.Dispose(); $bmp.Save($Path, [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}
Save-Logo "$pkg\Assets\StoreLogo.png" 50
Save-Logo "$pkg\Assets\Square44x44Logo.png" 44
Save-Logo "$pkg\Assets\Square150x150Logo.png" 150
Save-Logo "$pkg\ProviderAssets\Icon.png" 64

# The picker's preview: a medium card with sample numbers, drawn here so it needs no screenshot.
function Save-Preview([string]$Path) {
    $w = 600; $h = 600
    $bmp = New-Object Drawing.Bitmap $w, $h
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([Drawing.Color]::FromArgb(255, 32, 32, 36))
    $white = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 240, 240, 244))
    $subtle = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 160, 160, 170))
    $track = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 70, 70, 78))
    $blue = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 76, 154, 255))
    $amber = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 230, 162, 26))
    $bold = New-Object Drawing.Font 'Segoe UI Semibold', 30
    $big = New-Object Drawing.Font 'Segoe UI Semibold', 44
    $small = New-Object Drawing.Font 'Segoe UI', 22
    function Bar($y, $fill, $brush) {
        $r = 9
        $path = New-Object Drawing.Drawing2D.GraphicsPath
        $path.AddArc(48, $y, $r * 2, $r * 2, 90, 180); $path.AddArc($w - 48 - $r * 2, $y, $r * 2, $r * 2, 270, 180); $path.CloseFigure()
        $g.FillPath($track, $path)
        $fw = [math]::Max($r * 2, ($w - 96) * $fill)
        $p2 = New-Object Drawing.Drawing2D.GraphicsPath
        $p2.AddArc(48, $y, $r * 2, $r * 2, 90, 180); $p2.AddArc(48 + $fw - $r * 2, $y, $r * 2, $r * 2, 270, 180); $p2.CloseFigure()
        $g.FillPath($brush, $p2)
    }
    $g.DrawString('Claude usage', $bold, $white, 44, 40)
    $g.DrawString('Session', $bold, $white, 44, 130); $g.DrawString('42%', $big, $white, 440, 116)
    Bar 200 0.42 $blue
    $g.DrawString('Resets in 1h25 · Chill', $small, $subtle, 44, 236)
    $g.DrawString('Weekly', $bold, $white, 44, 330); $g.DrawString('68%', $big, $amber, 440, 316)
    Bar 400 0.68 $amber
    $g.DrawString('Resets in 2d 4h · On track', $small, $subtle, 44, 436)
    $g.Dispose(); $bmp.Save($Path, [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}
Save-Preview "$pkg\ProviderAssets\Screenshot.png"
$icon.Dispose()

# A sparse package's paths may resolve against the package folder or against the exe's folder
# (the external location), depending on who reads them. Put the images in both. build.ps1 keeps them.
Copy-Item "$pkg\ProviderAssets" $install -Recurse -Force
Copy-Item "$pkg\Public" $install -Recurse -Force
Copy-Item "$pkg\Assets\*.png" (Join-Path $install 'Assets') -Force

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
