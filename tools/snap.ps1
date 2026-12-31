# Snapshots of every page in light and dark, with seed data, on a fresh test store.
# Usage: tools/snap.ps1                     every page and every Settings pane
#        tools/snap.ps1 -Pages usage,settings  ("settings" is every pane, "settings-taskbar" one)
#        tools/snap.ps1 -Accent green       another accent from UI/Theme.cs, or a picked one: -Accent '#E8C547'
#        tools/snap.ps1 -Colors neon        other usage colors from UI/UsageColors.cs
#        tools/snap.ps1 -Track '#3A2B1C'  a picked background for rings and bars
#        tools/snap.ps1 -ActivityColor '#E8C547' -ActivityTrack '#3A2B1C'  picked Activity bars and background
#        tools/snap.ps1 -Grid               draw the grid and the layout probes
#        tools/snap.ps1 -Seed empty         another sample scenario from SeedData.cs (pro, max-models, hot, ultra, accounts, empty)
# Writes %TEMP%\TokenWidget-shots-<checkout>\<page>-light.png and -dark.png, each with a -layout.json.
# -Pages is an array: PowerShell turns `-Pages usage,settings` into one before the script sees it.
param([string[]]$Pages = @(), [string]$Accent = '', [string]$Colors = '', [string]$Track = '', [string]$ActivityColor = '', [string]$ActivityTrack = '', [string]$Seed = '1', [switch]$Grid)
. "$PSScriptRoot\common.ps1"
$store = Join-Path $env:TEMP "$AppName-test-$(Split-Path (Split-Path $PSScriptRoot -Parent) -Leaf).db"
$shots = Join-Path $env:TEMP "$AppName-shots-$(Split-Path (Split-Path $PSScriptRoot -Parent) -Leaf)"
# Seed data only fills an empty store, so start from nothing.
Remove-Store $store
Remove-Item $shots -Recurse -Force -ErrorAction SilentlyContinue
$vars = @{ APP_STORE = $store; APP_SEED = $Seed; APP_SNAPSHOT = $shots }
if ($Pages) { $vars.APP_SNAPSHOT_PAGES = $Pages -join ',' }
if ($Accent) { $vars.APP_ACCENT = $Accent }
if ($Colors) { $vars.APP_COLORS = $Colors }
if ($Track) { $vars.APP_TRACK = $Track }
if ($ActivityColor) { $vars.APP_ACTIVITY_COLOR = $ActivityColor }
if ($ActivityTrack) { $vars.APP_ACTIVITY_TRACK = $ActivityTrack }
if ($Grid) { $vars.APP_GRID = '1' }
$code = Invoke-App -Environment $vars
exit $code
