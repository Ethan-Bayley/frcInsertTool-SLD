<#
.SYNOPSIS
  Makes colour thumbnails for every part in a vendor library, in batches. Each batch runs in its own separate,
  minimised SOLIDWORKS that is closed afterwards (so memory never builds up), and your own SOLIDWORKS session is
  never touched: keep working while it runs.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\make-thumbnails.ps1
  powershell -ExecutionPolicy Bypass -File scripts\make-thumbnails.ps1 -Batch 40

  Stop it any time (Ctrl+C or close the window); run it again to carry on.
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

function Write-Log($msg) {
    $line = "{0:HH:mm:ss}  {1}" -f (Get-Date), $msg
    Write-Host $line
    Add-Content -Path $Log -Value $line
}

Write-Log "thumbnails for $Library, $Batch per separate SOLIDWORKS"
$idle = 0
while ($true) {
    $out = & $devtools thumbnails $Library $Batch --own-instance 2>&1 | ForEach-Object { "$_" }
    $out | Add-Content -Path $Log
    $todo = ($out | Select-String '^(\d+) thumbnails to make' | Select-Object -First 1).Matches.Groups[1].Value
    $made = ($out | Select-String '^\s+ok ').Count
    $fail = ($out | Select-String '^\s+FAIL').Count
    Write-Log "batch: $made made, $fail failed imports, $todo were left before it$(if ($out -match 'SOLIDWORKS stopped|LOST SOLIDWORKS') { ' (its SOLIDWORKS stopped)' })"
    if ($todo -ne $null -and $todo -ne '' -and [int]$todo -le $made + $fail) { Write-Log "done: every part has a thumbnail"; break }
    if ($made + $fail -eq 0) { $idle++ } else { $idle = 0 }
    if ($idle -ge 3) { Write-Log "three batches in a row made nothing; stopping (see $Log)"; break }
}
