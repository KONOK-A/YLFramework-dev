#requires -Version 7.6
#requires -PSEdition Core

# 探针的输入由 Sync-YLUnityHost 管理，证据始终写入 Results。仅 Library 是可抛弃区域。
function Get-YLProbeTree($Owner) {
    $path = Get-YLHostManagedPath $Owner 'Library'
    $files = [Collections.Generic.List[string]]::new()
    $folders = [Collections.Generic.List[string]]::new()
    $entries = [Collections.Generic.List[string]]::new()
    $bytes = 0L
    if ([IO.Directory]::Exists($path)) {
        $options = [IO.EnumerationOptions]::new()
        $options.RecurseSubdirectories = $true
        $options.AttributesToSkip = 0
        $options.IgnoreInaccessible = $false
        foreach ($item in ([IO.DirectoryInfo]$path).EnumerateFileSystemInfos('*', $options)) {
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                $item.Name -in '.git','.lease','.pinned','.yl-owner.json','.yl-workspace.json','UnityLockfile') {
                throw "Protected nested item in probe cache: $($item.Name)"
            }
            $name = $item.FullName.Substring($path.Length + 1)
            if ($item -is [IO.DirectoryInfo]) {
                $folders.Add($item.FullName)
                $entries.Add("D|$name")
            } else {
                $files.Add($item.FullName)
                $bytes += $item.Length
                $entries.Add("F|$name|$($item.Length)|$($item.LastWriteTimeUtc.Ticks)")
            }
        }
    } elseif ([IO.Path]::Exists($path)) { throw 'Expected a Library directory.' }
    # 只在实拍边界比较清单。避免对 PackageCache 内每个包重复读盘做内容哈希。
    $entries.Sort([StringComparer]::Ordinal)
    return @{ path = $path; bytes = $bytes; files = $files; folders = $folders; entries = $entries
        stamp = Get-YLProbeStamp $entries }
}

function Get-YLProbeStamp([string[]] $Entries) {
    $data = [Text.Encoding]::UTF8.GetBytes(($Entries -join [char]10))
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($data))
}

function Get-YLProbeRun($Workspace, $Owner) {
    $record = Read-YLCheckJson (Join-Path $Owner.path '.yl-probe.json')
    if ($Owner.kind -cne 'Host' -or $Owner.key -cnotmatch '^Probe-[0-9.]+f[0-9]+(c[0-9]+)?-(Current|Baseline)-[0-9A-F]{16}$' -or
        $record.purpose -cne 'YLTesting.Probe' -or $record.hostId -cne $Owner.id -or
        $record.workspaceId -cne $Workspace.id -or $record.run -cnotmatch '^[0-9a-f]{32}$') {
        throw 'Unknown probe ownership.'
    }
    $result = Get-YLTestDirectory $Workspace (Join-Path $Workspace.root "Results/$($Owner.key)/$($record.run)")
    if ($result.kind -cne 'Result' -or $result.id -cne $record.resultId) { throw 'Probe result identity mismatch.' }
    $pin = Get-YLTestPath (Join-Path $result.path '.pinned')
    if ([IO.Path]::Exists($pin) -and [IO.File]::ReadAllText($pin) -cne 'Explicit KeepReport retention.') {
        throw 'Probe artifacts are pinned.'
    }
    return $result
}

# 失败现场仅可显式复验。即使调用方选择重试，也不接管后来放入的缓存。
function Get-YLProbeCache {
    param($Workspace, $Owner, [IO.FileStream] $Lease, [switch] $ForReuse, [switch] $RetryProbe)
    $current = Get-YLTestDirectory $Workspace $Owner.path
    if ($current.id -cne $Owner.id -or !$Lease.CanWrite -or $Lease.Name -ine (Join-Path $Owner.path '.lease') -or
        [IO.Path]::Exists((Join-Path $Owner.path '.pinned')) -or [IO.Path]::Exists((Join-Path $Owner.path '.yl-workspace.json'))) {
        throw 'Missing probe lease, changed owner or pinned host.'
    }
    $result = Get-YLProbeRun $Workspace $current
    if ($ForReuse) { Assert-YLProbeReferences $Workspace $current }
    $path = Get-YLTestPath (Join-Path $result.path 'summary.json')
    $run = Read-YLCheckJson $path
    if ($run.action -cne 'Probe' -or $run.summary -ine $path -or $run.ownerId -cne $result.id -or
        $run.workspace -ine $Workspace.root -or $run.host.id -cne $current.id -or $run.host.path -ine $current.path) {
        throw 'Probe run identity mismatch.'
    }
    if ($run.status -ceq 'Passed') {
        $inputs = Read-YLCheckJson (Join-Path $current.path '.yl-inputs.json')
        if ($inputs.purpose -cne 'YLTesting.HostInputs' -or $inputs.hostId -cne $current.id -or
            $inputs.inputHash -cne $run.inputIdentity.sha256) { throw 'Probe input identity mismatch.' }
        $fact = Read-YLTestProcessResult (Join-Path $result.path 'process-1.log')
        Assert-YLTestProcessSucceeded $fact -AllowOwnedUnityHubCleanup
        if ($fact.isolatedDesktop -ne $true -or $fact.invocationId -cne $run.processes[0].invocationId -or
            $fact.pid -ne $run.processes[0].pid) { throw 'Mismatched probe process.' }
        $null = Read-YLProbeEvidence $result $fact $run.unity
    } elseif (!$ForReuse -or !$RetryProbe -or $run.status -cne 'Failed') {
        throw 'Unresolved probe. Inspect its result before using -RetryProbe.'
    }
    Assert-YLUnityHostIdle $current
    $tree = Get-YLProbeTree $current
    if ($ForReuse -and ![IO.Directory]::Exists($tree.path)) { return $tree }
    $tree.intent = Get-YLTestPath (Join-Path $result.path 'pruning.txt')
    if ([IO.File]::Exists($tree.intent)) {
        if ($ForReuse) { throw 'Interrupted probe cleanup. Complete -ProbeCache maintenance first.' }
        # 只允许继续处理已封存清单的子集，文件增改时保留整个现场。
        $entries = [IO.File]::ReadAllLines($tree.intent)
        $approved = [Collections.Generic.HashSet[string]]::new($entries, [StringComparer]::Ordinal)
        if ((Get-YLProbeStamp $entries) -cne $run.host.cacheStamp -or !$approved.IsSupersetOf($tree.entries)) {
            throw 'Probe cache changed during interrupted cleanup.'
        }
    } elseif ($tree.stamp -cne $run.host.cacheStamp -or $tree.bytes -ne $run.host.generatedBytes) {
        throw 'Library changed since the last verified run.'
    }
    $proof = "$($current.id)|$($result.id)|$($tree.stamp)|$((Get-FileHash -LiteralPath $path).Hash)"
    $tree.fingerprint = Get-YLProbeStamp $proof
    return $tree
}

function Read-YLProbeEvidence($Run, $Fact, $UnityInfo) {
    $proof = Read-YLCheckJson (Join-Path $Run.path 'probe.json')
    if ($Fact.isolatedDesktop -ne $true -or $proof.pid -isnot [long] -or $proof.pid -ne $Fact.pid -or
        $proof.status -cne 'Passed' -or $proof.unityVersion -cne $UnityInfo.requestedVersion -or
        $proof.isBatchMode -isnot [bool] -or $proof.isBatchMode -ne $UnityInfo.isBatchMode) {
        throw 'Probe evidence does not match the isolated Editor process.'
    }
    return $proof
}

function Remove-YLProbeCache($Workspace, $Owner, [IO.FileStream] $Lease, [string] $Fingerprint) {
    if (!$Fingerprint) { Assert-YLProbeReferences $Workspace $Owner }
    $tree = Get-YLProbeCache $Workspace $Owner $Lease
    if ($Fingerprint -and $tree.fingerprint -cne $Fingerprint) { throw 'Probe cache changed after preview.' }
    if (![IO.Directory]::Exists($tree.path)) { throw 'Missing probe Library.' }
    # 同一时间只清理一份 Library。保留租约与文件句柄到删除，拒绝删除清单外的新内容。
    $handles = [Collections.Generic.List[IO.FileStream]]::new()
    try {
        foreach ($file in $tree.files) { $handles.Add([IO.File]::Open($file, 'Open', 'Read', 'Delete')) }
        if ((Get-YLProbeTree $Owner).stamp -cne $tree.stamp -or
            (Get-YLTestDirectory $Workspace $Owner.path).id -cne $Owner.id -or
            [IO.Path]::Exists((Join-Path $Owner.path '.pinned'))) { throw 'Host changed before retirement.' }
        Assert-YLUnityHostIdle $Owner
        if (![IO.File]::Exists($tree.intent)) {
            $temp = Get-YLTestPath ($tree.intent + '.' + [guid]::NewGuid().ToString('N'))
            [IO.File]::WriteAllLines($temp, $tree.entries)
            [IO.File]::Move($temp, $tree.intent)
        }
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $count = 0
        foreach ($file in $tree.files) {
            [IO.File]::Delete($file)
            if ((++$count % 200) -eq 0) {
                if ($clock.ElapsedMilliseconds -gt 2500) { throw 'Slow deletion. Check the disk before resuming -ProbeCache.' }
                $clock.Restart()
            }
        }
    } finally {
        foreach ($handle in $handles) { $handle.Dispose() }
    }
    for ($i = $tree.folders.Count - 1; $i -ge 0; $i--) { [IO.Directory]::Delete($tree.folders[$i], $false) }
    [IO.Directory]::Delete($tree.path, $false)
    [IO.File]::Delete($tree.intent)
    return @{ bytes = $tree.bytes }
}
