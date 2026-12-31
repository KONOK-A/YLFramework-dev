#requires -Version 7.6
#requires -PSEdition Core

function New-YLCacheReferences([switch] $ProbeCache) {
    $refs = @{
        offline = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        probes = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        history = [Collections.Generic.List[string]]::new()
        extensions = [Collections.Generic.HashSet[string]]::new([string[]]@('.json','.jsonl','.md','.txt','.xml','.tsv','.sha256','.html'), [StringComparer]::OrdinalIgnoreCase)
        hostKey = $null; beeUsed = $false; reports = [Collections.Generic.List[string]]::new()
    }
    if ($ProbeCache) { $null = $refs.extensions.Add('.csv') }
    $refs.probeMode = [bool]$ProbeCache
    return $refs
}

function Assert-YLCacheHistory($Owner, $References) {
    foreach ($historical in $References.history) {
        if ($historical -ieq $Owner.path -or $historical.StartsWith($Owner.path + '\', [StringComparison]::OrdinalIgnoreCase) -or
            $Owner.path.StartsWith($historical + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Historical output.' }
    }
}

function Assert-YLProbeReferences($Workspace, $Owner) {
    $refs = New-YLCacheReferences -ProbeCache
    Read-YLAdditionalReferences $refs $Workspace $Owner
    Assert-YLCacheHistory $Owner $refs
    if ($refs.probes.Contains($Owner.key)) { throw 'Probe Library referenced by evidence.' }
}

function Read-YLCacheReferences([IO.FileInfo] $File, $References) {
    if ($File.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked record: $($File.FullName)" }
    if ($File.Length -gt 64MB) { throw "Oversized record requires manual inspection: $($File.FullName)" }
    $text = [IO.File]::ReadAllText($File.FullName)
    if ($References.probeMode) {
        # 同一份记录可能引用多个宿主，兼容 JSON 转义、Windows 路径和文档中的正斜杠。
        if ($text.Contains('Probe-', [StringComparison]::OrdinalIgnoreCase)) {
            foreach ($match in [regex]::Matches($text, '(?i)Probe-[\w.-]+(?=[\\/]+Library\b)')) {
                $null = $References.probes.Add($match.Value)
            }
        }
        return
    }
    if ($text.Contains('Offline-', [StringComparison]::OrdinalIgnoreCase)) {
        foreach ($match in [regex]::Matches($text, '(?i)Offline-[a-f0-9]{32}')) {
            $null = $References.offline.Add($match.Value)
        }
    }
    if (!$References.hostKey) { return }
    if ($File.Name -eq 'request.json' -and $File.Directory.Name -eq 'Discover' -and
        $text.Contains($References.hostId) -and ![IO.File]::Exists((Join-Path $File.Directory.Parent.FullName 'summary.json'))) {
        $References.beeUsed = $true
    }
    if (!$text.Contains($References.hostKey, [StringComparison]::OrdinalIgnoreCase)) { return }
    $normalized = $text.Replace('\\', '/').Replace('\', '/')
    if ($normalized.Contains("$($References.hostKey)/Library/Bee", [StringComparison]::OrdinalIgnoreCase)) {
        $References.beeUsed = $true
    }
    if ($File.Name -ieq 'summary.json') { $References.reports.Add($File.FullName) }
}

function Read-YLAdditionalReferences($References, $Workspace, $ProbeOwner = $null) {
    $root = $Workspace.root
    $repo = $Workspace.repository
    $index = Get-YLTestPath (Join-Path $root 'workspace-index.json')
    if ([IO.File]::Exists($index)) {
        $history = Read-YLCheckJson $index
        if ($history.workspaceRoot -ine $root -or $history.repository -ine $repo) { throw 'Historical index identity mismatch.' }
        foreach ($record in @($history.entries) + @($history.additionalArtifacts)) {
            foreach ($path in $record.path, $record.originalPath) {
                # 已回收的历史宿主只有原路径，没有迁移目标。
                if ([string]::IsNullOrEmpty($path) -and $record.status -ceq 'Removed' -and $record.originalPath) { continue }
                if (![IO.Path]::IsPathFullyQualified($path)) { throw 'Unknown historical path.' }
                $References.history.Add([IO.Path]::GetFullPath($path).TrimEnd('\'))
            }
        }
    }
    foreach ($file in ([IO.DirectoryInfo]::new($root)).EnumerateFiles()) {
        if ($References.extensions.Contains($file.Extension)) { Read-YLCacheReferences $file $References }
    }
    $docs = Get-YLTestPath (Join-Path $repo 'LocalDocs')

    $pending = [Collections.Generic.Stack[IO.DirectoryInfo]]::new()
    if ([IO.Directory]::Exists($docs)) { $pending.Push([IO.DirectoryInfo]::new($docs)) }
    # 日常实拍只查本组结果和宿主创建后写入的外部记录；显式维护才遍历全部 Results。
    $since = [datetime]::MinValue
    if ($ProbeOwner) {
        $since = [DateTimeOffset]::Parse($ProbeOwner.createdUtc).UtcDateTime
        $group = Get-YLTestPath (Join-Path $root "Results/$($ProbeOwner.key)")
        if ([IO.Directory]::Exists($group)) { $pending.Push([IO.DirectoryInfo]::new($group)) }
    }
    while ($pending.Count) {
        foreach ($entry in $pending.Pop().EnumerateFileSystemInfos()) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked local evidence.' }
            if ($entry -is [IO.DirectoryInfo]) { $pending.Push($entry) }
            elseif ($References.extensions.Contains($entry.Extension) -and ($entry.LastWriteTimeUtc -ge $since -or $entry.CreationTimeUtc -ge $since)) { Read-YLCacheReferences $entry $References }
        }
    }
}
