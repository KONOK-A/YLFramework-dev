#requires -Version 7.6
#requires -PSEdition Core
[CmdletBinding(DefaultParameterSetName = 'Prepare')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Prepare')]
    [Parameter(Mandatory, ParameterSetName = 'Run')]
    [ValidateSet('Prepare', 'Baseline', 'Online', 'Offline', IgnoreCase = $false)]
    [string] $Action,

    [Parameter(Mandatory, ParameterSetName = 'Prepare')]
    [ValidateSet('Unity2022', 'Unity6', IgnoreCase = $false)]
    [string] $Profile,

    [Parameter(Mandatory, ParameterSetName = 'Prepare')]
    [ValidateSet('Plain', 'Encrypted', IgnoreCase = $false)]
    [string] $Cell,

    [Parameter(Mandatory, ParameterSetName = 'Prepare')]
    [string] $Unity,

    [Parameter(Mandatory, ParameterSetName = 'Prepare')]
    [string] $PublicBase,

    [Parameter(Mandatory, ParameterSetName = 'Run')]
    [string] $Receipt,

    [string] $WorkspaceRoot = $env:YL_TEST_WORKSPACE
)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'The public delivery acceptance requires a Win64 IL2CPP Player.' }
if (($Action -ceq 'Prepare') -ne ($PSCmdlet.ParameterSetName -ceq 'Prepare')) {
    throw 'Prepare requires the build inputs; subsequent rounds require -Receipt.'
}

. (Join-Path $PSScriptRoot '../UnityHost.ps1')
. (Join-Path $PSScriptRoot '../Common/Process.ps1')
. (Join-Path $PSScriptRoot '../Common/Results.ps1')
. (Join-Path $PSScriptRoot '../Common/FrozenEncryptionInputs.ps1')
. (Join-Path $PSScriptRoot '../Common/FrozenPlayerEvidence.ps1')
. (Join-Path $PSScriptRoot 'ContentUpdateBuilds.ps1')
. (Join-Path $PSScriptRoot 'ContentUpdateScenarios.ps1')

function Get-PublicPublisher([string] $BaseUrl) {
    $publisher = $null
    if (-not [uri]::TryCreate($BaseUrl, [UriKind]::Absolute, [ref]$publisher) -or
        $publisher.Scheme -cne 'https' -or $publisher.IsLoopback -or $publisher.HostNameType -ne [UriHostNameType]::Dns -or
        $publisher.IdnHost.EndsWith('.localhost', [StringComparison]::OrdinalIgnoreCase) -or
        $publisher.UserInfo -or $publisher.Query -or $publisher.Fragment -or $publisher.AbsoluteUri -cne $BaseUrl -or
        $publisher.AbsolutePath -cnotmatch '^/(?:[A-Za-z0-9][A-Za-z0-9._-]*/)+$') {
        throw 'Supply a canonical HTTPS base with a dedicated directory, a DNS hostname, and a final slash.'
    }
    return $publisher
}

function Get-PublicRelativeRoute([uri] $Publisher, [string] $Source) {
    if (-not $Source.StartsWith($Publisher.AbsoluteUri, [StringComparison]::Ordinal)) {
        throw 'A signed artifact is outside the dedicated HTTPS base.'
    }
    $relative = $Source.Substring($Publisher.AbsoluteUri.Length)
    if ($relative -cnotmatch '^(?:[A-Za-z0-9][A-Za-z0-9._-]*/)*[A-Za-z0-9][A-Za-z0-9._-]*$' -or
        $relative -ieq 'announcement.json') {
        throw 'A signed artifact route is unsafe or occupies the announcement path.'
    }
    return $relative
}

function Read-PublicVersions([object] $Context) {
    $signer = New-UpdateVerificationKey $Context
    try {
        $rootA = Join-Path $Context.host.path 'A'
        $rootB = Join-Path $Context.host.path 'B'
        $a = Read-UpdateAnnouncement (Get-UpdateOwnedPath $rootA $Context.baseline.baselineAnnouncementPath -File) $signer
        $b = Read-UpdateAnnouncement (Get-UpdateOwnedPath $rootB $Context.update.announcements.valid -File) $signer
        if (-not $a.signedByFixture -or -not $b.signedByFixture -or $a.keyId -cne 'public-acceptance' -or
            $b.keyId -cne $a.keyId -or $a.manifest.sequence -ne 10 -or $b.manifest.sequence -ne 11 -or
            $a.manifest.releaseId -cne 'A' -or $b.manifest.releaseId -cne 'B' -or
            $a.digest -cne $Context.baseline.baselineDigest -or $a.digest -ceq $b.digest -or
            $a.manifest.settingsSha256 -cne $b.manifest.settingsSha256 -or $a.manifest.catalogRoute -cne $b.manifest.catalogRoute -or
            $Context.update.contentStateSha256 -cne $Context.baseline.contentStateSha256 -or
            (Get-YLFrozenFileSha256 (Get-UpdateOwnedPath $Context.host.path $Context.baseline.contentStatePath -File)) -cne
                $Context.baseline.contentStateSha256) {
            throw 'The public release signatures, identity, or frozen official baseline do not match.'
        }
        $expectedExtension = if ($Context.report.profile -ceq 'Unity2022') { '.json' } else { '.bin' }
        $expectedBuilder = if ($Context.report.profile -ceq 'Unity2022') { 'BuildScriptPackedMode' } else { 'BuildScriptSchemaDriven' }
        if ([IO.Path]::GetExtension($a.manifest.catalogRoute) -cne $expectedExtension -or
            $Context.baseline.contentBuilder -cne $expectedBuilder -or $Context.update.contentBuilder -cne $expectedBuilder) {
            throw 'The signed A and B catalogs did not come from the selected official builder and encoding.'
        }
        $Context.report['catalogEncoding'] = if ($expectedExtension -ceq '.json') { 'json' } else { 'binary' }
        $Context.report['contentBuilder'] = $expectedBuilder
        $a['artifactRoot'] = $rootA
        $b['artifactRoot'] = $rootB
        $Context.versions = [ordered]@{
            artifacts = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
            valid = $b
        }
        $publisher = [uri]$Context.server.Prefix
        foreach ($version in @($a, $b)) {
            $build = if ($version.manifest.releaseId -ceq 'A') { $Context.baseline } else { $Context.update }
            $entries = @(foreach ($artifact in $version.manifest.artifacts) {
                if (Test-UpdateInstalledArtifact $artifact) { continue }
                $route = Get-PublicRelativeRoute $publisher $artifact.source
                if ($Context.versions.artifacts.ContainsKey(([uri]$artifact.source).AbsolutePath)) { continue }
                $entry = @($build.files | Where-Object route -CEQ $route)
                if ($entry.Count -ne 1) { throw "The signed artifact has no unique build output: $route" }
                $entry[0]
            })
            Register-UpdateFileRoutes $Context $version.artifactRoot $entries
            Assert-UpdateManifestArtifacts $Context $version $a
        }
        if ($Context.encrypted -and (
            -not @($a.manifest.artifacts | Where-Object { $_.kind -ceq 'Ciphertext' -and (Test-UpdateInstalledArtifact $_) }).Count -or
            -not @($b.manifest.artifacts | Where-Object { $_.kind -ceq 'Ciphertext' -and -not (Test-UpdateInstalledArtifact $_) }).Count)) {
            throw 'Encrypted delivery requires installed protected A and actual HTTPS protected B artifacts.'
        }
        $Context.report['baselineAnnouncement'] = $a
        $Context.report['updateDigest'] = $b.digest
        Assert-UpdateOptionalInventory $Context $Context.update $b $Context.materialOptional
    } finally { $signer.Dispose() }
}

function New-PublicExportObject([string] $Directory, [string] $LocalPath, [string] $Route, [string] $Kind, [string] $Source) {
    $target = Get-UpdateOwnedPath $Directory (Join-Path $Directory $LocalPath)
    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    [IO.File]::Copy($Source, $target, $false)
    return [ordered]@{
        path = $Route; localPath = $LocalPath; kind = $Kind
        bytes = [IO.FileInfo]::new($target).Length; sha256 = Get-YLFrozenFileSha256 $target
    }
}

function New-PublicExport([object] $Context) {
    $directory = $Context.results
    $publisher = [uri]$Context.server.Prefix
    $seen = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    $stages = @(foreach ($version in @($Context.report.baselineAnnouncement, $Context.versions.valid)) {
        $name = $version.manifest.releaseId
        [long]$size = 0
        $immutable = @(foreach ($artifact in @($version.manifest.artifacts | Sort-Object -Property source -CaseSensitive)) {
            if (Test-UpdateInstalledArtifact $artifact) { continue }
            $route = Get-PublicRelativeRoute $publisher $artifact.source
            if ($seen.ContainsKey($route)) {
                $old = $seen[$route]
                if ($old.path -cne $route -or $old.sha256 -cne $artifact.sha256 -or $old.bytes -ne $artifact.length -or
                    $old.kind -cne $artifact.kind) {
                    throw "A signed route reused a public object path with a different representation: $route"
                }
                continue
            }
            if ($artifact.kind -cnotin @('Bundle', 'Catalog', 'EncryptedDescription', 'Ciphertext')) {
                throw "Unexpected public artifact kind: $($artifact.kind)"
            }
            $source = $Context.versions.artifacts[([uri]$artifact.source).AbsolutePath].path
            $row = New-PublicExportObject $directory "Immutable/$route" $route $artifact.kind $source
            if ($row.bytes -ne $artifact.length -or $row.sha256 -cne $artifact.sha256) {
                throw "The exported object does not match its signed bytes: $route"
            }
            $size += $row.bytes
            $seen.Add($route, $row)
            $row
        })
        $announcement = New-PublicExportObject $directory "Announcement/$name/announcement.json" 'announcement.json' 'Announcement' $version.path
        [ordered]@{
            id = $name; digest = $version.digest; immutable = $immutable; immutableCount = $immutable.Count
            immutableBytes = $size; announcement = $announcement
        }
    })
    $path = Join-Path $directory 'public-export.json'
    Write-YLTestJson -Path $path -Value ([ordered]@{
        schemaVersion = 1; purpose = 'YLResource.PublicDeliveryExport'; publicBase = $publisher.AbsoluteUri
        profile = $Context.report.profile; cell = $Context.report.cell; stages = $stages
    })
    return $path
}

function Assert-PublicAnnouncement([object] $Context, [string] $Stage) {
    $manifest = Read-YLPackageEvidenceJson $Context.report.exportPath
    $stageRows = @($manifest.stages | Where-Object id -CEQ $Stage)
    if ($stageRows.Count -ne 1) { throw "Missing public $Stage export evidence." }
    $expected = $stageRows[0].announcement
    $address = [uri]::new([uri]$Context.server.Prefix, $expected.path)
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $client = [Net.Http.HttpClient]::new($handler)
    try {
        $client.Timeout = [TimeSpan]::FromSeconds(25)
        $client.MaxResponseContentBufferSize = [long]$expected.bytes
        $reply = $client.GetAsync($address).GetAwaiter().GetResult()
        try {
            if ($reply.StatusCode -ne [Net.HttpStatusCode]::OK -or $reply.Content.Headers.ContentEncoding.Count -ne 0) {
                throw "Unexpected HTTPS announcement response for $Stage ($($reply.StatusCode))."
            }
            $bytes = $reply.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
            $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
            if ($bytes.LongLength -ne $expected.bytes -or $digest -cne $expected.sha256) {
                throw "The HTTPS announcement is not the exported $Stage envelope."
            }
            $Context.report["publicAnnouncement$Stage"] = @{ url = $address.AbsoluteUri; status = 200; bytes = $bytes.LongLength
                sha256 = $digest; verifiedUtc = [DateTime]::UtcNow.ToString('o') }
        } finally { $reply.Dispose() }
    } finally { $client.Dispose() }
}

function Assert-PublicCachedObject([object] $Context, [object] $Artifact) {
    $file = Get-UpdateCachedArtifact $Context $Artifact.sha256
    if ([IO.FileInfo]::new($file).Length -ne $Artifact.length) {
        throw "Player cache does not match the signed object length for $($Artifact.route)."
    }
}

function Assert-PublicTransferBodies([object] $Context, [object[]] $Transfers, [object[]] $Expected) {
    $targets = @($Expected | ForEach-Object { ([uri]$_.source).AbsolutePath })
    Assert-UpdatePaths $targets @($Transfers | ForEach-Object { $_.target }) 'Player HTTPS artifact paths'
    foreach ($artifact in $Expected) {
        $target = ([uri]$artifact.source).AbsolutePath
        $transfer = @($Transfers | Where-Object target -CEQ $target)[0]
        if ($transfer.firstWriteOffset -ne 0 -or $transfer.bytes -ne $artifact.length -or $transfer.reads -lt 1) {
            throw "Player did not receive all bytes for $target."
        }
        Assert-PublicCachedObject $Context $artifact
    }
}

function Get-PublicMaterialEvidence([object] $Material) {
    return @{ assetSha256 = $Material.assetSha256; dependencySha256 = $Material.dependencySha256
        ordinaryDependencySha256 = $Material.ordinaryDependencySha256 }
}

function Remove-PublicKeys([object] $Context, [string[]] $Names) {
    foreach ($name in $Names) {
        $path = $Context.keys[$name]
        if ($path) { [IO.File]::Delete((Get-UpdateOwnedPath $Context.host.path $path)) }
    }
}

function Invoke-PublicBaseline([object] $Context) {
    $Context.online = $false
    try {
        $null = Invoke-UpdateRun $Context 'sealed-a-offline' -Boot Baseline -SceneAtlas:(-not $Context.encrypted)
    } finally { $Context.online = $true }
    $baseline = Invoke-UpdateRun $Context 'a-public-current' -Operation prepare -Outcome NoUpdate
    if ($baseline.checkedDigest -cne $Context.baseline.baselineDigest -or @($baseline.transferReads).Count -ne 0) {
        throw 'Public A did not confirm its exact signed identity with zero repeated artifact reads.'
    }
    if ($Context.encrypted) {
        $null = Invoke-UpdateRun $Context 'a-cold-ordinary-public' -Operation optional-prepare -Outcome OptionalPrepared -Retained
        $null = Invoke-UpdateRun $Context 'a-warm-ordinary-public' -Operation optional-read -Outcome OptionalRead -Retained
    }
}

function Test-PublicFullResponse([object] $Response, [long] $Length) {
    return $Response.status -eq 200 -and -not $Response.contentRange -and -not $Response.contentEncoding -and
        $Response.declared -in @(-1L, $Length)
}

function Get-PublicResumeRepresentation([object[]] $Responses, [object] $Checkpoint, [object] $Transfer, [long] $Length) {
    if ($null -eq $Checkpoint) {
        if ($Responses.Count -ne 1 -or $Responses[0].range -or $Responses[0].ifRange -or
            -not (Test-PublicFullResponse $Responses[0] $Length) -or $Transfer.firstWriteOffset -ne 0 -or
            $Transfer.bytes -ne $Length) {
            throw 'The restarted Player did not fully receive a byte-zero 200 response without a checkpoint.'
        }
        return '200 OK full body without checkpoint'
    }
    if ($Responses.Count -eq 0 -or $Responses[0].range -cne "bytes=$($Checkpoint.offset)-" -or
        $Responses[0].ifRange -cne $Checkpoint.tag) {
        throw 'The restarted Player did not send the durable checkpoint offset and entity validator.'
    }

    $position = $Checkpoint.offset
    $expectFullRequest = $false
    for ($index = 0; $index -lt $Responses.Count; $index++) {
        $response = $Responses[$index]
        if ($expectFullRequest) {
            if ($response.range -or $response.ifRange -or $response.status -ne 200) {
                throw 'A rejected range did not lead to a full 200 response to a fresh request.'
            }
        } elseif ($position -ge $Length -or $response.range -cne "bytes=$position-" -or
            $response.ifRange -cne $Checkpoint.tag) {
            throw 'The Player did not request the next durable offset and entity validator.'
        }

        if ($response.status -eq 200) {
            # Player 的读取计数也包含回退前已接收的 206 字节。
            $appended = $position - $Checkpoint.offset
            $firstOffset = if ($appended -eq 0) { 0L } else { $Checkpoint.offset }
            if ($index -ne $Responses.Count - 1 -or -not (Test-PublicFullResponse $response $Length) -or
                $Transfer.firstWriteOffset -ne $firstOffset -or $Transfer.bytes -ne ($Length + $appended)) {
                throw 'The byte-zero fallback did not receive a full 200 response after the actual range request.'
            }
            return '200 OK full body fallback'
        }

        $range = $null
        if ($response.status -eq 206 -and $response.entity -ceq $Checkpoint.tag -and -not $response.contentEncoding -and
            [Net.Http.Headers.ContentRangeHeaderValue]::TryParse($response.contentRange, [ref]$range) -and
            $range.Unit -ceq 'bytes' -and $range.Length -eq $Length -and
            $range.From -eq $position -and $range.To -ge $position -and $range.To -lt $Length -and
            $response.declared -in @(-1L, ($range.To - $range.From + 1))) {
            $position = $range.To + 1
        } elseif ($response.status -in @(206, 416) -and $index -lt $Responses.Count - 1) {
            $expectFullRequest = $true
        } else {
            throw 'The receiver observed an invalid contiguous 206 response or mismatched validator.'
        }
    }

    if ($Transfer.firstWriteOffset -ne $Checkpoint.offset -or $position -ne $Length -or
        $Transfer.bytes -ne ($Length - $Checkpoint.offset)) {
        throw 'The continued responses did not cover the signed suffix from the durable checkpoint.'
    }
    return '206 Partial Content'
}

function Invoke-PublicUpdate([object] $Context) {
    $manifest = $Context.versions.valid.manifest
    $startup = @(Get-UpdateArtifactClosure $manifest (@($manifest.catalogRoute, $manifest.descriptionRoute) + $manifest.startupRoutes) |
        Where-Object { -not (Test-UpdateInstalledArtifact $_) })
    $digest = $Context.versions.valid.digest
    if ($Context.encrypted) {
        $cold = Invoke-UpdateRun $Context 'b-prepare-encrypted-public' -Operation prepare -Outcome Prepared -K2 missing
        if ($cold.checkedDigest -cne $digest) { throw 'The encrypted Player did not receive the signed B announcement.' }
        Assert-PublicTransferBodies $Context $cold.transferReads $startup
    } else {
        $target = @($startup | Where-Object sha256 -CEQ $Context.update.dependencyArtifactSha256)
        if ($target.Count -ne 1 -or $target[0].kind -cne 'Bundle' -or $target[0].length -le 4MB) {
            throw 'The ordinary signed update needs one real large startup dependency for interruption.'
        }
        $artifact = $target[0]
        $route = ([uri]$artifact.source).AbsolutePath
        $options = @{ TransferCancelRoute = $route; TransferCancelAfterBytes = 2MB }
        $interrupted = Invoke-UpdateRun $Context 'b-cancel-ordinary-public' -Operation prepare -Outcome TransferCanceled @options
        $prefix = @($interrupted.transferReads | Where-Object target -CEQ $route)
        $headers = @($interrupted.transferResponses | Where-Object target -CEQ $route)
        $paths = Get-UpdateResumeFiles $Context $artifact
        if ($interrupted.checkedDigest -cne $digest -or $prefix.Count -ne 1 -or $prefix[0].firstWriteOffset -ne 0 -or
            $prefix[0].reads -lt 1 -or $prefix[0].bytes -lt $options.TransferCancelAfterBytes -or $prefix[0].bytes -ge $artifact.length -or
            $headers.Count -ne 1 -or $headers[0].range -or $headers[0].ifRange -or
            -not (Test-PublicFullResponse $headers[0] $artifact.length) -or (Test-Path -LiteralPath $paths.published)) {
            throw 'The Player did not interrupt an incomplete full response for the signed dependency.'
        }

        $checkpoint = $null
        $interruption = @{ checkpoint = $null; checkpointAvailable = $false; response = $headers[0]; received = $prefix[0] }
        $tag = $null
        if ([Net.Http.Headers.EntityTagHeaderValue]::TryParse($headers[0].entity, [ref]$tag) -and -not $tag.IsWeak -and $tag.Tag -cne '*') {
            if (-not (Test-Path -LiteralPath $paths.part -PathType Leaf) -or -not (Test-Path -LiteralPath $paths.marker -PathType Leaf)) {
                throw 'The canceled response with a strong ETag did not leave both checkpoint files.'
            }
            $checkpoint = Read-UpdateCheckpoint $Context $artifact -AllowPublisherTag
            if ($headers[0].entity -cne $checkpoint.tag -or $checkpoint.offset -lt 1MB -or
                $checkpoint.offset -gt $options.TransferCancelAfterBytes -or $checkpoint.offset -gt $prefix[0].bytes) {
                throw 'The real public transfer did not leave a durable, incomplete, signed checkpoint.'
            }
            $known = [byte[]]::new($checkpoint.offset)
            $signedFile = [IO.File]::OpenRead($Context.versions.artifacts[$route].path)
            try { $signedFile.ReadExactly($known) } finally { $signedFile.Dispose() }
            $expectedPrefix = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($known)).ToLowerInvariant()
            $actualPrefix = Get-YLFrozenFileSha256 $checkpoint.path
            if ($actualPrefix -cne $expectedPrefix) { throw 'The persisted checkpoint does not match the prefix of the signed Bundle.' }
            $interruption.checkpoint = $checkpoint
            $interruption.checkpointAvailable = $true
            $interruption.markerSha256 = Get-YLFrozenFileSha256 $checkpoint.marker
            $interruption.partSha256 = $actualPrefix
        } elseif ((Test-Path -LiteralPath $paths.part) -or (Test-Path -LiteralPath $paths.marker)) {
            throw 'The canceled full response left a checkpoint without a strong ETag.'
        }
        $Context.report['interruptedTransfer'] = $interruption

        $restartName = if ($interruption.checkpointAvailable) { 'b-resume-ordinary-public' } else { 'b-restart-ordinary-public' }
        $prepared = Invoke-UpdateRun $Context $restartName -Operation prepare -Outcome Prepared
        $remaining = @($prepared.transferReads | Where-Object target -CEQ $route)
        if ($prepared.checkedDigest -cne $digest -or $remaining.Count -ne 1 -or $remaining[0].reads -lt 1) {
            throw 'The restarted Player did not resume or safely refetch its signed dependency.'
        }
        $transfer = $remaining[0]
        $responses = @($prepared.transferResponses | Where-Object target -CEQ $route)
        $representation = Get-PublicResumeRepresentation $responses $checkpoint $transfer $artifact.length
        $published = Get-UpdateCachedArtifact $Context $artifact.sha256
        if ($published -cne $paths.published -or [IO.FileInfo]::new($published).Length -ne $artifact.length -or
            (Test-Path -LiteralPath $paths.part) -or (Test-Path -LiteralPath $paths.marker)) {
            throw 'The restarted transfer did not publish the signed object and retire any checkpoint files.'
        }
        $restart = @{ representation = $representation; firstWriteOffset = $transfer.firstWriteOffset; receivedBytes = $transfer.bytes
            responses = $responses; publishedSha256 = $artifact.sha256; checkpointAvailable = $interruption.checkpointAvailable
            resumeSucceeded = $representation -ceq '206 Partial Content' }
        if ($interruption.checkpointAvailable) {
            $restart.publishedIdentity = [YLTesting.UpdateFileEvidence]::Read($published).Key
            if ($restart.resumeSucceeded -ne ($restart.publishedIdentity -ceq $checkpoint.fileIdentity)) {
                throw 'The restarted transfer did not preserve or replace the checkpoint file as indicated by its responses.'
            }
            $Context.report['resumedTransfer'] = $restart
        }
        $Context.report['restartedTransfer'] = $restart
        foreach ($member in $startup | Where-Object sha256 -CNE $artifact.sha256) { Assert-PublicCachedObject $Context $member }
    }
    $restarted = Invoke-UpdateRun $Context 'b-activate-public-restart' -Boot Activated -Active B -Previous A -Highest B -Advance
    $repeated = Invoke-UpdateRun $Context 'b-repeat-public-announcement' -Operation prepare -Outcome NoUpdate -Active B -Previous A -Highest B
    if ($repeated.checkedDigest -cne $digest -or @($restarted.transferReads).Count -ne 0 -or @($repeated.transferReads).Count -ne 0) {
        throw 'B activation or the repeated announcement fetched an unexpected artifact or used another release.'
    }
    $null = Invoke-UpdateRun $Context 'b-cold-optional-public' -Operation optional-prepare -Outcome OptionalPrepared -Active B -Previous A -Highest B
    $null = Invoke-UpdateRun $Context 'b-warm-optional-public' -Operation optional-read -Outcome OptionalRead -Active B -Previous A -Highest B
    if ($Context.encrypted) {
        $active = @{ Active = 'B'; Previous = 'A'; Highest = 'B'; K1 = 'missing' }
        $null = Invoke-UpdateRun $Context 'b-warm-ordinary-a-origin-public' -Operation optional-read -Outcome OptionalRead -Retained @active
    }
}

function Invoke-PublicOffline([object] $Context) {
    $active = @{ Active = 'B'; Previous = 'A'; Highest = 'B' }
    $null = Invoke-UpdateRun $Context 'b-restart-offline' @active
    $null = Invoke-UpdateRun $Context 'b-optional-offline' -Operation optional-read -Outcome OptionalRead @active
    if ($Context.encrypted) {
        $null = Invoke-UpdateRun $Context 'b-ordinary-a-origin-offline' -Operation optional-read -Outcome OptionalRead -Retained -K1 missing @active
    }
    $null = Invoke-UpdateRun $Context 'rollback-queue-offline' -Operation rollback -Outcome RollbackQueued @active
    $null = Invoke-UpdateRun $Context 'a-rollback-offline' -Boot RolledBack -Highest B -Advance
    $null = Invoke-UpdateRun $Context 'a-restart-after-rollback-offline' -Highest B
}


$repository = Get-YLTestPath ([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..')))
if ($Action -ceq 'Prepare') {
    $null = Get-PublicPublisher $PublicBase
} else {
    if (-not [IO.Path]::IsPathFullyQualified($Receipt)) { throw 'Supply an absolute managed receipt path.' }
    $Receipt = Get-YLTestPath $Receipt
    $previous = Read-YLPackageEvidenceJson $Receipt
    if ($PSBoundParameters.ContainsKey('WorkspaceRoot') -and (Get-YLTestPath $WorkspaceRoot) -ine $previous.workspace) {
        throw 'The managed receipt belongs to another workspace.'
    }
    $WorkspaceRoot = $previous.workspace
}

$workspace = Initialize-YLTestWorkspace -WorkspaceRoot $WorkspaceRoot -Repository $repository
if ($Action -ceq 'Prepare') {
    $result = New-YLTestDirectory -Workspace $workspace -Kind Result -Key 'ResourcePublicDelivery'
    $Receipt = Join-Path $result.path 'public-receipt.json'
} else {
    $result = Get-YLTestDirectory -Workspace $workspace -Path ([IO.Path]::GetDirectoryName($Receipt))
    if ($result.kind -cne 'Result' -or $result.key -cne 'ResourcePublicDelivery' -or
        [IO.Path]::GetFileName($Receipt) -cne 'public-receipt.json') {
        throw 'The receipt must be under its managed public delivery result.'
    }
}

$resultLease = Lock-YLTestDirectory -Workspace $workspace -Path $result.path
$hostLease = $null
$report = $null
$phaseStarted = $false
try {
    if ($Action -ceq 'Prepare') {
        $Unity = Get-YLTestPath $Unity -ReadOnly
        $configuration = Read-YLPackageEvidenceJson (Join-Path $repository 'Tools/Testing/TestSuites.json')
        $editor = [pscustomobject](Get-YLTestEditorProfile -Editors $configuration.editors -VersionInfo ([Diagnostics.FileVersionInfo]::GetVersionInfo($Unity)))
        $addressables = Get-YLUnityAddressablesVersion $editor
        $expectedAddressables = if ($Profile -ceq 'Unity2022') { '1.29.0' } else { '5.0.0' }
        if ($addressables -cne $expectedAddressables) { throw "Public $Profile requires Registry Addressables $expectedAddressables." }
        $toolchain = @($Unity) + @(Get-YLFrozenWin64Module -Unity $Unity -Backend IL2CPP)
        $owner = New-YLTestDirectory -Workspace $workspace -Kind Host -Key ('PUB' + [guid]::NewGuid().ToString('N').Substring(0, 8)) -NewOnly
        $report = [ordered]@{
            schemaVersion = 1; purpose = 'YLResource.PublicDeliveryAcceptance'; status = 'Preparing'; phase = 'BaselineBuild'
            profile = $Profile; cell = $Cell; publicBase = $PublicBase; workspace = $workspace.root; resultId = $result.id
            host = $owner.path; hostId = $owner.id; unity = $Unity; unityVersion = $editor.version; addressables = $addressables
            backend = 'IL2CPP'; buildFlavor = 'Release'; encrypted = $Cell -ceq 'Encrypted'
            exportPath = $null; exportSha256 = $null; baselineEvidence = [ordered]@{}; runs = [Collections.Generic.List[object]]::new()
        }
        Write-UpdateProgress $Receipt $report
    } else {
        $report = Read-YLPackageEvidenceJson $Receipt
        $expected = @{ Baseline = 'Prepared'; Online = 'BaselinePassed'; Offline = 'OnlinePassed' }[$Action]
        if ($report.schemaVersion -ne 1 -or $report.purpose -cne 'YLResource.PublicDeliveryAcceptance' -or
            $report.resultId -cne $result.id -or $report.status -cne $expected) {
            $report = $null
            throw "$Action requires the previous managed phase to be $expected."
        }
        $owner = Get-YLTestDirectory -Workspace $workspace -Path $report.host
        $null = Get-PublicPublisher $report.publicBase
        if ($owner.kind -cne 'Host' -or $owner.id -cne $report.hostId -or
            $report.exportPath -cne (Join-Path $result.path 'public-export.json') -or
            $report.exportSha256 -cne (Get-YLFrozenFileSha256 $report.exportPath)) {
            throw 'Managed host or export evidence changed after preparation.'
        }
        $runs = [Collections.Generic.List[object]]::new()
        foreach ($round in $report.runs) { $runs.Add($round) }
        $report.runs = $runs
    }

    $hostLease = Lock-YLTestDirectory -Workspace $workspace -Path $owner.path
    $keys = [ordered]@{}
    foreach ($name in @('signingPrivateKeyPath', 'signingPublicKeyPath', 'unknownPrivateKeyPath')) {
        $keys[$name] = Join-Path $owner.path "keys/$name.json"
    }
    foreach ($name in @('k1Path', 'k2Path', 'wrongKeyPath')) {
        $keys[$name] = if ($report.encrypted) { Join-Path $owner.path "keys/$name.bin" } else { '' }
    }
    $context = [pscustomobject]@{
        id = "$($report.profile)-$($report.cell)-IL2CPP-Public"; host = $owner; results = $result.path; report = $report
        unity = $report.unity; editorVersion = $report.unityVersion; addressables = $report.addressables; backend = 'IL2CPP'
        encrypted = $report.encrypted; tuned = $true; publicHttps = $true; server = @{ Prefix = $report.publicBase }
        userData = Join-Path $owner.path 'D'; install = Join-Path $owner.path 'P'; online = $Action -cin @('Baseline', 'Online')
        perRun = $report.runs.Count; keys = $keys; oldAddress = $report['baselineAddress']
        newAddress = $report['chapterAddress']; optionalAddress = $report['optionalAddress']
        materialA = $null; materialNew = $null; materialReplacement = $null; materialOptional = $null
        baseline = $null; update = $null; exe = $null; inventory = $null; generation = $report['generation']; versions = $null
    }
    if ($Action -ceq 'Baseline') { Assert-PublicAnnouncement $context A }
    if ($Action -ceq 'Online') { Assert-PublicAnnouncement $context B }
    $phaseStarted = $true
    $report.status = 'Running'
    $report.phase = $Action
    Write-UpdateProgress $Receipt $report
    if ($Action -ceq 'Prepare') {
        $context | Add-Member -NotePropertyName toolchain -NotePropertyValue $toolchain
        $context.oldAddress = 'baseline-' + [guid]::NewGuid().ToString('N')
        $context.newAddress = ''
        $context.materialA = New-UpdateMaterial
        $report['baselineAddress'] = $context.oldAddress
        $null = [IO.Directory]::CreateDirectory($context.userData)
        try {
            $context.keys = New-UpdateKeyMaterial $context
            $null = New-UpdateHostInputs $context $editor
            $context.baseline = Invoke-UpdateEditorBuild $context A
            Assert-UpdateBaseline $context $context.baseline
            $sealed = Invoke-YLFrozenReadOnlyInstallation -OwnedHostRoot $owner.path -InstallRoot $context.install -InstallDirectoryName P -RunPlayer {
                $context.newAddress = 'chapter-' + [guid]::NewGuid().ToString('N')
                $context.optionalAddress = 'optional-' + [guid]::NewGuid().ToString('N')
                $context.materialReplacement = New-UpdateMaterial $context.materialA.ordinary -TransferProof
                $context.materialNew = New-UpdateMaterial $context.materialA.ordinary -TransferProof -BulkTransfer:(-not $context.encrypted)
                $context.materialOptional = New-UpdateMaterial $context.materialA.ordinary
                $context.update = Invoke-UpdateEditorBuild $context B
                Assert-UpdateInstallation $context
            }
            $report['prepareReadOnly'] = $sealed.proof
            $report['chapterAddress'] = $context.newAddress
            $report['optionalAddress'] = $context.optionalAddress
            $report['materials'] = @{
                baseline = Get-PublicMaterialEvidence $context.materialA
                replacement = Get-PublicMaterialEvidence $context.materialReplacement
                chapter = Get-PublicMaterialEvidence $context.materialNew
                optional = Get-PublicMaterialEvidence $context.materialOptional
            }
            Read-PublicVersions $context
            $report.exportPath = New-PublicExport $context
            $report.exportSha256 = Get-YLFrozenFileSha256 $report.exportPath
        } finally {
            Remove-PublicKeys $context @('signingPrivateKeyPath', 'unknownPrivateKeyPath', 'wrongKeyPath')
        }
        $report.status = 'Prepared'
    } else {
        foreach ($phase in @('A', 'B')) {
            $path = Join-Path $result.path "$phase-build.json"
            if ((Get-YLFrozenFileSha256 $path) -cne $report["build${phase}ReceiptSha256"]) {
                throw "Build $phase receipt changed after sealing."
            }
        }
        $context.baseline = Read-YLPackageEvidenceJson (Join-Path $result.path 'A-build.json')
        $context.update = Read-YLPackageEvidenceJson (Join-Path $result.path 'B-build.json')
        $context.exe = Get-UpdateOwnedPath $context.install $context.baseline.playerExe -File
        $inventoryPath = Join-Path $result.path 'A-installation.json'
        if ((Get-YLFrozenFileSha256 $inventoryPath) -cne $report.installationSha256) { throw 'The installation receipt changed.' }
        $context.inventory = @([IO.File]::ReadAllText($inventoryPath) | ConvertFrom-Json -AsHashtable -DateKind String)
        $context.materialA = $report.materials.baseline
        $context.materialReplacement = $report.materials.replacement
        $context.materialNew = $report.materials.chapter
        $context.materialOptional = $report.materials.optional
        Assert-UpdateInstallation $context
        Read-PublicVersions $context
        $sealed = Invoke-YLFrozenReadOnlyInstallation -OwnedHostRoot $owner.path -InstallRoot $context.install -InstallDirectoryName P -RunPlayer {
            switch ($Action) {
                Baseline { Invoke-PublicBaseline $context }
                Online { Invoke-PublicUpdate $context }
                Offline { Invoke-PublicOffline $context }
            }
            Assert-UpdateInstallation $context
        }
        $report["${Action}ReadOnly"] = $sealed.proof
        if ($Action -ceq 'Offline') { Remove-PublicKeys $context @('k1Path', 'k2Path') }
        $report.status = @{ Baseline = 'BaselinePassed'; Online = 'OnlinePassed'; Offline = 'Passed' }[$Action]
    }
    $report['generation'] = $context.generation
    $report.phase = $Action
    Write-UpdateProgress $Receipt $report
    "Public delivery $($report.status). Receipt: $Receipt"
} catch {
    if ($phaseStarted -and $null -ne $report -and $null -ne $hostLease) {
        $report.status = 'Failed'
        $report['error'] = $_.Exception.Message
        Write-UpdateProgress $Receipt $report
    }
    throw
} finally {
    if ($null -ne $hostLease) { $hostLease.Dispose() }
    $resultLease.Dispose()
}
