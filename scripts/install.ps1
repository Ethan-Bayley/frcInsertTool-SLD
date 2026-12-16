<#
.SYNOPSIS
  Installs the Redbacks Design Lib SOLIDWORKS add-in.

.DESCRIPTION
  Default: per-user install, no admin needed. Copies FrcInsert.dll to
  %LOCALAPPDATA%\Programs\FrcInsert and writes the COM + SOLIDWORKS add-in keys under HKCU.

  -AllUsers: machine-wide install with RegAsm (run PowerShell as administrator).
  -Dev:      register the DLL where it is (e.g. build\Release) instead of copying it,
             so rebuilding picks up changes (close SOLIDWORKS before rebuilding).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\install.ps1
#>
param(
    [string]$DllPath,
    [switch]$AllUsers,
    [switch]$Dev,
    [switch]$NoLauncher   # don't start the add-in automatically with SOLIDWORKS (use the shortcut instead)
)
$ErrorActionPreference = 'Stop'

$AddinGuid = '{DBE4B5D0-0B87-49F3-86DB-4A91786179F3}'
$Classes = @(
    @{ Guid = $AddinGuid;                                ProgId = 'FrcInsert.SwAddin';  Class = 'FrcInsert.SolidWorks.SwAddin' },
    @{ Guid = '{CA63C73A-AB22-4D57-8431-596A945707C2}'; ProgId = 'FrcInsert.TaskPane'; Class = 'FrcInsert.UI.TaskPaneControl' }
)

if (-not $DllPath) {
    $candidates = @("$PSScriptRoot\FrcInsert.dll", "$PSScriptRoot\..\build\Release\FrcInsert.dll")
    $DllPath = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $DllPath) { throw "FrcInsert.dll not found. Build first (scripts\build.ps1) or pass -DllPath." }
}
$DllPath = (Resolve-Path $DllPath).Path

if (Get-Process SLDWORKS -ErrorAction SilentlyContinue) {
    Write-Warning "SOLIDWORKS is running. Close it before installing, or the new version won't load until you restart it."
}

$LauncherName = 'RedbacksDesignLib.Launcher'
# the launcher (from a previous install) keeps its exe locked; stop it so it can be replaced
Get-Process $LauncherName -ErrorAction SilentlyContinue | Stop-Process -Force

function Copy-Retry([string]$from, [string]$to) {
    # SOLIDWORKS can take a few seconds to release the DLL after it closes
    for ($i = 0; ; $i++) {
        try { Copy-Item $from $to -Force -Recurse; return }
        catch { if ($i -ge 10) { throw "Couldn't copy $from (is SOLIDWORKS still open?): $($_.Exception.Message)" }; Start-Sleep 2 }
    }
}

$sourceDir = Split-Path $DllPath
if (-not $Dev) {
    $target = Join-Path $env:LOCALAPPDATA 'Programs\FrcInsert'
    New-Item -ItemType Directory -Force $target | Out-Null
    Copy-Retry $DllPath $target
    $pdb = [IO.Path]::ChangeExtension($DllPath, '.pdb')
    if (Test-Path $pdb) { Copy-Retry $pdb $target }
    # shipped models (e.g. the bearing builder master) live in Resources next to the DLL
    $resources = Join-Path $sourceDir 'Resources'
    if (Test-Path $resources) { Copy-Retry $resources $target }
    $launcherExe = Join-Path $sourceDir "$LauncherName.exe"
    if (Test-Path $launcherExe) { Copy-Retry $launcherExe $target }
    $partsExe = Join-Path $sourceDir 'RedbacksParts.exe'   # the library from the command line
    if (Test-Path $partsExe) { Copy-Retry $partsExe $target }
    $DllPath = Join-Path $target 'FrcInsert.dll'
}

if ($AllUsers) {
    $regasm = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
    & $regasm /codebase $DllPath
    if ($LASTEXITCODE -ne 0) { throw "RegAsm failed (are you running as administrator?)" }
    Write-Host "Installed for all users from $DllPath"
    return
}

$asmName  = [Reflection.AssemblyName]::GetAssemblyName($DllPath)
$codeBase = ([Uri]$DllPath).AbsoluteUri

function Set-Key([string]$path, [hashtable]$values) {
    if (-not (Test-Path $path)) { New-Item -Path $path -Force | Out-Null }
    foreach ($name in $values.Keys) {
        $v = $values[$name]
        $type = if ($v -is [int]) { 'DWord' } else { 'String' }
        if ($name -eq '') { Set-Item -Path $path -Value $v -Force; if ($type -eq 'DWord') { New-ItemProperty -Path $path -Name '(default)' -Value $v -PropertyType DWord -Force | Out-Null } }
        else { New-ItemProperty -Path $path -Name $name -Value $v -PropertyType $type -Force | Out-Null }
    }
}

foreach ($c in $Classes) {
    $clsid = "HKCU:\Software\Classes\CLSID\$($c.Guid)"
    $inproc = @{
        ''             = 'mscoree.dll'
        ThreadingModel = 'Both'
        Class          = $c.Class
        Assembly       = $asmName.FullName
        RuntimeVersion = 'v4.0.30319'
        CodeBase       = $codeBase
    }
    Set-Key $clsid @{ '' = $c.Class }
    Set-Key "$clsid\InprocServer32" $inproc
    $verInproc = $inproc.Clone(); $verInproc.Remove('')
    $verInproc.Remove('ThreadingModel')
    Set-Key "$clsid\InprocServer32\$($asmName.Version)" $verInproc
    Set-Key "$clsid\ProgId" @{ '' = $c.ProgId }
    Set-Key "$clsid\Implemented Categories\{62C8FE65-4EBB-45e7-B440-6E39B2CDBF29}" @{}
    Set-Key "HKCU:\Software\Classes\$($c.ProgId)" @{ '' = $c.Class }
    Set-Key "HKCU:\Software\Classes\$($c.ProgId)\CLSID" @{ '' = $c.Guid }
}

# SOLIDWORKS only lists add-ins registered under HKLM (admin). Without admin, the add-in is
# started by a tiny macro instead, from a shortcut that launches SOLIDWORKS with /m.
foreach ($old in "HKCU:\Software\SolidWorks\AddIns\$AddinGuid", "HKCU:\Software\SolidWorks\AddInsStartup\$AddinGuid") {
    if (Test-Path $old) { Remove-Item $old -Recurse -Force }
}

$macroDir = Split-Path $DllPath
$macro = Join-Path $macroDir 'FrcInsertStart.swb'
@"
' Starts the Redbacks Design Lib task pane (per-user install, no admin needed).
' Run from Tools > Macro > Run, or launch SOLIDWORKS with:  SLDWORKS.exe /m "<this file>"
' It only asks SOLIDWORKS to load the add-in (LoadAddIn), so the add-in isn't created inside VBA:
' creating it inside the macro made SOLIDWORKS crash later, after it unloaded VBA.
Dim swApp As Object
Sub main()
    Set swApp = Application.SldWorks
    swApp.LoadAddIn "$DllPath"
End Sub
"@ | Set-Content -Encoding ASCII $macro

$swExe = Get-ChildItem 'HKLM:\SOFTWARE\SolidWorks' -ErrorAction SilentlyContinue |
    Where-Object { $_.PSChildName -match '^SOLIDWORKS \d{4}$' } | Sort-Object PSChildName -Descending |
    ForEach-Object { (Get-ItemProperty "$($_.PSPath)\Setup" -ErrorAction SilentlyContinue).'SolidWorks Folder' } |
    Where-Object { $_ -and (Test-Path (Join-Path $_ 'SLDWORKS.exe')) } | Select-Object -First 1
$swExe = if ($swExe) { Join-Path $swExe 'SLDWORKS.exe' } else { 'C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe' }

foreach ($old in (Join-Path ([Environment]::GetFolderPath('Desktop')) 'SOLIDWORKS + FRC Insert.lnk'),
                 (Join-Path ([Environment]::GetFolderPath('Programs')) 'SOLIDWORKS + FRC Insert.lnk')) {
    if (Test-Path $old) { Remove-Item $old -Force }   # name used by earlier versions
}
$shell = New-Object -ComObject WScript.Shell
$shortcuts = @(
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'SOLIDWORKS + Redbacks Design Lib.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'SOLIDWORKS + Redbacks Design Lib.lnk')
)
foreach ($lnkPath in $shortcuts) {
    $lnk = $shell.CreateShortcut($lnkPath)
    $lnk.TargetPath = $swExe
    $lnk.Arguments = "/m `"$macro`""
    $lnk.WorkingDirectory = Split-Path $swExe
    $lnk.IconLocation = "$swExe,0"
    $lnk.Description = 'Start SOLIDWORKS with the Redbacks Design Lib task pane'
    $lnk.Save()
}

# Launcher: starts at login and switches the add-in on whenever SOLIDWORKS opens, however it's opened.
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$launcher = Join-Path (Split-Path $DllPath) "$LauncherName.exe"
if ($NoLauncher) {
    if (Get-ItemProperty $runKey -Name 'RedbacksDesignLib' -ErrorAction SilentlyContinue) { Remove-ItemProperty $runKey -Name 'RedbacksDesignLib' }
} elseif (Test-Path $launcher) {
    New-ItemProperty -Path $runKey -Name 'RedbacksDesignLib' -Value "`"$launcher`"" -PropertyType String -Force | Out-Null
    Start-Process $launcher   # start watching now, not just from next login
}

Write-Host "Installed Redbacks Design Lib $($asmName.Version) for $env:USERNAME"
Write-Host "  DLL:   $DllPath"
Write-Host "  Macro: $macro"
if (-not $NoLauncher -and (Test-Path $launcher)) {
    Write-Host "Open SOLIDWORKS however you like (Start menu, taskbar, a part file): Redbacks Design Lib switches on by itself."
    Write-Host "  (a small background helper, $LauncherName, starts at login to do this; no admin needed)"
} else {
    Write-Host "Start SOLIDWORKS with the 'SOLIDWORKS + Redbacks Design Lib' shortcut (Desktop / Start menu)."
}
Write-Host "Already running? Tools > Macro > Run > $macro"
Write-Host "The Redbacks Design Lib tab appears in the Task Pane on the right."
Write-Host "(With admin rights, 'install.ps1 -AllUsers' registers a normal add-in that loads automatically.)"
