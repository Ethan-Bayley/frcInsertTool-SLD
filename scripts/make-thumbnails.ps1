<#
.SYNOPSIS
  Makes colour thumbnails for every part in a vendor library. Several separate, minimised SOLIDWORKS work at once
  (-Workers, default 2), each on its own share of the parts and closed after each batch so memory never builds up.
  Your own SOLIDWORKS session is never touched.

.DESCRIPTION
  Order: every part's main picture first, small files before big assemblies. A watchdog closes a worker whose
  SOLIDWORKS stops making progress for -StallMinutes; that file is marked and skipped. Results are merged into
  catalog.json after every round.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\make-thumbnails.ps1
  powershell -ExecutionPolicy Bypass -File scripts\make-thumbnails.ps1 -Workers 1     # gentler on a busy computer

  Stop it any time (Ctrl+C or close the window); run it again to carry on.
#>
param(
    [string]$Library = (Join-Path $env:USERPROFILE "RedbacksDesignLib\vendor-library"),
    [int]$Workers = 2,
    [int]$Batch = 100,
    [int]$StallMinutes = 6,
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

function Merge {
    $m = & $devtools thumbnails-merge $Library 2>&1 | ForEach-Object { "$_" }
    Write-Log ($m -join ' ')
    return ($m | Select-String '(\d+) thumbnails left' | Select-Object -First 1).Matches.Groups[1].Value
}

Write-Log "thumbnails for $Library : $Workers background SOLIDWORKS at a time, $Batch each"
$left = Merge
$idle = 0
while ($left -ne $null -and [int]$left -gt 0) {
    # start one worker per shard
    $jobs = @()
    for ($k = 0; $k -lt $Workers; $k++) {
        $out = Join-Path $env:TEMP "redbacks-thumbnails-worker$k.log"
        Remove-Item $out -ErrorAction SilentlyContinue
        $proc = Start-Process -FilePath $devtools -WindowStyle Hidden -PassThru -RedirectStandardOutput $out `
            -ArgumentList @('thumbnails', "`"$Library`"", $Batch, '--own-instance', '--shard', "$k/$Workers")
        $jobs += [pscustomobject]@{ K = $k; Proc = $proc; Out = $out; Size = -1; Changed = Get-Date; Stalled = $false }
        Start-Sleep 20      # stagger start-ups so they don't load at once
    }
    # watch them: a worker whose log hasn't grown for StallMinutes is stuck on one file
    while ($jobs | Where-Object { -not $_.Proc.HasExited }) {
        Start-Sleep 15
        foreach ($j in $jobs | Where-Object { -not $_.Proc.HasExited }) {
            $size = if (Test-Path $j.Out) { (Get-Item $j.Out).Length } else { 0 }
            if ($size -ne $j.Size) { $j.Size = $size; $j.Changed = Get-Date }
            elseif (((Get-Date) - $j.Changed).TotalMinutes -ge $StallMinutes) {
                $swPid = (Select-String -Path $j.Out -Pattern '\(process (\d+)\)' | Select-Object -First 1).Matches.Groups[1].Value
                if ($swPid) { Stop-Process -Id ([int]$swPid) -Force -ErrorAction SilentlyContinue }
                Stop-Process -Id $j.Proc.Id -Force -ErrorAction SilentlyContinue
                $j.Stalled = $true
            }
        }
    }
    $made = 0
    foreach ($j in $jobs) {
        $o = if (Test-Path $j.Out) { Get-Content $j.Out } else { @() }
        $o | Add-Content -Path $Log
        $made += ($o | Select-String '^\s+(ok|FAIL) ').Count
        if ($j.Stalled) { Write-Log "worker $($j.K) got stuck on $((($o | Select-String '^\s+\.\.\.\s+(.*)$') | Select-Object -Last 1).Matches.Groups[1].Value); it will be skipped" }
    }
    $left = Merge
    if ($made -eq 0 -and -not ($jobs | Where-Object Stalled)) { $idle++ } else { $idle = 0 }
    if ($idle -ge 3) { Write-Log "three rounds in a row made nothing; stopping (see $Log)"; break }
}
Write-Log "finished: $left thumbnails left"
