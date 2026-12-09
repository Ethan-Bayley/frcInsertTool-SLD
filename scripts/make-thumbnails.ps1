<#
.SYNOPSIS
  Makes colour thumbnails (and pre-converted .sldprt files) for every part in a vendor library, restarting
  SOLIDWORKS between batches so it never runs out of memory.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\make-thumbnails.ps1
  powershell -ExecutionPolicy Bypass -File scripts\make-thumbnails.ps1 -Batch 40

  Stop it any time (Ctrl+C, or close the window); run it again to carry on. Leave SOLIDWORKS alone while it runs:
  it is closed and reopened after every batch.
#>
param(
    [string]$Library = (Join-Path $env:USERPROFILE "RedbacksDesignLib\vendor-library"),
    [int]$Batch = 60,
    [string]$Log = (Join-Path $env:TEMP "redbacks-thumbnails.log")
)
$ErrorActionPreference = 'Continue'
$repo = Split-Path $PSScriptRoot -Parent
$devtools = Join-Path $repo "build\devtools\FrcInsert.DevTools.exe"
if (-not (Test-Path $devtools)) { throw "Build first (scripts\build.ps1 and the DevTools project): $devtools is missing." }
$addinLog = Join-Path $env:LOCALAPPDATA "FrcInsert\frcinsert.log"

function Write-Log($msg) {
    $line = "{0:HH:mm:ss}  {1}" -f (Get-Date), $msg
    Write-Host $line
    Add-Content -Path $Log -Value $line
}

function Restart-SolidWorks {
    for ($i = 0; $i -lt 10 -and (Get-Process SLDWORKS -ErrorAction SilentlyContinue); $i++) {
        Get-Process SLDWORKS -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep 3
    }
    $mark = Get-Date
    $lnk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'SOLIDWORKS + Redbacks Design Lib.lnk'
    if (Test-Path $lnk) {
        $s = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk)
        Start-Process -FilePath $s.TargetPath -ArgumentList $s.Arguments
    } else {
        Start-Process "C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\SLDWORKS.exe"   # the background launcher attaches the add-in
    }
    $deadline = (Get-Date).AddSeconds(240)
    do {
        Start-Sleep 5
        $ok = (Test-Path $addinLog) -and (Get-Content $addinLog -Tail 30 | Where-Object {
            $_ -match 'connected to SolidWorks' -and [datetime]($_.Substring(0, 19)) -ge $mark.AddSeconds(-2) })
    } until ($ok -or (Get-Date) -gt $deadline)
    if (-not $ok) { Write-Log "SOLIDWORKS started but the add-in didn't connect within 4 minutes"; return $false }
    Start-Sleep 5
    return $true
}

Write-Log "thumbnails for $Library, $Batch per SOLIDWORKS session"
$idle = 0
while ($true) {
    if (-not (Restart-SolidWorks)) { $idle++; if ($idle -ge 3) { break } else { continue } }
    $out = & $devtools thumbnails $Library $Batch 2>&1 | ForEach-Object { "$_" }
    $out | Add-Content -Path $Log
    $todo = ($out | Select-String '^(\d+) thumbnails to make' | Select-Object -First 1).Matches.Groups[1].Value
    $made = ($out | Select-String '^\s+ok ').Count
    $fail = ($out | Select-String '^\s+FAIL').Count
    Write-Log "batch: $made made, $fail failed imports, $todo were left before it$(if ($out -match 'SOLIDWORKS stopped|LOST SOLIDWORKS') { ' (SOLIDWORKS stopped; restarting)' })"
    if ($todo -ne $null -and $todo -ne '' -and [int]$todo -le $made + $fail) { Write-Log "done: every part has a thumbnail"; break }
    if ($made + $fail -eq 0) { $idle++ } else { $idle = 0 }
    if ($idle -ge 3) { Write-Log "three batches in a row made nothing; stopping (see $Log)"; break }
}
