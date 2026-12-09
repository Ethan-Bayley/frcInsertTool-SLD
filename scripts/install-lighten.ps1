<#
.SYNOPSIS
  Installs the Redbacks Part Lighten SOLIDWORKS add-in for this user (no admin needed).

.DESCRIPTION
  Copies PartLighten.dll to %LOCALAPPDATA%\Programs\PartLighten and registers it under HKCU. SOLIDWORKS only
  starts add-ins registered for the whole machine by itself, so a small background helper (the Redbacks launcher,
  shared with Redbacks Design Lib) switches it on whenever SOLIDWORKS opens.
  -AllUsers: machine-wide with RegAsm (run as administrator); SOLIDWORKS then loads it by itself for everyone.
  -Dev: register the DLL where it is (build\lighten) instead of copying it.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\install-lighten.ps1
#>
param([string]$DllPath, [switch]$AllUsers, [switch]$Dev)
$ErrorActionPreference = 'Stop'

$Guid = '{E8851ACB-CC1E-4EBA-B6FF-0B890451EBBE}'
$ProgId = 'PartLighten.SwAddin'
$Class = 'PartLighten.SolidWorks.LightenAddin'
$LauncherName = 'RedbacksDesignLib.Launcher'

if (-not $DllPath) {
    $DllPath = @("$PSScriptRoot\PartLighten.dll", "$PSScriptRoot\..\build\lighten\PartLighten.dll") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $DllPath) { throw "PartLighten.dll not found. Build first (scripts\build.ps1) or pass -DllPath." }
}
$DllPath = (Resolve-Path $DllPath).Path
if (Get-Process SLDWORKS -ErrorAction SilentlyContinue) {
    Write-Warning "SOLIDWORKS is running: the new version loads next time SOLIDWORKS starts (or Tools > Add-Ins)."
}

if (-not $Dev) {
    $target = Join-Path $env:LOCALAPPDATA 'Programs\PartLighten'
    New-Item -ItemType Directory -Force $target | Out-Null
    foreach ($f in $DllPath, [IO.Path]::ChangeExtension($DllPath, '.pdb')) {
        if (-not (Test-Path $f)) { continue }
        for ($i = 0; ; $i++) {
            try { Copy-Item $f $target -Force; break }
            catch { if ($i -ge 10) { throw "Couldn't copy $f (is SOLIDWORKS still using it? close SOLIDWORKS and try again)" }; Start-Sleep 2 }
        }
    }
    $DllPath = Join-Path $target 'PartLighten.dll'
}

if ($AllUsers) {
    & (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe') /codebase /silent $DllPath
    if ($LASTEXITCODE -ne 0) { throw "RegAsm failed (run PowerShell as administrator)" }
    Write-Host "Installed Redbacks Part Lighten for all users from $DllPath"
    return
}

$asm = [Reflection.AssemblyName]::GetAssemblyName($DllPath)
$clsid = "HKCU:\Software\Classes\CLSID\$Guid"
function Set-Default([string]$path, [string]$value) { if (-not (Test-Path $path)) { New-Item $path -Force | Out-Null }; Set-Item $path -Value $value }
Set-Default $clsid $Class
Set-Default "$clsid\InprocServer32" 'mscoree.dll'
foreach ($k in "$clsid\InprocServer32", "$clsid\InprocServer32\$($asm.Version)") {
    if (-not (Test-Path $k)) { New-Item $k -Force | Out-Null }
    $vals = @{ Class = $Class; Assembly = $asm.FullName; RuntimeVersion = 'v4.0.30319'; CodeBase = 'file:///' + $DllPath.Replace('\', '/') }
    if ($k -eq "$clsid\InprocServer32") { $vals.ThreadingModel = 'Both' }
    foreach ($n in $vals.Keys) { New-ItemProperty $k -Name $n -Value $vals[$n] -PropertyType String -Force | Out-Null }
}
Set-Default "$clsid\ProgId" $ProgId
if (-not (Test-Path "$clsid\Implemented Categories\{62C8FE65-4EBB-45e7-B440-6E39B2CDBF29}")) { New-Item "$clsid\Implemented Categories\{62C8FE65-4EBB-45e7-B440-6E39B2CDBF29}" -Force | Out-Null }
Set-Default "HKCU:\Software\Classes\$ProgId" $Class
Set-Default "HKCU:\Software\Classes\$ProgId\CLSID" $Guid

# the shared launcher switches it on whenever SOLIDWORKS opens: Design Lib's if installed, else our own copy
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$designLibLauncher = Join-Path $env:LOCALAPPDATA "Programs\FrcInsert\$LauncherName.exe"
if (Test-Path $designLibLauncher) {
    Get-Process $LauncherName -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Process $designLibLauncher
    Write-Host "Redbacks Design Lib's launcher will switch Part Lighten on too."
} else {
    $src = @("$PSScriptRoot\$LauncherName.exe", "$PSScriptRoot\..\build\Release\$LauncherName.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($src) {
        $dir = Join-Path $env:LOCALAPPDATA 'Programs\PartLighten'
        New-Item -ItemType Directory -Force $dir | Out-Null
        Get-Process $LauncherName -ErrorAction SilentlyContinue | Stop-Process -Force
        Copy-Item $src $dir -Force
        $launcher = Join-Path $dir "$LauncherName.exe"
        New-ItemProperty -Path $runKey -Name 'RedbacksPartLighten' -Value "`"$launcher`"" -PropertyType String -Force | Out-Null
        Start-Process $launcher
    } else { Write-Warning "Launcher not found: start Part Lighten from Tools > Add-Ins each time, or install Redbacks Design Lib." }
}

Write-Host "Installed Redbacks Part Lighten $($asm.Version) for $env:USERNAME ($DllPath)"
Write-Host "Open a part: the 'Part Lighten' tab is on the ribbon (also Tools > Part Lighten)."
