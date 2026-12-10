<#
.SYNOPSIS
  Makes colour thumbnails for every part in a vendor library. Several separate, minimised SOLIDWORKS work at once
  (-Workers, default 1), each on its own share of the parts. Each fresh SOLIDWORKS first imports one small known-good
  part; if that hangs it is closed and another started, so real parts are never blamed for a bad start-up.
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
    [int]$Workers = 1,
    [int]$Batch = 5000,   # a SOLIDWORKS that's running smoothly keeps going; restarts are where it stalls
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

function Merge($shard) {
    $margs = @('thumbnails-merge', $Library); if ($shard -ne $null) { $margs += "$shard" }
    $m = & $devtools @margs 2>&1 | ForEach-Object { "$_" }
    Write-Log ($m -join ' ')
    return ($m | Select-String '(\d+) thumbnails left' | Select-Object -First 1).Matches.Groups[1].Value
}

function Start-Worker($k) {
    $out = Join-Path $env:TEMP "redbacks-thumbnails-worker$k.log"
    Remove-Item $out -ErrorAction SilentlyContinue
    $proc = Start-Process -FilePath $devtools -WindowStyle Hidden -PassThru -RedirectStandardOutput $out `
        -ArgumentList @('thumbnails', "`"$Library`"", $Batch, '--own-instance', '--shard', "$k/$Workers")
    return [pscustomobject]@{ K = $k; Proc = $proc; Out = $out; Size = -1; Changed = Get-Date; Stalled = $false }
}

Write-Log "thumbnails for $Library : $Workers background SOLIDWORKS at a time, $Batch each"
$left = Merge $null
# keep every worker slot busy: as soon as one finishes its batch, merge just its results and start it again
$slots = @{}
for ($k = 0; $k -lt $Workers; $k++) { $slots[$k] = Start-Worker $k; Start-Sleep 20 }   # stagger start-ups
$idle = @{}
$lastLive = Get-Date
while ($slots.Count -gt 0) {
    Start-Sleep 15
    # every 15 minutes, add the pictures made so far to the library (the task pane shows them after its next refresh)
    if (((Get-Date) - $lastLive).TotalMinutes -ge 15) {
        $lastLive = Get-Date
        Write-Log ((& $devtools thumbnails-merge $Library --live 2>&1 | ForEach-Object { "$_" }) -join ' ')
    }
    foreach ($k in @($slots.Keys)) {
        $j = $slots[$k]
        if (-not $j.Proc.HasExited) {
            # a worker whose log hasn't grown for StallMinutes is stuck on one file
            $size = if (Test-Path $j.Out) { (Get-Item $j.Out).Length } else { 0 }
            if ($size -ne $j.Size) { $j.Size = $size; $j.Changed = Get-Date; continue }
            if (((Get-Date) - $j.Changed).TotalMinutes -lt $StallMinutes) { continue }
            $swPid = (Select-String -Path $j.Out -Pattern '\(process (\d+)\)' | Select-Object -First 1).Matches.Groups[1].Value
            if ($swPid) { Stop-Process -Id ([int]$swPid) -Force -ErrorAction SilentlyContinue }
            Stop-Process -Id $j.Proc.Id -Force -ErrorAction SilentlyContinue
            $j.Stalled = $true
            Start-Sleep 3
        }
        $o = if (Test-Path $j.Out) { Get-Content $j.Out } else { @() }
        $o | Add-Content -Path $Log
        $made = ($o | Select-String '^\s+(ok|FAIL) ').Count
        if ($j.Stalled) { Write-Log "worker $k got stuck on $((($o | Select-String '^\s+\.\.\.\s+(.*)$') | Select-Object -Last 1).Matches.Groups[1].Value); it will be skipped" }
        $left = Merge $k
        $warmupHung = [bool]($o | Select-String 'WARM-UP HUNG|warm-up failed')
        if ($warmupHung) { Write-Log "worker $k : fresh SOLIDWORKS hung on its warm-up import; starting another" }
        $idle[$k] = if ($made -eq 0 -and -not $j.Stalled -and -not $warmupHung) { 1 + [int]$idle[$k] } else { 0 }
        if (($left -ne $null -and [int]$left -le 0) -or $idle[$k] -ge 3) { $slots.Remove($k); continue }
        $slots[$k] = Start-Worker $k
    }
}
Write-Log "finished: $left thumbnails left"
