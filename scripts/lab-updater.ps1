<#
.SYNOPSIS
  Keeps a lab PC's Redbacks Design Lib up to date from GitHub.

.DESCRIPTION
  Run by the "Redbacks Design Lib updater" scheduled task (as SYSTEM) a few minutes after start-up, at about 3 am
  and at about 12:30; install-lab.ps1 -Feed (or lab-bootstrap.ps1) sets that up.

  1. Reads manifest.json from the feed (made by scripts\publish-library.ps1).
  2. Add-in: when the published version isn't the one installed and SOLIDWORKS isn't open, downloads it and runs
     its install-lab.ps1 (which also installs the newest copy of this script).
  3. Library (C:\ProgramData\RedbacksDesignLib\vendor-library): downloads the zip of each part whose files are
     missing or different, checks every file's SHA-256 and puts it in place. catalog.json comes last, and only when
     everything else arrived, so students never see parts whose files aren't there yet. Files the manifest no longer
     lists are deleted, but only ones this script put there (parts students converted themselves are kept).

  Stopping it at any point (a shutdown) is fine: the next run carries on where it stopped.
  Log: C:\ProgramData\RedbacksDesignLib\updater.log

.PARAMETER Feed        manifest.json URL. Default: the feed in updater.json.
.PARAMETER MachineDir  Default C:\ProgramData\RedbacksDesignLib (tests use another folder).
.PARAMETER NoApp       Only update the library.
#>
param(
    [string]$Feed,
    [string]$MachineDir = (Join-Path $env:ProgramData 'RedbacksDesignLib'),
    [switch]$NoApp
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem, System.Web.Extensions

New-Item -ItemType Directory -Force $MachineDir | Out-Null
$log = Join-Path $MachineDir 'updater.log'
if ((Test-Path $log) -and (Get-Item $log).Length -gt 2MB) { Move-Item $log "$log.old" -Force }
function Say([string]$m) {
    $line = "{0:yyyy-MM-dd HH:mm:ss}  {1}" -f (Get-Date), $m
    Write-Host $line
    Add-Content -LiteralPath $log $line
}

$json = New-Object System.Web.Script.Serialization.JavaScriptSerializer
$json.MaxJsonLength = [int]::MaxValue
$configPath = Join-Path $MachineDir 'updater.json'
$config = @{}
if (Test-Path $configPath) { $config = $json.DeserializeObject([IO.File]::ReadAllText($configPath)) }
if (-not $Feed) { $Feed = $config['feed'] }
if (-not $Feed) { Say "No feed set: install with lab-bootstrap.ps1, or install-lab.ps1 -Feed <manifest url>"; exit 2 }
$library = Join-Path $MachineDir 'vendor-library'
$tmp = Join-Path $MachineDir 'download'

# one run at a time (start-up and a daily run can overlap on a slow first download)
$mutex = New-Object Threading.Mutex($false, 'Global\RedbacksDesignLibUpdater')
try { if (-not $mutex.WaitOne(0)) { Say "Another update is already running"; exit 0 } }
catch [Threading.AbandonedMutexException] { }   # the last run was stopped part-way: carry on

$web = New-Object Net.WebClient
$web.Encoding = [Text.Encoding]::UTF8
if ($config['proxy']) {
    $web.Proxy = New-Object Net.WebProxy($config['proxy'], $true)
    $web.Proxy.UseDefaultCredentials = $true
} elseif ($web.Proxy) { $web.Proxy.Credentials = [Net.CredentialCache]::DefaultNetworkCredentials }

function Save-Url([string]$url, [string]$path) {
    for ($try = 1; ; $try++) {
        try { $web.Headers['User-Agent'] = 'RedbacksDesignLib-updater'; $web.DownloadFile($url, $path); return }
        catch {
            if ($try -ge 4) { throw }
            Say "  download failed ($($_.Exception.Message)); retrying"
            Start-Sleep (20 * $try)
        }
    }
}
function Get-Sha([string]$path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Get-LocalPath([string]$root, [string]$p) { Join-Path $root ($p.Replace('/', '\')) }

# what this script put in the library: "relative path" -> "size|write time|sha256", so a file needn't be hashed again
$statePath = Join-Path $MachineDir 'sync-state.json'
$state = @{}
if (Test-Path $statePath) {
    try { $d = $json.DeserializeObject([IO.File]::ReadAllText($statePath)); foreach ($k in $d.Keys) { $state[$k] = $d[$k] } }
    catch { Say "sync-state.json unreadable; checking every file again" }
}
function Save-State { [IO.File]::WriteAllText($statePath, $json.Serialize($state)) }

# true when the library already has this file exactly as published
function Test-Have($e) {
    $path = Get-LocalPath $library $e['p']
    if (-not (Test-Path -LiteralPath $path)) { return $false }
    $f = Get-Item -LiteralPath $path
    if ($f.Length -ne [long]$e['s']) { return $false }
    $key = "$($f.Length)|$($f.LastWriteTimeUtc.Ticks)"
    $known = $state[$e['p']]
    if ($known -and $known.StartsWith("$key|")) { return $known -eq "$key|$($e['h'])" }
    $h = Get-Sha $path
    $state[$e['p']] = "$key|$h"
    return $h -eq $e['h']
}

$script:failed = 0
# downloads a pack's zip and puts the listed files under $root; returns how many files changed
function Sync-Pack($pack, [string]$root, [bool]$isLibrary) {
    $need = @(foreach ($e in $pack['files']) { if (-not $isLibrary -or -not (Test-Have $e)) { $e } })
    if ($need.Count -eq 0) { return 0 }
    $bytes = [long]0; foreach ($e in $need) { $bytes += [long]$e['s'] }
    $drive = New-Object IO.DriveInfo([IO.Path]::GetPathRoot($root))
    if ($drive.AvailableFreeSpace -lt 2 * $bytes + 2GB) {
        throw ("Not enough disk space for {0} ({1:N1} GB free)" -f $pack['name'], ($drive.AvailableFreeSpace / 1GB))
    }
    New-Item -ItemType Directory -Force $tmp | Out-Null
    $zipPath = Join-Path $tmp ([IO.Path]::GetFileName($pack['a']))
    $url = if ($pack['a'] -match '^[a-z]+://') { $pack['a'] } else { $script:base + $pack['a'] }
    Save-Url $url $zipPath
    $changed = 0
    $zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        foreach ($e in $need) {
            $dest = Get-LocalPath $root $e['p']
            # a short name next to the file (same folder = same permissions, and the move is instant): "<name>.download"
            # pushed the longest library paths over Windows' 260-character limit
            $part = Join-Path (Split-Path $dest) '~rdl.part'
            try {
                $entry = $zip.GetEntry($e['p'])
                if (-not $entry) { throw "not in the zip" }
                New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $part, $true)
                if ((Get-Sha $part) -ne $e['h']) { throw "checksum mismatch" }
                # the published time, so a converted part stays newer than its STEP file (= no re-import)
                [IO.File]::SetLastWriteTimeUtc($part, [DateTime]::Parse($e['t'], $null, [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime())
                Move-Item -LiteralPath $part -Destination $dest -Force
                if ($isLibrary) {
                    $f = Get-Item -LiteralPath $dest
                    $state[$e['p']] = "$($f.Length)|$($f.LastWriteTimeUtc.Ticks)|$($e['h'])"
                }
                $changed++
            } catch {
                # e.g. the file is open in SOLIDWORKS right now: next run
                $script:failed++
                Say "  couldn't update $($e['p']): $($_.Exception.Message)"
                Remove-Item -LiteralPath $part -Force -ErrorAction SilentlyContinue
            }
        }
    } finally {
        $zip.Dispose()
        Remove-Item -LiteralPath $zipPath -Force -ErrorAction SilentlyContinue
    }
    return $changed
}

$exit = 0
try {
    Say "Checking $Feed"
    $m = $json.DeserializeObject($web.DownloadString($Feed))
    if ($m['schema'] -ne 1) { throw "Unknown manifest version $($m['schema']): this PC needs a newer updater (run lab-bootstrap.ps1 again)" }
    $script:base = $m['base']
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }

    # ---- the add-in
    $versionPath = Join-Path $MachineDir 'app-version.txt'
    $have = if (Test-Path $versionPath) { (Get-Content $versionPath -Raw).Trim() } else { '' }
    $want = $m['app']['version']
    if ($NoApp) { }
    elseif ($want -eq $have) { Say "Add-in is up to date ($have)" }
    elseif (Get-Process SLDWORKS -ErrorAction SilentlyContinue) { Say "Add-in $want is ready but SOLIDWORKS is open: installing next time" }
    else {
        Say "Installing add-in $want (was $(if ($have) { $have } else { 'none' }))"
        $stage = Join-Path $MachineDir 'app-staging'
        if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
        New-Item -ItemType Directory $stage | Out-Null
        $before = $script:failed
        [void](Sync-Pack $m['app']['pack'] $stage $false)
        if ($script:failed -gt $before) { throw "The add-in download was incomplete" }
        $installArgs = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $stage 'install-lab.ps1'),
                         '-AppDir', (Join-Path $stage 'app'), '-Feed', $Feed, '-Version', $want, '-Unattended')
        if ($config['program']) { $installArgs += '-Program', $config['program'] }
        if ($config['units']) { $installArgs += '-Units', $config['units'] }
        if ($config['proxy']) { $installArgs += '-Proxy', $config['proxy'] }
        $out = & powershell.exe @installArgs 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) { $script:failed++; Say "Add-in install failed: $out" } else { Say "Add-in $want installed" }
        Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
    }

    # ---- the library
    New-Item -ItemType Directory -Force $library | Out-Null
    $packs = @($m['packs'])
    $catalogAt = -1
    for ($i = 0; $i -lt $packs.Count; $i++) { foreach ($e in $packs[$i]['files']) { if ($e['p'] -eq 'catalog.json') { $catalogAt = $i } } }
    $changed = 0; $n = 0
    for ($i = 0; $i -lt $packs.Count; $i++) {
        if ($i -eq $catalogAt) { continue }
        $pack = $packs[$i]
        $c = Sync-Pack $pack $library $true
        if ($c) { Say "  $($pack['name']): $c file(s)" }
        $changed += $c
        if ((++$n % 50) -eq 0) { Save-State }
    }
    if ($script:failed) { Say "Keeping the old catalog for now: $($script:failed) file(s) didn't update (next run tries again)" }
    else {
        if ($catalogAt -ge 0) { $changed += Sync-Pack $packs[$catalogAt] $library $true }
        # files this script put there that the new manifest doesn't list any more
        $listed = @{}
        foreach ($pack in $packs) { foreach ($e in $pack['files']) { $listed[$e['p']] = 1 } }
        $removed = 0
        foreach ($p in @($state.Keys)) {
            if ($listed.ContainsKey($p)) { continue }
            $path = Get-LocalPath $library $p
            if (Test-Path -LiteralPath $path) {
                $f = Get-Item -LiteralPath $path
                # only if nobody changed it since
                if ($state[$p].StartsWith("$($f.Length)|$($f.LastWriteTimeUtc.Ticks)|")) {
                    try { Remove-Item -LiteralPath $path -Force; $removed++ } catch { Say "  couldn't remove $p ($($_.Exception.Message))"; continue }
                    $dir = Split-Path $path
                    if (-not (Get-ChildItem -LiteralPath $dir -Force -ErrorAction SilentlyContinue)) { Remove-Item -LiteralPath $dir -Force -ErrorAction SilentlyContinue }
                }
            }
            $state.Remove($p)
        }
        if ($removed) { Say "  removed $removed file(s) no longer in the library" }
    }
    Save-State
    Say ("Library {0}: {1} file(s) updated" -f $(if ($script:failed) { 'partly up to date' } else { 'up to date' }), $changed)
    if ($script:failed) { $exit = 1 }
} catch {
    Say "Update failed: $($_.Exception.Message)"
    try { Save-State } catch { }
    $exit = 1
} finally {
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
    $mutex.ReleaseMutex()
}
exit $exit
