<#
.SYNOPSIS
  Installs Redbacks Design Lib on this PC for every account and keeps it up to date from GitHub.
  Run once per PC in an administrator PowerShell; the command to paste is printed by scripts\publish-library.ps1.

.DESCRIPTION
  Downloads the newest add-in from the published feed and runs its install-lab.ps1 -Feed, which:
    - installs the add-in (and Part Lighten) for every account
    - adds the "Redbacks Design Lib updater" scheduled task, which from then on downloads new and changed parts
      and new versions of the add-in by itself
    - starts the first library download straight away (several GB, in the background)
  publish-library.ps1 fills in the feed address below when it uploads this file.

.PARAMETER Program  Which tab students see first: FRC (default) or FTC.
.PARAMETER Units    mm (default) or in.
.PARAMETER Proxy    A web proxy for the updater, if the school network needs one (e.g. http://proxy:8080).
#>
param(
    [ValidateSet('FRC', 'FTC')][string]$Program = 'FRC',
    [ValidateSet('mm', 'in')][string]$Units = 'mm',
    [string]$Proxy,
    [string]$Feed = '__FEED__'
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

if ($Feed -like '*__FEED*') { throw "This copy of lab-bootstrap.ps1 has no feed address: use the one publish-library.ps1 uploads, or pass -Feed <manifest url>." }

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    if ($PSCommandPath) {
        Write-Host "Asking Windows for administrator rights..."
        $again = "-NoProfile -ExecutionPolicy Bypass -NoExit -File `"$PSCommandPath`" -Program $Program -Units $Units -Feed `"$Feed`""
        if ($Proxy) { $again += " -Proxy `"$Proxy`"" }
        Start-Process powershell.exe -Verb RunAs -ArgumentList $again
        return
    }
    throw "Run this in an administrator PowerShell (right-click PowerShell > Run as administrator)."
}

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem, System.Web.Extensions
$json = New-Object System.Web.Script.Serialization.JavaScriptSerializer
$json.MaxJsonLength = [int]::MaxValue
$web = New-Object Net.WebClient
$web.Encoding = [Text.Encoding]::UTF8
if ($Proxy) { $web.Proxy = New-Object Net.WebProxy($Proxy, $true); $web.Proxy.UseDefaultCredentials = $true }

$versions = @(Get-ChildItem 'HKLM:\SOFTWARE\SolidWorks' -ErrorAction SilentlyContinue |
    ForEach-Object { if ($_.PSChildName -match '^SOLIDWORKS (\d{4})$') { [int]$Matches[1] } })
$newest = ($versions | Measure-Object -Maximum).Maximum
if (-not $versions) { Write-Warning "SOLIDWORKS doesn't seem to be installed on this PC: install it first, or the add-in has nothing to load into." }
elseif ($newest -lt 2025) { Write-Warning "This PC has SOLIDWORKS $newest; the add-in is made for SOLIDWORKS 2025 or newer, so some parts may not open." }

# the updater runs as SYSTEM, which doesn't get this account's proxy settings: hand it the proxy this account uses
if (-not $Proxy) {
    try {
        $via = [Net.WebRequest]::GetSystemWebProxy().GetProxy([Uri]$Feed)
        if ($via -and $via.Host -ne ([Uri]$Feed).Host) { $Proxy = $via.GetLeftPart([UriPartial]::Authority); Write-Host "Updates will go through this PC's web proxy, $Proxy" }
    } catch { }
}

Write-Host "Reading $Feed"
$m = $json.DeserializeObject($web.DownloadString($Feed))
$libraryBytes = [long]0
foreach ($p in $m['packs']) { foreach ($e in $p['files']) { $libraryBytes += [long]$e['s'] } }
$librarySize = "{0:N1} GB" -f ($libraryBytes / 1GB)
$pack = $m['app']['pack']
$stage = Join-Path $env:TEMP "RedbacksDesignLib-install-$PID"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null
try {
    $zip = Join-Path $stage 'app.zip'
    $url = if ($pack['a'] -match '^[a-z]+://') { $pack['a'] } else { $m['base'] + $pack['a'] }
    Write-Host "Downloading the add-in ($($m['app']['version']))"
    $web.DownloadFile($url, $zip)
    $files = Join-Path $stage 'files'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $files)
    foreach ($e in $pack['files']) {
        $path = Join-Path $files ($e['p'].Replace('/', '\'))
        if (-not (Test-Path -LiteralPath $path) -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -ne $e['h']) {
            throw "The download is damaged ($($e['p'])): try again."
        }
    }
    $installArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $files 'install-lab.ps1'),
        '-AppDir', (Join-Path $files 'app'), '-Feed', $Feed, '-Version', $m['app']['version'], '-Program', $Program, '-Units', $Units)
    if ($Proxy) { $installArgs += '-Proxy', $Proxy }
    & powershell.exe @installArgs
    if ($LASTEXITCODE -ne 0) { throw "The install didn't finish (see above)." }
} finally {
    Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host ""
Write-Host "Done. The parts library ($librarySize) is downloading in the background, the first time only; the vendor"
Write-Host "parts appear in the Redbacks Design Lib tab by themselves once it finishes (built-in parts work straight away)."
Write-Host "Progress: $env:ProgramData\RedbacksDesignLib\updater.log"
