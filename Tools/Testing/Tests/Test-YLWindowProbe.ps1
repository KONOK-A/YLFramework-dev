#requires -Version 7.6
#requires -PSEdition Core
[CmdletBinding()]
param([Parameter(Mandatory)][string] $TemporaryRoot)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../Common/Workspace.ps1')

function Assert-Probe([bool] $Condition, [string] $Message) {
    if (!$Condition) { throw $Message }
}

function Assert-ProbeRefused([scriptblock] $Action, [string] $Pattern) {
    try { $null = & $Action }
    catch {
        if ($_.Exception -is [Management.Automation.CommandNotFoundException] -or $_.Exception.Message -notmatch $Pattern) { throw }
        return
    }
    throw "Expected a refusal matching $Pattern"
}

# 仅替换进程启动边界。宿主同步、租约、回执核验与实际回收都在临时目录中执行。
function Invoke-TestingProcess([string] $Exe, [string[]] $Arguments, [switch] $CleanupOwnedUnityHub) {
    $script:launches++
    if ($ProbeMethod -eq 'Example.Mutate') {
        [IO.File]::AppendAllText("$($hostRecord.path)\Assets\Editor\Probe.cs", '// changed by Editor')
    }
    $dir = $run.path
    Assert-Probe ($Arguments -contains $hostRecord.path -and $Arguments -contains $dir -and
        $Arguments -contains '-batchmode' -and $Arguments -contains $ProbeMethod) 'Probe argument mismatch.'
    $package = "$($hostRecord.path)\Library\PackageCache\com.example.fixture"
    $null = [IO.Directory]::CreateDirectory($package)
    if (![IO.File]::Exists("$package\package.json")) {
        [IO.File]::WriteAllText("$package\package.json", '{"name":"com.example.fixture"}')
    }
    [IO.File]::WriteAllText("$($hostRecord.path)\Library\ArtifactDB", 'cache')
    if ($ProbeMethod -eq 'Example.Foreign') {
        [IO.File]::WriteAllText("$($hostRecord.path)\Library\.pinned", 'keep')
    }
    $fact = [pscustomobject]@{
        purpose = 'YLTesting.Process'; schemaVersion = 1; invocationId = [guid]::NewGuid().ToString('N')
        pid = 1; exe = $Exe; log = "$dir\process-1.log"; status = 'Exited'; observedExit = $true; exitCode = 0
        timedOut = $false; cancelled = $false; forcedCleanup = $false; observerError = ''; cleanupError = ''
        isolatedDesktop = $true; jobAssigned = $true; activeProcesses = 0; streamsDrained = $true
    }
    Write-YLTestJson "$dir\process-1.log.identity.json" $fact
    Write-YLTestJson "$dir\process-1.log.exit.json" $fact
    $Summary.processes += $fact
    Write-YLTestJson "$dir\probe.json" @{ status = 'Passed'; pid = $script:probePid
        unityVersion = $EditorProfile.version; isBatchMode = $true }
    return $fact
}

function Invoke-Fixture([hashtable] $Options) {
    $result = [ordered]@{ schemaVersion = 1; status = 'PrerequisiteNotMet'; action = 'Probe'; processes = @(); reason = $null }
    $null = Invoke-YLWindowProbe @fixture @Options -Summary $result
    Assert-Probe ($result.status -ceq 'Passed' -and [IO.File]::Exists($result.summary)) 'Missing successful probe report.'
    return $result
}

$parent = Get-YLTestPath $TemporaryRoot
if (![IO.Directory]::Exists($parent)) { throw 'TemporaryRoot must exist.' }
$sandbox = Join-Path $parent ('yl-probe-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $sandbox
try {
    $repo = Join-Path $sandbox 'Repo'
    $tools = Join-Path $repo 'Tools/Testing'
    $null = [IO.Directory]::CreateDirectory("$tools\Common")
    foreach ($file in 'Common/CacheReferences.ps1','Invoke-YLTestMaintenance.ps1','UnityHost.ps1','Common/Results.ps1','Common/Workspace.ps1',
        'Common/Process.ps1','Common/Packages.ps1','Common/Check.ps1','Common/ProbeCache.ps1','Common/Probe.ps1') {
        Copy-Item -LiteralPath (Join-Path "$PSScriptRoot/.." $file) -Destination (Join-Path $tools $file)
    }
    foreach ($file in 'Common/Process.ps1','Common/Results.ps1','Common/Check.ps1','UnityHost.ps1',
        'Common/ProbeCache.ps1','Common/Probe.ps1') {
        . (Join-Path $tools $file)
    }
    $work = Join-Path $sandbox 'W'
    $src = Join-Path $sandbox 'Fixture'
    $null = [IO.Directory]::CreateDirectory("$src\Assets\Editor")
    $null = [IO.Directory]::CreateDirectory("$src\Packages")
    $driver = "$src\Assets\Editor\Probe.cs"
    [IO.File]::WriteAllText($driver, '// first')
    $manifest = "$src\Packages\manifest.json"
    [IO.File]::WriteAllText($manifest, '{"dependencies":{"com.example.a":"1.0.0","com.example.b":"1.0.0"}}')
    [IO.File]::WriteAllText("$sandbox\Unity.exe", 'offline fixture')
    $fixture = @{ Repository = $repo; WorkspaceRoot = $work; Unity = "$sandbox\Unity.exe"; ProbeRoot = $src
        ProbeMethod = 'Example.Run'; EditorProfile = [pscustomobject]@{ version = '6000.3.27f1' } }
    $script:launches = 0
    $script:probePid = 1
    $runner = "$tools\Invoke-YLTestMaintenance.ps1"
    $preview = @{ WorkspaceRoot = $work; ProbeCache = $true }

    $first = Invoke-Fixture @{ KeepWarm = $true; KeepReport = $true }
    $project = $first.host.path
    $library = "$project\Library"
    $cached = "$library\PackageCache\com.example.fixture\package.json"
    $stamp = [IO.File]::GetLastWriteTimeUtc($cached)
    $bytes = ([IO.FileInfo]$cached).Length + ([IO.FileInfo]"$library\ArtifactDB").Length
    Assert-Probe ($first.host.beforeBytes -eq 0 -and $first.host.generatedBytes -eq $bytes -and
        $first.retention.retainedBytes -eq $bytes -and $first.retention.removedBytes -eq 0) 'Incorrect cold probe accounting.'
    $warm = Read-YLCheckJson (Read-YLCheckJson $first.summary).retentionFile
    Assert-Probe ($warm.nextStep -ceq $first.retention.nextStep -and $warm.nextStep.Contains('-KeepWarm') -and
        $warm.nextStep.Contains('-ProbeCache')) 'A warm run needs an actionable handoff in both receipts.'
    [IO.File]::WriteAllText($manifest, '{ "dependencies": { "com.example.b":"1.0.0", "com.example.a":"1.0.0" } }')
    [IO.File]::WriteAllText($driver, '// second')
    $fixture.ProbeMethod = 'Example.Updated'
    $second = Invoke-Fixture @{ KeepWarm = $true }
    Assert-Probe ($first.host.created -and !$second.host.created -and $second.host.id -ceq $first.host.id -and
        $second.host.beforeBytes -eq $bytes -and $second.inputIdentity.sha256 -cne $first.inputIdentity.sha256 -and
        $second.summary -ine $first.summary -and [IO.File]::Exists($first.summary) -and
        [IO.File]::ReadAllText("$project\Assets\Editor\Probe.cs") -ceq '// second' -and
        [IO.File]::GetLastWriteTimeUtc($cached) -eq $stamp) 'Changing the driver must reuse the warm host and keep separate reports.'
    $changedManifest = [IO.File]::ReadAllText($manifest)
    [IO.File]::WriteAllText($manifest, $changedManifest.Replace('1.0.0','2.0.0'))
    $different = Invoke-Fixture @{}
    Assert-Probe ($different.host.id -cne $first.host.id) 'Different package versions must not share a host.'
    [IO.File]::WriteAllText($manifest, $changedManifest)
    $count = $script:launches
    $null = [IO.Directory]::CreateDirectory("$project\PackageSources")
    foreach ($unexpected in "$project\Assets\Extra.asset", "$project\PackageSources\Extra.cs") {
        [IO.File]::WriteAllText($unexpected, 'external')
        Assert-ProbeRefused { Invoke-Fixture @{} } 'unmanaged'
        Assert-Probe ($count -eq $script:launches -and [IO.File]::Exists($unexpected)) 'Unexpected input was used or overwritten.'
        [IO.File]::Delete($unexpected)
    }

    $before = Invoke-Fixture @{ Baseline = $true; KeepArtifacts = $true }
    Assert-Probe ($before.retention.nextStep.Contains('-KeepReport')) 'A fixed run should explain report-only retention.'
    $fixedTree = Get-YLProbeTree $before.host
    $baseline = Invoke-Fixture @{ Baseline = $true }
    Assert-Probe ($baseline.host.id -cne $before.host.id -and $baseline.host.id -cne $first.host.id -and
        (Get-YLProbeTree $before.host).stamp -ceq $fixedTree.stamp) 'Fixed artifacts blocked or changed during normal baseline use.'
    $fixture.EditorProfile.version = '2022.3.62f3'
    $older = Invoke-Fixture @{}
    $fixture.EditorProfile.version = '6000.3.27f1'
    Assert-Probe (@(($older.host.id, $before.host.id, $first.host.id) | Sort-Object -Unique).Count -eq 3 -and
        $older.retention.removedBytes -eq $bytes -and $older.retention.retainedBytes -eq 0 -and
        ![IO.Path]::Exists("$($older.host.path)\Library")) 'Baseline or Editor version collided, or one-shot cache leaked.'

    $script:probePid = 2
    Assert-ProbeRefused { Invoke-Fixture @{} } 'probe|pid|identity'
    foreach ($attempt in 1..3) {
        Assert-ProbeRefused { Invoke-Fixture @{ RetryProbe = $true } } 'probe|pid|identity'
    }
    $failures = @(Get-ChildItem (Split-Path (Split-Path $first.summary)) -Directory |
        Where-Object { (Read-YLCheckJson "$($_.FullName)\summary.json").status -eq 'Failed' })
    Assert-Probe ($failures.Count -eq 3) 'Unpinned failures must obey the ordinary rotation limit.'
    $failed = Read-YLCheckJson (Join-Path $failures[0].FullName 'probe-retention.json')
    Assert-Probe ($failed.nextStep.Contains('-RetryProbe') -and !$failed.nextStep.Contains('-ProbeCache')) 'Failures need review before retry, not cache removal.'
    $script:probePid = 1
    $count = $script:launches
    Assert-ProbeRefused { Invoke-Fixture @{} } 'retry|failed|prior'
    [IO.File]::WriteAllText("$library\external.txt", 'new data after failure')
    Assert-ProbeRefused { Invoke-Fixture @{ RetryProbe = $true } } 'changed'
    Assert-Probe ([IO.File]::Exists("$library\external.txt")) 'Retry discarded new data.'
    [IO.File]::Delete("$library\external.txt")
    $blocked = & $runner @preview | ConvertFrom-Json
    Assert-Probe ($script:launches -eq $count -and $blocked.eligibleCount -eq 0 -and $blocked.protectedCount -eq 2 -and
        [IO.File]::Exists($cached)) 'Failed or pinned probe was overwritten or offered for cleanup.'
    $retry = Invoke-Fixture @{ RetryProbe = $true; KeepWarm = $true; KeepReport = $true }
    Assert-Probe ($retry.host.id -ceq $first.host.id) 'Retry must revalidate the same host.'

    $workspace = Initialize-YLTestWorkspace $work $repo
    $ordinary = New-YLTestDirectory $workspace Host 'R123456'
    $null = [IO.Directory]::CreateDirectory("$($ordinary.path)\Library")
    $plan = & $runner @preview | ConvertFrom-Json
    Assert-Probe ($plan.eligibleCount -eq 1 -and $plan.eligibleBytes -eq $bytes -and
        $plan.areas.Hosts.probes.count -eq 5 -and $plan.areas.Hosts.otherHosts.count -eq 1 -and
        $plan.removedCount -eq 0 -and [IO.File]::Exists($cached)) 'Expected a read-only preview of one warm Library.'
    $lease = Lock-YLTestDirectory $workspace $project
    try { Assert-ProbeRefused { & $runner @preview -Apply -PlanId $plan.planId } 'changed' }
    finally { $lease.Dispose() }
    $busy = [IO.File]::Open($cached, 'Open', 'Read', 'None')
    try {
        Assert-ProbeRefused { & $runner @preview -Apply -PlanId $plan.planId } 'process cannot access|in use|another process|占用|访问|changed'
        Assert-Probe ([IO.File]::Exists("$library\ArtifactDB")) 'A locked file allowed partial removal.'
    } finally { $busy.Dispose() }
    $exitFile = Join-Path (Split-Path $retry.summary) 'process-1.log.exit.json'
    [IO.File]::Move($exitFile, "$exitFile.bak")
    Assert-ProbeRefused { & $runner @preview -Apply -PlanId $plan.planId } 'changed'
    [IO.File]::Move("$exitFile.bak", $exitFile)
    $null = [IO.Directory]::CreateDirectory("$repo\LocalDocs")
    [IO.File]::WriteAllText("$repo\LocalDocs\links.md", $cached.Replace('\','/'))
    Assert-ProbeRefused { & $runner @preview -Apply -PlanId $plan.planId } 'changed'
    Assert-ProbeRefused { Invoke-Fixture @{} } 'referenced'
    Assert-Probe ([IO.File]::Exists($cached)) 'Automatic cleanup crossed a retained reference.'
    [IO.File]::Delete("$repo\LocalDocs\links.md")
    [IO.File]::WriteAllText("$library\unexpected.txt", 'external')
    Assert-ProbeRefused { & $runner @preview -Apply -PlanId $plan.planId } 'changed'
    Assert-Probe ([IO.File]::Exists("$library\unexpected.txt") -and [IO.File]::Exists($cached)) 'Stale plan removed data.'
    Assert-ProbeRefused { Invoke-Fixture @{ RetryProbe = $true } } 'changed'
    [IO.File]::Delete("$library\unexpected.txt")
    # 模拟清理已写下待删清单，中途只移除了第一个文件。
    $intent = Join-Path (Split-Path $retry.summary) 'pruning.txt'
    [IO.File]::WriteAllLines($intent, (Get-YLProbeTree $retry.host).entries)
    [IO.File]::Delete("$library\ArtifactDB")
    Assert-ProbeRefused { & $runner @preview -Apply -PlanId $plan.planId } 'changed'
    Assert-ProbeRefused { Invoke-Fixture @{} } 'interrupted|maintenance'
    $resume = & $runner @preview | ConvertFrom-Json
    Assert-Probe ($resume.eligibleCount -eq 1 -and $resume.eligibleBytes -eq ([IO.FileInfo]$cached).Length) 'Wrong remaining size.'
    [IO.File]::WriteAllText("$library\external.txt", 'new data during pruning')
    Assert-ProbeRefused { & $runner @preview -Apply -PlanId $resume.planId } 'changed'
    [IO.File]::Delete("$library\external.txt")
    [IO.File]::Move($cached, "$sandbox\original.json")
    [IO.File]::WriteAllText($cached, 'changed during pruning')
    Assert-ProbeRefused { & $runner @preview -Apply -PlanId $resume.planId } 'changed'
    [IO.File]::Delete($cached)
    [IO.File]::Move("$sandbox\original.json", $cached)
    $done = & $runner @preview -Apply -PlanId $resume.planId | ConvertFrom-Json
    Assert-Probe ($done.removedCount -eq 1 -and $done.removedBytes -eq $resume.eligibleBytes -and ![IO.Path]::Exists($intent) -and
        ![IO.Path]::Exists($library) -and [IO.File]::Exists($retry.summary) -and [IO.File]::Exists("$project\Packages\manifest.json") -and
        [IO.Directory]::Exists("$($ordinary.path)\Library") -and [IO.Directory]::Exists("$($before.host.path)\Library")) 'Cleanup scope mismatch.'
    Assert-ProbeRefused { & $runner @preview -Apply -PlanId $resume.planId } 'changed'
    $cold = Invoke-Fixture @{}
    Assert-Probe ($cold.host.id -ceq $first.host.id -and $cold.host.beforeBytes -eq 0 -and ![IO.Path]::Exists($library)) 'A retired cache must not force a new host.'
    Assert-Probe (![IO.File]::Exists($second.summary) -and [IO.File]::Exists($first.summary)) 'Probe reports did not rotate or a retained report was lost.'
    Assert-Probe (!$cold.retention.Contains('nextStep')) 'A retired cache should not advertise further work.'
    $fixture.ProbeMethod = 'Example.Mutate'
    Assert-ProbeRefused { Invoke-Fixture @{} } 'Staged probe input changed'
    Assert-Probe ([IO.File]::Exists($cached)) 'A mutated input triggered automatic deletion.'
    $fixture.ProbeMethod = 'Example.Foreign'
    Assert-ProbeRefused { Invoke-Fixture @{ Baseline = $true } } 'Protected nested'
    $foreign = Get-ChildItem (Split-Path (Split-Path $baseline.summary)) -Directory |
        Where-Object { Test-Path "$($_.FullName)\summary.json" } |
        ForEach-Object { Read-YLCheckJson "$($_.FullName)\summary.json" } |
        Where-Object status -eq 'Failed'
    Assert-Probe ($foreign.reason -match 'inventory' -and [IO.File]::Exists("$($baseline.host.path)\Library\.pinned")) 'Inventory failure lost the terminal report or protected content.'
    'PASS: probe reuse, isolation, failure, retry, pins, references, preview and cache retirement.'
} finally {
    if ((Get-YLTestPath $sandbox) -ine $sandbox -or [IO.Path]::GetDirectoryName($sandbox) -ine $parent) { throw 'Unexpected test fixture.' }
    [IO.Directory]::Delete($sandbox, $true)
}
