<#
.SYNOPSIS
  Publishes the parts library and the add-in to GitHub, where every lab PC's updater picks them up overnight.

.DESCRIPTION
  What lab PCs get (C:\ProgramData\RedbacksDesignLib\vendor-library on each PC):
    - catalog.json and the thumbnails
    - each part's converted SOLIDWORKS files (converted\sw33\...), not the STEP files they were made from
    - the STEP file only for a variant that hasn't been converted yet (the add-in converts it on first insert)
  plus the add-in itself (FrcInsert.dll, Part Lighten, the lab install and updater scripts).

  Files go up as zips, one per part (split at 1.5 GB), named by their contents, as assets of a few releases
  ("files-0".."files-3") of a PUBLIC GitHub repo. Only zips that aren't there yet are uploaded, so after the first
  run a new or fixed part is one small upload. Then manifest.json (the list of every file, its size and SHA-256)
  and lab-bootstrap.ps1 are replaced in the "lab-latest" release: the moment manifest.json is replaced, PCs see
  the new version on their next check (at start-up, about 3 am and about 12:30).

  GitHub login: $env:GITHUB_TOKEN if set, else the one git already uses for github.com (git credential fill).

.PARAMETER Repo       owner/name of the public repo for the downloads (the code repo can stay private).
.PARAMETER CreateRepo Create that repo (public) if it doesn't exist.
.PARAMETER Library    Library to publish. Default: %USERPROFILE%\RedbacksDesignLib\vendor-library.
.PARAMETER DryRun     Work out what would be uploaded, upload nothing.
.PARAMETER LocalFeed  Test: "publish" into this folder instead of GitHub (the updater can read file:// feeds).
.PARAMETER Prune      Delete uploaded zips the new manifest no longer uses.
.PARAMETER SkipBuild  Publish the add-in already in build\Release and build\lighten.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\publish-library.ps1 -Repo Ethan-Bayley/redbacks-design-lib-files
#>
param(
    [string]$Repo,
    [switch]$CreateRepo,
    [string]$Library = (Join-Path $env:USERPROFILE 'RedbacksDesignLib\vendor-library'),
    [switch]$DryRun,
    [string]$LocalFeed,
    [switch]$Prune,
    [switch]$SkipBuild,
    [int]$SwVersion = 33   # converted\sw33 = SOLIDWORKS 2025
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.Net.Http, System.IO.Compression, System.IO.Compression.FileSystem, System.Web.Extensions
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $Repo -and -not $LocalFeed) { throw "Give -Repo owner/name (the public repo for the downloads), or -LocalFeed <folder> to test." }
$Library = (Get-Item -LiteralPath $Library).FullName.TrimEnd('\')   # long form: relative paths are cut from it
$json = New-Object System.Web.Script.Serialization.JavaScriptSerializer
$json.MaxJsonLength = [int]::MaxValue
$PackLimit = 1.5GB
$Buckets = 4

# ---------------------------------------------------------------- the add-in
if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot 'build.ps1')
    if ($LASTEXITCODE) { throw "Build failed" }
}
$release = Join-Path $root 'build\Release'
if (-not (Test-Path "$release\FrcInsert.dll")) { throw "No build in $release" }
# the add-in's own catalog reader and converted-file lookup, so what's published is exactly what it will look for
Add-Type -Path "$release\FrcInsert.dll"

$work = (New-Item -ItemType Directory -Force (Join-Path $env:TEMP "rdl-publish-$PID")).FullName   # not C:\Users\ABCDEF~1
$appDir = Join-Path $work 'app'
New-Item -ItemType Directory -Force "$appDir\app" | Out-Null
foreach ($item in 'FrcInsert.dll', 'FrcInsert.pdb', 'Resources') { Copy-Item "$release\$item" "$appDir\app" -Recurse -Force -ErrorAction SilentlyContinue }
foreach ($item in 'PartLighten.dll', 'PartLighten.pdb') {
    $src = Join-Path $root "build\lighten\$item"
    if (Test-Path $src) { Copy-Item $src "$appDir\app" -Force } else { Write-Warning "Part Lighten not built ($src): lab PCs won't get it" }
}
foreach ($s in 'install-lab.ps1', 'uninstall-lab.ps1', 'lab-updater.ps1') { Copy-Item (Join-Path $PSScriptRoot $s) $appDir -Force }

# ---------------------------------------------------------------- hashing (cached: 24 GB takes a while)
$cacheFile = Join-Path $env:LOCALAPPDATA 'FrcInsert\publish-hashes.json'
$hashCache = @{}
if (Test-Path $cacheFile) {
    $d = $json.DeserializeObject([IO.File]::ReadAllText($cacheFile))
    foreach ($k in $d.Keys) { $hashCache[$k] = $d[$k] }
}
function Get-Sha([IO.FileInfo]$f) {
    $key = "$($f.Length)|$($f.LastWriteTimeUtc.Ticks)"
    $hit = $hashCache[$f.FullName]
    if ($hit -and $hit.StartsWith("$key|")) { return $hit.Substring($key.Length + 1) }
    $h = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $hashCache[$f.FullName] = "$key|$h"
    return $h
}
function Get-TextSha([string]$s) {
    $sha = [Security.Cryptography.SHA256]::Create()
    -join ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($s)) | ForEach-Object { $_.ToString('x2') })
}
function New-Entry([string]$baseDir, [string]$full) {
    $f = Get-Item -LiteralPath $full
    if (-not $f.FullName.StartsWith($baseDir + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "$($f.FullName) isn't in $baseDir" }
    $full = $f.FullName
    [ordered]@{
        p = $full.Substring($baseDir.Length).TrimStart('\').Replace('\', '/')
        s = $f.Length
        h = Get-Sha $f
        t = $f.LastWriteTimeUtc.ToString('o')
    }
}
function Get-SafeName([string]$s) { ($s -replace '[^A-Za-z0-9._-]+', '-').Trim('-') }
function Get-Sum($items, [string]$prop) { $t = [long]0; foreach ($i in $items) { $t += $i.$prop }; $t }
# plain dictionaries and lists, so the JSON writer never sees PowerShell's wrappers
function ConvertTo-Plain($o) {
    if ($null -eq $o) { return $null }
    if ($o -is [psobject]) { $o = $o.psobject.BaseObject }
    if ($o -is [Collections.IDictionary]) {
        $d = New-Object 'System.Collections.Generic.Dictionary[string,object]'
        foreach ($k in $o.Keys) { $v = ConvertTo-Plain $o[$k]; if ($null -ne $v) { $v = $v.psobject.BaseObject }; $d[[string]$k] = $v }
        return ,$d
    }
    if ($o -is [Collections.IEnumerable] -and $o -isnot [string]) {
        $l = New-Object 'System.Collections.Generic.List[object]'
        foreach ($x in $o) { $v = ConvertTo-Plain $x; if ($null -ne $v) { $v = $v.psobject.BaseObject }; $l.Add($v) }
        return ,$l
    }
    return $o
}

# ---------------------------------------------------------------- what each part needs
Write-Host "Reading $Library\catalog.json"
$catalog = [FrcInsert.Core.Catalog]::Parse([IO.File]::ReadAllText("$Library\catalog.json"))
$importable = '.x_t', '.x_b', '.xmt_txt', '.xmt_bin', '.step', '.stp', '.igs', '.iges'
$stats = [ordered]@{ parts = 0; converted = 0; stepOnly = 0; stale = 0; missing = 0 }
$missing = New-Object System.Collections.Generic.List[string]
$groups = New-Object System.Collections.Generic.List[object]   # @{ name; files = list of full paths }
foreach ($part in $catalog.Parts) {
    if ($part.Builtin) { continue }
    $stats.parts++
    $files = New-Object System.Collections.Generic.List[string]
    $add = { param($p) if (-not $files.Contains($p)) { $files.Add($p) } }
    $sources = @()
    if ($part.Mode -eq [FrcInsert.Core.PartMode]::Parametric) { $sources += $part.File }
    $variantFiles = @($part.Variants | ForEach-Object { $_.File } | Where-Object { $_ })
    $convDir = Join-Path $Library "converted\sw$SwVersion\$(Get-SafeName $part.Id)"
    foreach ($rel in $variantFiles) {
        $src = Join-Path $Library ($rel.Replace('/', '\'))
        if ($importable -notcontains [IO.Path]::GetExtension($rel).ToLowerInvariant()) { $sources += $rel; continue }
        $conv = [FrcInsert.Core.Library]::FindConverted($convDir, $part.Id, $src)
        if ($conv) {
            & $add $conv
            $stats.converted++
            # the STEP was updated after it was converted: send both, so the PC converts the new one
            if ((Test-Path -LiteralPath $src) -and (Get-Item -LiteralPath $src).LastWriteTimeUtc -gt (Get-Item -LiteralPath $conv).LastWriteTimeUtc) {
                & $add $src; $stats.stale++
            }
        } elseif (Test-Path -LiteralPath $src) { & $add $src; $stats.stepOnly++ }
        else { $stats.missing++; $missing.Add("$($part.Id): $rel") }
    }
    foreach ($rel in $sources) {
        $src = Join-Path $Library ($rel.Replace('/', '\'))
        if (Test-Path -LiteralPath $src) { & $add $src } else { $stats.missing++; $missing.Add("$($part.Id): $rel") }
    }
    if ($files.Count) { $groups.Add(@{ name = "part $($part.Id)"; files = $files }) }
}
$thumbs = @(Get-ChildItem "$Library\thumbs" -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -ne '.tmp' } | ForEach-Object FullName)
if ($thumbs.Count) { $groups.Add(@{ name = 'thumbnails'; files = $thumbs }) }
# catalog.json last: a PC only switches to the new catalog once everything it lists is in place
$rootFiles = @(Get-ChildItem $Library -File -Filter *.json | Where-Object { $_.Name -ne 'catalog.json' } | ForEach-Object FullName) + "$Library\catalog.json"
$groups.Add(@{ name = 'catalog'; files = $rootFiles })

Write-Host ("{0} parts: {1} converted variants, {2} STEP only (not converted yet), {3} with a newer STEP, {4} missing files" -f `
    $stats.parts, $stats.converted, $stats.stepOnly, $stats.stale, $stats.missing)
if ($missing.Count) {
    $missing | Select-Object -First 10 | ForEach-Object { Write-Warning "missing: $_" }
    if ($missing.Count -gt 10) { Write-Warning "...and $($missing.Count - 10) more" }
}

# ---------------------------------------------------------------- packs (one zip per part, split at 1.5 GB)
Write-Host "Hashing files (only new or changed ones take time)..."
function New-Pack([string]$name, [string]$baseDir, $entries) {
    $key = Get-TextSha (($entries | ForEach-Object { "$($_.p)|$($_.h)" }) -join "`n")
    $bucket = "files-$([Convert]::ToInt32($key.Substring(0, 1), 16) % $Buckets)"
    @{ name = $name; base = $baseDir; key = $key; tag = $bucket; asset = "$($key.Substring(0, 40)).zip"; entries = $entries
       size = (Get-Sum $entries 's') }
}
$packs = New-Object System.Collections.Generic.List[object]
$done = 0
foreach ($g in $groups) {
    $entries = @($g.files | Sort-Object | ForEach-Object { New-Entry $Library $_ })
    $done++
    if ($done % 100 -eq 0) { Write-Host "  $done / $($groups.Count)" }
    $chunk = New-Object System.Collections.Generic.List[object]; $sum = 0; $n = 1
    foreach ($e in $entries) {
        if ($chunk.Count -and $sum + $e.s -gt $PackLimit) {
            $packs.Add((New-Pack "$($g.name) ($n)" $Library $chunk.ToArray())); $chunk.Clear(); $sum = 0; $n++
        }
        $chunk.Add($e); $sum += $e.s
    }
    if ($chunk.Count) { $packs.Add((New-Pack $(if ($n -gt 1) { "$($g.name) ($n)" } else { $g.name }) $Library $chunk.ToArray())) }
}
$appEntries = @(Get-ChildItem $appDir -Recurse -File | Sort-Object FullName | ForEach-Object { New-Entry $appDir $_.FullName })
$appPack = New-Pack 'add-in' $appDir $appEntries
$appPack.asset = "app-$($appPack.key.Substring(0, 40)).zip"
$cacheDir = Split-Path $cacheFile
New-Item -ItemType Directory -Force $cacheDir | Out-Null
[IO.File]::WriteAllText($cacheFile, $json.Serialize($hashCache))
$all = [object[]]$packs.ToArray() + @($appPack)

# ---------------------------------------------------------------- where it goes
$token = $null
if ($LocalFeed) {
    New-Item -ItemType Directory -Force $LocalFeed | Out-Null
    $LocalFeed = (Resolve-Path $LocalFeed).Path
    $base = ([Uri]($LocalFeed.TrimEnd('\') + '\')).AbsoluteUri
} else {
    $base = "https://github.com/$Repo/releases/download/"
    $token = $env:GITHUB_TOKEN
    if (-not $token) {
        # Talk to git directly (PowerShell's pipe to a program can mangle the input). Some Git versions
        # refuse 'credential fill' with Git Credential Manager, so ask the manager itself as a fallback.
        foreach ($gitArgs in 'credential fill', 'credential-manager get') {
            $psi = New-Object System.Diagnostics.ProcessStartInfo 'git', $gitArgs
            $psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true
            $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
            $psi.EnvironmentVariables['GIT_TERMINAL_PROMPT'] = '0'
            try { $git = [Diagnostics.Process]::Start($psi) } catch { continue }
            $inBytes = [Text.Encoding]::ASCII.GetBytes("protocol=https`nhost=github.com`n`n")
            $git.StandardInput.BaseStream.Write($inBytes, 0, $inBytes.Length); $git.StandardInput.Close()
            $errTask = $git.StandardError.ReadToEndAsync()
            $cred = $git.StandardOutput.ReadToEnd() -split "`r?`n"
            $git.WaitForExit(); $null = $errTask.Result
            $token = ($cred | Where-Object { $_ -like 'password=*' } | Select-Object -First 1) -replace '^password=', ''
            if ($token) { break }
        }
    }
    if (-not $token) { throw "No GitHub login: set GITHUB_TOKEN, or sign in to GitHub with git once (git push does it)." }
}
$http = New-Object System.Net.Http.HttpClient
$http.Timeout = [TimeSpan]::FromHours(3)
$http.DefaultRequestHeaders.UserAgent.ParseAdd('RedbacksDesignLib-publish')
if ($token) { $http.DefaultRequestHeaders.Authorization = New-Object System.Net.Http.Headers.AuthenticationHeaderValue('token', $token) }
$http.DefaultRequestHeaders.Accept.ParseAdd('application/vnd.github+json')

function Invoke-Api([string]$method, [string]$url, $body) {
    for ($try = 1; ; $try++) {
        $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::new($method), $url)
        if ($null -ne $body) { $req.Content = New-Object System.Net.Http.StringContent($json.Serialize($body), [Text.Encoding]::UTF8, 'application/json') }
        $resp = $http.SendAsync($req).GetAwaiter().GetResult()
        $text = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $code = [int]$resp.StatusCode
        if ($resp.IsSuccessStatusCode) { if ($text) { return $json.DeserializeObject($text) } else { return $null } }
        if ($code -eq 404) { return $null }
        if (($code -eq 429 -or ($code -eq 403 -and $text -match 'rate limit')) -and $try -le 6) {
            $wait = 60 * $try
            if ($resp.Headers.RetryAfter -and $resp.Headers.RetryAfter.Delta) { $wait = [int]$resp.Headers.RetryAfter.Delta.Value.TotalSeconds + 5 }
            Write-Host "  GitHub says slow down ($code); waiting $wait s"; Start-Sleep $wait; continue
        }
        if ($code -ge 500 -and $try -le 4) { Start-Sleep (15 * $try); continue }
        throw "GitHub $method $url failed ($code): $text"
    }
}

$releases = @{}   # tag -> @{ id; assets = @{ name -> id } }
function Get-Release([string]$tag, [bool]$pre) {
    if ($releases[$tag]) { return $releases[$tag] }
    $r = @{ id = $null; assets = @{} }
    if ($LocalFeed) {
        New-Item -ItemType Directory -Force (Join-Path $LocalFeed $tag) | Out-Null
        Get-ChildItem (Join-Path $LocalFeed $tag) -File | ForEach-Object { $r.assets[$_.Name] = $_.FullName }
    } else {
        $rel = Invoke-Api GET "https://api.github.com/repos/$Repo/releases/tags/$tag"
        if (-not $rel -and -not $DryRun) {
            $notes = if ($pre) { 'Parts library files for Redbacks Design Lib lab PCs (made by scripts/publish-library.ps1).' }
                     else { "The lab PCs' updater reads manifest.json from here. Install on a PC: see lab-bootstrap.ps1." }
            $rel = Invoke-Api POST "https://api.github.com/repos/$Repo/releases" @{ tag_name = $tag; name = $tag; body = $notes; prerelease = $pre; make_latest = $(if ($pre) { 'false' } else { 'true' }) }
        }
        if ($rel) {
            $r.id = $rel['id']
            for ($page = 1; ; $page++) {
                $list = Invoke-Api GET "https://api.github.com/repos/$Repo/releases/$($r.id)/assets?per_page=100&page=$page"
                if (-not $list -or $list.Count -eq 0) { break }
                foreach ($a in $list) {
                    # an upload that was cut off leaves a half-made asset: delete it so it gets sent again
                    if ($a['state'] -ne 'uploaded') { Invoke-Api DELETE "https://api.github.com/repos/$Repo/releases/assets/$($a['id'])" $null | Out-Null; continue }
                    $r.assets[$a['name']] = $a['id']
                }
                if ($list.Count -lt 100) { break }
            }
        }
    }
    $releases[$tag] = $r
    return $r
}

function Send-Asset([string]$tag, [string]$file, [string]$name) {
    $r = Get-Release $tag ($tag -ne 'lab-latest')
    if ($LocalFeed) { Copy-Item $file (Join-Path (Join-Path $LocalFeed $tag) $name) -Force; $r.assets[$name] = $name; return }
    if ($r.assets.ContainsKey($name)) { Invoke-Api DELETE "https://api.github.com/repos/$Repo/releases/assets/$($r.assets[$name])" $null | Out-Null }
    for ($try = 1; ; $try++) {
        $fs = [IO.File]::OpenRead($file)
        try {
            $content = New-Object System.Net.Http.StreamContent($fs, 1MB)
            $content.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::new('application/octet-stream')
            $url = "https://uploads.github.com/repos/$Repo/releases/$($r.id)/assets?name=$([Uri]::EscapeDataString($name))"
            $resp = $http.PostAsync($url, $content).GetAwaiter().GetResult()
            $text = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        } catch { $resp = $null; $text = $_.Exception.Message } finally { $fs.Dispose() }
        if ($resp -and $resp.IsSuccessStatusCode) { $r.assets[$name] = ($json.DeserializeObject($text))['id']; return }
        $code = if ($resp) { [int]$resp.StatusCode } else { 0 }
        $limited = $code -eq 429 -or ($code -eq 403 -and $text -match 'rate limit')
        if ($try -ge 6 -or ($code -ge 400 -and $code -lt 500 -and -not $limited)) { throw "Upload of $name failed ($code): $text" }
        $wait = if ($limited) { 120 * $try } else { 20 * $try }
        Write-Host "  upload of $name failed ($code), retrying in $wait s"
        Start-Sleep $wait
    }
}

function New-Zip($pack, [string]$zipPath) {
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    $zip = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
    try {
        foreach ($e in $pack.entries) {
            $full = Join-Path $pack.base ($e.p.Replace('/', '\'))
            # SOLIDWORKS files are already compressed; STEP text, pictures and JSON shrink a lot
            $level = if ($e.p -match '\.(sldprt|sldasm)$') { 'NoCompression' } else { 'Optimal' }
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $full, $e.p, $level)
        }
    } finally { $zip.Dispose() }
}

# ---------------------------------------------------------------- the repo
if (-not $LocalFeed) {
    $info = Invoke-Api GET "https://api.github.com/repos/$Repo" $null
    if (-not $info) {
        if (-not $CreateRepo) { throw "No repo $Repo (or this login can't see it). Create it as a PUBLIC repo on GitHub, or re-run with -CreateRepo." }
        if ($DryRun) { Write-Host "Would create the public repo $Repo" }
        else {
            $owner, $name = $Repo.Split('/')
            $me = (Invoke-Api GET 'https://api.github.com/user' $null)['login']
            $url = if ($owner -eq $me) { 'https://api.github.com/user/repos' } else { "https://api.github.com/orgs/$owner/repos" }
            # auto_init: a release needs a commit to tag
            Invoke-Api POST $url @{ name = $name; private = $false; auto_init = $true; has_issues = $false; has_wiki = $false
                description = 'Downloads for Redbacks Design Lib lab PCs (parts library and add-in), made by scripts/publish-library.ps1' } | Out-Null
            Write-Host "Created the public repo $Repo"
        }
    } elseif ($info['private']) {
        throw "$Repo is private: school PCs can't download from it without a login. Make it public or use another repo."
    }
}

# ---------------------------------------------------------------- upload what's new
$todo = @($all | Where-Object { -not (Get-Release $_.tag $true).assets.ContainsKey($_.asset) })
$todoSize = Get-Sum $todo 'size'
Write-Host ("{0} zips in all ({1:N1} GB); {2} new to upload ({3:N2} GB)" -f $all.Count, ((Get-Sum $all 'size') / 1GB), $todo.Count, ($todoSize / 1GB))
foreach ($b in 0..($Buckets - 1)) {
    $count = @($all | Where-Object { $_.tag -eq "files-$b" }).Count
    if ($count -gt 950) { throw "files-$b would hold $count zips (GitHub allows 1000 per release): raise `$Buckets in this script" }
}
if ($DryRun) {
    $todo | Select-Object -First 15 | ForEach-Object { Write-Host ("  would upload {0}  ({1:N1} MB)" -f $_.name, ($_.size / 1MB)) }
    if ($todo.Count -gt 15) { Write-Host "  ...and $($todo.Count - 15) more" }
    Remove-Item $work -Recurse -Force
    return
}
$i = 0; $sent = 0
$started = Get-Date
foreach ($p in $todo) {
    $i++
    $zipPath = Join-Path $work $p.asset
    New-Zip $p $zipPath
    $mb = (Get-Item $zipPath).Length / 1MB
    Send-Asset $p.tag $zipPath $p.asset
    Remove-Item $zipPath -Force
    $sent += $p.size
    $eta = if ($sent -gt 0) { [TimeSpan]::FromSeconds(((Get-Date) - $started).TotalSeconds / $sent * ($todoSize - $sent)) } else { [TimeSpan]::Zero }
    Write-Host ("  [{0}/{1}] {2} ({3:N1} MB)  about {4:hh\:mm} left" -f $i, $todo.Count, $p.name, $mb, $eta)
}

# ---------------------------------------------------------------- the manifest, then the installer
function Get-PackJson($p) { [ordered]@{ name = $p.name; a = "$($p.tag)/$($p.asset)"; files = $p.entries } }
$manifest = [ordered]@{
    schema    = 1
    generated = (Get-Date).ToUniversalTime().ToString('o')
    base      = $base
    sw        = $SwVersion
    app       = [ordered]@{ version = $appPack.key.Substring(0, 12); pack = (Get-PackJson $appPack) }
    packs     = @($packs | ForEach-Object { Get-PackJson $_ })
}
$manifestPath = Join-Path $work 'manifest.json'
[IO.File]::WriteAllText($manifestPath, $json.Serialize((ConvertTo-Plain $manifest).psobject.BaseObject), (New-Object Text.UTF8Encoding($false)))
$feed = "${base}lab-latest/manifest.json"
$bootstrap = (Get-Content (Join-Path $PSScriptRoot 'lab-bootstrap.ps1') -Raw).Replace('__FEED__', $feed)
$bootstrapPath = Join-Path $work 'lab-bootstrap.ps1'
[IO.File]::WriteAllText($bootstrapPath, $bootstrap, (New-Object Text.UTF8Encoding($true)))
Send-Asset 'lab-latest' $bootstrapPath 'lab-bootstrap.ps1'
Send-Asset 'lab-latest' $manifestPath 'manifest.json'
Write-Host "Published: lab PCs update at their next check. Add-in version $($manifest.app.version)."

if ($Prune) {
    $keep = @{}; foreach ($p in $all) { $keep["$($p.tag)/$($p.asset)"] = 1 }
    $gone = 0
    foreach ($b in 0..($Buckets - 1)) {
        $tag = "files-$b"; $r = Get-Release $tag $true
        foreach ($name in @($r.assets.Keys)) {
            if ($keep["$tag/$name"]) { continue }
            if ($LocalFeed) { Remove-Item (Join-Path (Join-Path $LocalFeed $tag) $name) -Force }
            else { Invoke-Api DELETE "https://api.github.com/repos/$Repo/releases/assets/$($r.assets[$name])" $null | Out-Null }
            $r.assets.Remove($name); $gone++
        }
    }
    Write-Host "Pruned $gone old zips."
}
Remove-Item $work -Recurse -Force

$bootUrl = "${base}lab-latest/lab-bootstrap.ps1"
Write-Host ""
Write-Host "Install on a school PC (admin PowerShell, once per PC):"
Write-Host "  [Net.ServicePointManager]::SecurityProtocol='Tls12'; iwr '$bootUrl' -OutFile `$env:TEMP\rdl.ps1 -UseBasicParsing; powershell -NoProfile -ExecutionPolicy Bypass -File `$env:TEMP\rdl.ps1"
