# Writes the widget's sparse package (Package\AppxManifest.xml for this CPU, its logos, and the
# picker's preview) into -Out, and copies the images next to the exe in -App: a sparse package's
# paths may resolve against either folder, depending on who reads them.
# Used by tools/register-widget.ps1 (this PC) and tools/publish.ps1 (the release, where the app
# registers it from Settings > Widgets board).
param([Parameter(Mandatory = $true)][string]$Out, [Parameter(Mandatory = $true)][string]$App, [string]$Arch = '')
$ErrorActionPreference = 'Stop'
$name = 'TokenWidget'
$root = Split-Path $PSScriptRoot -Parent
$pkg = $Out
$install = $App
if (-not $Arch) { $Arch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' } }
New-Item -ItemType Directory -Force $pkg, "$pkg\Assets", "$pkg\ProviderAssets", "$pkg\Public" | Out-Null
$manifest = [IO.File]::ReadAllText((Join-Path $root 'Package\AppxManifest.xml')).Replace('__ARCH__', $Arch)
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

# Put the images next to the exe too. build.ps1 keeps them.
Copy-Item "$pkg\ProviderAssets" $install -Recurse -Force
Copy-Item "$pkg\Public" $install -Recurse -Force
Copy-Item "$pkg\Assets\*.png" (Join-Path $install 'Assets') -Force

exit 0
