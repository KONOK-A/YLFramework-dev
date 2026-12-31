#requires -Version 7.6
#requires -PSEdition Core
. (Join-Path $PSScriptRoot 'Common/Packages.ps1')

function Get-YLNativeTestAssembly {
    param([Collections.IDictionary] $Assembly, [string[]] $PackageIds, [Collections.IDictionary] $Catalog)
    if ($Assembly['name'] -isnot [string] -or $Assembly['name'] -cnotmatch '\.Tests(?:\.|$)' -or $Assembly['references'] -isnot [array]) {
        throw 'Only declared test assembly metadata may be projected; product definitions are immutable.'
    }
    $known = @($Catalog['packages'] | ForEach-Object { $_['id'] })
    if (@($PackageIds | Where-Object { $_ -cnotin $known }).Count) { throw 'Unknown package in the native test closure.' }
    $absent = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($package in $Catalog['packages'] | Where-Object { $_['id'] -cnotin $PackageIds }) {
        foreach ($declaration in $package['assemblies']) { $null = $absent.Add($declaration['name']) }
    }
    if ('com.kano.ylframework.localization' -cnotin $PackageIds) {
        foreach ($name in @('Unity.Localization', 'Unity.Localization.Editor')) {
            $null = $absent.Add($name)
        }
    }
    if ('com.kano.ylframework' -cnotin $PackageIds -and 'com.kano.ylframework.localization' -cnotin $PackageIds) {
        foreach ($name in @('Unity.Addressables', 'Unity.Addressables.Editor', 'Unity.ResourceManager')) { $null = $absent.Add($name) }
    }
    $copy = ConvertFrom-Json -InputObject (ConvertTo-Json -InputObject $Assembly -Depth 25) -AsHashtable -NoEnumerate
    $copy['references'] = @($Assembly['references'] | Where-Object { -not $absent.Contains($_) })
    return ,$copy
}

function Assert-YLUnityResourcePackageVersion {
    param([string] $PackageId, [string] $Label, [string] $ExpectedVersion, [Collections.IDictionary] $Lock,
        [object] $Response, [string] $Field)
    $dependencies = $Lock['dependencies']
    $entry = if ($dependencies -is [Collections.IDictionary]) { $dependencies[$PackageId] }
    $versionProperty = $Response.PSObject.Properties[$Field + 'Version']
    $sourceProperty = $Response.PSObject.Properties[$Field + 'Source']
    if ($null -eq $entry -or $entry.version -cne $ExpectedVersion -or $entry.source -cne 'registry' -or
        $null -eq $versionProperty -or $versionProperty.Value -cne $ExpectedVersion -or
        $null -eq $sourceProperty -or $sourceProperty.Value -cne 'Registry') {
        throw "$Label must resolve from the official Registry at version $ExpectedVersion. Check Packages/manifest.json and the generated packages-lock.json."
    }
    return [ordered]@{ requested = $ExpectedVersion; resolved = $entry.version; source = $entry.source; loaded = $versionProperty.Value }
}

function Assert-YLUnityAddressablesVersion {
    param([string] $ExpectedVersion, [Collections.IDictionary] $Lock, [object] $Response)
    return Assert-YLUnityResourcePackageVersion -PackageId 'com.unity.addressables' -Label 'Addressables' -ExpectedVersion $ExpectedVersion -Lock $Lock -Response $Response -Field 'addressables'
}

function Assert-YLUnityScriptableBuildPipelineVersion {
    param([string] $ExpectedVersion, [Collections.IDictionary] $Lock, [object] $Response)
    return Assert-YLUnityResourcePackageVersion -PackageId 'com.unity.scriptablebuildpipeline' -Label 'Scriptable Build Pipeline' -ExpectedVersion $ExpectedVersion -Lock $Lock -Response $Response -Field 'scriptableBuildPipeline'
}

function Get-YLHostManagedPath([object] $HostRecord, [string] $Relative) {
    if ([IO.Path]::IsPathRooted($Relative)) { throw 'Host input names must be relative.' }
    $path = Get-YLTestPath (Join-Path $HostRecord.path $Relative)
    if (-not $path.StartsWith($HostRecord.path + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Host input is outside the owned host.' }
    return $path
}

function Get-YLPackedCatalogProfile([string] $Module, [object] $EditorProfile) {
    if ($Module -cnotin @('ResourcePackedCatalog', 'ResourcePackedCatalogBinary')) { return }
    $addressables = Get-YLUnityAddressablesVersion $EditorProfile
    $legacyBinary = $Module -ceq 'ResourcePackedCatalogBinary'
    if ($legacyBinary -and $addressables -cne '1.29.0') { throw 'ResourcePackedCatalogBinary requires a pinned Unity 2022 Editor and Registry Addressables 1.29.0.' }
    $define = if ($legacyBinary) { 'ENABLE_BINARY_CATALOG' } else { '' }
    $symbolIdentity = if ($legacyBinary) { $define } else { 'None' }
    $encoding = if ($addressables -ceq '1.29.0' -and -not $legacyBinary) { 'json' } else { 'binary' }
    return [pscustomobject]@{ define = $define; expectedEncoding = $encoding; keySuffix = "-$Module-Win64-Defines$symbolIdentity-$encoding" }
}

function Initialize-YLPackedBinarySettings([object] $HostRecord) {
    $settings = Get-YLHostManagedPath $HostRecord 'ProjectSettings/ProjectSettings.asset'
    if (-not [IO.File]::Exists($settings)) {
        if ([IO.Path]::Exists((Get-YLHostManagedPath $HostRecord 'Library'))) { throw 'Refusing to reseed a compiled host without its original ENABLE_BINARY_CATALOG settings.' }
        # Player settings apply to Editor and runtime assemblies. Unity 2022's csc.rsp does not cover Editor scripts.
        $seed = [Text.Encoding]::UTF8.GetBytes("%YAML 1.1`n%TAG !u! tag:unity3d.com,2011:`n--- !u!129 &1`nPlayerSettings:`n  m_ObjectHideFlags: 0`n  serializedVersion: 26`n  scriptingDefineSymbols:`n    Standalone: ENABLE_BINARY_CATALOG`n")
        $stream = [IO.File]::Open($settings, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read)
        try { $stream.Write($seed, 0, $seed.Length) } finally { $stream.Dispose() }
    }
    $text = [IO.File]::ReadAllText($settings)
    if ($text -cnotmatch '(?m)^  scriptingDefineSymbols:\r?\n    Standalone: ENABLE_BINARY_CATALOG\r?$') {
        throw 'Owned binary host lost its exact Standalone ENABLE_BINARY_CATALOG settings; preserving the existing file.'
    }
    return $settings
}

function Read-YLPackedCatalogEncoding([string] $Log, [object] $Packed, [string] $AddressablesVersion) {
    $legacyBinary = $Packed.define -ceq 'ENABLE_BINARY_CATALOG'
    $extension = if ($Packed.expectedEncoding -ceq 'binary') { '.bin' } else { '.json' }
    $catalogs = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($line in [IO.File]::ReadAllLines($Log)) {
        if (-not $line.StartsWith('[PackedContract] Addressables ', [StringComparison]::Ordinal)) { continue }
        if ($line -cnotmatch '^\[PackedContract\] Addressables (?<version>\d+\.\d+\.\d+), ENABLE_BINARY_CATALOG=(?<binary>True|False), ENABLE_JSON_CATALOG=False, runtime catalog=(?<catalog>.+)$' -or
            $Matches.version -cne $AddressablesVersion -or $Matches.binary -cne $legacyBinary.ToString() -or
            [IO.Path]::GetExtension($Matches.catalog) -cne $extension) {
            throw 'Packed catalog encoding or compiled test symbols contradict the pinned profile.'
        }
        $null = $catalogs.Add($Matches.catalog)
    }
    if ($catalogs.Count -eq 0) { throw 'Missing Packed catalog encoding in the Unity test log.' }
    return [ordered]@{ encoding = $Packed.expectedEncoding; catalogs = @($catalogs); log = $Log
        logSha256 = (Get-FileHash -LiteralPath $Log -Algorithm SHA256).Hash.ToLowerInvariant() }
}

function Assert-YLUnityResponseIdentity {
    param([object] $Response, [object] $Request, [string] $UnityVersion)
    $expectedStatus = switch -CaseSensitive ($Request.action) {
        'Discover' { 'Completed' }
        'Run' { 'Passed' }
        'PrepareSamples' { 'Prepared' }
        'PrepareInput' { 'Prepared' }
        default { throw 'Unknown native request action.' }
    }
    foreach ($field in @('hostId', 'inputHash', 'status', 'unityVersion')) {
        if ($Response.$field -isnot [string]) { throw 'Host response identity fields must be strings.' }
    }
    if ($Response.schemaVersion -isnot [long] -or $Response.schemaVersion -ne 1 -or
        $Response.hostId -cne $Request.hostId -or $Response.inputHash -cne $Request.inputHash -or
        $Response.status -cne $expectedStatus -or $Response.unityVersion -cne $UnityVersion) {
        throw 'Host response identity mismatch.'
    }
}

# 执行器和离线入口检查共用同一套分类与程序集选择规则，不改变清单中的原始定义。
function Resolve-YLUnityDefinition([object] $Definition, [ValidateSet('Daily', 'Special')][string] $Suite) {
    $resolved = $Definition.PSObject.Copy()
    if ($Suite -ceq 'Daily' -and 'nativeAssemblies' -cin $Definition.PSObject.Properties.Name) {
        $resolved.category = ''
        $resolved.assemblies = @($Definition.nativeAssemblies)
    }
    if ($Suite -ceq 'Special') {
        if ('specialCategory' -cin $Definition.PSObject.Properties.Name -and -not [string]::IsNullOrWhiteSpace($Definition.specialCategory)) {
            $resolved.category = $Definition.specialCategory
            $resolved.assemblies = @()
            $resolved.excludedCategories = @()
        } else {
            $assemblies = @($Definition.assemblies)
            $emptyCategory = [string]::IsNullOrWhiteSpace($Definition.category)
            if (@($Definition.suites).Count -ne 1 -or $emptyCategory -eq ($assemblies.Count -eq 0) -or
                @($assemblies | Where-Object { [string]::IsNullOrWhiteSpace($_) }).Count) {
                throw 'A native Special module requires exactly one selector: a category or a dedicated assembly list.'
            }
        }
    }
    return $resolved
}

function Get-YLUnityExpectedModes {
    param([object] $Definition, [string] $Suite)
    $expected = if ($Suite -ceq 'Special') {
        if ('specialModes' -cin $Definition.PSObject.Properties.Name) { @($Definition.specialModes) } else { @('EditMode') }
    } else {
        if ('modes' -cin $Definition.PSObject.Properties.Name) { @($Definition.modes) } else { @('EditMode', 'PlayMode') }
    }
    return $expected
}

function Assert-YLUnitySelectionModes {
    param([object] $Selection, [object] $Definition, [string] $Suite)
    $expected = @(Get-YLUnityExpectedModes $Definition $Suite)
    $actual = @($Selection.tests.mode | Sort-Object -Unique)
    if ($actual.Count -ne $expected.Count -or
        -not [Collections.Generic.HashSet[string]]::new([string[]]$expected, [StringComparer]::Ordinal).SetEquals([string[]]$actual)) {
        throw 'Actual discovered execution modes differ from the declared profile; an entire mode may be missing.'
    }
}

function Assert-YLUnityHostIdle([object] $HostRecord) {
    foreach ($process in @(Get-CimInstance Win32_Process -Filter "Name='Unity.exe'")) {
        if ($process.CommandLine -and $process.CommandLine -match '(?i)(?:^|\s)-projectPath\s+(?:"(?<quoted>[^"]+)"|(?<plain>\S+))') {
            $project = if ($Matches['quoted']) { $Matches['quoted'] } else { $Matches['plain'] }
            if ([IO.Path]::GetFullPath($project).TrimEnd('\', '/') -ieq $HostRecord.path) { throw 'The owned host is already open in an Editor; it will not be stopped or modified.' }
        }
    }
    $lockPath = Get-YLHostManagedPath $HostRecord 'Temp/UnityLockfile'
    if ([IO.File]::Exists($lockPath)) {
        $probe = [IO.File]::Open($lockPath, 'Open', 'ReadWrite', 'None')
        $probe.Dispose()
    }
}

function Start-YLPlayerRetention {
    param($HostRecord, $Run, [switch] $FormalCandidate, [switch] $KeepArtifacts)
    $context = [ordered]@{ schemaVersion = 1; host = $HostRecord.path; hostId = $HostRecord.id; resultId = $Run.id
        formalCandidate = [bool]$FormalCandidate; keepArtifacts = [bool]$KeepArtifacts }
    Write-YLTestJson -Path (Join-Path $Run.path 'host-context.json') -Value $context
    if ($FormalCandidate -or $KeepArtifacts) {
        foreach ($dir in $HostRecord.path,$Run.path) { Write-YLTestJson -Path (Join-Path $dir '.pinned') -Value $context }
    }
}

function Complete-YLPlayerRun {
    param($Workspace, $HostRecord, $Run, [IO.FileStream] $HostLease, [Collections.IDictionary] $Summary, [switch] $KeepArtifacts)
    $owned = Get-YLTestDirectory $Workspace $HostRecord.path
    $result = Get-YLTestDirectory $Workspace $Run.path
    $file, $prefix = switch -CaseSensitive ($result.key) {
        'ResourceAAIL2CPP' { 'execution.json', 'RAP' }
        'FrozenEncryption' { 'frozen.json', 'RFD' }
        { $_ -cin 'NativeDeliveryP0','NativeDeliveryFinal' } { 'p0-c.json', 'RNC' }
        default { throw 'Not a one-shot Player result group.' }
    }
    if ($owned.kind -cne 'Host' -or $result.kind -cne 'Result' -or $owned.key -cnotmatch "^${prefix}[0-9a-f]{8}$" -or
        $owned.id -cne $HostRecord.id -or $result.id -cne $Run.id -or $Summary['host'] -ine $owned.path -or
        $Summary['hostId'] -cne $owned.id -or $Summary['resultId'] -cne $result.id) { throw 'Player host/result identity mismatch.' }

    # Preserve the run result before cleanup, but publish a terminal pass only after retention succeeds.
    Write-YLTestJson -Path (Join-Path $result.path 'run-outcome.json') -Value $Summary
    if ($null -eq $HostLease -or -not $HostLease.CanWrite -or $HostLease.Name -ine (Join-Path $owned.path '.lease')) {
        throw 'Player finalization requires the original host lease.'
    }
    $reason = if ($KeepArtifacts) { 'KeepArtifacts' } elseif ($Summary['formalCandidate']) { 'FormalCandidate' }
        elseif ($Summary['status'] -isnot [string] -or $Summary['status'] -cne 'Passed') { 'NotPassed' }
        elseif ([IO.Path]::Exists((Join-Path $owned.path '.pinned')) -or [IO.Path]::Exists((Join-Path $result.path '.pinned'))) { 'ExistingPin' }
        else { 'PassedDiagnostic' }
    $retention = [ordered]@{ schemaVersion = 1; host = $owned.path; hostId = $owned.id; resultId = $result.id; reason = $reason; hostStatus = 'Pinned' }
    try {
        if ($reason -cne 'PassedDiagnostic') {
            foreach ($path in $owned.path, $result.path) {
                $pin = Get-YLTestPath (Join-Path $path '.pinned')
                if (-not [IO.File]::Exists($pin)) { Write-YLTestJson -Path $pin -Value $retention }
            }
        } else {
            Assert-YLUnityHostIdle $owned
            $retention['evidenceSha256'] = [ordered]@{}
            foreach ($relative in '.yl-inputs.json','Packages/manifest.json','Packages/packages-lock.json','fixture.json','Private/audit.json') {
                $source = Get-YLHostManagedPath $owned $relative
                if (-not [IO.File]::Exists($source)) { continue }
                $copy = Get-YLTestPath (Join-Path $result.path "host-evidence/$relative")
                $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($copy))
                [IO.File]::Copy($source, $copy, $false)
                $hash = (Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash
                if ($hash -cne (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash) { throw "Host evidence copy changed: $relative" }
                $retention.evidenceSha256[$relative] = $hash
            }
            $retention.hostStatus = 'RemovalPending'
            Write-YLTestJson -Path (Join-Path $result.path 'retirement-intent.json') -Value $retention
            $removed = Remove-YLTestDirectory -Workspace $Workspace -Path $owned.path -Apply -ExpectedId $owned.id -HeldLease $HostLease
            $retention.hostStatus = $removed.status
        }
    } catch {
        $retention.hostStatus = 'CleanupFailed'
        $retention['error'] = $_.Exception.Message
        $Summary['runStatus'] = $Summary['status']
        $Summary['status'] = 'Failed'
        $Summary['retentionError'] = $_.Exception.Message
        throw
    } finally {
        Write-YLTestJson -Path (Join-Path $result.path 'retention.json') -Value $retention
        Write-YLTestJson -Path (Join-Path $result.path $file) -Value $Summary
    }
}

# 2022.3 首次导入仅含 GUID 的脚本元数据时会补全默认 MonoImporter。
# 只对宿主副本产生与该导入结果一致的字节，源文件仍按原始内容参与输入身份。
function Get-YLUnity2022ScriptMeta([byte[]] $Bytes) {
    $text = [Text.Encoding]::UTF8.GetString($Bytes)
    if ($text -cnotmatch '\AfileFormatVersion: 2\r?\nguid: ([0-9a-f]{32})(?:\r?\n)?\z') { return ,$Bytes }
    $normalized = "fileFormatVersion: 2`nguid: $($Matches[1])`nMonoImporter:`n  externalObjects: {}`n  serializedVersion: 2`n  defaultReferences: []`n  executionOrder: 0`n  icon: {instanceID: 0}`n  userData: `n  assetBundleName: `n  assetBundleVariant: `n"
    return ,([Text.Encoding]::UTF8.GetBytes($normalized))
}

# 旧回执记录两行源文件的哈希，磁盘上可能已是 Unity 2022 补全的默认导入设置。
function Test-YLUnityLegacyScriptMeta([string] $Path, [string] $EditorVersion, [string] $RecordedHash, [string] $ActualHash) {
    if (-not $EditorVersion.StartsWith('2022.3.', [StringComparison]::Ordinal) -or
        -not $Path.EndsWith('.cs.meta', [StringComparison]::Ordinal) -or
        [IO.File]::ReadAllText($Path) -cnotmatch '\AfileFormatVersion: 2\nguid: ([0-9a-f]{32})\n') { return $false }
    $guid = $Matches[1]
    $expanded = Get-YLUnity2022ScriptMeta ([Text.Encoding]::UTF8.GetBytes("fileFormatVersion: 2`nguid: $guid"))
    if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($expanded)) -cne $ActualHash) { return $false }
    foreach ($newline in "`n", "`r`n") {
        foreach ($ending in '', "`n", "`r`n") {
            $source = [Text.Encoding]::UTF8.GetBytes("fileFormatVersion: 2${newline}guid: $guid$ending")
            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($source)) -ceq $RecordedHash) { return $true }
        }
    }
    return $false
}

function Sync-YLUnityHost([object] $HostRecord, [Collections.IDictionary] $Files, [object] $Identity, [string] $EditorVersion) {
    $statePath = Get-YLHostManagedPath $HostRecord '.yl-inputs.json'
    $previous = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
    if ([IO.File]::Exists($statePath)) {
        $state = [IO.File]::ReadAllText($statePath) | ConvertFrom-Json -DateKind String
        if ($state.schemaVersion -isnot [long] -or $state.schemaVersion -ne 1 -or $state.purpose -isnot [string] -or
            $state.purpose -cne 'YLTesting.HostInputs' -or $state.hostId -isnot [string] -or $state.hostId -cne $HostRecord.id) { throw 'Host input receipt identity is invalid.' }
        foreach ($item in $state.files) {
            if ($item.path -isnot [string] -or $item.sha256 -isnot [string]) { throw 'Host input receipt paths and hashes must be strings.' }
            $previous.Add($item.path, $item.sha256)
        }
    }
    $importedSamples = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
    $sampleReceiptPath = Get-YLHostManagedPath $HostRecord '.yl-samples.json'
    if ([IO.File]::Exists($sampleReceiptPath)) {
        $samples = [IO.File]::ReadAllText($sampleReceiptPath) | ConvertFrom-Json -AsHashtable -DateKind String
        if ($samples['schemaVersion'] -isnot [long] -or $samples['schemaVersion'] -ne 1 -or
            $samples['purpose'] -isnot [string] -or $samples['purpose'] -cne 'YLTesting.Samples' -or
            $samples['hostId'] -isnot [string] -or $samples['hostId'] -cne $HostRecord.id -or
            $samples['inputHash'] -isnot [string] -or $samples['inputHash'] -cne $Identity.sha256 -or
            $samples['files'] -isnot [Collections.IList] -or $samples['files'].Count -eq 0) { throw 'Imported sample ownership does not match this exact host input.' }
        foreach ($sample in $samples['files']) {
            if ($sample -isnot [Collections.IDictionary] -or $sample['path'] -isnot [string] -or
                -not $sample['path'].StartsWith('Assets/Samples/', [StringComparison]::Ordinal) -or
                $sample['path'] -match '(?:^|/)\.\.?(?:/|$)' -or
                $sample['sha256'] -isnot [string] -or $sample['sha256'] -cnotmatch '^[0-9a-fA-F]{64}$') { throw 'Invalid imported sample file identity.' }
            $samplePath = Get-YLHostManagedPath $HostRecord $sample['path']
            if (-not [IO.File]::Exists($samplePath) -or
                -not [string]::Equals((Get-FileHash -LiteralPath $samplePath -Algorithm SHA256).Hash, $sample['sha256'], [StringComparison]::OrdinalIgnoreCase)) { throw "Imported sample was changed or removed; preserve it instead of overwriting: $($sample['path'])" }
            $importedSamples.Add($sample['path'], $sample['sha256'])
        }
    }
    $assetRoot = Get-YLHostManagedPath $HostRecord 'Assets'
    if ([IO.Directory]::Exists($assetRoot)) {
        foreach ($path in @(Get-YLTestTreeFiles $assetRoot)) {
            $relative = [IO.Path]::GetRelativePath($HostRecord.path, $path).Replace('\', '/')
            if ($relative.StartsWith('Assets/Samples/', [StringComparison]::Ordinal) -and
                -not $previous.ContainsKey($relative) -and -not $Files.Contains($relative) -and -not $importedSamples.ContainsKey($relative)) {
                throw "Unowned sample content must not be adopted or overwritten: $relative"
            }
            if ([IO.Path]::GetExtension($path) -cin @('.cs', '.asmdef', '.asmref', '.dll', '.rsp') -and
                -not $previous.ContainsKey($relative) -and -not $Files.Contains($relative) -and -not $importedSamples.ContainsKey($relative)) {
                throw "Unmanaged source input is present in the reusable host: $relative"
            }
        }
    }
    $manifest = [Collections.Generic.List[object]]::new()
    foreach ($entry in $Files.GetEnumerator()) {
        $path = Get-YLHostManagedPath $HostRecord $entry.Key
        $bytes = [byte[]]$entry.Value
        if ($EditorVersion.StartsWith('2022.3.', [StringComparison]::Ordinal) -and $entry.Key.EndsWith('.cs.meta', [StringComparison]::Ordinal)) {
            $bytes = Get-YLUnity2022ScriptMeta $bytes
        }
        $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
        $existing = if ([IO.File]::Exists($path)) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash } else { $null }
        if ($existing -and $existing -cne $hash -and (-not $previous.ContainsKey($entry.Key) -or
            ($existing -cne $previous[$entry.Key] -and -not (Test-YLUnityLegacyScriptMeta $path $EditorVersion $previous[$entry.Key] $existing)))) {
            throw "Host input was changed outside the producer; preserving it: $($entry.Key)"
        }
        if ($existing -cne $hash) {
            $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
            $temporary = $path + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
            [IO.File]::WriteAllBytes($temporary, $bytes)
            [IO.File]::Move($temporary, $path, $true)
        }
        $manifest.Add([ordered]@{ path = $entry.Key; sha256 = $hash })
    }
    # 先处理旧文件，再由内到外处理目录元数据；始终使用非递归删除。
    $removed = $previous.Keys | Where-Object { -not $Files.Contains($_) } | Sort-Object { ($_ -split '[/\\]').Length } -Descending
    foreach ($relative in $removed) {
        $path = Get-YLHostManagedPath $HostRecord $relative
        if (-not [IO.File]::Exists($path)) { continue }
        $existing = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        if ($existing -cne $previous[$relative] -and -not (Test-YLUnityLegacyScriptMeta $path $EditorVersion $previous[$relative] $existing)) {
            throw "Removed host input was changed externally; preserving it: $relative"
        }
        if ($path.EndsWith('.meta', [StringComparison]::OrdinalIgnoreCase) -and [IO.Directory]::Exists($path.Substring(0, $path.Length - 5))) {
            $directory = Get-YLHostManagedPath $HostRecord $relative.Substring(0, $relative.Length - 5)
            if ($relative -cnotmatch '^(Assets|PackageSources)/' -or
                [IO.File]::ReadAllText($path) -cnotmatch '(?m)^folderAsset: yes\r?$' -or
                [IO.Directory]::GetFileSystemEntries($directory).Length -ne 0) {
                $manifest.Add([ordered]@{ path = $relative; sha256 = $previous[$relative] })
                continue
            }
            [IO.Directory]::Delete($directory, $false)
        }
        [IO.File]::Delete($path)
    }
    $versionPath = Get-YLHostManagedPath $HostRecord 'ProjectSettings/ProjectVersion.txt'
    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($versionPath))
    if ([IO.File]::Exists($versionPath)) {
        if (-not [IO.File]::ReadAllLines($versionPath).Contains("m_EditorVersion: $EditorVersion")) { throw 'The reusable host has a different Unity project version.' }
    } else { [IO.File]::WriteAllText($versionPath, "m_EditorVersion: $EditorVersion`n", [Text.UTF8Encoding]::new($false)) }
    $state = [ordered]@{ schemaVersion = 1; purpose = 'YLTesting.HostInputs'; hostId = $HostRecord.id; inputHash = $Identity.sha256; files = $manifest.ToArray() }
    $temporary = $statePath + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    Write-YLTestJson -Path $temporary -Value $state
    [IO.File]::Move($temporary, $statePath, $true)
}

function Add-YLPlayerTimings([object] $Clock, [string] $Output) {
    $path = Join-Path $Output 'player-timings.jsonl'
    if (-not [IO.File]::Exists($path)) { return }
    try {
        foreach ($line in [IO.File]::ReadLines((Get-YLTestPath $path))) {
            $row = $line | ConvertFrom-Json -DateKind String
            if ($row.phase -cnotin @('Build', 'Run') -or $row.backend -cnotin @('Mono2x', 'IL2CPP') -or
                $row.elapsedMs -isnot [long] -or $row.elapsedMs -lt 0 -or $row.round -isnot [long] -or
                ($row.phase -ceq 'Build' -and $row.round -ne 0) -or ($row.phase -ceq 'Run' -and $row.round -lt 1)) {
                throw 'Invalid Player timing.'
            }
            $Clock.players.Add([ordered]@{ phase = $row.phase; backend = $row.backend; round = $row.round; elapsedMs = $row.elapsedMs })
        }
    } catch {
        # 中途退出可能留下半行，保留已完成的统计并显式标记缺口，避免覆盖原始测试失败原因。
        $Clock.playerTimingsIncomplete = $true
    }
}

# 影响编译或验收身份的宿主选项必须在首次发现前由 Unity 持久化。
function Test-YLUnityHostProfile([object] $HostRecord, [int] $InputHandler, [bool] $DisableDomainReload) {
    if ($InputHandler -ne 0) {
        $path = Get-YLHostManagedPath $HostRecord 'ProjectSettings/ProjectSettings.asset'
        if (-not [IO.File]::Exists($path) -or [IO.File]::ReadAllText($path) -cnotmatch "(?m)^  activeInputHandler: $InputHandler\r?$") {
            return $false
        }
    }
    if ($DisableDomainReload) {
        $path = Get-YLHostManagedPath $HostRecord 'ProjectSettings/EditorSettings.asset'
        if (-not [IO.File]::Exists($path)) { return $false }
        $settings = [IO.File]::ReadAllText($path)
        return ($settings -cmatch '(?m)^  m_EnterPlayModeOptionsEnabled: 1\r?$' -and
            $settings -cmatch '(?m)^  m_EnterPlayModeOptions: 1\r?$')
    }
    return $true
}

function Get-YLUnityPlayerPaths($HostRecord) {
    $root = Get-YLHostManagedPath $HostRecord 'P'
    if (-not [IO.Directory]::Exists($root)) { return }
    foreach ($entry in [IO.Directory]::GetFileSystemEntries($root)) {
        $name = [IO.Path]::GetFileName($entry)
        if ($name -in '.pinned','.git','.yl-workspace.json','.yl-owner.json','.lease') { throw "Protected Player root: $root" }
        if ($name -cmatch '^[0-9a-f]{8}$') { $entry }
    }
}

function Remove-YLUnityRunPlayers {
    param($Workspace, $HostRecord, $Run, [IO.FileStream] $HostLease, [IO.FileStream] $ReportPin, [string[]] $Previous)
    $fresh = @(Get-YLUnityPlayerPaths $HostRecord | Where-Object { $_ -notin $Previous })
    if (-not $fresh.Count -or [IO.Path]::Exists((Join-Path $HostRecord.path '.pinned'))) { return }
    $owned = Get-YLTestDirectory $Workspace $HostRecord.path
    $result = Get-YLTestDirectory $Workspace $Run.path
    if ($owned.kind -cne 'Host' -or $owned.id -cne $HostRecord.id -or $result.kind -cne 'Result' -or $result.id -cne $Run.id -or
        -not $HostLease.CanWrite -or $HostLease.Name -ine (Join-Path $owned.path '.lease')) { throw 'Player cleanup requires the original host, lease and result.' }

    # PlayerAcceptance 在结果根、模式目录或更深的子目录记录位置。只认本轮新建、且原始回执与归档相同的构建。
    $prefixes = @{
        'standalone-player-location.txt' = 'StandalonePlayer'; 'save-player-location.txt' = 'SavePlayer'
        'unity-json-player-location.txt' = 'UnityJsonPlayer'; 'ui-player-path.txt' = 'UIPlayer'
        'fsm-player-location.txt' = 'FsmPlayer'; 'movement2d-player-location.txt' = 'Movement2DPlayer'
    }
    $receipt = [ordered]@{ schemaVersion = 1; hostId = $owned.id; resultId = $result.id; removed = @(); status = 'Removed' }
    $handles = [Collections.Generic.List[IO.FileStream]]::new()
    try {
        Assert-YLUnityHostIdle $owned
        $allowPin = $null -ne $ReportPin -and $ReportPin.CanWrite -and $ReportPin.Name -ieq (Join-Path $result.path '.pinned')
        $files = @(Get-YLTestTreeFiles $result.path -ProtectNested -AllowRootPin:$allowPin)
        $targets = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($locator in $files) {
            $prefix = $prefixes[[IO.Path]::GetFileName($locator)]
            if (-not $prefix) { continue }
            $player = Get-YLTestPath ([IO.File]::ReadAllText($locator))
            if ($player -notin $fresh -or -not $targets.Add($player)) { throw "Ambiguous or pre-existing Player location: $locator" }
            $exe = if ($prefix -ceq 'UIPlayer') { 'UIAcceptance' } else { 'P' }
            $output = [IO.Path]::GetDirectoryName($locator)
            $log = if ($prefix -ceq 'UnityJsonPlayer') { 'player' } else { $prefix }
            $copies = @{}
            foreach ($round in 1,2) {
                if ($round -eq 2 -and $prefix -ceq 'UIPlayer') { break }
                $copies[(Join-Path $player "result-$round.json")] = Join-Path $output "$prefix-$round.json"
                $copies[(Join-Path $player "player-$round.log")] = Join-Path $output "$log-$round.log"
            }
            $directories = @("${exe}_Data", "${exe}_BackUpThisFolder_ButDontShipItWithYourGame", 'D3D12', 'MonoBleedingEdge')
            if ($prefix -cin 'UnityJsonPlayer','SavePlayer') { $directories += 'Store' }
            $names = @("$exe.exe",'UnityCrashHandler64.exe','UnityPlayer.dll','GameAssembly.dll','baselib.dll','WinPixEventRuntime.dll',
                '.fsm-owner.json','.movement2d-owner.json','.action-timing-owner.json','.pooling-owner.json','.overlap-owner.json','.reddot-owner.json')
            foreach ($entry in [IO.Directory]::GetFileSystemEntries($player)) {
                $name = [IO.Path]::GetFileName($entry)
                if ([IO.Directory]::Exists($entry)) {
                    if ($name -cnotin $directories) { throw "Unknown Player directory: $entry" }
                } elseif ($name -cnotin $names -and -not $copies.ContainsKey($entry)) { throw "Unknown Player file: $entry" }
            }
            foreach ($file in @(Get-YLTestTreeFiles $player -ProtectNested)) {
                $stream = [IO.File]::Open($file, 'Open', 'Read', 'Delete')
                $handles.Add($stream)
                if ($copies.ContainsKey($file)) {
                    $copy = Get-YLTestPath $copies[$file]
                    if (-not $stream.Length -or (Get-FileHash -InputStream $stream).Hash -cne (Get-FileHash -LiteralPath $copy).Hash) { throw "Player evidence mismatch: $copy" }
                    $copies.Remove($file)
                }
            }
            if ($copies.Count -or -not [IO.FileInfo]::new((Join-Path $player "$exe.exe")).Length -or
                -not [IO.FileInfo]::new((Join-Path $player 'UnityPlayer.dll')).Length -or
                -not [IO.Directory]::Exists((Join-Path $player "${exe}_Data"))) { throw "Incomplete Player or evidence: $player" }
        }
        if (-not $targets.Count) { throw 'No verified locator for the new Player output.' }
        foreach ($player in $targets) {
            $null = @(Get-YLTestTreeFiles $player -ProtectNested)
            [IO.Directory]::Delete($player, $true)
            $receipt.removed += $player
        }
    } catch {
        $receipt.status = 'CleanupFailed'
        $receipt['error'] = $_.Exception.Message
        throw
    } finally {
        foreach ($handle in $handles) { $handle.Dispose() }
        Write-YLTestJson -Path (Join-Path $result.path 'player-retention.json') -Value $receipt
    }
}

# 只有显式标记的自足窗口测试可以脱离资源构建夹具。选集仍从完整发现结果产生。
function Assert-YLWindowSelection([object[]] $Tests, [object[]] $Discovered) {
    $eligible = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($row in $Discovered) {
        if ($row.mode -ceq 'EditMode' -and $row.windowCase -eq $true) {
            $null = $eligible.Add($row.assembly + '|' + $row.fullName)
        }
    }
    foreach ($row in $Tests) {
        if ($row.mode -cne 'EditMode' -or -not $eligible.Contains($row.assembly + '|' + $row.fullName)) {
            throw 'Window requires self-contained EditMode tests with the YL.Window category.'
        }
    }
}

# 常规窗口用例与独立实拍共用图片和布局校验。
function Read-YLWindowCapturePair($Execution, [string] $Name, [string] $Test) {
    $image = Get-YLTestPath (Join-Path $Execution.output "$name.png")
    $layout = Get-YLTestPath (Join-Path $Execution.output "$name.json")
    if (-not [IO.File]::Exists($layout) -or -not [IO.File]::Exists($image) -or -not ([IO.FileInfo]$image).Length) {
        throw 'Missing window capture pair.'
    }
    $data = [IO.File]::ReadAllText($layout) | ConvertFrom-Json -DateKind String
    if ($data.pid -ne $Execution.process.pid -or $data.unityVersion -cne $Execution.response.unityVersion -or
        $data.width -lt 2 -or $data.height -lt 2 -or [string]::IsNullOrEmpty($data.windowType)) {
        throw 'Mismatched window capture identity.'
    }
    # 解码器有时能容忍截断，另核对 PNG 结尾的 IEND 块。
    $bytes = [IO.File]::ReadAllBytes($image)
    if ($bytes.Length -lt 12 -or [Convert]::ToHexString($bytes, $bytes.Length - 12, 12) -cne '0000000049454E44AE426082') {
        throw 'Invalid window PNG ending.'
    }
    $stream = [IO.MemoryStream]::new($bytes, $false)
    $decoded = $null
    try {
        $decoded = [Drawing.Image]::FromStream($stream, $false, $true)
        if ($decoded.RawFormat.Guid -ne [Drawing.Imaging.ImageFormat]::Png.Guid -or
            $decoded.Width -ne $data.width -or $decoded.Height -ne $data.height) { throw 'Invalid window PNG size or format.' }
    } finally {
        if ($decoded) { $decoded.Dispose() }
        $stream.Dispose()
    }
    return @{ test = $Test; image = $image; layout = $layout }
}

# UTF 的 XML 负责断言和总数。这里把每项清理记录、可选实拍与本进程关联。
function Read-YLWindowEvidence([object] $Execution, [object] $Selection, [switch] $Capture) {
    if ($Execution.process.isolatedDesktop -ne $true) { throw 'Window tests require an isolated Editor process.' }
    $remaining = [Collections.Generic.HashSet[string]]::new([string[]]$Selection.tests.fullName, [StringComparer]::Ordinal)
    $captures = [Collections.Generic.List[object]]::new()
    $progress = Get-YLTestPath (Join-Path $Execution.output 'progress.jsonl')
    foreach ($line in [IO.File]::ReadLines($progress)) {
        $event = $line | ConvertFrom-Json -DateKind String
        if ($event.phase -ceq 'WindowClean') {
            if (-not $remaining.Remove($event.fullName)) { throw 'Unknown or repeated window test.' }
        } elseif ($event.phase.StartsWith('Capture:', [StringComparison]::Ordinal)) {
            $name = $event.phase.Substring(8)
            if (-not $Capture -or $name -cnotmatch '^window-[0-9]{3,}-[A-Za-z0-9_-]+$' -or -not $remaining.Contains($event.fullName)) {
                throw 'Unexpected window capture.'
            }
            $captures.Add((Read-YLWindowCapturePair $Execution $name $event.fullName))
        }
    }
    if ($remaining.Count) { throw 'Incomplete window test cleanup.' }
    if ($Capture -and -not $captures.Count) { throw 'The selected tests produced no capture.' }
    return @{ cases = $Selection.tests.Count; progress = $progress; captures = $captures.ToArray() }
}

function Invoke-YLUnitySuite {
    param(
        [string] $Repository, [object] $Definition, [object] $EditorProfile,
        [string] $Unity, [string] $WorkspaceRoot, [string] $Action, [string] $Suite, [string] $Module,
        [int] $TimeoutSeconds, [string] $Selection, [string] $DOTweenArchive, [bool] $KeepArtifacts, [Collections.IDictionary] $Summary,
        [object] $SuiteClock = (New-YLTestClock), [switch] $InputSystemOnly, [bool] $KeepReport = $false,
        [string[]] $TestClass = @(), [string[]] $TestName = @(), [switch] $Window, [switch] $Capture
    )
    $focused = [bool]($TestClass.Count -or $TestName.Count)
    Set-YLTestPhase $SuiteClock 'Inputs'
    $packed = Get-YLPackedCatalogProfile -Module $Module -EditorProfile $EditorProfile
    $sources = Get-SelectedSources -Repository $Repository -Definition $Definition -Suite $Suite -EditorProfile $EditorProfile -Window:$Window
    $sessionScene = 'prepareSessionScene' -cin $Definition.PSObject.Properties.Name -and $Definition.prepareSessionScene
    $disableDomainReload = $Suite -ceq 'Special' -and 'disableDomainReload' -cin $Definition.PSObject.Properties.Name -and $Definition.disableDomainReload
    $desktop = $Window -or (Test-YLInteractiveSuite $Definition $Suite)
    $nativeSdk = if ('nativeSdk' -cin $Definition.PSObject.Properties.Name) { $Definition.nativeSdk } else { '' }
    if ($nativeSdk -isnot [string] -or $nativeSdk -cnotin @('', 'DOTween', 'HybridCLR')) { throw 'Unsupported native SDK; only explicit DOTween and HybridCLR profiles are accepted.' }
    $dotween = $nativeSdk -ceq 'DOTween'
    $hybridClr = $nativeSdk -ceq 'HybridCLR'
    $hybridSdk = $null
    $nativeTools = @($Unity)
    if ($dotween) {
        if ($Definition.nativeSdk -isnot [string] -or $Definition.nativeSdk -cne 'DOTween' -or $Module -cne 'DOTween' -or $Suite -cne 'Special' -or
            $Definition.nativeLayout -cne 'Framework' -or [string]::IsNullOrWhiteSpace($DOTweenArchive)) { throw 'PrerequisiteNotMet: DOTween native behavior requires its explicit approved Standard archive in the Framework module.' }
        $DOTweenArchive = Get-YLTestPath -Path $DOTweenArchive -ReadOnly
        $nativeTools += $DOTweenArchive
    } elseif ($DOTweenArchive) { throw 'An ordinary native module cannot deploy a DOTween SDK.' }
    if ($hybridClr) {
        if ($Module -cnotin @('HybridCLR', 'ResourceAddressablesHybridCLR') -or $Suite -cne 'Special' -or $Definition.nativeLayout -cne 'Framework' -or
            ('com.kano.ylframework.hybridclr' -cnotin @($Definition.packageInputs))) { throw 'PrerequisiteNotMet: HybridCLR SDK requires its explicit Special Framework integration module and package.' }
        $hybridSdk = Get-YLIntegrationHybridSdk -Repository $Repository
    }
    $profile = Get-YLTestProfile $Definition $Suite $Module $EditorProfile $Repository -InputSystemOnly:$InputSystemOnly
    if ($desktop) { . (Join-Path $PSScriptRoot 'Common/WindowLayout.ps1') }
    if ($Window) {
        $profile += '-Window'
        if ($Capture) { $profile += '-Capture' }
    }
    $addressablesVersion = if ($Definition.nativeLayout -ceq 'Framework') { Get-YLUnityAddressablesVersion $EditorProfile } else { $null }
    $identity = Get-YLTestInputIdentity -Repository $Repository -Paths $sources.inputs -ConfigurationHash $sources.configurationHash -Toolchain $nativeTools -Profile $profile
    Set-YLTestPhase $SuiteClock 'StageHost'
    $workspace = Initialize-YLTestWorkspace -WorkspaceRoot $WorkspaceRoot -Repository $Repository
    $repositoryKey = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Repository.ToLowerInvariant()))).Substring(0, 12)
    $hostKey = "Unity-$($EditorProfile.version)-$Suite-$Module-$repositoryKey"
    if ($addressablesVersion) { $hostKey += '-AA' + $addressablesVersion }
    if ($packed) { $hostKey += $packed.keySuffix }
    if ($dotween) { $hostKey += '-SdkInitializeOnce' }
    if ($hybridClr) { $hostKey += '-HybridClrGitSdk' }
    $hasSamples = 'sampleInputs' -cin $Definition.PSObject.Properties.Name -and @($Definition.sampleInputs).Count -gt 0
    if ($hasSamples) { $hostKey += '-Samples-' + $identity.sha256 }
    if ($sessionScene) { $hostKey += '-SessionScenes' }
    if ($InputSystemOnly) { $hostKey += '-InputSystemOnly' }
    if ($desktop) { $hostKey += '-Desktop' }
    $fullHostKey = $hostKey
    $shortHost = $hasSamples -or ('shortHostKey' -cin $Definition.PSObject.Properties.Name -and $Definition.shortHostKey)
    if ($shortHost) {
        $keyHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($hostKey)))
        $hostKey = 'R' + $keyHash.Substring(0, 6)
    }
    $newHost = ![IO.Path]::Exists((Join-Path $workspace.root "Hosts/$hostKey"))
    $hostRecord = New-YLTestDirectory -Workspace $workspace -Kind Host -Key $hostKey
    $hostLease = Lock-YLTestDirectory -Workspace $workspace -Path $hostRecord.path
    $run = $null
    $runLease = $null
    $reportPin = $previousPlayers = $null
    $Summary['profile'] = $profile
    $Summary['host'] = [ordered]@{ path = $hostRecord.path; id = $hostRecord.id; created = $newHost
        libraryReused = [IO.Directory]::Exists((Join-Path $hostRecord.path 'Library')); retention = 'Reusable' }
    $Summary['unity'] = [ordered]@{ executable = $Unity; requestedVersion = $EditorProfile.version; actualVersion = $null; execution = 'Unity Editor EditMode/PlayMode' }
    try {
        if ($shortHost) {
            $keyReceipt = Join-Path $hostRecord.path '.yl-host-key.json'
            if ([IO.File]::Exists($keyReceipt)) {
                $receipt = [IO.File]::ReadAllText($keyReceipt) | ConvertFrom-Json -DateKind String
                if ($receipt.hostId -isnot [string] -or $receipt.fullKey -isnot [string] -or
                    $receipt.hostId -cne $hostRecord.id -or $receipt.fullKey -cne $fullHostKey) { throw 'The short host key collided with a different exact identity.' }
            } else {
                if ([IO.Directory]::Exists((Join-Path $hostRecord.path 'Assets'))) { throw 'Do not adopt a short host without its original key receipt.' }
                Write-YLTestJson -Path $keyReceipt -Value @{ hostId = $hostRecord.id; fullKey = $fullHostKey }
            }
        }
        Assert-YLUnityHostIdle $hostRecord
        $resultKey = "$Action-$Suite-$Module-$($EditorProfile.version)"
        if ($focused) { $resultKey += '-Focused' }
        $run = New-YLTestDirectory -Workspace $workspace -Kind Result -Key $resultKey
        $runLease = Lock-YLTestDirectory -Workspace $workspace -Path $run.path
        $Summary['ownerId'] = $run.id
        $Summary['summary'] = Join-Path $run.path 'summary.json'
        $Summary['status'] = 'Failed'
        if ($KeepArtifacts -or $KeepReport) {
            $message = if ($KeepArtifacts) { 'Explicit KeepArtifacts retention.' } else { 'Explicit KeepReport retention.' }
            $reportPin = [IO.File]::Open((Join-Path $run.path '.pinned'), 'CreateNew', 'Write', 'Read')
            $reportPin.Write([Text.Encoding]::UTF8.GetBytes($message))
            $reportPin.Flush()
        }
        if ($Action -ceq 'Run' -and -not $KeepArtifacts -and -not [IO.Path]::Exists((Join-Path $hostRecord.path '.pinned'))) {
            try { $previousPlayers = @(Get-YLUnityPlayerPaths $hostRecord) }
            catch { [Console]::Error.WriteLine('Player cleanup disabled: ' + $_.Exception.Message) }
        }
        $sdk = $null
        if ($dotween) {
            $sdk = Get-YLIntegrationDotweenSdk -Repository $Repository -Archive $DOTweenArchive -OwnedSdkRoot (Join-Path $run.path 'ApprovedSdk')
            $Summary['sdk'] = @{ mode = 'Required'; version = $sdk.version; archiveSha256 = $sdk.archiveSha256; assemblySha256 = $sdk.assemblySha256; sdkDeployed = $true; defineEnabled = $true }
        }
        if ($hybridClr) {
            $Summary['sdk'] = @{ source = 'Git'; version = $hybridSdk.version; declaration = $hybridSdk.declaration; revision = $hybridSdk.revision; nativeInstallation = 'NotRun' }
        }
        $ids = if ('packageInputs' -cin $Definition.PSObject.Properties.Name) { @($Definition.packageInputs) } else { @('com.kano.ylframework') }
        $productPackages = @(Get-YLUpmPackages -Repository $Repository -Ids $ids)
        $catalog = Read-YLPackageCatalog
        $files = [ordered]@{}
        foreach ($relative in $sources.hostInputs) {
            if ($relative -ceq 'Tools/Testing/WindowCapture.cs') {
                $files['Assets/Tests/YLFramework/Infrastructure/Editor/WindowCapture.cs'] = [IO.File]::ReadAllBytes((Join-Path $Repository $relative))
                continue
            }
            if ($Module -ceq 'AnalyzerSource') {
                # Unity 会清理 Temp。只在独立作者宿主的 Tools 目录保存源码副本和构建回执。
                if ($relative -ceq 'Temp/YLFramework.Analyzers/build-info.json') {
                    $files['Tools/YLFramework.Analyzers/build-info.json'] = [IO.File]::ReadAllBytes((Join-Path $Repository $relative))
                    continue
                }
                if ($relative.StartsWith('Tools/YLFramework.Analyzers/', [StringComparison]::Ordinal)) {
                    $files[$relative] = [IO.File]::ReadAllBytes((Join-Path $Repository $relative))
                    continue
                }
            }
            if ((-not $relative.StartsWith('Assets/', [StringComparison]::Ordinal) -and
                -not $relative.StartsWith('PackageSources/', [StringComparison]::Ordinal)) -or
                ($Definition.nativeLayout -ceq 'Slice' -and $relative -cin $Definition.assemblyMetadata)) { continue }
            $target = $relative
            if ($Definition.nativeLayout -ceq 'Slice' -and $relative.StartsWith('PackageSources/', [StringComparison]::Ordinal)) {
                $prefix = 'PackageSources/com.kano.ylframework/'
                if (-not $relative.StartsWith($prefix, [StringComparison]::Ordinal)) { throw 'A source-slice host only supports explicitly selected main-package inputs.' }
                $target = 'Assets/YLFramework/' + $relative.Substring($prefix.Length)
            }
            $files[$target] = [IO.File]::ReadAllBytes((Join-Path $Repository $relative))
            if ($Definition.nativeLayout -ceq 'Framework' -and $relative.StartsWith('Assets/Tests/', [StringComparison]::Ordinal) -and $relative.EndsWith('.asmdef', [StringComparison]::Ordinal)) {
                $assembly = [Text.Encoding]::UTF8.GetString($files[$target]) | ConvertFrom-Json -AsHashtable -DateKind String
                if ($assembly['name'] -is [string] -and $assembly['name'] -cmatch '\.Tests(?:\.|$)') {
                    $projected = Get-YLNativeTestAssembly -Assembly $assembly -PackageIds @($productPackages.id) -Catalog $catalog
                    $files[$target] = [Text.UTF8Encoding]::new($false).GetBytes((ConvertTo-Json -InputObject $projected -Depth 25))
                }
            }
        }
        foreach ($relative in @($Definition.assemblyMetadata | Where-Object { $Definition.nativeLayout -ceq 'Slice' })) {
            $assembly = [IO.File]::ReadAllText((Join-Path $Repository $relative)) | ConvertFrom-Json -AsHashtable -DateKind String
            $assembly['overrideReferences'] = $true
            $assembly['autoReferenced'] = $false
            if ($relative.Contains('/Runtime/')) {
                $assembly['references'] = @('UnityEngine.UI')
                $assembly['precompiledReferences'] = @()
            } else {
                $assembly['references'] = @('YLFramework.Runtime', 'UnityEngine.UI', 'UnityEngine.TestRunner')
                if ($relative.Contains('/EditMode/')) { $assembly['references'] += 'UnityEditor.TestRunner' }
                $assembly['precompiledReferences'] = @('nunit.framework.dll')
                $null = $assembly.Remove('optionalUnityReferences')
                $assembly['defineConstraints'] = @('UNITY_INCLUDE_TESTS')
            }
            $target = $relative
            if ($relative.StartsWith('PackageSources/com.kano.ylframework/', [StringComparison]::Ordinal)) { $target = 'Assets/YLFramework/' + $relative.Substring('PackageSources/com.kano.ylframework/'.Length) }
            $files[$target] = [Text.UTF8Encoding]::new($false).GetBytes((ConvertTo-Json -InputObject $assembly -Depth 15))
        }
        $dependencies = [ordered]@{
            'com.unity.test-framework' = $EditorProfile.testFramework
            'com.unity.ugui' = $EditorProfile.ugui
            'com.unity.modules.jsonserialize' = '1.0.0'
        }
        if ($Definition.nativeLayout -ceq 'Framework') {
            $dependencies['com.unity.addressables'] = $addressablesVersion
            $packageInputs = @(Get-YLUnityPackageInputs -EditorProfile $EditorProfile)
            $projectManifest = [IO.File]::ReadAllText((Join-Path $Repository $packageInputs[0])) | ConvertFrom-Json -DateKind String
            foreach ($dependency in $projectManifest.dependencies.PSObject.Properties | Where-Object { $_.Name.StartsWith('com.unity.modules.', [StringComparison]::Ordinal) }) {
                $dependencies[$dependency.Name] = $dependency.Value
            }
            $projectLock = [IO.File]::ReadAllText((Join-Path $Repository $packageInputs[1])) | ConvertFrom-Json -DateKind String
            $dependencies['com.unity.nuget.newtonsoft-json'] = $projectLock.dependencies.'com.unity.nuget.newtonsoft-json'.version
            foreach ($id in @(if ('nativeUnityPackages' -cin $Definition.PSObject.Properties.Name) { $Definition.nativeUnityPackages })) {
                if ($id -isnot [string] -or $id -cne 'com.unity.inputsystem') { throw 'Unsupported native Unity package; only the explicit Input System consumer is approved.' }
                $declared = $projectManifest.dependencies.$id
                $locked = $projectLock.dependencies.$id
                if ($declared -isnot [string] -or $declared -cnotmatch '^\d+\.\d+\.\d+$' -or
                    $locked.source -isnot [string] -or $locked.source -cne 'registry' -or
                    $locked.version -isnot [string] -or $locked.version -cne $declared) { throw "PrerequisiteNotMet: native Unity package declaration and target lock must match: $id" }
                $dependencies[$id] = $declared
            }
        }
        $manifest = @{ dependencies = $dependencies }
        foreach ($package in $productPackages) {
            $manifest.dependencies[$package.id] = 'file:../' + $package.relative
        }
        if ($hybridClr) { $manifest.dependencies['com.code-philosophy.hybridclr'] = $hybridSdk.declaration }
        $files['Packages/manifest.json'] = [Text.UTF8Encoding]::new($false).GetBytes((ConvertTo-Json -InputObject $manifest -Depth 8))
        if ($dotween) {
            foreach ($relative in $sdk.files.Keys) { $files['Assets/Plugins/Demigiant/DOTween/' + $relative] = [IO.File]::ReadAllBytes((Join-Path $sdk.root $relative)) }
        }
        Sync-YLUnityHost -HostRecord $hostRecord -Files $files -Identity $identity -EditorVersion $EditorProfile.version
        if ($packed) {
            $Summary.host['fullKey'] = $fullHostKey
            $Summary['packedCatalog'] = [ordered]@{
                category = $Definition.category; buildTarget = 'Win64'; expectedEncoding = $packed.expectedEncoding
                scriptingDefines = @(if ($packed.define) { $packed.define }); settings = $null; evidence = $null
            }
            if ($packed.define) { $Summary.packedCatalog.settings = Initialize-YLPackedBinarySettings -HostRecord $hostRecord }
        }
        if ($dotween) {
            $settings = Get-YLHostManagedPath $hostRecord 'ProjectSettings/ProjectSettings.asset'
            $created = -not [IO.File]::Exists($settings)
            if ($created) {
                # Initial settings become Unity-managed output, not a fixed source file to overwrite after every run.
                $stream = [IO.File]::Open($settings, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read)
                try {
                    $seed = [Text.Encoding]::UTF8.GetBytes("%YAML 1.1`n%TAG !u! tag:unity3d.com,2011:`n--- !u!129 &1`nPlayerSettings:`n  m_ObjectHideFlags: 0`n  serializedVersion: 26`n  scriptingDefineSymbols:`n    Standalone: DOTWEEN`n")
                    $stream.Write($seed, 0, $seed.Length)
                } finally { $stream.Dispose() }
            }
            $Summary['sdkInitialization'] = @{ settings = $settings; created = $created; lifecycle = 'InitializeOnceThenUnityManaged' }
        }

        function Confirm-NativeDiscovery([object] $DiscoveryResponse) {
            Set-YLTestPhase $SuiteClock 'VerifySelection'
            $fresh = Get-SelectedSources -Repository $Repository -Definition $Definition -Suite $Suite -EditorProfile $EditorProfile -Window:$Window
            $sourceRecheck = Get-YLTestInputIdentity -Repository $Repository -Paths $fresh.inputs -ConfigurationHash $fresh.configurationHash -Toolchain $nativeTools -Profile $profile
            if ($sourceRecheck.sha256 -cne $identity.sha256) { throw 'Source inputs drifted during Unity discovery.' }
            $artifacts = @((Join-Path $hostRecord.path 'Packages/manifest.json'), (Join-Path $hostRecord.path 'Packages/packages-lock.json')) + @($DiscoveryResponse.compiledInputs)
            $effective = Complete-YLTestInputIdentity -Baseline $identity -Artifacts $artifacts
            $actualSelection = New-YLTestSelection -InputIdentity $effective -Tests $DiscoveryResponse.tests
            Assert-YLUnitySelectionModes -Selection $actualSelection -Definition $Definition -Suite $Suite
            if ("required${Suite}Categories" -cin $Definition.PSObject.Properties.Name) {
                Assert-YLRequiredCategories $Definition $Suite $DiscoveryResponse.selectedCategories
            }
            $Summary['inputIdentity'] = $effective
            $actualSelection = Select-YLTestFocus $actualSelection -TestClass $TestClass -TestName $TestName
            if ($Window) { Assert-YLWindowSelection $actualSelection.tests $DiscoveryResponse.tests }
            if ($Selection) {
                $saved = [IO.File]::ReadAllText((Get-YLTestPath $Selection)) | ConvertFrom-Json -DateKind String
                Assert-YLSavedSelection $saved $actualSelection
            }
            $Summary['selection'] = Join-Path $run.path 'selection.json'
            Write-YLTestJson -Path $Summary.selection -Value $actualSelection
            return $actualSelection
        }

        function Read-NativeResponse([object] $Request) {
            $response = [IO.File]::ReadAllText((Join-Path $Request.output 'response.json')) | ConvertFrom-Json -DateKind String
            Assert-YLUnityResponseIdentity -Response $response -Request $request -UnityVersion $EditorProfile.version
            if ('playerTimingsIncomplete' -cin $response.PSObject.Properties.Name -and $response.playerTimingsIncomplete) {
                $SuiteClock.playerTimingsIncomplete = $true
            }
            if ($hybridClr) { $null = Get-YLIntegrationHybridSdk -Repository $hostRecord.path }
            $Summary.unity.actualVersion = $response.unityVersion
            if ($addressablesVersion) {
                $actualLock = [IO.File]::ReadAllText((Join-Path $hostRecord.path 'Packages/packages-lock.json')) | ConvertFrom-Json -AsHashtable -DateKind String
                $Summary['addressables'] = Assert-YLUnityAddressablesVersion -ExpectedVersion $addressablesVersion -Lock $actualLock -Response $response
                $Summary['scriptableBuildPipeline'] = Assert-YLUnityScriptableBuildPipelineVersion -ExpectedVersion (Get-YLUnityScriptableBuildPipelineVersion $EditorProfile) -Lock $actualLock -Response $response
            }
            if ($response.isBatchMode -isnot [bool] -or $response.isBatchMode -eq $desktop) { throw 'The actual Editor desktop/batch mode differs from the explicit host profile.' }
            $Summary.unity['isBatchMode'] = $response.isBatchMode
            $Summary.unity['testFrameworkVersion'] = $response.testFrameworkVersion
            $Summary['runtimeReferences'] = @($response.runtimeReferences)
            if ($Request.action -ceq 'Discover') {
                $Summary['excludedCategories'] = @($Definition.excludedCategories)
                $Summary['excludedTests'] = @($response.excludedTests)
                $Summary['graphics'] = [bool]$Definition.graphics
            }
            return $response
        }

        function New-NativeRequest([string] $Operation, [object[]] $Tests = @(), [string] $Mode = '', [string] $FirstMode = '',
            [scriptblock] $MayPublish) {
            $output = Join-Path $run.path $(if ($Mode) { "$Operation-$Mode" } else { $Operation })
            $null = [IO.Directory]::CreateDirectory($output)
            $prepareContent = $Operation -ceq 'Run' -and -not $Window
            $request = [ordered]@{
                schemaVersion = 1; hostId = $hostRecord.id; workspaceId = $workspace.id; resultId = $run.id
                expectedUnityVersion = $EditorProfile.version; inputHash = $identity.sha256
                action = $Operation; firstMode = $FirstMode; category = $Definition.category; assemblies = @($Definition.assemblies)
                samples = @(if ('sampleInputs' -cin $Definition.PSObject.Properties.Name) { $Definition.sampleInputs })
                excludedCategories = @($Definition.excludedCategories); sortingLayer = $Definition.sortingLayer; output = $output; tests = $Tests
                disableDomainReload = $disableDomainReload
                inputSystemOnly = [bool]$InputSystemOnly
                prepareSceneTemplates = ('prepareSceneTemplates' -cin $Definition.PSObject.Properties.Name -and $Definition.prepareSceneTemplates)
                prepareSessionScene = ($sessionScene -and $Mode -cne 'PlayMode')
                prepareAddressablesContent = ($prepareContent -and 'prepareAddressablesContent' -cin $Definition.PSObject.Properties.Name -and $Definition.prepareAddressablesContent)
                prepareAddressablesConsumerContent = ($prepareContent -and 'prepareAddressablesConsumerContent' -cin $Definition.PSObject.Properties.Name -and $Definition.prepareAddressablesConsumerContent)
                prepareCoreContent = ($prepareContent -and 'prepareCoreContent' -cin $Definition.PSObject.Properties.Name -and $Definition.prepareCoreContent)
                prepareLocalizationContent = (-not $Window -and 'prepareLocalizationContent' -cin $Definition.PSObject.Properties.Name -and $Definition.prepareLocalizationContent)
                interactiveDesktop = $desktop
                focused = $focused
                windowRun = [bool]$Window
                capture = [bool]$Capture
            }
            $requestPath = Join-Path $output 'request.json'
            # 运行中的 Editor 只读取发布完毕的首模式请求。
            Write-YLTestJson -Path ($requestPath + '.tmp') -Value $request
            # 校验和序列化可能跨过截止时间。只在原进程仍有预算时发布，超时或取消由进程观察器判定。
            if ($null -ne $MayPublish -and -not (& $MayPublish)) {
                [IO.File]::Delete($requestPath + '.tmp')
                return
            }
            [IO.File]::Move($requestPath + '.tmp', $requestPath)
            return $request
        }

        function Invoke-NativeOperation([string] $Operation, [object[]] $Tests = @(), [string] $Mode = '', [string] $FirstMode = '') {
            Set-YLTestPhase $SuiteClock ($Operation + $Mode)
            $request = New-NativeRequest $Operation $Tests $Mode $FirstMode
            $requestPath = Join-Path $request.output 'request.json'
            $output = $request.output
            $onPoll = $null
            if ($FirstMode) {
                # 定向请求的实际首模式在发现之后才确定，合并日志随 Discover 保存。
                if (-not $focused) {
                    $output = Join-Path $run.path "Run-$FirstMode"
                    $null = [IO.Directory]::CreateDirectory($output)
                }
                $handoff = @{ discovery = $request; mode = $FirstMode; next = $null; error = $null }
                $onPoll = {
                    param([scriptblock] $MayPublish)
                    if ($handoff.next -or $handoff.error -or -not [IO.File]::Exists((Join-Path $handoff.discovery.output 'ready'))) { return }
                    try {
                        $discovery = Read-NativeResponse $handoff.discovery
                        $handoff.selection = Confirm-NativeDiscovery $discovery
                        # 定向筛选可能只剩 PlayMode。继续使用已发现测试的进程。
                        $handoff.mode = @($handoff.selection.tests.mode | Sort-Object -Unique)[0]
                        $leaves = @($handoff.selection.tests | Where-Object mode -CEQ $handoff.mode)
                        if ($null -eq $MayPublish) { throw 'Missing first-mode publication guard.' }
                        $handoff.next = New-NativeRequest -Operation Run -Mode $handoff.mode -Tests $leaves -MayPublish $MayPublish
                        if ($handoff.next) { Set-YLTestPhase $SuiteClock ('Run' + $handoff.mode) }
                    } catch {
                        $handoff.error = $_
                        Write-YLTestJson -Path (Join-Path $handoff.discovery.output 'rejected') -Value @{ rejected = $true }
                    }
                }
            }
            $unityLog = Join-Path $output 'unity.log'
            try {
                $arguments = @(if ($desktop) { '-ylTestInteractive' } else { '-batchmode' })
                if (-not $Definition.graphics) { $arguments += '-nographics' }
                # 状态机在选择变化和退出时写入固定偏好键，必须在首次加载程序集前隔离。
                if ($Definition.packageInputs -contains 'com.kano.ylframework.state-machine') {
                    $arguments += '-ylSessionPreferences'
                }
                if ($packed) {
                    if ($packed.define) { $null = Initialize-YLPackedBinarySettings -HostRecord $hostRecord }
                    $arguments += @('-buildTarget', 'Win64')
                }
                $arguments += @('-projectPath', $hostRecord.path, '-executeMethod', 'YLFramework.Testing.Editor.YLTestEntry.Execute',
                    '-ylTestRequest', $requestPath, '-logFile', $unityLog)
                # 每次非批处理启动都可能写回共享布局，包括独立执行的发现与原生输入专项。
                if ($desktop) {
                    # 本次快照或恢复失败时，不能沿用上一次的成功标记。
                    $null = $Summary.Remove('windowLayout')
                    $layout = Get-YLWindowLayoutSnapshot -Project $hostRecord.path -Version $EditorProfile.version
                }
                try {
                    $fact = Invoke-TestingProcess -Exe $Unity -Arguments $arguments -CleanupOwnedUnityHub:$desktop -OnPoll $onPoll
                } finally {
                    if ($desktop) { $Summary['windowLayout'] = Restore-YLWindowLayout -Snapshot $layout }
                    if ($FirstMode -and $handoff.error) { throw $handoff.error }
                }
                $verified = $null
                if ($FirstMode) {
                    if (-not $handoff.next) { throw 'The native host exited before the first mode was approved.' }
                    $request = $handoff.next
                    $output = $request.output
                    $verified = $handoff.selection
                }
                $response = Read-NativeResponse $request
                return [pscustomobject]@{ response = $response; process = $fact; output = $output; log = $unityLog; selection = $verified }
            } finally {
                if ($Operation -ceq 'Run' -or $FirstMode) {
                    if ($FirstMode -and $handoff.next) { $output = $handoff.next.output }
                    Add-YLPlayerTimings $SuiteClock $output
                    $Summary['xml'] = @($Summary.xml + @(@('EditMode', 'PlayMode') | ForEach-Object { Join-Path $output "results-$_.xml" } | Where-Object { [IO.File]::Exists($_) }) | Select-Object -Unique)
                }
            }
        }

        if ('sampleInputs' -cin $Definition.PSObject.Properties.Name -and @($Definition.sampleInputs).Count -gt 0) {
            $prepared = Invoke-NativeOperation -Operation PrepareSamples
            if ($prepared.response.status -cne 'Prepared') { throw 'The declared package samples were not prepared.' }
            $sampleRoot = Get-YLHostManagedPath $hostRecord 'Assets/Samples'
            $sampleFiles = @(Get-YLTestTreeFiles $sampleRoot | ForEach-Object {
                @{ path = [IO.Path]::GetRelativePath($hostRecord.path, $_).Replace('\', '/'); sha256 = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash }
            })
            if ($sampleFiles.Count -eq 0) { throw 'No files were imported for the declared samples.' }
            $sampleReceiptPath = Join-Path $hostRecord.path '.yl-samples.json'
            if ([IO.File]::Exists($sampleReceiptPath)) {
                $recorded = [IO.File]::ReadAllText($sampleReceiptPath) | ConvertFrom-Json -AsHashtable -DateKind String
                $recordedFiles = @{}
                foreach ($item in $recorded['files']) { $recordedFiles.Add($item['path'], $item['sha256']) }
                if ($recordedFiles.Count -ne $sampleFiles.Count) { throw 'A reused sample import changed its owned file set.' }
                foreach ($item in $sampleFiles) {
                    if (-not $recordedFiles.ContainsKey($item.path) -or $recordedFiles[$item.path] -cne $item.sha256) { throw 'A reused sample import changed its owned content.' }
                }
            } else {
                Write-YLTestJson -Path $sampleReceiptPath -Value @{
                    schemaVersion = 1; purpose = 'YLTesting.Samples'; hostId = $hostRecord.id; inputHash = $identity.sha256; files = $sampleFiles
                }
            }
        }
        $inputHandler = if ($InputSystemOnly) { 1 } elseif ($Module -cin 'Core','CoreUIPlayer') { 2 } else { 0 }
        if (-not (Test-YLUnityHostProfile $hostRecord $inputHandler $disableDomainReload)) {
            # 两种选项用同一次准备。已符合条件的热宿主不增加 Editor 进程。
            $null = Invoke-NativeOperation -Operation PrepareInput
            if (-not (Test-YLUnityHostProfile $hostRecord $inputHandler $disableDomainReload)) {
                throw 'The owned Unity host did not persist its required input and Play Mode settings before discovery.'
            }
        }
        # 交互桌面、外部 SDK 与样例导入保留各自的独立发现周期。
        $firstMode = ''
        if ($Action -ceq 'Run' -and -not (($desktop -and -not $Window) -or $nativeSdk -or $hasSamples)) {
            $firstMode = @(Get-YLUnityExpectedModes $Definition $Suite | Sort-Object -Unique)[0]
        }
        $discovered = Invoke-NativeOperation -Operation Discover -FirstMode $firstMode
        $actualSelection = if ($firstMode) { $discovered.selection } else { Confirm-NativeDiscovery $discovered.response }
        $effective = $actualSelection.inputIdentity
        if ($firstMode) { $firstMode = @($actualSelection.tests.mode | Sort-Object -Unique)[0] }
        if ($Action -ceq 'Run') {
            $modes = @(foreach ($mode in @($actualSelection.tests.mode | Sort-Object -Unique)) {
                $execution = if ($mode -ceq $firstMode) {
                    $discovered
                } else {
                    $modeTests = @($actualSelection.tests | Where-Object { $_.mode -ceq $mode })
                    Invoke-NativeOperation -Operation Run -Tests $modeTests -Mode $mode
                }
                Set-YLTestPhase $SuiteClock ('Verify' + $mode)
                if ($execution.response.status -cne 'Passed') { throw 'Native execution was not an ordinary test pass.' }
                $fresh = Get-SelectedSources -Repository $Repository -Definition $Definition -Suite $Suite -EditorProfile $EditorProfile -Window:$Window
                $currentTools = @($nativeTools) + @((Join-Path $hostRecord.path 'Packages/manifest.json'), (Join-Path $hostRecord.path 'Packages/packages-lock.json')) + @($execution.response.compiledInputs)
                $current = Get-YLTestInputIdentity -Repository $Repository -Paths $fresh.inputs -ConfigurationHash $fresh.configurationHash -Toolchain $currentTools -Profile $profile
                if ($current.sha256 -cne $effective.sha256) {
                    $Summary['inputDrift'] = @{
                        mode = $mode
                        expectedHash = $effective.sha256; actualHash = $current.sha256
                        expectedProfile = $effective.profile; actualProfile = $current.profile
                        expectedRepository = $effective.repository; actualRepository = $current.repository
                        sources = @(Compare-Object -ReferenceObject @($effective.files | ForEach-Object { [pscustomobject]$_ }) -DifferenceObject @($current.files | ForEach-Object { [pscustomobject]$_ }) -Property path, sha256 -CaseSensitive | Select-Object path, sha256, SideIndicator)
                        toolchain = @(Compare-Object -ReferenceObject @($effective.toolchain | ForEach-Object { [pscustomobject]$_ }) -DifferenceObject @($current.toolchain | ForEach-Object { [pscustomobject]$_ }) -Property path, sha256 -CaseSensitive | Select-Object path, sha256, SideIndicator)
                    }
                }
                $result = Read-YLTestXml -Path (Join-Path $execution.output "results-$mode.xml") -Selection $actualSelection `
                    -InputIdentity $current -Mode $mode -ProcessResult $execution.process -AllowOwnedUnityHubCleanup:$desktop
                if ($Window) {
                    $Summary['windowEvidence'] = Read-YLWindowEvidence $execution $actualSelection -Capture:$Capture
                }
                if ($Module -ceq 'CoreUIPlayer') {
                    $observation = Read-YLPackageEvidenceJson (Join-Path $execution.output 'UIPlayer-process.json')
                    $player = Read-YLPackageEvidenceJson (Join-Path $execution.output 'UIPlayer-1.json')
                    $log = Get-YLTestPath (Join-Path $execution.output 'UIPlayer-1.log')
                    Assert-YLUIPlayerEvidence -Process $observation -Report $player -Log ([IO.File]::ReadAllLines($log)) `
                        -ResultId $run.id -UnityVersion $EditorProfile.version
                    if ($execution.process.isolatedDesktop -ne $true) { throw 'Debugger UI requires an isolated host.' }
                    $debugger = Assert-YLDebuggerWindowEvidence -Directory (Join-Path $execution.output 'Debugger') `
                        -Player $player -Log ([IO.File]::ReadAllLines($log))
                    $Summary['uiPlayer'] = [ordered]@{ process = $observation; report = $player; log = $log; debugger = $debugger }
                }
                if ($packed) { $Summary.packedCatalog.evidence = Read-YLPackedCatalogEncoding -Log $execution.log -Packed $packed -AddressablesVersion $addressablesVersion }
                $result
            })
            $total = ($modes | Measure-Object -Property total -Sum).Sum
            $Summary['testResult'] = [ordered]@{ status = 'Passed'; total = $total; passed = $total; failed = 0; skipped = 0; modes = @($modes) }
        }
        if ($dotween) {
            $null = Get-YLIntegrationDotweenSdk -Repository $Repository -Archive $DOTweenArchive -OwnedSdkRoot $sdk.root
            $null = Get-YLIntegrationDotweenSdk -Repository $Repository -Archive $DOTweenArchive -OwnedSdkRoot (Join-Path $hostRecord.path 'Assets/Plugins/Demigiant/DOTween')
        }
        $Summary['status'] = if ($Action -ceq 'Run') { 'Passed' } else { 'Completed' }
    } catch {
        $Summary['reason'] = $_.Exception.Message
        throw
    } finally {
        try {
            if ($null -ne $run) {
                $Summary['timings'] = Complete-YLTestClock $SuiteClock
                $Summary['endUtc'] = [DateTime]::UtcNow.ToString('o')
                Write-YLTestJson -Path $Summary.summary -Value $Summary
                if ($Summary.status -ceq 'Passed' -and $null -ne $previousPlayers) {
                    try { Remove-YLUnityRunPlayers $workspace $hostRecord $run $hostLease $reportPin $previousPlayers }
                    catch { [Console]::Error.WriteLine('Player cleanup failed: ' + $_.Exception.Message) }
                }
            }
        } finally {
            if ($null -ne $reportPin) { $reportPin.Dispose() }
            if ($null -ne $runLease) { $runLease.Dispose() }
            $hostLease.Dispose()
        }
        if ($null -ne $run) {
            $null = Invoke-YLTestRotation -Workspace $workspace -Key $run.key
        }
    }
}
