# Makes a release people install with Setup.exe and that installed copies update to.
# Usage: tools/release.ps1 -Version 1.0.1            build it in %LOCALAPPDATA%\Dev\TokenWidget\release\packages
#        tools/release.ps1 -Version 1.0.1 -Upload    and publish it as the GitHub release v1.0.1
#        tools/release.ps1 -Version 1.0.1 -SkipSelfTest   (CI)
# The usual way to release is a tag: `git tag v1.0.1; git push origin v1.0.1` runs
# .github/workflows/release.yml, which does the same thing on GitHub's machine.
#
# Velopack (vpk) turns the published folder into Setup.exe, a portable zip, and full and delta
# update packages. Installed copies find them on GitHub (AppUpdates.cs).
# The pack id is TokenWidget.App, not TokenWidget: Velopack installs to %LOCALAPPDATA%\<pack id> and
# removes that folder on uninstall, and %LOCALAPPDATA%\TokenWidget is where the usage history and
# settings live. Never change it after the first release: installed copies update by it.
param([Parameter(Mandatory = $true)][string]$Version, [switch]$Upload, [switch]$SkipSelfTest, [string]$Token = '')
$ErrorActionPreference = 'Continue'
$name = 'TokenWidget'
$packId = 'TokenWidget.App'
$repo = 'https://github.com/causefx/TokenWidget'
$root = Split-Path $PSScriptRoot -Parent
$work = if ($env:RELEASE_DIR) { $env:RELEASE_DIR } else { Join-Path $env:LOCALAPPDATA "Dev\$name\release" }
$app = Join-Path $work 'app'
$packages = Join-Path $work 'packages'
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { Write-Output "version must look like 1.2.3, not '$Version'"; exit 1 }
if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) { Write-Output 'vpk is missing: dotnet tool install -g vpk'; exit 1 }
if (-not $Token -and $Upload) { $Token = (& gh auth token 2>$null) }
if ($Upload -and -not $Token) { Write-Output 'uploading needs a GitHub token: gh auth login, or -Token'; exit 1 }

# NativeAOT: about 75 MB installed instead of 237, starts faster, no JIT. Needs the MSVC linker
# (GitHub's windows-latest runner has it).
$publish = @{ Version = $Version; Out = $app; Aot = $true }
if ($SkipSelfTest) { $publish.SkipSelfTest = $true }
& "$PSScriptRoot\publish.ps1" @publish
if ($LASTEXITCODE) { Write-Output 'publish failed'; exit 1 }

New-Item -ItemType Directory -Force $packages | Out-Null
# The previous release, so vpk can make a small delta package next to the full one.
$download = @('download', 'github', '--repoUrl', $repo, '--outputDir', $packages)
if ($Token) { $download += @('--token', $Token) }
& vpk @download 2>&1 | Select-Object -Last 2

$notes = Join-Path $work 'notes.md'
# The changes since the previous tag. In CI HEAD carries this version's tag, so leave it out.
$previous = git -C $root describe --tags --abbrev=0 --exclude "v$Version" HEAD 2>$null
$changes = if ($previous) { git -C $root log --pretty='- %s' -n 30 "$previous..HEAD" 2>$null }
if (-not $changes) { $changes = '- First release.' }
$global:LASTEXITCODE = 0
$install = "## Install`n`nDownload **$packId-win-Setup.exe** below and run it. It isn't code-signed yet: if SmartScreen says " +
    "`"Windows protected your PC`", choose **More info**, then **Run anyway**. Installed copies update themselves."
Set-Content $notes "## What's new`n`n$($changes -join "`n")`n`n$install" -Encoding utf8
& vpk pack --packId $packId --packVersion $Version --packDir $app --mainExe "$name.exe" --packTitle $name --packAuthors $name `
    --icon "$root\src\$name\Assets\AppIcon.ico" --releaseNotes $notes --outputDir $packages --shortcuts 'StartMenuRoot'
if ($LASTEXITCODE) { Write-Output 'vpk pack failed'; exit 1 }
Get-ChildItem $packages -Filter "*$Version*" | ForEach-Object { Write-Output "packed $($_.FullName)" }

if ($Upload) {
    & vpk upload github --repoUrl $repo --outputDir $packages --token $Token --publish --releaseName "$name $Version" --tag "v$Version"
    if ($LASTEXITCODE) { Write-Output 'upload failed'; exit 1 }
    Write-Output "released $repo/releases/tag/v$Version"
}
exit 0
