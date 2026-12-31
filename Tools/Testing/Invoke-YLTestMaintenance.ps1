#requires -Version 7.6
#requires -PSEdition Core

<#
.SYNOPSIS
预览 YL 测试空间占用。独立实拍宿主收尾用 -ProbeCache。
.DESCRIPTION
按原 -WorkspaceRoot 盘点。默认筛选离线缓存，-ProbeCache 单独检查探针 Library。
先核对受保护项和引用，只有获授权后才能用 -Apply 和对应的 -PlanId。
.LINK
Tools/Testing/README.md#空间盘点与缓存回收
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $WorkspaceRoot,
    [string] $BeeReport,
    [switch] $Apply,
    [ValidatePattern('^[0-9a-fA-F]{64}$')][string] $PlanId,
    [switch] $ProbeCache
)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Common/Process.ps1')
. (Join-Path $PSScriptRoot 'Common/Results.ps1')
. (Join-Path $PSScriptRoot 'Common/Check.ps1')
. (Join-Path $PSScriptRoot 'UnityHost.ps1')

. (Join-Path $PSScriptRoot 'Common/CacheReferences.ps1')

function Get-YLMaintenanceHash([string[]] $Values) {
    $bytes = [Text.Encoding]::UTF8.GetBytes(($Values -join [char]10))
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
}

# 只统计直接归属本工作根的区域。历史归档和嵌套工作根独立管理。
function Measure-YLTestArea($Workspace, [string] $Name, $References) {
    $path = Join-Path $Workspace.root $Name
    $null = New-YLTestContainer $Workspace $path Area $Name -ExistingOnly
    $sizes = @{}
    $nested = 0
    $links = 0
    $pending = [Collections.Generic.Stack[IO.DirectoryInfo]]::new()
    $pending.Push([IO.DirectoryInfo]::new($path))
    while ($pending.Count) {
        $dir = $pending.Pop()
        foreach ($item in $dir.EnumerateFileSystemInfos()) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                # 第三方构建目录可能包含头文件别名。只计数，不进入链接。常规运行回执不能被链接替换。
                if ($Name -eq 'Results' -and ($item.FullName.Substring($path.Length + 1) -match '^(Run|Discover)-' -or
                    ($ProbeCache -and $item.FullName.Substring($path.Length + 1) -like 'Probe-*') -or
                    $References.extensions.Contains($item.Extension))) { throw "Linked evidence: $($item.FullName)" }
                $links++
                continue
            }
            if ($item -is [IO.DirectoryInfo]) {
                if ([IO.File]::Exists([IO.Path]::Combine($item.FullName, '.yl-workspace.json'))) { $nested++; continue }
                $pending.Push($item)
                continue
            }
            if ($item.DirectoryName -eq $path -and $item.Name -in '.yl-owner.json','.lease') { continue }
            $key = $item.FullName.Substring($path.Length + 1).Split('\', 2)[0]
            $sizes[$key] += $item.Length
            if ($Name -eq 'Results' -and $References.extensions.Contains($item.Extension)) {
                Read-YLCacheReferences $item $References
            }
        }
    }
    $largest = @($sizes.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 5 |
        ForEach-Object { [ordered]@{ name = $_.Key; bytes = $_.Value } })
    if ($Name -eq 'Cache') { $References.sizes = $sizes }
    $total = 0L
    foreach ($size in $sizes.Values) { $total += $size }
    $area = [ordered]@{ bytes = $total; largest = $largest; skippedWorkspaces = $nested; skippedLinks = $links }
    if ($Name -eq 'Hosts') {
        # 分组只用于盘点。目录名不证明所有权，回收还需要租约和通过的实拍回执。
        $area.probes = @{ count = 0; bytes = 0L }
        $area.otherHosts = @{ count = 0; bytes = 0L }
        foreach ($key in $sizes.Keys) {
            if (![IO.Directory]::Exists([IO.Path]::Combine($path, $key))) { continue }
            $group = if ($key -like 'Probe-*') { $area.probes } else { $area.otherHosts }
            $group.count++
            $group.bytes += $sizes[$key]
        }
    }
    return $area
}

function Get-YLOfflineCacheHashes($Owner, [string[]] $Files) {
    $build = Join-Path $Owner.path 'Build'
    $manifest = Read-YLCheckJson (Join-Path $build 'build.json')
    if ($manifest.sourceIdentity -isnot [string] -or $manifest.sourceIdentity -cnotmatch '^[0-9a-f]{64}$' -or
        $Owner.key -cne ('Offline-' + $manifest.sourceIdentity.Substring(0, 32)) -or $manifest.files -isnot [array]) {
        throw 'Invalid offline build identity.'
    }
    $expected = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $manifest.files) {
        if ($file.name -isnot [string] -or $file.name -cnotmatch '^(?:[a-zA-Z0-9_.-]+\.dll|YLFramework\.Tests\.EditMode\.(exe|runtimeconfig\.json))$' -or
            $file.sha256 -isnot [string] -or !$expected.TryAdd($file.name, $file.sha256)) {
            throw 'Offline output does not match build.json.'
        }
    }
    if (!$expected.ContainsKey('YLFramework.Tests.EditMode.exe') -or !$expected.ContainsKey('nunit.framework.dll') -or
        !($manifest.files.name -cmatch '^YLFramework\..+\.dll$') -or $Files.Count -ne $expected.Count + 3 -or
        [IO.Directory]::GetDirectories($Owner.path).Count -ne 1 -or [IO.Directory]::GetDirectories($build).Count) {
        throw 'Unexpected or incomplete offline cache.'
    }
    return $expected
}

# 仅接受当前宿主实际执行过的 Run。结果固定与构建固定分开处理，早期 KeepArtifacts 也不自动回收。
function Assert-YLBeeReport($Workspace, $Owner, [string] $Report, $References) {
    if ($References.beeUsed) { throw 'Bee path referenced by evidence.' }
    $dir = [IO.Path]::GetDirectoryName($Report)
    $result = Get-YLTestDirectory $Workspace $dir
    $run = Read-YLCheckJson $Report
    $state = Read-YLCheckJson (Join-Path $Owner.path '.yl-inputs.json')
    $request = Read-YLCheckJson (Join-Path $dir 'Discover/request.json')
    if ($Owner.kind -cne 'Host' -or $result.kind -cne 'Result' -or $result.key -cnotmatch '^Run-(Daily|Special)-' -or
        $run.action -cne 'Run' -or $run.status -cne 'Passed' -or $run.summary -ine $Report -or
        $run.workspace -ine $Workspace.root -or $run.ownerId -cne $result.id -or $run.host.id -cne $Owner.id -or
        $run.host.path -ine $Owner.path -or $state.purpose -cne 'YLTesting.HostInputs' -or $state.hostId -cne $Owner.id -or
        $request.hostId -cne $Owner.id -or $request.resultId -cne $result.id -or $request.workspaceId -cne $Workspace.id -or
        $request.action -cne 'Discover' -or $request.inputHash -cne $state.inputHash -or $state.inputHash -cnotmatch '^[a-f0-9]{64}$') {
        throw 'Run, host and discovery identities do not match.'
    }
    if ($Report -inotIn $References.reports) { throw 'The selected report was not in the workspace inventory.' }
    $end = [DateTimeOffset]::ParseExact($run.endUtc, 'o', [Globalization.CultureInfo]::InvariantCulture)
    foreach ($path in $References.reports) {
        $other = [IO.File]::ReadAllText($path) | ConvertFrom-Json -AsHashtable -DateKind String
        if (!$other['host'] -or $other['host']['path'] -ine $Owner.path) { continue }
        $pin = Get-YLTestPath (Join-Path ([IO.Path]::GetDirectoryName($path)) '.pinned')
        if ([IO.Path]::Exists($pin) -and [IO.File]::ReadAllText($pin) -cne 'Explicit KeepReport retention.') {
            throw 'Host has a fixed build or unknown retention.'
        }
        if ($path -ine $Report -and [DateTimeOffset]::ParseExact($other['endUtc'], 'o', [Globalization.CultureInfo]::InvariantCulture) -ge $end) {
            throw 'Newer or ambiguous host result.'
        }
    }
    $selection = Read-YLCheckJson (Join-Path $dir 'selection.json')
    Assert-YLTestSelection $selection $run.inputIdentity
    $modes = @($selection.tests.mode | Sort-Object -Unique)
    $check = [pscustomobject]@{ report = $Report; profile = $run.profile; reason = '' }
    if (!(Test-YLCheckExecution $run $selection $run.inputIdentity $modes $false $check)) { throw $check.reason }
    Assert-YLUnityHostIdle $Owner
    return $end.UtcDateTime
}

function Assert-YLBeeFile([string] $Relative) {
    # 只承认 Unity Bee 的已知根文件和产物目录，保留其它插件或手工放入的文件。
    if ($Relative -cmatch '^(bee_backend\.info|backend\d+\.traceevents|buildprogram\d+\.traceevents|fullprofile\.json|tundra\.(digestcache|log\.json)|TundraBuildState\.state(\.map)?|[a-fA-F0-9]{7}[EP]\w*(-inputdata\.json|\.dag([._]\w+)?))$') { return }
    if ($Relative -cmatch '^CachedNodeOutput\\([a-fA-F0-9]+\\)*[a-fA-F0-9]+_out$') { return }
    if ($Relative -cmatch '^PlayerScriptAssemblies\\[\w.-]+\.(dll|pdb)$') { return }
    if ($Relative -cmatch '^artifacts\\([a-fA-F0-9]{7}[EP]\w*\.dag|mvdfrm|rsp|csharpactions|UnityLinkerInputs|WinPlayerBuildProgram)\\.+\.(obj|cpp|c|dll|pdb|txt|dat|lib|pch|config|def|exp|xml|json|mvfrm|rsp2?|info|traceevents|scancache)$') { return }
    if ($Relative -cmatch '^artifacts\\(il2cpp_conv|unitylinker)_\w+\.traceevents$') { return }
    throw "Unknown Bee file: $Relative"
}

function Get-YLCacheFingerprint($Row) {
    $proof = [Collections.Generic.List[string]]::new()
    $proof.Add($Row.owner.id)
    $files = @(Get-YLTestTreeFiles $Row.path -ForCleanup -ProtectNested | Sort-Object -CaseSensitive)
    if ($Row.kind -eq 'Offline') {
        $expected = Get-YLOfflineCacheHashes $Row.owner $files
    } else {
        if (![IO.File]::Exists((Join-Path $Row.path 'bee_backend.info')) -or ![IO.Directory]::Exists((Join-Path $Row.path 'artifacts'))) {
            throw 'Unknown Bee layout.'
        }
        $proof.Add((Get-FileHash -LiteralPath $BeeReport).Hash)
        $proof.Add((Get-FileHash -LiteralPath (Join-Path $Row.owner.path '.yl-inputs.json')).Hash)
    }
    $folders = @([IO.Directory]::GetDirectories($Row.path, '*', [IO.SearchOption]::AllDirectories) | Sort-Object)
    foreach ($folder in $folders) { $proof.Add((Get-YLTestPath $folder)) }
    $size = 0L
    foreach ($file in $files) {
        $item = [IO.FileInfo]::new($file)
        if ($item.IsReadOnly) { throw 'Read-only cache entry.' }
        if ($Row.kind -eq 'Bee') {
            if ($item.LastWriteTimeUtc -gt $Row.end) { throw 'Bee output newer than report.' }
            Assert-YLBeeFile ([IO.Path]::GetRelativePath($Row.path, $file))
        }
        if ($item.Name -ine '.lease') {
            $probe = [IO.File]::Open($file, 'Open', 'Read', 'None')
            try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($probe)) }
            finally { $probe.Dispose() }
            if ($Row.kind -eq 'Offline' -and $item.Name -notin 'build.json','.yl-owner.json') {
                if ($item.DirectoryName -ine (Join-Path $Row.path 'Build') -or !$expected.ContainsKey($item.Name) -or
                    $expected[$item.Name] -ine $hash) { throw 'Offline output does not match build.json.' }
                $null = $expected.Remove($item.Name)
            }
            $proof.Add($hash)
        }
        $size += $item.Length
        $proof.Add("$file|$($item.Length)|$($item.LastWriteTimeUtc.Ticks)")
    }
    if ($Row.kind -eq 'Offline' -and $expected.Count) { throw 'Missing offline output.' }
    $Row.bytes = $size
    $Row.files = $files
    $Row.folders = $folders
    return Get-YLMaintenanceHash $proof.ToArray()
}

function Open-YLCacheCandidate($Workspace, [string] $Path, [string] $Kind) {
    $row = [ordered]@{ kind = $Kind; path = $Path; bytes = $null; status = 'Protected'; reason = ''; fingerprint = $null }
    try {
        $ownerPath = if ($Kind -eq 'Bee') { [IO.Path]::GetDirectoryName([IO.Path]::GetDirectoryName($Path)) } else { $Path }
        if ($Kind -eq 'Probe') {
            $row.path = Join-Path $Path 'Library'
            $null = Get-YLTestPath $row.path
            if (![IO.Path]::Exists($row.path)) { return }
            if ([IO.Path]::Exists((Join-Path $Path '.yl-workspace.json'))) { throw 'Nested workspace.' }
        }
        $owner = Get-YLTestDirectory $Workspace $ownerPath
        if ([IO.Path]::Exists((Join-Path $ownerPath '.pinned'))) { throw 'Pinned output.' }
        if ($Kind -eq 'Offline' -and ($owner.kind -cne 'Cache' -or $owner.key -cnotmatch '^Offline-[a-f0-9]{32}$')) { throw 'Unknown offline cache.' }
        $row.owner = $owner
        if ($Apply) { $row.lease = Lock-YLTestDirectory $Workspace $ownerPath }
    } catch { $row.reason = $_.Exception.Message }
    return $row
}

function Test-YLCacheCandidate($Workspace, $Row, $References) {
    if ($Row.kind -eq 'Offline') { $Row.bytes = $References.sizes[[IO.Path]::GetFileName($Row.path)] }
    if ($Row.reason) { return }
    try {
        if (!$Apply) { $Row.lease = Lock-YLTestDirectory $Workspace $Row.owner.path }
        Assert-YLCacheHistory $Row.owner $References
        if ($Row.kind -eq 'Probe') {
            if ($References.probes.Contains($Row.owner.key)) { throw 'Probe Library referenced by evidence.' }
            $tree = Get-YLProbeCache -Workspace $Workspace -Owner $Row.owner -Lease $Row.lease
            if ($tree.path -ine $Row.path -or !$tree.fingerprint) { throw 'Unexpected probe cache identity.' }
            $Row.bytes = $tree.bytes
            $Row.fingerprint = $tree.fingerprint
        } else {
            if ($Row.kind -eq 'Offline') {
                if ($References.offline.Contains($Row.owner.key)) { throw 'Referenced by a report or local record.' }
            } else {
                $Row.end = Assert-YLBeeReport $Workspace $Row.owner $BeeReport $References
            }
            $Row.fingerprint = Get-YLCacheFingerprint $Row
        }
        $Row.status = 'Eligible'
    } catch { $Row.reason = $_.Exception.Message }
    finally {
        if (!$Apply -and $Row['lease']) { $Row.lease.Dispose(); $Row.lease = $null }
    }
}

function Remove-YLReviewedCache($Workspace, $Row) {
    if ($Row.kind -eq 'Probe') {
        $removed = Remove-YLProbeCache -Workspace $Workspace -Owner $Row.owner -Lease $Row.lease -Fingerprint $Row.fingerprint
        $Row.bytes = $removed.bytes
        $Row.status = 'Removed'
        return
    }
    $owner = Get-YLTestDirectory $Workspace $Row.owner.path
    if ($Row.kind -eq 'Bee') {
        Assert-YLUnityHostIdle $owner
        if ((Get-YLHostManagedPath $owner 'Library/Bee') -ine $Row.path) { throw 'Invalid Bee directory.' }
    }
    if ($owner.id -cne $Row.owner.id -or [IO.Path]::Exists((Join-Path $owner.path '.pinned')) -or
        $Row.fingerprint -cne (Get-YLCacheFingerprint $Row)) { throw 'Output changed before cleanup.' }
    # 清单外的新文件不能随目录一起删除。所有权标记和租约留到最后。
    foreach ($file in $Row.files) {
        if ([IO.Path]::GetFileName($file) -in '.yl-owner.json','.lease') { continue }
        [IO.File]::Delete($file)
    }
    foreach ($folder in ($Row.folders | Sort-Object Length -Descending)) { [IO.Directory]::Delete((Get-YLTestPath $folder), $false) }
    if ($Row.kind -eq 'Offline') {
        [IO.File]::Delete((Join-Path $owner.path '.yl-owner.json'))
        [IO.File]::Delete((Join-Path $owner.path '.lease'))
    }
    [IO.Directory]::Delete($Row.path, $false)
    $Row.status = 'Removed'
}

if ([bool]$Apply -ne [bool]$PlanId) { throw 'Use -Apply and the reviewed -PlanId together.' }
if ($ProbeCache) {
    if ($PSBoundParameters.ContainsKey('BeeReport')) { throw 'ProbeCache and BeeReport cannot be combined.' }
    . (Join-Path $PSScriptRoot 'Common/ProbeCache.ps1')
}
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$root = (Get-YLTestWorkspacePaths $WorkspaceRoot $repo).root
$workspace = Read-YLCheckJson (Join-Path $root '.yl-workspace.json')
if ($workspace.root -ine $root -or $workspace.repository -ine $repo) { throw 'Workspace repository/identity mismatch.' }
Assert-YLTestWorkspace $workspace

$refs = New-YLCacheReferences -ProbeCache:$ProbeCache
$areas = [ordered]@{}
$rows = [Collections.Generic.List[object]]::new()
try {
    $areas.Cache = Measure-YLTestArea $workspace 'Cache' $refs
    $areas.Hosts = Measure-YLTestArea $workspace 'Hosts' $refs
    # 实际回收时先取得输出租约，再盘点引用。预览仅在核实单个候选时短暂占用。
    if ($ProbeCache) {
        foreach ($path in ([IO.Directory]::EnumerateDirectories((Join-Path $root 'Hosts'), 'Probe-*') | Sort-Object)) {
            $candidate = Open-YLCacheCandidate $workspace $path Probe
            if ($candidate) { $rows.Add($candidate) }
        }
    } else {
        foreach ($path in ([IO.Directory]::EnumerateDirectories((Join-Path $root 'Cache'), 'Offline-*') | Sort-Object)) {
            $rows.Add((Open-YLCacheCandidate $workspace $path Offline))
        }
    }
    if ($BeeReport) {
        $BeeReport = Get-YLTestPath $BeeReport
        if (!$BeeReport.StartsWith("$root\Results\", [StringComparison]::OrdinalIgnoreCase) -or
            [IO.Path]::GetFileName($BeeReport) -cne 'summary.json') { throw 'BeeReport must be a summary in this workspace.' }
        $run = Read-YLCheckJson $BeeReport
        $hostRecord = Get-YLTestDirectory $workspace $run.host.path
        if ($hostRecord.kind -cne 'Host' -or $hostRecord.id -cne $run.host.id) { throw 'Wrong host identity.' }
        $refs.hostKey = $hostRecord.key
        $refs.hostId = $hostRecord.id
        $rows.Add((Open-YLCacheCandidate $workspace (Get-YLHostManagedPath $hostRecord 'Library/Bee') Bee))
    }
    Read-YLAdditionalReferences $refs $workspace
    $areas.Results = Measure-YLTestArea $workspace 'Results' $refs
    foreach ($row in $rows) { Test-YLCacheCandidate $workspace $row $refs }
    $eligible = @($rows | Where-Object { $_.status -eq 'Eligible' })
    $identity = @($workspace.id, $root, $BeeReport) + @($eligible | ForEach-Object { $_.fingerprint })
    if ($ProbeCache) { $identity += 'ProbeCache' }
    $plan = Get-YLMaintenanceHash $identity
    if ($Apply -and $plan -cne $PlanId) { throw 'Cache candidates changed. Preview again before applying.' }
    $bytes = 0L
    $removedBytes = 0L
    $removedCount = 0
    $failure = $null
    foreach ($row in $eligible) {
        $bytes += $row.bytes
        if (!$Apply) { continue }
        if ($failure) {
            $row.status = 'NotAttempted'
            $row.reason = 'Stopped after a previous cleanup failure.'
            continue
        }
        try {
            Remove-YLReviewedCache $workspace $row
            $removedBytes += $row.bytes
            $removedCount++
        } catch {
            if (!$ProbeCache) { throw }
            $failure = $_
            $row.status = 'CleanupFailed'
            $row.reason = $_.Exception.Message
        }
    }
    $summary = [ordered]@{
        workspace = $root; areas = $areas; planId = $plan; apply = [bool]$Apply
        eligibleBytes = $bytes; removedBytes = $removedBytes
        candidates = @($rows | ForEach-Object {
            [ordered]@{ path = $_.path; kind = $_.kind; bytes = $_.bytes; status = $_.status; reason = $_.reason }
        })
    }
    if ($ProbeCache) {
        $summary.eligibleCount = $eligible.Count
        $summary.removedCount = $removedCount
        $summary.protectedCount = $rows.Count - $eligible.Count
    }
    ConvertTo-Json -InputObject $summary -Depth 8
    if ($failure) { throw $failure }
} finally {
    foreach ($row in $rows) { if ($row['lease']) { $row.lease.Dispose() } }
}
