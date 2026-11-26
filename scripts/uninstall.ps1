<#
.SYNOPSIS
  Removes the Redbacks Design Lib add-in (per-user install; use -AllUsers as admin for a RegAsm install).
  Your settings (%APPDATA%\FrcInsert) and cache (%LOCALAPPDATA%\FrcInsert) are kept unless -Purge.
#>
param([switch]$AllUsers, [switch]$Purge)
$ErrorActionPreference = 'Stop'

$AddinGuid = '{DBE4B5D0-0B87-49F3-86DB-4A91786179F3}'
$guids   = @($AddinGuid, '{CA63C73A-AB22-4D57-8431-596A945707C2}')
$progIds = @('FrcInsert.SwAddin', 'FrcInsert.TaskPane')
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\FrcInsert'

if (Get-Process SLDWORKS -ErrorAction SilentlyContinue) {
    Write-Warning "SOLIDWORKS is running; close it so the DLL can be deleted."
}

# background launcher: stop it and remove it from login
Get-Process 'RedbacksDesignLib.Launcher' -ErrorAction SilentlyContinue | Stop-Process -Force
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (Get-ItemProperty $runKey -Name 'RedbacksDesignLib' -ErrorAction SilentlyContinue) { Remove-ItemProperty $runKey -Name 'RedbacksDesignLib' }

if ($AllUsers) {
    $regasm = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
    & $regasm /unregister (Join-Path $installDir 'FrcInsert.dll')
}

$paths = @(
    "HKCU:\Software\SolidWorks\AddIns\$AddinGuid",
    "HKCU:\Software\SolidWorks\AddInsStartup\$AddinGuid"
) + ($guids | ForEach-Object { "HKCU:\Software\Classes\CLSID\$_" }) + ($progIds | ForEach-Object { "HKCU:\Software\Classes\$_" })
foreach ($p in $paths) { if (Test-Path $p) { Remove-Item $p -Recurse -Force } }

foreach ($lnk in (Join-Path ([Environment]::GetFolderPath('Desktop')) 'SOLIDWORKS + Redbacks Design Lib.lnk'),
                 (Join-Path ([Environment]::GetFolderPath('Programs')) 'SOLIDWORKS + Redbacks Design Lib.lnk'),
                 (Join-Path ([Environment]::GetFolderPath('Desktop')) 'SOLIDWORKS + FRC Insert.lnk'),
                 (Join-Path ([Environment]::GetFolderPath('Programs')) 'SOLIDWORKS + FRC Insert.lnk')) {
    if (Test-Path $lnk) { Remove-Item $lnk -Force }
}

if (Test-Path $installDir) {
    try { Remove-Item $installDir -Recurse -Force } catch { Write-Warning "Couldn't delete ${installDir}: $($_.Exception.Message)" }
}
if ($Purge) {
    foreach ($d in @("$env:APPDATA\FrcInsert", "$env:LOCALAPPDATA\FrcInsert")) {
        if (Test-Path $d) { Remove-Item $d -Recurse -Force }
    }
}
Write-Host "Redbacks Design Lib uninstalled."
