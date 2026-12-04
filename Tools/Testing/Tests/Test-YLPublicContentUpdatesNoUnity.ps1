#requires -Version 7.6
#requires -PSEdition Core
[CmdletBinding()]
param([Parameter(Mandatory)][string] $TemporaryRoot)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../UnityHost.ps1')
. (Join-Path $PSScriptRoot '../Common/FrozenEncryptionInputs.ps1')
. (Join-Path $PSScriptRoot '../ResourceUpdates/ContentUpdateBuilds.ps1')
. (Join-Path $PSScriptRoot '../ResourceUpdates/ContentUpdateScenarios.ps1')
$checks = 0

function Check([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
    $script:checks++
}

function Reject([scriptblock] $Operation, [string] $ExpectedMessage) {
    $failure = $null
    try { $null = & $Operation } catch { $failure = $_ }
    Check ($null -ne $failure -and $failure.Exception.Message -match $ExpectedMessage) "Expected failure matching $ExpectedMessage."
}

function Get-ToolAst([string] $File) {
    $path = Join-Path $PSScriptRoot "../ResourceUpdates/$File"
    $tokens = $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
    if ($errors) { throw ($errors.Message -join [Environment]::NewLine) }
    return $ast
}

# 导入真实控制器的纯函数和 HTTP 读取逻辑，不执行其命令入口。
foreach ($file in @('Invoke-PublicContentUpdates.ps1', 'Test-PublicDeliveryObjects.ps1')) {
    $ast = Get-ToolAst $file
    foreach ($definition in $ast.EndBlock.Statements) {
        if ($definition -is [Management.Automation.Language.FunctionDefinitionAst]) {
            . ([scriptblock]::Create($definition.Extent.Text))
        }
    }
}

$publisher = Get-PublicPublisher 'https://delivery.example/public/run/'
Check ((Get-PublicRelativeRoute $publisher 'https://delivery.example/public/run/objects/B/entry.bundle') -ceq
    'objects/B/entry.bundle') 'The signed source did not map to the public relative route.'
Reject { Get-PublicPublisher 'http://delivery.example/public/run/' } 'canonical HTTPS'
Reject { Get-PublicPublisher 'https://localhost/public/run/' } 'canonical HTTPS'
Reject { Assert-PublicRoot ([uri]'https://127.0.0.1/') } 'public HTTPS'
Reject { Assert-PublicRoot ([uri]'https://origin.example/?ignored=1') } 'public HTTPS'
Reject { Get-PublicRelativeRoute $publisher 'https://delivery.example/public/run/../other.bundle' } 'unsafe'
Reject { Get-PublicRelativeRoute $publisher 'https://delivery.example/public/run/%2E%2E/other.bundle' } 'unsafe'
Reject { Get-PublicRelativeRoute $publisher 'https://delivery.example/public/run/Announcement.json' } 'announcement'
Reject { Get-PublicRelativeRoute $publisher 'https://delivery.example/public/other/entry.bundle' } 'outside'

$checkpoint = @{ offset = 6L; length = 20L; tag = '"stage-identifier"' }
$ranged = @{ range = 'bytes=6-'; ifRange = $checkpoint.tag; entity = $checkpoint.tag; status = 206
    contentRange = 'bytes 6-12/20'; declared = 7; contentEncoding = '' }
$remaining = @{ range = 'bytes=13-'; ifRange = $checkpoint.tag; entity = $checkpoint.tag; status = 206
    contentRange = 'bytes 13-19/20'; declared = 7; contentEncoding = '' }
$full = @{ range = ''; ifRange = ''; entity = '"fresh-identifier"'; status = 200
    contentRange = ''; declared = 20; contentEncoding = '' }
$ignored = $full.Clone()
$ignored.range = 'bytes=6-'
$ignored.ifRange = $checkpoint.tag
$unsatisfiable = $ranged.Clone()
$unsatisfiable.status = 416
$unsatisfiable.contentRange = 'bytes */20'
$unsatisfiable.declared = 0
$continuation = @{ firstWriteOffset = 6L; bytes = 14L }
$fallback = @{ firstWriteOffset = 0L; bytes = 20L }
Check ((Get-PublicResumeRepresentation @($ranged, $remaining) $checkpoint $continuation 20L) -ceq
    '206 Partial Content') 'Contiguous 206 responses did not prove the resumed suffix.'
Check ((Get-PublicResumeRepresentation @($ignored) $checkpoint $fallback 20L) -ceq
    '200 OK full body fallback') 'A direct full response to a range did not prove fallback.'
Check ((Get-PublicResumeRepresentation @($unsatisfiable, $full) $checkpoint $fallback 20L) -ceq
    '200 OK full body fallback') 'A rejected range followed by a clean full response did not prove fallback.'
Reject { Get-PublicResumeRepresentation @($full) $checkpoint $fallback 20L } 'did not send'
Reject { Get-PublicResumeRepresentation @($ranged) $checkpoint $continuation 20L } 'did not cover'
Reject { Get-PublicResumeRepresentation @($ranged, $remaining) $checkpoint $fallback 20L } 'did not cover'
$wrongTag = $remaining.Clone()
$wrongTag.entity = '"different-entity"'
Reject { Get-PublicResumeRepresentation @($ranged, $wrongTag) $checkpoint $continuation 20L } 'validator'
$lateFull = $ignored.Clone()
$lateFull.range = $remaining.range
$lateFallback = @{ firstWriteOffset = 6L; bytes = 27L }
Check ((Get-PublicResumeRepresentation @($ranged, $lateFull) $checkpoint $lateFallback 20L) -ceq
    '200 OK full body fallback') 'A full response after a partial suffix did not prove fallback and both reads.'
Reject { Get-PublicResumeRepresentation @($ranged, $lateFull) $checkpoint $fallback 20L } 'byte-zero fallback'
Reject { Get-PublicResumeRepresentation @($ranged, $remaining) $null $continuation 20L } 'without a checkpoint'
Reject { Get-PublicResumeRepresentation @($full) $null @{ firstWriteOffset = 0L; bytes = 19L } 20L } 'without a checkpoint'
$encoded = $full.Clone()
$encoded.contentEncoding = 'gzip'
Reject { Get-PublicResumeRepresentation @($encoded) $null $fallback 20L } 'without a checkpoint'

$offlineContext = [pscustomobject]@{ server = @{ Prefix = $publisher.AbsoluteUri } }
$offline = @{ publicPublisher = $publisher.AbsoluteUri; offlineRejection = 'Transport'; offlineBlockedConnections = 1
    transferReads = @(); transferResponses = @() }
Assert-PublicPlayerTransport $offlineContext $offline $false
$checks++
$offline.offlineBlockedConnections = 0
Reject { Assert-PublicPlayerTransport $offlineContext $offline $false } 'prove blocked transport'
$offline.offlineBlockedConnections = 1
$offline.transferReads = @(@{ bytes = 98 })
Reject { Assert-PublicPlayerTransport $offlineContext $offline $false } 'zero artifact reads'
$offline.publicPublisher = 'https://different.example/'
Reject { Assert-PublicPlayerTransport $offlineContext $offline $true } 'unexpected HTTPS publisher'

$parent = Get-YLTestPath $TemporaryRoot
if (-not [IO.Directory]::Exists($parent)) { throw 'TemporaryRoot must exist.' }
$key = 'yl-public-update-contract-' + [guid]::NewGuid().ToString('N')
$sandbox = Join-Path $parent $key
$null = New-Item -ItemType Directory -Path $sandbox
try {
    $source = Join-Path $sandbox 'Source'
    $export = Join-Path $sandbox 'Export'
    $null = [IO.Directory]::CreateDirectory($source)
    $null = [IO.Directory]::CreateDirectory($export)

    function New-FixtureFile([string] $Name, [string] $Content) {
        $path = Join-Path $source $Name
        [IO.File]::WriteAllText($path, $Content, [Text.UTF8Encoding]::new($false))
        return $path
    }

    function New-FixtureArtifact([string] $Route, [string] $Kind, [string] $File) {
        return @{ route = $Route; source = [uri]::new($publisher, $Route).AbsoluteUri; kind = $Kind
            length = [IO.FileInfo]::new($File).Length; sha256 = Get-YLFrozenFileSha256 $File }
    }

    $aFile = New-FixtureFile 'a.bundle' 'Public fixture A'
    $bFile = New-FixtureFile 'b.bundle' 'Public fixture B'
    $aAnnouncement = New-FixtureFile 'a.json' 'Fixture stage A envelope'
    $bAnnouncement = New-FixtureFile 'b.json' 'Fixture stage B envelope'
    $privateFile = New-FixtureFile 'scratch.authoring' 'Synthetic unpublished fixture material'
    $a = New-FixtureArtifact 'A/ordinary/a.bundle' Bundle $aFile
    $b = New-FixtureArtifact 'B/protected/b.bundle' Ciphertext $bFile
    & {
        $largeFile = Join-Path $source 'ordinary.bundle'
        [IO.File]::WriteAllBytes($largeFile, [byte[]]::new(5MB))
        $ordinary = New-FixtureArtifact 'B/ordinary/large.bundle' Bundle $largeFile
        $ordinary.dependencies = @()
        $ordinaryTarget = ([uri]$ordinary.source).AbsolutePath
        $plannedDigest = 'b' * 64
        $runNames = [Collections.Generic.List[string]]::new()
        $round = [pscustomobject]@{ initialEntity = ''; fault = ''; prepared = $false }
        $plain = [pscustomobject]@{
            report = @{}; encrypted = $false; userData = (Join-Path $sandbox 'Plain')
            update = @{ dependencyArtifactSha256 = $ordinary.sha256 }
            versions = @{
                valid = @{ digest = $plannedDigest; manifest = @{ catalogRoute = ''; descriptionRoute = ''
                    startupRoutes = @($ordinary.route); artifacts = @($ordinary) } }
                artifacts = @{ $ordinaryTarget = @{ path = $largeFile } }
            }
        }
        $store = Join-Path $plain.userData 'YLResourceContent/fixture'
        $null = [IO.Directory]::CreateDirectory((Join-Path $store 'objects'))
        [IO.File]::WriteAllText((Join-Path $store 'state'), 'Synthetic installed baseline state')
        $paths = Get-UpdateResumeFiles $plain $ordinary

        function Invoke-UpdateRun {
            [CmdletBinding()]
            param($Context, $Name, $Operation, $Outcome, $Active, $Previous, $Highest, $Boot,
                [switch] $Advance, $TransferCancelRoute, $TransferCancelAfterBytes)
            $runNames.Add($Name)
            $result = @{ checkedDigest = $plannedDigest; transferReads = @(); transferResponses = @() }
            switch ($Outcome) {
                TransferCanceled {
                    Check ($TransferCancelRoute -ceq $ordinaryTarget -and $TransferCancelAfterBytes -eq 2MB) 'The controller did not interrupt the signed dependency.'
                    $result.transferReads = @(@{ target = $ordinaryTarget; firstWriteOffset = 0L; bytes = 2MB; reads = 16 })
                    $result.transferResponses = @(@{ target = $ordinaryTarget; range = ''; ifRange = ''; entity = $round.initialEntity
                        status = 200; contentRange = ''; contentEncoding = ''; declared = $ordinary.length })
                    if ($round.fault -ceq 'leftover-checkpoint') { [IO.File]::WriteAllText($paths.marker, 'unexpected marker') }
                }
                Prepared {
                    [IO.File]::Copy($largeFile, $paths.published, $true)
                    if ($round.fault -ceq 'bad-hash') { Flip-UpdateArtifactByte $paths.published }
                    $result.transferReads = @(@{ target = $ordinaryTarget; firstWriteOffset = 0L; bytes = $ordinary.length; reads = 40 })
                    $result.transferResponses = @(@{ target = $ordinaryTarget; range = ''; ifRange = ''; entity = '"fresh"'
                        status = 200; contentRange = ''; contentEncoding = ''; declared = $ordinary.length })
                    if ($round.fault -ceq 'unexpected-range') { $result.transferResponses[0].range = 'bytes=0-' }
                    $round.prepared = $true
                }
            }
            if ($Boot -ceq 'Activated' -or $Boot -ceq 'RolledBack') {
                Check ($round.prepared -and $Advance) 'Version switching ran before the restarted transfer prepared the signed release.'
            }
            return $result
        }

        foreach ($initialEntity in @($null, '', 'W/"weak"')) {
            $round.initialEntity = $initialEntity
            $round.prepared = $false
            $plain.report = @{}
            $runNames.Clear()
            Invoke-PublicUpdate $plain
            Invoke-PublicOffline $plain
            Check (-not $plain.report.interruptedTransfer.checkpointAvailable -and
                $null -eq $plain.report.interruptedTransfer.checkpoint -and
                -not $plain.report.restartedTransfer.resumeSucceeded -and
                $plain.report.restartedTransfer.representation -ceq '200 OK full body without checkpoint' -and
                -not $plain.report.ContainsKey('resumedTransfer') -and
                $plain.report.restartedTransfer.publishedSha256 -ceq $ordinary.sha256) 'The safe full download evidence was missing or marked as resumed.'
            Check ($runNames.Contains('b-activate-public-restart') -and $runNames.Contains('a-rollback-offline') -and
                $runNames[-1] -ceq 'a-restart-after-rollback-offline') 'The full download did not reach activation and offline rollback.'
            [IO.File]::Delete($paths.published)
        }

        foreach ($case in @(
            @{ fault = 'leftover-checkpoint'; message = 'without a strong ETag' },
            @{ fault = 'unexpected-range'; message = 'without a checkpoint' },
            @{ fault = 'bad-hash'; message = 'does not match' }
        )) {
            $round.fault = $case.fault
            $runNames.Clear()
            Reject { Invoke-PublicUpdate $plain } $case.message
            Check (-not $runNames.Contains('b-activate-public-restart')) 'An invalid restarted transfer reached release activation.'
            [IO.File]::Delete($paths.marker)
            [IO.File]::Delete($paths.published)
        }
        $round.initialEntity = '"strong"'
        $round.fault = ''
        Reject { Invoke-PublicUpdate $plain } 'with a strong ETag did not leave both checkpoint files'
    }
    $installed = @{ source = 'install:settings-copy.json'; kind = 'Catalog' }
    $artifacts = @{
        ([uri]$a.source).AbsolutePath = @{ path = $aFile }
        ([uri]$b.source).AbsolutePath = @{ path = $bFile }
        '/public/run/scratch.authoring' = @{ path = $privateFile }
    }
    $plan = [pscustomobject]@{
        results = $export; server = @{ Prefix = $publisher.AbsoluteUri }
        report = @{
            profile = 'Unity6'; cell = 'Encrypted'; baselineAnnouncement = @{ path = $aAnnouncement; digest = 'a' * 64
                manifest = @{ releaseId = 'A'; artifacts = @($installed, $a) } }
        }
        versions = @{
            artifacts = $artifacts; valid = @{ path = $bAnnouncement; digest = 'b' * 64
                manifest = @{ releaseId = 'B'; artifacts = @($installed, $a, $b) } }
        }
    }

    $manifestPath = New-PublicExport $plan
    $manifest = Read-YLPackageEvidenceJson $manifestPath
    $stageA = @(Get-PublicStageEntries $manifest A)
    $stageB = @(Get-PublicStageEntries $manifest B)
    Check ($stageA.Count -eq 1 -and $stageA[0].path -ceq $a.route -and $stageA[0].sha256 -ceq $a.sha256) 'A export object mismatch.'
    Check ($stageB.Count -eq 1 -and $stageB[0].path -ceq $b.route -and $stageB[0].sha256 -ceq $b.sha256) 'B duplicated A or exported the wrong object.'
    foreach ($stage in $manifest.stages) {
        $announcement = Get-PublicStageEntries $manifest $stage.id -Announcement
        Check ($announcement.path -ceq 'announcement.json' -and $announcement.localPath -ceq "Announcement/$($stage.id)/announcement.json") 'The announcements must be staged separately.'
        foreach ($object in @($stage.immutable) + @($announcement)) {
            $path = Join-Path $export $object.localPath
            Check ([IO.FileInfo]::new($path).Length -eq $object.bytes -and
                (Get-YLFrozenFileSha256 $path) -ceq $object.sha256) 'Export bytes differ from the publication manifest.'
        }
    }
    Check (@(Get-YLTestTreeFiles $export).Count -eq 5) 'The export contains an unlisted or private file.'
    function Copy-Manifest {
        return (ConvertTo-Json -InputObject $manifest -Depth 15 | ConvertFrom-Json -AsHashtable)
    }
    $bad = Copy-Manifest
    $bad.stages[1].immutable[0].path = '../forbidden.bundle'
    Reject { Get-PublicStageEntries $bad B } 'Invalid public object metadata'
    $bad = Copy-Manifest
    $bad.stages[1].immutable[0].localPath = 'Immutable/../forbidden.bundle'
    Reject { Get-PublicStageEntries $bad B } 'Invalid public object metadata'
    $bad = Copy-Manifest
    $bad.stages[1].announcement.path = $b.route
    Reject { Get-PublicStageEntries $bad B -Announcement } 'Invalid announcement metadata'
    $bad = Copy-Manifest
    $bad.stages[1].immutableBytes++
    Reject { Get-PublicStageEntries $bad B } 'stage bytes'
    $bad = Copy-Manifest
    $bad.stages[1].immutableCount++
    Reject { Get-PublicStageEntries $bad B } 'Incomplete publication'
    $bad = Copy-Manifest
    $bad.stages[1].immutable += $bad.stages[1].immutable[0]
    $bad.stages[1].immutableCount++
    $bad.stages[1].immutableBytes += $bad.stages[1].immutable[0].bytes
    Reject { Get-PublicStageEntries $bad B } 'Invalid public object metadata'

    Add-Type -TypeDefinition @"
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

public sealed class YLPublicObjectContractHandler : HttpMessageHandler
{
    public HttpResponseMessage Response { get; set; }
    public Uri Target { get; private set; }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellation)
    {
        Target = request.RequestUri;
        return Response;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation) =>
        Task.FromResult(Send(request, cancellation));
}
"@
    $rows = [Collections.Generic.List[object]]::new()
    $transport = [YLPublicObjectContractHandler]::new()
    $client = [Net.Http.HttpClient]::new($transport)
    $route = [uri]::new($publisher, $b.route)
    try {
        foreach ($fault in @('none', 'redirect', 'encoded', 'range', 'truncated', 'bad-hash')) {
            $bytes = [IO.File]::ReadAllBytes($bFile)
            if ($fault -ceq 'bad-hash') { $bytes[0] = $bytes[0] -bxor 1 }
            if ($fault -ceq 'truncated') { $bytes = $bytes[0..($bytes.Length - 2)] }
            $status = if ($fault -ceq 'redirect') { [Net.HttpStatusCode]::Redirect } else { [Net.HttpStatusCode]::OK }
            $transport.Response = [Net.Http.HttpResponseMessage]::new($status)
            $transport.Response.Content = [Net.Http.ByteArrayContent]::new([byte[]]$bytes)
            $null = $transport.Response.Headers.TryAddWithoutValidation('X-Cache', 'HIT')
            $transport.Response.Headers.ETag = [Net.Http.Headers.EntityTagHeaderValue]::new('"fixture-tag"')
            $transport.Response.Headers.AcceptRanges.Add('bytes')
            if ($fault -ceq 'encoded') { $transport.Response.Content.Headers.ContentEncoding.Add('gzip') }
            if ($fault -ceq 'range') {
                $transport.Response.Content.Headers.ContentRange = [Net.Http.Headers.ContentRangeHeaderValue]::new(0, 2, 3)
            }
            if ($fault -ceq 'none') {
                Read-PublicObject $route $stageB[0] 'synthetic' 1
                Check ($rows[-1].passed -and $rows[-1].cache -ceq 'HIT' -and $rows[-1].strongETag -and
                    $rows[-1].acceptsBytes -and $transport.Target.AbsoluteUri -ceq $route.AbsoluteUri) 'Complete response evidence differs.'
            } else {
                Reject { Read-PublicObject $route $stageB[0] 'synthetic' 1 } 'Unexpected HTTP response|Object mismatch'
                Check (-not $rows[-1].passed) "Invalid $fault response produced a passing row."
            }
        }
    } finally { $client.Dispose() }
} finally {
    $resolved = Get-YLTestPath $sandbox
    if ([IO.Path]::GetDirectoryName($resolved) -ine $parent -or [IO.Path]::GetFileName($resolved) -cne $key) {
        throw 'The temporary fixture escaped its owned directory.'
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}

"Public delivery offline contracts passed ($checks checks)."
