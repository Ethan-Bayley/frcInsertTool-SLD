<#
.SYNOPSIS
  Removes a lab (all-users) install of Redbacks Design Lib. Run as administrator.
  The shared library in C:\ProgramData\RedbacksDesignLib is kept unless -RemoveLibrary.
  Students' own settings and caches (in their profiles) are left alone.
#>
param([switch]$RemoveLibrary)
$ErrorActionPreference = 'Stop'

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this as administrator."
}
# automatic updates first, so the updater can't reinstall anything mid-way
Unregister-ScheduledTask -TaskName 'Redbacks Design Lib updater' -Confirm:$false -ErrorAction SilentlyContinue
while (Get-Process SLDWORKS -ErrorAction SilentlyContinue) {
    Write-Warning "SOLIDWORKS is open on this PC (maybe in another account). Close it, then press Enter."
    [void](Read-Host)
}

$AddinGuid  = '{DBE4B5D0-0B87-49F3-86DB-4A91786179F3}'
$installDir = Join-Path $env:ProgramFiles 'Redbacks Design Lib'
$machineDir = Join-Path $env:ProgramData 'RedbacksDesignLib'
$dll = Join-Path $installDir 'FrcInsert.dll'

if (Test-Path $dll) {
    $regasm = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
    & $regasm /unregister /silent $dll | Out-Null
}
$lighten = Join-Path $installDir 'PartLighten.dll'
if (Test-Path $lighten) { & (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe') /unregister /silent $lighten | Out-Null }
# PowerShell's registry provider, not reg.exe (school PCs block reg.exe by policy)
foreach ($g in $AddinGuid, '{E8851ACB-CC1E-4EBA-B6FF-0B890451EBBE}') {
    Remove-Item "HKLM:\SOFTWARE\SolidWorks\AddIns\$g" -Recurse -Force -ErrorAction SilentlyContinue
}
if (Test-Path $installDir) { Remove-Item $installDir -Recurse -Force }
foreach ($f in 'lab-settings.json', 'updater.json', 'app-version.txt', 'sync-state.json') {
    Remove-Item (Join-Path $machineDir $f) -ErrorAction SilentlyContinue
}
if ($RemoveLibrary -and (Test-Path $machineDir)) { Remove-Item $machineDir -Recurse -Force }

Write-Host "Removed Redbacks Design Lib and Part Lighten from $env:COMPUTERNAME$(if (-not $RemoveLibrary) { ' (library kept in ' + $machineDir + ')' })."
