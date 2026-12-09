<#
.SYNOPSIS
  Makes colour thumbnails for every part in a vendor library, in batches. Each batch runs in its own separate,
  minimised SOLIDWORKS that is closed afterwards (so memory never builds up), and your own SOLIDWORKS session is
  never touched: keep working while it runs.

.DESCRIPTION
  A watchdog closes a batch's SOLIDWORKS if it stops making progress for -StallMinutes (a file that makes SOLIDWORKS
  hang); the next batch skips that file and marks it in catalog.json.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\make-thumbnails.ps1

  Stop it any time (Ctrl+C or close the window); run it again to carry on.
#>
param(
    [string]$Library = (Join-Path $env:USERPROFILE "RedbacksDesignLib\vendor-library"),
    [int]$Batch = 60,
    [int]$StallMinutes = 5,
    [string]$Log = (Join-Path $env:TEMP "redbacks-thumbnails.log")
)
$ErrorActionPreference = 'Continue'
$repo = Split-Path $PSScriptRoot -Parent
$devtools = Join-Path $repo "build\devtools\FrcInsert.DevTools.exe"
if (-not (Test-Path $devtools)) { throw "Build first (scripts\build.ps1 and the DevTools project): $devtools is missing." }
$batchLog = Join-Path $env:TEMP "redbacks-thumbnails-batch.log"

function Write-Log($msg) {
    $line = "{0:HH:mm:ss}  {1}" -f (Get-Date), $msg
    Write-Host $line
    Add-Content -Path $Log -Value $line
}

Write-Log "thumbnails for $Library, $Batch per separate SOLIDWORKS"
$idle = 0
while ($true) {
    Remove-Item $batchLog -ErrorAction SilentlyContinue
    $proc = Start-Process -FilePath $devtools -ArgumentList @('thumbnails', "`"$Library`"", $Batch, '--own-instance') `
        -RedirectStandardOutput $batchLog -WindowStyle Hidden -PassThru
    $lastSize = -1; $lastChange = Get-Date; $stalled = $false
    while (-not $proc.HasExited) {
        Start-Sleep 15
        $size = if (Test-Path $batchLog) { (Get-Item $batchLog).Length } else { 0 }
        if ($size -ne $lastSize) { $lastSize = $size; $lastChange = Get-Date }
        elseif (((Get-Date) - $lastChange).TotalMinutes -ge $StallMinutes) {
            # stuck on one file: close this batch's own SOLIDWORKS (its process id is in the batch log) and the tool
            $swPid = (Select-String -Path $batchLog -Pattern '\(process (\d+)\)' | Select-Object -First 1).Matches.Groups[1].Value
            if ($swPid) { Stop-Process -Id ([int]$swPid) -Force -ErrorAction SilentlyContinue }
            Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
            $stalled = $true
            break
        }
    }
    $out = if (Test-Path $batchLog) { Get-Content $batchLog } else { @() }
    $out | Add-Content -Path $Log
    $todo = ($out | Select-String '^(\d+) thumbnails to make' | Select-Object -First 1).Matches.Groups[1].Value
    $made = ($out | Select-String '^\s+ok ').Count
    $fail = ($out | Select-String '^\s+FAIL').Count
    $note = if ($stalled) { " (stuck on $((($out | Select-String '^\s+\.\.\.\s+(.*)$') | Select-Object -Last 1).Matches.Groups[1].Value); skipping it next batch)" }
            elseif ($out -match 'LOST SOLIDWORKS') { " (its SOLIDWORKS stopped)" } else { "" }
    Write-Log "batch: $made made, $fail failed imports, $todo were left before it$note"
    if (-not $stalled -and $todo -ne $null -and $todo -ne '' -and [int]$todo -le $made + $fail) { Write-Log "done: every part has a thumbnail"; break }
    if ($made + $fail -eq 0 -and -not $stalled) { $idle++ } else { $idle = 0 }
    if ($idle -ge 3) { Write-Log "three batches in a row made nothing; stopping (see $Log)"; break }
}
