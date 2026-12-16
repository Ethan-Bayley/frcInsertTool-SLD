<#
.SYNOPSIS
  Builds the add-in and runs the Core tests. Needs Visual Studio or the VS Build Tools
  (with MSBuild) and SOLIDWORKS installed (for the interop DLLs).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\build.ps1
  powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Package   # also makes dist\FrcInsert-<ver>.zip
#>
param(
    [string]$Configuration = 'Release',
    [string]$SolidWorksDir,
    [switch]$SkipTests,
    [switch]$Package
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\.."

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$msbuild = $null
if (Test-Path $vswhere) {
    $msbuild = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
}
if (-not $msbuild) { throw "MSBuild not found. Install Visual Studio 2022+ or the VS Build Tools." }

$props = @("-p:Configuration=$Configuration", '-nologo', '-v:minimal')
if ($SolidWorksDir) { $props += "-p:SolidWorksDir=$SolidWorksDir" }

& $msbuild "$root\src\FrcInsert.AddIn\FrcInsert.AddIn.csproj" @props
if ($LASTEXITCODE -ne 0) { throw "Add-in build failed." }
& $msbuild "$root\src\FrcInsert.Launcher\FrcInsert.Launcher.csproj" @props
if ($LASTEXITCODE -ne 0) { throw "Launcher build failed." }
& $msbuild "$root\src\FrcInsert.Cli\FrcInsert.Cli.csproj" @props
if ($LASTEXITCODE -ne 0) { throw "Command-line tool build failed." }
& $msbuild "$root\src\PartLighten.AddIn\PartLighten.AddIn.csproj" @props
if ($LASTEXITCODE -ne 0) { throw "Part Lighten build failed." }

if (-not $SkipTests) {
    & $msbuild "$root\src\FrcInsert.Tests\FrcInsert.Tests.csproj" @props
    if ($LASTEXITCODE -ne 0) { throw "Test build failed." }
    & "$root\build\tests\FrcInsert.Tests.exe"
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
    & $msbuild "$root\src\PartLighten.Tests\PartLighten.Tests.csproj" @props
    if ($LASTEXITCODE -ne 0) { throw "Part Lighten test build failed." }
    & "$root\build\lighten-tests\PartLighten.Tests.exe"
    if ($LASTEXITCODE -ne 0) { throw "Part Lighten tests failed." }
}

$dll = "$root\build\$Configuration\FrcInsert.dll"
Write-Host "`nBuilt $dll"

if ($Package) {
    $ver = [Reflection.AssemblyName]::GetAssemblyName($dll).Version.ToString(3)
    $stage = Join-Path $root "dist\RedbacksDesignLib-$ver"
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    New-Item -ItemType Directory -Force $stage | Out-Null
    Copy-Item $dll, "$root\build\$Configuration\RedbacksDesignLib.Launcher.exe", "$root\build\$Configuration\RedbacksParts.exe", "$root\scripts\install.ps1", "$root\scripts\uninstall.ps1" $stage
    Copy-Item "$root\build\$Configuration\Resources" $stage -Recurse   # shipped bearing master
    @"
Redbacks Design Lib $ver for SOLIDWORKS
==============================
1. Close SOLIDWORKS.
2. Right-click install.ps1 > Run with PowerShell
   (or: powershell -ExecutionPolicy Bypass -File install.ps1)
3. Start SOLIDWORKS. The Redbacks Design Lib tab is in the Task Pane on the right.

No admin rights needed. Remove with uninstall.ps1.
"@ | Set-Content -Encoding UTF8 "$stage\README.txt"
    $zip = "$stage.zip"
    if (Test-Path $zip) { Remove-Item $zip }
    Compress-Archive -Path "$stage\*" -DestinationPath $zip
    Write-Host "Packaged $zip"
}
