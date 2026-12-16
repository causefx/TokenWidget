# Checks that the Widgets board can reach TokenWidget's widget provider, without opening the board.
# Runs a small process inside the TokenWidget package (Invoke-CommandInDesktopPackage), where
# CoCreateInstance of the provider's CLSID with the IWidgetProvider IID must return 0. That is the
# call the board makes: it starts TokenWidget.exe -RegisterProcessAsComServer if needed (a running
# copy hands over to it, see Program.cs), and the factory in Widgets/WidgetServer.cs answers.
# From outside the package only IUnknown works, so the check has to run inside it.
#
# Usage: tools/check-widget-com.ps1        after ./build.ps1 and tools/register-widget.ps1
# Prints PASS or FAIL with the HRESULT. Exit 0 on PASS.
param([int]$TimeoutSeconds = 30)
$ErrorActionPreference = 'Stop'
$name = 'TokenWidget'
$root = Split-Path $PSScriptRoot -Parent
$package = Get-AppxPackage -Name $name
if (-not $package) { Write-Output "FAIL the $name package is not registered: run tools/register-widget.ps1"; exit 1 }
$clsid = ([xml](Get-Content (Join-Path $root 'Package\AppxManifest.xml'))).SelectNodes('//*[local-name()="Class"]')[0].Id
$iid = '5C5774CC-72A0-452D-B9ED-075C0DD25EED' # Microsoft.Windows.Widgets.Providers.IWidgetProvider

$work = Join-Path $env:TEMP "$name-com-check"
New-Item -ItemType Directory -Force $work | Out-Null
$result = Join-Path $work 'result.txt'
Remove-Item $result -ErrorAction SilentlyContinue
$inner = Join-Path $work 'inner.ps1'
Set-Content $inner -Encoding utf8 @"
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ComCheck {
    [DllImport("ole32.dll")] static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, out IntPtr result);
    public static int Create(string clsid, string iid) {
        var c = new Guid(clsid); var i = new Guid(iid);
        IntPtr p;
        int hr = CoCreateInstance(ref c, IntPtr.Zero, 4, ref i, out p);
        if (p != IntPtr.Zero) Marshal.Release(p);
        return hr;
    }
}
'@
`$hr = [ComCheck]::Create('$clsid', '$iid')
Set-Content '$result' ('0x{0:X8}' -f `$hr)
"@

Invoke-CommandInDesktopPackage -PackageFamilyName $package.PackageFamilyName -AppId $name `
    -Command "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" `
    -Args "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$inner`"" -PreventBreakaway
$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
while (-not (Test-Path $result) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
if (-not (Test-Path $result)) { Write-Output "FAIL no answer within $TimeoutSeconds s"; exit 1 }
$hr = (Get-Content $result -Raw).Trim()
if ($hr -eq '0x00000000') { Write-Output "PASS the board can create the widget provider ($hr)"; exit 0 }
Write-Output "FAIL CoCreateInstance returned $hr"
exit 1
