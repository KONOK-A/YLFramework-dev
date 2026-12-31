#requires -Version 7.6
#requires -PSEdition Core

. (Join-Path $PSScriptRoot 'CacheReferences.ps1')

# 输入是独立夹具，不复制开发工程、用户设置、凭据或 Library。
function Read-YLProbeInputs([string] $Source, [string] $Profile, [switch] $Capture) {
    $manifest = Get-YLTestPath (Join-Path $Source 'Packages/manifest.json')
    $files = [ordered]@{ 'Packages/manifest.json' = [IO.File]::ReadAllBytes($manifest) }
    $package = [Text.Encoding]::UTF8.GetString($files['Packages/manifest.json']).TrimStart([char]0xfeff) |
        ConvertFrom-Json -AsHashtable -DateKind String
    if ($package.dependencies -isnot [Collections.IDictionary]) { throw 'Missing probe package dependencies.' }
    foreach ($value in $package.dependencies.Values) {
        if ($value -like 'file:*' -and $value -cnotmatch '^file:\.\./PackageSources/[a-z0-9][a-z0-9.-]+$') {
            throw 'Stage local probe dependencies in PackageSources.'
        }
    }
    foreach ($area in 'Assets', 'PackageSources') {
        $dir = Get-YLTestPath (Join-Path $Source $area)
        if ($area -eq 'PackageSources' -and ![IO.Directory]::Exists($dir)) { continue }
        foreach ($path in Get-YLTestTreeFiles $dir -ProtectNested) {
            $name = [IO.Path]::GetRelativePath($Source, $path).Replace('\','/')
            $files[$name] = [IO.File]::ReadAllBytes($path)
        }
    }
    if (!($files.Keys -cmatch '^Assets/.+\.cs$')) { throw 'Missing probe driver under Assets.' }
    if ($Capture) {
        $helper = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../WindowCapture.cs'))
        $files.Add('Assets/Editor/YLWindowCapture.cs', [Text.Encoding]::UTF8.GetBytes("#define YL_STANDALONE_PROBE`n$helper"))
    }
    $index = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($file in $files.GetEnumerator()) {
        $index.Add($file.Key, [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($file.Value)))
    }
    $text = $Profile + [char]10 + (ConvertTo-Json -InputObject $index -Compress)
    $hash = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($text))
    # 夹具重新生成清单时键顺序和缩进可能变化。复用看依赖配置，输入回执仍按原始字节核对。
    $deps = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($dep in $package.dependencies.GetEnumerator()) { $deps.Add($dep.Key, $dep.Value) }
    $package.dependencies = $deps
    $normalized = [Collections.Generic.SortedDictionary[string,object]]::new([StringComparer]::Ordinal)
    foreach ($field in $package.GetEnumerator()) { $normalized.Add($field.Key, $field.Value) }
    $config = ConvertTo-Json -InputObject $normalized -Depth 32 -Compress
    return @{ files = $files; identity = @{ sha256 = [Convert]::ToHexString($hash).ToLowerInvariant(); profile = $Profile }
        manifestHash = Get-YLProbeStamp $config }
}

function Assert-YLProbeSources($Owner, [switch] $VerifyWritten) {
    # 同步器保护已登记文件。额外的样式、配置或包源码也会影响画面，不能静默复用。
    $state = Read-YLCheckJson (Get-YLHostManagedPath $Owner '.yl-inputs.json')
    if ($state.hostId -cne $Owner.id) { throw 'Wrong probe input owner.' }
    if ($VerifyWritten) {
        foreach ($inputFile in $state.files) {
            $path = Get-YLHostManagedPath $Owner $inputFile.path
            if (![IO.File]::Exists($path) -or (Get-FileHash -LiteralPath $path).Hash -cne $inputFile.sha256) {
                throw "Staged probe input changed during execution: $($inputFile.path)"
            }
        }
    }
    $known = [Collections.Generic.HashSet[string]]::new([string[]]$state.files.path, [StringComparer]::OrdinalIgnoreCase)
    foreach ($name in 'Assets','PackageSources') {
        $root = Get-YLHostManagedPath $Owner $name
        if (![IO.Directory]::Exists($root)) { continue }
        foreach ($file in Get-YLTestTreeFiles $root -ProtectNested) {
            $relative = [IO.Path]::GetRelativePath($Owner.path, $file).Replace('\','/')
            if (!$known.Contains($relative) -and !$relative.EndsWith('.meta', [StringComparison]::OrdinalIgnoreCase)) {
                throw "Unmanaged probe input: $relative"
            }
        }
    }
}

function Invoke-YLWindowProbe {
    param(
        [string] $Repository, [string] $WorkspaceRoot, $EditorProfile, [string] $Unity,
        [string] $ProbeRoot, [string] $ProbeMethod, [Collections.IDictionary] $Summary,
        [switch] $Window, [switch] $Capture, [switch] $Baseline, [switch] $KeepWarm,
        [switch] $RetryProbe, [switch] $KeepReport, [switch] $KeepArtifacts
    )
    if ($ProbeMethod -cnotmatch '^[A-Za-z_]\w*(\.[A-Za-z_]\w*)+$') { throw 'Expected a qualified probe entry method.' }
    $source = Get-YLTestPath $ProbeRoot
    if ($source -ieq $Repository -or [IO.Path]::Exists("$source\.yl-owner.json") -or [IO.Path]::Exists("$source\Library")) {
        throw 'Use a dedicated probe input directory, not an existing Unity project.'
    }
    $version = $EditorProfile.version
    $role = if ($Baseline) { 'Baseline' } else { 'Current' }
    $profile = "Probe-$version-$role"
    $inputSet = Read-YLProbeInputs $source "$profile|$ProbeMethod|$Window|$Capture" -Capture:$Capture
    # 方法、界面状态、源码版本只进入本次回执。依赖不同的工程不能共用锁文件或导入缓存。
    $key = $profile + '-' + $inputSet.manifestHash.Substring(0,16)
    if ($KeepArtifacts) { $key += '-Fixed-' + [guid]::NewGuid().ToString('N').Substring(0,8) }
    $workspace = Initialize-YLTestWorkspace $WorkspaceRoot $Repository
    $created = ![IO.Path]::Exists((Join-Path $workspace.root "Hosts/$key"))
    $hostRecord = New-YLTestDirectory $workspace Host $key -NewOnly:$created
    $lease = Lock-YLTestDirectory $workspace $hostRecord.path
    $runLease = $run = $null
    try {
        Assert-YLUnityHostIdle $hostRecord
        if ([IO.Path]::Exists((Join-Path $hostRecord.path '.pinned'))) { throw 'Pinned probe host.' }
        $marker = Get-YLHostManagedPath $hostRecord '.yl-probe.json'
        $beforeBytes = 0L
        if (!$created) {
            $beforeBytes = (Get-YLProbeCache $workspace $hostRecord $lease -ForReuse -RetryProbe:$RetryProbe).bytes
            Assert-YLProbeSources $hostRecord
        }
        $run = New-YLTestDirectory $workspace Result $key
        $runLease = Lock-YLTestDirectory $workspace $run.path
        $Summary.status = 'Failed'
        $Summary.workspace = $workspace.root
        $Summary.ownerId = $run.id
        $Summary.summary = Join-Path $run.path 'summary.json'
        $Summary.inputIdentity = $inputSet.identity
        $Summary.host = [ordered]@{ path = $hostRecord.path; id = $hostRecord.id; created = $created
            beforeBytes = $beforeBytes; libraryReused = [IO.Directory]::Exists((Join-Path $hostRecord.path 'Library')) }
        $Summary.unity = @{ executable = $Unity; requestedVersion = $version; isBatchMode = !$Window }
        # 首先切换最新回执。进程中断或验收未完成时，维护工具不能再引用上一轮的通过记录。
        $pending = "$marker.$($run.id).tmp"
        Write-YLTestJson $pending @{ purpose = 'YLTesting.Probe'; workspaceId = $workspace.id; hostId = $hostRecord.id
            resultId = $run.id; run = [IO.Path]::GetFileName($run.path) }
        [IO.File]::Move($pending, $marker, !$created)
        if ($KeepArtifacts -or $KeepReport) {
            $pin = if ($KeepArtifacts) { 'Explicit KeepArtifacts retention.' } else { 'Explicit KeepReport retention.' }
            [IO.File]::WriteAllText((Join-Path $run.path '.pinned'), $pin)
            if ($KeepArtifacts) { Write-YLTestJson (Join-Path $hostRecord.path '.pinned') @{ resultId = $run.id } }
        }
        Sync-YLUnityHost $hostRecord $inputSet.files $inputSet.identity $version
        $arguments = @('-projectPath', $hostRecord.path, '-executeMethod', $ProbeMethod, '-ylProbeOutput', $run.path,
            '-ylSessionPreferences', '-logFile', (Join-Path $run.path 'unity.log'))
        if ($Window) {
            . (Join-Path $PSScriptRoot 'WindowLayout.ps1')
            $layout = Get-YLWindowLayoutSnapshot -Project $hostRecord.path -Version $version
        } else { $arguments += @('-batchmode', '-nographics', '-quit') }
        try {
            $fact = Invoke-TestingProcess -Exe $Unity -Arguments $arguments -CleanupOwnedUnityHub:$Window
        } finally {
            if ($Window) { $Summary.windowLayout = Restore-YLWindowLayout -Snapshot $layout }
        }
        $proof = Read-YLProbeEvidence $run $fact $Summary.unity
        if ($Capture) {
            $execution = @{ process = $fact; output = $run.path; response = $proof }
            $images = @(foreach ($png in [IO.Directory]::EnumerateFiles($run.path, '*.png')) {
                $name = [IO.Path]::GetFileNameWithoutExtension($png)
                if ($name -cnotmatch '^[A-Za-z0-9_-]+$') { throw 'Unexpected probe capture name.' }
                Read-YLWindowCapturePair $execution $name $ProbeMethod
            })
            if (!$images.Count) { throw 'The probe produced no window captures.' }
            $Summary.windowEvidence = @{ captures = $images }
        }
        $fresh = Read-YLProbeInputs $source $inputSet.identity.profile -Capture:$Capture
        if ($fresh.identity.sha256 -cne $inputSet.identity.sha256) { throw 'Probe inputs changed during execution.' }
        Assert-YLProbeSources $hostRecord -VerifyWritten
        $Summary.status = 'Passed'
    } catch {
        $Summary.reason = $_.Exception.Message
        throw
    } finally {
        try {
            if ($runLease) {
                try {
                    $tree = Get-YLProbeTree $hostRecord
                    $Summary.host.generatedBytes = $tree.bytes
                    $Summary.host.cacheStamp = $tree.stamp
                } catch {
                    # 盘点失败仍须留下终态。未知内容不允许被下一次重试自动接管。
                    $Summary.status = 'Failed'
                    $Summary.reason = ("$($Summary.reason) Cannot inventory probe cache: " + $_.Exception.Message).Trim()
                    $Summary.endUtc = [datetime]::UtcNow.ToString('o')
                    Write-YLTestJson $Summary.summary $Summary
                    throw
                }
                $Summary.endUtc = [datetime]::UtcNow.ToString('o')
                $Summary.retentionFile = Join-Path $run.path 'probe-retention.json'
                Write-YLTestJson $Summary.summary $Summary
                $reason = if ($Summary.status -cne 'Passed') { 'NotPassed' } elseif ($KeepArtifacts) { 'KeepArtifacts' }
                    elseif ($KeepWarm) { 'KeepWarm' } elseif (![IO.Directory]::Exists($tree.path)) { 'NoLibrary' } else { 'BatchComplete' }
                $retention = [ordered]@{ reason = $reason; removedBytes = 0L; retainedBytes = $tree.bytes }
                if ($reason -eq 'BatchComplete') {
                    try {
                        $removed = Remove-YLProbeCache $workspace $hostRecord $lease
                        $retention.removedBytes = $removed.bytes
                        $retention.retainedBytes = 0L
                    } catch {
                        $retention.reason = 'CleanupFailed'
                        $retention.error = $_.Exception.Message.Replace($tree.path, '<probe cache>')
                        $retention.retainedBytes = $null
                        [Console]::Error.WriteLine('Probe cleanup failed: ' + $retention.error)
                    }
                }
                switch ($retention.reason) {
                    'KeepWarm' { $retention.nextStep = '复用原工作根，末轮去掉 -KeepWarm。若不再复跑，用 Invoke-YLTestMaintenance.ps1 -ProbeCache 预览。' }
                    'CleanupFailed' { $retention.nextStep = '先检查 error 和磁盘状态，再用 Invoke-YLTestMaintenance.ps1 -ProbeCache 重新预览。' }
                    'KeepArtifacts' { $retention.nextStep = '已固定完整现场。以后仅需报告和截图时用 -KeepReport。' }
                    'NotPassed' {
                        $retention.nextStep = if ($KeepArtifacts) {
                            '已固定失败现场。保留原工程，检查 summary.json 和 unity.log。'
                        } else { '保留失败现场。检查 summary.json 和 unity.log，确认可复验后用 -RetryProbe。' }
                    }
                }
                Write-YLTestJson $Summary.retentionFile $retention
                $Summary.retention = $retention
            }
        } finally {
            if ($runLease) { $runLease.Dispose() }
            $lease.Dispose()
        }
        if ($runLease) { $null = Invoke-YLTestRotation $workspace $key }
    }
}
