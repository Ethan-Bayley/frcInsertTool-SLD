<#
.SYNOPSIS
  Makes a folder you can put on a USB stick or network share to install Redbacks Design Lib on lab PCs.

.DESCRIPTION
  Builds the add-in and creates dist\RedbacksDesignLib-Lab\ with:
    Install on this PC.cmd     double-click (asks for admin): installs for every account on the PC
    Uninstall from this PC.cmd
    app\                       the add-in
    vendor-library\            the parts library with pictures and pre-converted parts (unless -NoLibrary)
    install-lab.ps1, uninstall-lab.ps1, README-LAB.txt
  Re-running updates the folder in place (only changed library files are copied).

.PARAMETER Library   Library to include. Default: your built vendor library (%USERPROFILE%\RedbacksDesignLib\vendor-library).
.PARAMETER NoLibrary Leave the library out (e.g. PCs will use -LibraryShare, or already have it).
.PARAMETER Out       Output folder. Default: dist\RedbacksDesignLib-Lab.
.PARAMETER Zip       Also make a .zip of the folder.
.PARAMETER SkipBuild Package what's already in build\Release.
#>
param(
    [string]$Library = (Join-Path $env:USERPROFILE 'RedbacksDesignLib\vendor-library'),
    [switch]$NoLibrary,
    [string]$Out = (Join-Path $PSScriptRoot '..\dist\RedbacksDesignLib-Lab'),
    [switch]$Zip,
    [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')

if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot 'build.ps1')
    if ($LASTEXITCODE) { throw "Build failed" }
}
$release = Join-Path $root 'build\Release'
if (-not (Test-Path (Join-Path $release 'FrcInsert.dll'))) { throw "No build in $release" }

New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$app = Join-Path $Out 'app'
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
New-Item -ItemType Directory $app | Out-Null
foreach ($item in 'FrcInsert.dll', 'FrcInsert.pdb', 'Resources') {
    $src = Join-Path $release $item
    if (Test-Path $src) { Copy-Item $src $app -Recurse -Force }
}
foreach ($item in 'PartLighten.dll', 'PartLighten.pdb') {
    $src = Join-Path $root "build\lighten\$item"
    if (Test-Path $src) { Copy-Item $src $app -Force } else { Write-Warning "Part Lighten not built ($src): the package won't include it" }
}
Copy-Item (Join-Path $PSScriptRoot 'install-lab.ps1'), (Join-Path $PSScriptRoot 'uninstall-lab.ps1'), (Join-Path $PSScriptRoot 'lab-updater.ps1') $Out -Force

# double-clickable wrappers that ask Windows for admin rights themselves
$cmdTemplate = @'
@echo off
rem {0}
net session >nul 2>&1
if errorlevel 1 (
  powershell -NoProfile -Command "Start-Process -Verb RunAs -FilePath '%~f0'"
  exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0{1}"
echo.
pause
'@
($cmdTemplate -f 'Installs Redbacks Design Lib for every account on this PC (asks for admin).', 'install-lab.ps1') |
    Set-Content -Encoding ASCII (Join-Path $Out 'Install on this PC.cmd')
($cmdTemplate -f 'Removes Redbacks Design Lib from this PC (asks for admin). The library is kept.', 'uninstall-lab.ps1') |
    Set-Content -Encoding ASCII (Join-Path $Out 'Uninstall from this PC.cmd')

@'
Redbacks Design Lib - lab install
=================================

On each lab PC (needs an administrator account, once per PC):
  1. Close SOLIDWORKS.
  2. Double-click "Install on this PC.cmd" and say Yes to the admin prompt.
     (Or copy this whole folder to the PC first if it's on a slow network share.)
  3. Open SOLIDWORKS with any student account: the "Redbacks Design Lib" tab is in the Task Pane
     (right-hand side). Nothing to do per student.

What it does:
  - add-in   -> C:\Program Files\Redbacks Design Lib  (registered for all users)
  - Part Lighten -> same folder (PartLighten.dll): the "Part Lighten" ribbon tab in parts and assemblies
  - library  -> C:\ProgramData\RedbacksDesignLib\vendor-library  (shared, students can add converted parts)
  - defaults -> C:\ProgramData\RedbacksDesignLib\lab-settings.json  (FRC tab, mm)

Updating: make a new package and double-click "Install on this PC.cmd" again; only changed files are copied.

Options (run install-lab.ps1 from an admin PowerShell):
  -LibraryShare \\server\share\vendor-library   use one library on the network instead of a copy per PC
  -Program FTC                                  students start on the FTC tab
  -Units in                                     number boxes show inches

Remote / many PCs at once (admin PowerShell, PCs on the domain, package on a share):
  $pcs = 'LAB-PC01','LAB-PC02'
  Invoke-Command -ComputerName $pcs -ScriptBlock {
      robocopy '\\server\share\RedbacksDesignLib-Lab' C:\Temp\RedbacksDesignLib-Lab /MIR /NFL /NDL /NJH /NP
      powershell -NoProfile -ExecutionPolicy Bypass -File C:\Temp\RedbacksDesignLib-Lab\install-lab.ps1
  }

If the tab is missing for someone: SOLIDWORKS > Tools > Add-Ins > tick "Redbacks Design Lib" (both boxes).
Log: C:\ProgramData\RedbacksDesignLib\install.log    Uninstall: "Uninstall from this PC.cmd"
'@ | Set-Content -Encoding UTF8 (Join-Path $Out 'README-LAB.txt')

if (-not $NoLibrary) {
    if (-not (Test-Path (Join-Path $Library 'catalog.json'))) { throw "No library at $Library (pass -Library or -NoLibrary)" }
    Write-Host "Copying the library (first time takes a while; later only changes)..."
    robocopy $Library (Join-Path $Out 'vendor-library') /MIR /R:2 /W:2 /NFL /NDL /NP /NJH /XF 'thumbs-*' '*.tmp' /XD 'shard-*' | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Copying the library failed (robocopy code $LASTEXITCODE)" }
}

$size = (Get-ChildItem $Out -Recurse -File | Measure-Object Length -Sum).Sum / 1GB
Write-Host ("Lab package ready: {0} ({1:N1} GB)" -f $Out, $size)
if ($Zip) {
    $zipPath = "$Out.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath }
    Compress-Archive -Path "$Out\*" -DestinationPath $zipPath -CompressionLevel Fastest
    Write-Host "Zip: $zipPath"
}
