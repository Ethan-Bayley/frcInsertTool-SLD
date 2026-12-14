<#
.SYNOPSIS
  Installs Redbacks Design Lib on a lab / shared PC for every account (run as administrator once per PC).

.DESCRIPTION
  - Copies the add-in to "C:\Program Files\Redbacks Design Lib" and registers it machine-wide, so SOLIDWORKS
    loads it for every student who signs in (nothing to do per student, no launcher, no shortcut).
  - Copies the vendor library (with its pictures and pre-converted parts, so inserts are instant) to
    C:\ProgramData\RedbacksDesignLib\vendor-library, shared by everyone. Re-running only copies what changed.
  - Writes C:\ProgramData\RedbacksDesignLib\lab-settings.json: the defaults every student starts with.

  Usually run from a lab package made by scripts\make-lab-package.ps1: double-click "Install on this PC.cmd".

.PARAMETER Library
  Vendor library folder to copy onto the PC. Default: the "vendor-library" folder next to this script, if any.
.PARAMETER LibraryShare
  Use a library on a network share instead of copying it (e.g. \\server\robotics\vendor-library).
  Parts that aren't converted yet are then converted into each student's own cache.
.PARAMETER Program
  Which tab students see first: FRC (default) or FTC.
.PARAMETER Units
  mm (default) or in.
.PARAMETER Feed
  Keep this PC up to date from GitHub: the manifest.json URL scripts\publish-library.ps1 prints. Installs a
  scheduled task (as SYSTEM: a few minutes after start-up, about 3 am and about 12:30) that runs lab-updater.ps1,
  which downloads new and changed parts and new versions of the add-in. Usually set by lab-bootstrap.ps1.
.PARAMETER Version
  The published add-in version being installed (written to app-version.txt for the updater).
.PARAMETER Unattended
  No questions: fail instead of waiting when SOLIDWORKS is open (the updater uses this).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File install-lab.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File install-lab.ps1 -LibraryShare \\fileserver\robotics\vendor-library -Program FTC
#>
param(
    [string]$Library,
    [string]$LibraryShare,
    [ValidateSet('FRC', 'FTC')][string]$Program = 'FRC',
    [ValidateSet('mm', 'in')][string]$Units = 'mm',
    [string]$AppDir,  # folder holding FrcInsert.dll; default: "app" next to this script, else build\Release
    [string]$Feed,
    [string]$Version,
    [string]$Proxy,   # web proxy for the updater, if the school network needs one
    [switch]$Unattended
)
$ErrorActionPreference = 'Stop'

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this as administrator (right-click 'Install on this PC.cmd' > Run as administrator)."
}

$AddinGuid  = '{DBE4B5D0-0B87-49F3-86DB-4A91786179F3}'
$installDir = Join-Path $env:ProgramFiles 'Redbacks Design Lib'
$machineDir = Join-Path $env:ProgramData 'RedbacksDesignLib'
$sharedLib  = Join-Path $machineDir 'vendor-library'
New-Item -ItemType Directory -Force $machineDir | Out-Null
$log = Join-Path $machineDir 'install.log'
function Say([string]$msg) { Write-Host $msg; Add-Content $log ("{0:yyyy-MM-dd HH:mm:ss}  {1}" -f (Get-Date), $msg) }

if (-not $AppDir) {
    $AppDir = @("$PSScriptRoot\app", "$PSScriptRoot\..\build\Release") |
        Where-Object { Test-Path (Join-Path $_ 'FrcInsert.dll') } | Select-Object -First 1
    if (-not $AppDir) { throw "FrcInsert.dll not found next to this script (app\) or in build\Release." }
}
$AppDir = (Resolve-Path $AppDir).Path

while (Get-Process SLDWORKS -ErrorAction SilentlyContinue) {
    if ($Unattended) { throw "SOLIDWORKS is open on this PC" }
    Write-Warning "SOLIDWORKS is open on this PC (maybe in another account). Close it, then press Enter (or Ctrl+C to stop)."
    [void](Read-Host)
}
Get-Process 'RedbacksDesignLib.Launcher' -ErrorAction SilentlyContinue | Stop-Process -Force

# ---- add-in files ---------------------------------------------------------------------------
Say "Installing the add-in to $installDir"
New-Item -ItemType Directory -Force $installDir | Out-Null
foreach ($item in 'FrcInsert.dll', 'FrcInsert.pdb', 'Resources', 'PartLighten.dll', 'PartLighten.pdb') {
    $src = Join-Path $AppDir $item
    if (Test-Path $src) {
        for ($i = 0; ; $i++) {
            try { Copy-Item $src $installDir -Recurse -Force; break }
            catch { if ($i -ge 10) { throw "Couldn't copy $item (is SOLIDWORKS still closing?): $($_.Exception.Message)" }; Start-Sleep 2 }
        }
    }
}
$dll = Join-Path $installDir 'FrcInsert.dll'
foreach ($script in 'lab-updater.ps1', 'uninstall-lab.ps1') {
    if (Test-Path "$PSScriptRoot\$script") { Copy-Item "$PSScriptRoot\$script" $installDir -Force }
}

# ---- machine-wide registration (COM + SOLIDWORKS add-in list, loads at start-up for everyone) ----
$regasm = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe'
$out = & $regasm /codebase /silent $dll 2>&1
if ($LASTEXITCODE -ne 0) { throw "RegAsm failed: $out" }
# (the DLL's own registration writes this too; repeated so it's certain) 1 = on at start-up unless a student turns it off.
# PowerShell's registry provider, not reg.exe: school PCs block reg.exe by policy ("Registry editing has been disabled").
function Set-AddinKey([string]$guid, [string]$title) {
    $k = "HKLM:\SOFTWARE\SolidWorks\AddIns\$guid"
    if (-not (Test-Path $k)) { New-Item $k -Force | Out-Null }
    Set-ItemProperty $k -Name '(default)' -Value 1 -Type DWord
    Set-ItemProperty $k -Name Title -Value $title -Type String
}
Set-AddinKey $AddinGuid 'Redbacks Design Lib'
Say "Registered for all users (SOLIDWORKS > Tools > Add-Ins lists 'Redbacks Design Lib')"

# Part Lighten (separate add-in, in the same folder): registers itself in HKLM AddIns, on at start-up
$lighten = Join-Path $installDir 'PartLighten.dll'
if (Test-Path $lighten) {
    $out = & $regasm /codebase /silent $lighten 2>&1
    if ($LASTEXITCODE -ne 0) { throw "RegAsm failed for Part Lighten: $out" }
    Set-AddinKey '{E8851ACB-CC1E-4EBA-B6FF-0B890451EBBE}' 'Redbacks Part Lighten'
    Say "Registered Redbacks Part Lighten for all users"
    foreach ($p in 'HKCU:\Software\Classes\CLSID\{E8851ACB-CC1E-4EBA-B6FF-0B890451EBBE}', 'HKCU:\Software\Classes\PartLighten.SwAddin') {
        if (Test-Path $p) { Remove-Item $p -Recurse -Force }
    }
}

# an old per-user install for this account would win over the machine one: remove its registration
foreach ($p in "HKCU:\Software\Classes\CLSID\$AddinGuid", 'HKCU:\Software\Classes\CLSID\{CA63C73A-AB22-4D57-8431-596A945707C2}',
               'HKCU:\Software\Classes\FrcInsert.SwAddin', 'HKCU:\Software\Classes\FrcInsert.TaskPane') {
    if (Test-Path $p) { Remove-Item $p -Recurse -Force; Say "removed this account's old per-user registration ($p)" }
}

# ---- library ------------------------------------------------------------------------------------
$catalogSource = $null
if ($LibraryShare) {
    if (-not (Test-Path (Join-Path $LibraryShare 'catalog.json'))) { Write-Warning "No catalog.json in $LibraryShare (yet?)" }
    $catalogSource = $LibraryShare
    Say "Students will use the library on $LibraryShare"
} else {
    if (-not $Library) { $Library = @("$PSScriptRoot\vendor-library") | Where-Object { Test-Path (Join-Path $_ 'catalog.json') } | Select-Object -First 1 }
    if ($Library) {
        Say "Copying the library from $Library to $sharedLib (only what changed)"
        # /MIR keeps it identical to the package; skip the thumbnail tool's own working files; keep timestamps so
        # pre-converted parts stay newer than their STEP files (= instant inserts)
        robocopy $Library $sharedLib /MIR /R:2 /W:2 /NFL /NDL /NP /NJH /XF 'thumbs-*' '*.tmp' /XD 'shard-*' | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Copying the library failed (robocopy code $LASTEXITCODE)" }
    } elseif (Test-Path (Join-Path $sharedLib 'catalog.json')) {
        Say "Keeping the library already on this PC ($sharedLib)"
    } elseif ($Feed) {
        New-Item -ItemType Directory -Force $sharedLib | Out-Null
        Say "The library downloads in the background (several GB the first time; log: $machineDir\updater.log)"
    } else {
        Write-Warning "No library given and none on this PC yet: students will see the built-in builders only. Re-run with -Library <folder> or -LibraryShare <\\server\share>."
    }
    if (Test-Path $sharedLib) {
        # students convert parts that weren't pre-converted into the shared folder, so the next student gets them instantly
        icacls $sharedLib /grant '*S-1-5-32-545:(OI)(CI)M' /T /C /Q | Out-Null   # BUILTIN\Users: modify
        $catalogSource = $sharedLib
    }
}

# ---- defaults for every account -------------------------------------------------------------------
$defaults = [ordered]@{ Program = $Program; Units = $Units }
if ($catalogSource) { $defaults.CatalogSource = $catalogSource }
$defaults | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $machineDir 'lab-settings.json')
Say "Defaults for new students: $($defaults.Keys | ForEach-Object { "$_=$($defaults[$_])" })"

# ---- automatic updates ------------------------------------------------------------------------------
$taskName = 'Redbacks Design Lib updater'
if ($Feed) {
    $updater = Join-Path $installDir 'lab-updater.ps1'
    if (-not (Test-Path $updater)) { throw "lab-updater.ps1 isn't next to this script" }
    $updaterSettings = [ordered]@{ feed = $Feed; program = $Program; units = $Units }
    if ($Proxy) { $updaterSettings.proxy = $Proxy }
    $updaterSettings | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $machineDir 'updater.json')
    if ($Version) { Set-Content -Encoding ASCII (Join-Path $machineDir 'app-version.txt') $Version }
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' `
        -Argument "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$updater`""
    $atStart = New-ScheduledTaskTrigger -AtStartup
    $atStart.Delay = 'PT3M'
    $night = New-ScheduledTaskTrigger -Daily -At '3:00' -RandomDelay (New-TimeSpan -Minutes 60)
    $lunch = New-ScheduledTaskTrigger -Daily -At '12:30' -RandomDelay (New-TimeSpan -Minutes 30)
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    # StartWhenAvailable: a PC that was off at 3 am catches up when it's turned on
    $settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -RunOnlyIfNetworkAvailable -AllowStartIfOnBatteries `
        -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Hours 12) -MultipleInstances IgnoreNew
    Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $atStart, $night, $lunch -Principal $principal -Settings $settings `
        -Description "Keeps Redbacks Design Lib and its parts library up to date from $Feed" -Force | Out-Null
    Say "Automatic updates on: checks $Feed at start-up, about 3 am and about 12:30"
    if (-not $Unattended) {
        $updaterLog = Join-Path $machineDir 'updater.log'
        $seen = if (Test-Path $updaterLog) { @(Get-Content $updaterLog).Count } else { 0 }
        Start-ScheduledTask -TaskName $taskName
        Say "Started the first update now (it runs in the background; progress in $updaterLog)"
        # watch its first minute or so, so whoever is installing sees whether this PC can reach GitHub
        Write-Host "Checking the background download gets going..."
        $verdict = $null
        for ($t = 0; $t -lt 60 -and -not $verdict; $t++) {
            Start-Sleep 2
            if (-not (Test-Path $updaterLog)) { continue }
            $new = @(Get-Content $updaterLog | Select-Object -Skip $seen)
            $seen += $new.Count
            foreach ($line in $new) {
                Write-Host "  $line"
                if ($line -match 'Update failed|Not enough disk') { $verdict = 'failed' }
                elseif ($line -match ': \d+ file\(s\)$|Library (up to date|partly)') { $verdict = 'ok' }
            }
        }
        if ($verdict -eq 'ok') { Say "The download is working; it carries on in the background (and after a restart)." }
        elseif ($verdict -eq 'failed') {
            Write-Warning ("The background download couldn't start (see the line above). If the school network needs a proxy, " +
                "run the install again with -Proxy http://<proxy>:<port>. It also retries by itself at start-up, about 3 am and 12:30.")
        } else { Write-Warning "The background download hasn't reported anything yet: check $updaterLog in a few minutes." }
    }
}

$version = [Reflection.AssemblyName]::GetAssemblyName($dll).Version
Say "Installed Redbacks Design Lib $version for everyone on $env:COMPUTERNAME"
Write-Host ""
Write-Host "Done. Open SOLIDWORKS (any account): the Redbacks Design Lib tab is in the Task Pane on the right."
Write-Host "If it's missing for someone: Tools > Add-Ins > tick 'Redbacks Design Lib' (both boxes)."
