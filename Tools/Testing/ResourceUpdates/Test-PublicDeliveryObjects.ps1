#requires -Version 7.6
#requires -PSEdition Core
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Export,
    [Parameter(Mandatory)][uri] $Origin,
    [Parameter(Mandatory)][ValidateSet('A', 'B')][string] $Stage,
    [Parameter(Mandatory)][string] $Receipt,
    [switch] $Announcement
)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../Common/Packages.ps1')

# 两端读取同一条已发布路径。公告可变，单独在切换后核对，避免提前缓存不存在的公告。
function Assert-PublicRoot([uri] $Root) {
    if (-not $Root.IsAbsoluteUri -or $Root.Scheme -cne 'https' -or $Root.UserInfo -or $Root.IsLoopback -or
        $Root.HostNameType -ne [UriHostNameType]::Dns -or
        $Root.IdnHost.EndsWith('.localhost', [StringComparison]::OrdinalIgnoreCase) -or $Root.AbsolutePath -cnotmatch '^/(?:[A-Za-z0-9][A-Za-z0-9._-]*/)*$' -or
        $Root.Query -or $Root.Fragment -or -not $Root.AbsolutePath.EndsWith('/')) {
        throw 'Expected a public HTTPS directory without credentials, query or fragment.'
    }
}

function Get-PublicStageEntries([object] $Manifest, [string] $Stage, [switch] $Announcement) {
    if ($Manifest['schemaVersion'] -ne 1 -or $Manifest['purpose'] -cne 'YLResource.PublicDeliveryExport' -or
        $Manifest['stages'] -isnot [array]) {
        throw 'Expected the versioned export manifest from Invoke-PublicContentUpdates.'
    }
    $selected = @($Manifest.stages | Where-Object { $_['id'] -ceq $Stage })
    if ($selected.Count -ne 1) { throw 'Missing or ambiguous publication stage.' }
    $stagePlan = $selected[0]
    $marker = $stagePlan['announcement']
    $immutable = $stagePlan['immutable']
    if ($null -eq $marker -or $immutable -isnot [array] -or $stagePlan['immutableCount'] -ne $immutable.Count -or
        $stagePlan['immutableBytes'] -isnot [long] -or $stagePlan['immutableBytes'] -lt 0 -or
        $stagePlan['digest'] -cnotmatch '^[a-f0-9]{64}$') {
        throw 'Incomplete publication stage.'
    }
    if ($marker['path'] -cne 'announcement.json' -or $marker['localPath'] -cne "Announcement/$Stage/announcement.json" -or
        $marker['kind'] -cne 'Announcement' -or $marker['sha256'] -cnotmatch '^[a-f0-9]{64}$' -or
        $marker['bytes'] -isnot [long] -or $marker['bytes'] -le 0) {
        throw 'Invalid announcement metadata.'
    }
    [long]$total = 0
    $routes = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $immutable) {
        if ($entry['path'] -cnotmatch '^(?:[A-Za-z0-9][A-Za-z0-9._-]*/)*[A-Za-z0-9][A-Za-z0-9._-]*$' -or
            $entry['path'] -ieq 'announcement.json' -or $entry['localPath'] -cne ('Immutable/' + $entry['path']) -or
            $entry['kind'] -cnotin @('Bundle', 'Catalog', 'EncryptedDescription', 'Ciphertext') -or
            $entry['sha256'] -cnotmatch '^[a-f0-9]{64}$' -or $entry['bytes'] -isnot [long] -or $entry['bytes'] -le 0 -or
            -not $routes.Add($entry['path'])) {
            throw 'Invalid public object metadata.'
        }
        $total += $entry.bytes
    }
    if ($total -ne $stagePlan.immutableBytes) { throw 'Incomplete publication stage bytes.' }
    if ($Announcement) { return $marker }
    return $immutable
}

function Get-CacheState($Response) {
    foreach ($name in 'EO-Cache-Status', 'X-Cache', 'CF-Cache-Status') {
        if ($Response.Headers.Contains($name)) {
            $value = $Response.Headers.GetValues($name) -join ','
            if ($value -match '\b(HIT|MISS|BYPASS|EXPIRED|DYNAMIC|REVALIDATED|STALE)\b') {
                return $Matches[1].ToUpperInvariant()
            }
        }
    }
    return 'Unknown'
}

function Read-PublicObject([uri] $Uri, $Entry, [string] $Side, [int] $Attempt) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, $Uri)
    $response = $null
    $row = [ordered]@{
        side = $Side; path = $Entry.path; attempt = $Attempt; status = $null; cache = 'Unknown'
        strongETag = $false; acceptsBytes = $false; bytes = 0L; sha256 = $null; elapsedMs = 0L; passed = $false
    }
    $rows.Add($row)
    try {
        $response = $client.Send($request, [Net.Http.HttpCompletionOption]::ResponseHeadersRead)
        $row.status = [int]$response.StatusCode
        $row.cache = Get-CacheState $response
        $row.strongETag = $null -ne $response.Headers.ETag -and -not $response.Headers.ETag.IsWeak
        $row.acceptsBytes = $response.Headers.AcceptRanges.Contains('bytes')
        $headers = $response.Content.Headers
        if ($row.status -ne 200 -or $headers.ContentEncoding.Count -or $headers.ContentRange -or
            ($null -ne $headers.ContentLength -and $headers.ContentLength -ne $Entry.bytes)) {
            throw 'Unexpected HTTP response.'
        }
        $stream = $response.Content.ReadAsStream()
        $hash = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
        try {
            $buffer = [byte[]]::new(65536)
            $deadline = [Threading.CancellationTokenSource]::new([TimeSpan]::FromMinutes(5))
            try {
                while (($n = $stream.ReadAsync($buffer, 0, $buffer.Length, $deadline.Token).GetAwaiter().GetResult()) -gt 0) {
                    $row.bytes += $n
                    if ($row.bytes -gt $Entry.bytes) { throw 'Unexpected object length.' }
                    $hash.AppendData($buffer, 0, $n)
                }
            }
            finally { $deadline.Dispose() }
            $row.sha256 = [Convert]::ToHexString($hash.GetHashAndReset()).ToLowerInvariant()
        }
        finally {
            $hash.Dispose()
            $stream.Dispose()
        }
        if ($row.bytes -ne $Entry.bytes -or $row.sha256 -ne $Entry.sha256) {
            throw 'Object mismatch.'
        }
        $row.passed = $true
    }
    finally {
        $row.elapsedMs = $watch.ElapsedMilliseconds
        if ($null -ne $response) { $response.Dispose() }
        $request.Dispose()
    }
}

$manifest = Read-YLPackageEvidenceJson ([IO.Path]::GetFullPath($Export))
$entries = @(Get-PublicStageEntries $manifest $Stage -Announcement:$Announcement)
$cdn = [uri]$manifest.publicBase
Assert-PublicRoot $Origin
Assert-PublicRoot $cdn
if ($Origin.AbsolutePath -cne '/' -or $Origin.Authority -eq $cdn.Authority -or $cdn.AbsolutePath -ceq '/') {
    throw 'Provide a distinct origin host root and a versioned public directory.'
}
$rows = [Collections.Generic.List[object]]::new()
$report = [ordered]@{
    startUtc = [DateTime]::UtcNow.ToString('o'); stage = $Stage; announcement = [bool]$Announcement
    origin = $Origin.AbsoluteUri; cdn = $cdn.AbsoluteUri; status = 'Failed'; objects = $rows
}
$output = [IO.File]::Open([IO.Path]::GetFullPath($Receipt), 'CreateNew', 'Write', 'None')
$handler = [Net.Http.HttpClientHandler]::new()
$handler.AllowAutoRedirect = $false
$handler.UseCookies = $false
$client = [Net.Http.HttpClient]::new($handler)
try {
    foreach ($entry in $entries) {
        $url = [uri]::new($cdn, [string]$entry.path)
        Read-PublicObject ([uri]::new($Origin, $url.AbsolutePath.TrimStart('/'))) $entry 'origin' 1
        Read-PublicObject $url $entry 'cdn' 1
        Read-PublicObject $url $entry 'cdn' 2
    }
    $report.status = if ($rows.Count) { 'Passed' } else { 'NoObjects' }
}
catch {
    throw "Public object verification failed ($($_.Exception.GetType().Name)). See the separate receipt."
}
finally {
    $client.Dispose()
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes(($report | ConvertTo-Json -Depth 8))
        $output.Write($bytes, 0, $bytes.Length)
    }
    finally { $output.Dispose() }
}
