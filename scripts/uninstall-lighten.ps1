<#
.SYNOPSIS
  Removes the Redbacks Part Lighten add-in for this user (-AllUsers as admin for a RegAsm install).
  Parts already lightened keep their sketches and cuts: they're ordinary SOLIDWORKS features.
#>
param([switch]$AllUsers)
$ErrorActionPreference = 'Stop'
$Guid = '{E8851ACB-CC1E-4EBA-B6FF-0B890451EBBE}'
$dir = Join-Path $env:LOCALAPPDATA 'Programs\PartLighten'
if (Get-Process SLDWORKS -ErrorAction SilentlyContinue) { Write-Warning "Close SOLIDWORKS so the DLL can be deleted." }
if ($AllUsers -and (Test-Path "$dir\PartLighten.dll")) {
    & (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe') /unregister /silent "$dir\PartLighten.dll"
}
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (Get-ItemProperty $runKey -Name 'RedbacksPartLighten' -ErrorAction SilentlyContinue) {
    Remove-ItemProperty $runKey -Name 'RedbacksPartLighten'
    Get-CimInstance Win32_Process -Filter "Name='RedbacksDesignLib.Launcher.exe'" | Where-Object { $_.ExecutablePath -like "$dir*" } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
}
foreach ($p in "HKCU:\Software\Classes\CLSID\$Guid", 'HKCU:\Software\Classes\PartLighten.SwAddin',
               "HKCU:\Software\SolidWorks\AddIns\$Guid", "HKCU:\Software\SolidWorks\AddInsStartup\$Guid") {
    if (Test-Path $p) { Remove-Item $p -Recurse -Force }
}
if (Test-Path $dir) { Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host "Removed Redbacks Part Lighten for $env:USERNAME."
