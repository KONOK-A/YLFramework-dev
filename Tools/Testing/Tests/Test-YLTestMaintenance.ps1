#requires -Version 7.6
#requires -PSEdition Core
[CmdletBinding()]
param([Parameter(Mandatory)][string] $TemporaryRoot)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../Common/Results.ps1')

function Assert-Condition([bool] $Condition, [string] $Message) {
    if (!$Condition) { throw $Message }
}

function Assert-Refused([scriptblock] $Action, [string] $Pattern) {
    try { $null = & $Action }
    catch { if ($_.Exception.Message -match $Pattern) { return }; throw }
    throw "Expected a refusal matching $Pattern"
}

function New-OfflineFixture {
    $hash = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $cache = New-YLTestDirectory $workspace Cache ('Offline-' + $hash.Substring(0,32))
    $build = [IO.Directory]::CreateDirectory((Join-Path $cache.path 'Build'))
    $files = foreach ($name in 'YLFramework.Tests.EditMode.exe','YLFramework.Runtime.dll','nunit.framework.dll') {
        $path = Join-Path $build.FullName $name
        [IO.File]::WriteAllText($path, "offline fixture $name")
        @{ name = $name; sha256 = (Get-FileHash -LiteralPath $path).Hash }
    }
    Write-YLTestJson (Join-Path $build.FullName 'build.json') @{ sourceIdentity = $hash; files = $files }
    return $cache
}

function New-BeeFixture {
    $project = New-YLTestDirectory $workspace Host 'R54321A'
    $run = New-YLTestDirectory $workspace Result 'Run-Daily-Example-6000.3.27f1'
    $null = [IO.Directory]::CreateDirectory("$($project.path)\Library\Bee\artifacts")
    [IO.File]::WriteAllText("$($project.path)\Library\Bee\bee_backend.info", 'generated')
    [IO.File]::WriteAllText("$($project.path)\Library\keep.txt", 'outside Bee')
    $identity = @{ schemaVersion = 1; repository = $repo; profile = 'Unity'; sha256 = 'a'*64 }
    $selection = New-YLTestSelection $identity @(@{ assembly = 'Example.Tests'; fullName = 'Example.Case'; mode = 'EditMode'; runState = 'Runnable' })
    $inputHash = 'b'*64
    Write-YLTestJson "$($project.path)\.yl-inputs.json" @{ purpose = 'YLTesting.HostInputs'; hostId = $project.id; inputHash = $inputHash }
    $dir = $run.path
    $null = [IO.Directory]::CreateDirectory("$dir\Discover")
    Write-YLTestJson "$dir\Discover\request.json" @{ hostId = $project.id; resultId = $run.id; workspaceId = $workspace.id
        inputHash = $inputHash; action = 'Discover' }
    Write-YLTestJson "$dir\selection.json" $selection
    $null = [IO.Directory]::CreateDirectory("$dir\Run-EditMode")
    $xml = "$dir\Run-EditMode\results-EditMode.xml"
    [IO.File]::WriteAllText($xml, '<test-suite type="Assembly" name="Example.Tests.dll" result="Passed" total="1" passed="1" failed="0" skipped="0" inconclusive="0"><test-case fullname="Example.Case" result="Passed"/></test-suite>')
    $process = @{ purpose = 'YLTesting.Process'; schemaVersion = 1; invocationId = [guid]::NewGuid().ToString('N')
        pid = 1; exe = "$repo\Unity.exe"; log = "$dir\process-1.log"; status = 'Exited'; observedExit = $true; exitCode = 0
        timedOut = $false; cancelled = $false; forcedCleanup = $false; observerError = ''; cleanupError = ''
        jobAssigned = $true; activeProcesses = 0; streamsDrained = $true }
    Write-YLTestJson "$dir\process-1.log.identity.json" $process
    Write-YLTestJson "$dir\process-1.log.exit.json" $process
    $mode = @{ status = 'Passed'; mode = 'EditMode'; total = 1; passed = 1; failed = 0; skipped = 0 }
    $report = "$dir\summary.json"
    Write-YLTestJson $report @{ schemaVersion = 1; workspace = $workspace.root; ownerId = $run.id; host = $project
        action = 'Run'; profile = 'Unity'; status = 'Passed'; summary = $report; endUtc = [datetime]::UtcNow.AddMinutes(1).ToString('o')
        inputIdentity = $identity; selection = "$dir\selection.json"; unity = @{ executable = $process.exe }
        processes = @($process); xml = @($xml); testResult = $mode + @{ modes = @($mode) } }
    return $report
}

$parent = Get-YLTestPath $TemporaryRoot
if (![IO.Directory]::Exists($parent)) { throw 'TemporaryRoot must exist.' }
$sandbox = Join-Path $parent ('yl-maint-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $sandbox
try {
    # 在工具副本旁设置本机资料，不能用测试去改开发仓库的回执或标记。
    $repo = Join-Path $sandbox 'Repo'
    $tools = Join-Path $repo 'Tools/Testing'
    $null = [IO.Directory]::CreateDirectory("$tools\Common")
    foreach ($file in 'Common/CacheReferences.ps1','Invoke-YLTestMaintenance.ps1','UnityHost.ps1','Common/Results.ps1','Common/Check.ps1',
        'Common/Workspace.ps1','Common/Process.ps1','Common/Packages.ps1') {
        Copy-Item -LiteralPath (Join-Path "$PSScriptRoot/.." $file) -Destination (Join-Path $tools $file)
    }
    $runner = Join-Path $tools 'Invoke-YLTestMaintenance.ps1'
    $work = Join-Path $sandbox 'Workspace'
    Assert-Refused { & $runner -WorkspaceRoot $work } 'workspace|not find'
    Assert-Condition (![IO.Path]::Exists($work)) 'A preview created the workspace.'
    $workspace = Initialize-YLTestWorkspace $work $repo
    $otherRepo = [IO.Directory]::CreateDirectory((Join-Path $sandbox 'OtherRepo'))
    $other = Initialize-YLTestWorkspace (Join-Path $sandbox 'Other') $otherRepo.FullName
    Assert-Refused { & $runner -WorkspaceRoot $other.root } 'identity mismatch'
    $empty = & $runner -WorkspaceRoot $work | ConvertFrom-Json
    Assert-Condition ($empty.candidates.Count -eq 0 -and $empty.eligibleBytes -eq 0) 'Unexpected empty workspace totals.'
    $obsolete = New-OfflineFixture
    $pinned = New-OfflineFixture
    $locked = New-OfflineFixture
    $changed = New-OfflineFixture
    $inUse = New-OfflineFixture
    $historical = New-OfflineFixture
    $extra = New-OfflineFixture
    $local = New-OfflineFixture
    $receipt = New-YLTestDirectory $workspace Result 'Run-Quick-Example-6000.3.27f1'
    Write-YLTestJson "$($receipt.path)\selection.json" @{ path = "$($inUse.path)\Build\YLFramework.Runtime.dll" }
    [IO.File]::WriteAllText("$($pinned.path)\.pinned", 'keep')
    [IO.File]::AppendAllText("$($changed.path)\Build\YLFramework.Runtime.dll", 'changed')
    [IO.File]::WriteAllText("$($extra.path)\notes.txt", 'user data')
    $null = [IO.Directory]::CreateDirectory("$repo\LocalDocs")
    [IO.File]::WriteAllText("$repo\LocalDocs\links.md", $local.path)
    Write-YLTestJson "$work\workspace-index.json" @{ workspaceRoot = $work; repository = $repo; additionalArtifacts = @()
        entries = @(@{ path = "$work\Archive\history"; originalPath = "$($historical.path)\Build" },
            @{ path = $null; originalPath = "$work\retired"; status = 'Removed' }) }
    $unknown = [IO.Directory]::CreateDirectory("$work\Cache\Offline-unknown")
    $nested = Initialize-YLTestWorkspace "$($unknown.FullName)\Workspace" $repo
    $lease = Lock-YLTestDirectory $workspace $locked.path
    try {
        $plan = & $runner -WorkspaceRoot $work | ConvertFrom-Json
        $free = @($plan.candidates | Where-Object status -eq Eligible)
        Assert-Condition ($free.Count -eq 1 -and $free[0].path -eq $obsolete.path -and $plan.eligibleBytes -gt 0 -and
            !$plan.removedBytes -and [IO.Directory]::Exists($obsolete.path)) 'Only the orphan cache should be eligible.'
        Assert-Condition ($plan.areas.Cache.skippedWorkspaces -eq 1 -and $plan.candidates.Count -eq 9) 'Nested workspace or exclusions not reported.'
        Assert-Refused { & $runner -WorkspaceRoot $work -Apply } 'PlanId'
        $busyFile = [IO.File]::Open("$($obsolete.path)\Build\YLFramework.Runtime.dll", 'Open', 'Read', 'None')
        try { Assert-Refused { & $runner -WorkspaceRoot $work -Apply -PlanId $plan.planId } 'candidates changed' }
        finally { $busyFile.Dispose() }
        $junction = Join-Path $obsolete.path 'nested'
        $null = New-Item -ItemType Junction -Path $junction -Target $otherRepo.FullName
        try {
            $linked = & $runner -WorkspaceRoot $work | ConvertFrom-Json
            Assert-Condition ($linked.areas.Cache.skippedLinks -eq 1 -and !$linked.eligibleBytes) 'A linked output was eligible.'
        } finally { [IO.Directory]::Delete($junction, $false) }
        [IO.File]::WriteAllText("$work\later.txt", $obsolete.path)
        Assert-Refused { & $runner -WorkspaceRoot $work -Apply -PlanId $plan.planId } 'candidates changed'
        Assert-Condition ([IO.Directory]::Exists($obsolete.path)) 'A new reference did not invalidate the preview.'
        [IO.File]::Delete("$work\later.txt")
        $done = & $runner -WorkspaceRoot $work -Apply -PlanId $plan.planId | ConvertFrom-Json
        Assert-Condition ($done.removedBytes -eq $plan.eligibleBytes -and ![IO.Path]::Exists($obsolete.path)) 'Reviewed cache not removed.'
        foreach ($item in $pinned,$locked,$changed,$inUse,$historical,$extra,$local) {
            Assert-Condition ([IO.File]::Exists("$($item.path)\Build\build.json")) 'A protected cache was modified.'
        }
        Assert-Condition ([IO.Directory]::Exists($nested.root)) 'Nested workspace removed.'
    } finally { $lease.Dispose() }
    [IO.File]::WriteAllText("$($locked.path)\.pinned", 'keep')

    $report = New-BeeFixture
    $project = "$work\Hosts\R54321A"
    $pin = Join-Path (Split-Path -Parent $report) '.pinned'
    $bee = "$project\Library\Bee"
    $argsForBee = @{ WorkspaceRoot = $work; BeeReport = $report }
    [IO.File]::WriteAllText($pin, 'Explicit KeepArtifacts retention.')
    $fixed = & $runner @argsForBee | ConvertFrom-Json
    Assert-Condition (!$fixed.eligibleBytes) 'Fixed build was eligible.'
    [IO.File]::WriteAllText($pin, 'Explicit KeepReport retention.')
    [IO.File]::WriteAllText("$bee\notes.txt", 'unmanaged')
    Assert-Condition (!(& $runner @argsForBee | ConvertFrom-Json).eligibleBytes) 'Unknown Bee data was eligible.'
    [IO.File]::Delete("$bee\notes.txt")
    $plan = & $runner @argsForBee | ConvertFrom-Json
    $target = $plan.candidates | Where-Object kind -eq Bee
    Assert-Condition ($target.status -eq 'Eligible' -and $plan.eligibleBytes -eq 9) "Unexpected Bee plan: $($target.reason)"
    $newer = New-YLTestDirectory $workspace Result 'Run-Daily-Example-6000.3.27f1'
    $hostId = (Get-Content -Raw -LiteralPath "$project\.yl-owner.json" | ConvertFrom-Json).id
    $null = [IO.Directory]::CreateDirectory("$($newer.path)\Discover")
    Write-YLTestJson "$($newer.path)\Discover\request.json" @{ hostId = $hostId }
    Assert-Refused { & $runner @argsForBee -Apply -PlanId $plan.planId } 'candidates changed'
    Write-YLTestJson "$($newer.path)\summary.json" @{ host = @{ path = $project; id = $hostId }
        status = 'Failed'; endUtc = [datetime]::UtcNow.AddDays(1).ToString('o') }
    Assert-Refused { & $runner @argsForBee -Apply -PlanId $plan.planId } 'candidates changed'
    $null = Remove-YLTestDirectory $workspace $newer.path -ExpectedId $newer.id -Apply -Confirm:$false
    [IO.File]::WriteAllText("$repo\LocalDocs\bee.md", "$project\Library\Bee\bee_backend.info")
    Assert-Refused { & $runner @argsForBee -Apply -PlanId $plan.planId } 'candidates changed'
    [IO.File]::Delete("$repo\LocalDocs\bee.md")
    $null = [IO.Directory]::CreateDirectory("$project\Temp")
    $busy = [IO.File]::Open("$project\Temp\UnityLockfile", 'CreateNew', 'Write', 'None')
    try { Assert-Refused { & $runner @argsForBee -Apply -PlanId $plan.planId } 'candidates changed' }
    finally { $busy.Dispose() }
    $done = & $runner @argsForBee -Apply -PlanId $plan.planId | ConvertFrom-Json
    Assert-Condition ($done.removedBytes -eq 9 -and ![IO.Path]::Exists($bee) -and
        [IO.File]::Exists("$project\Library\keep.txt") -and [IO.File]::Exists($report)) 'Bee cleanup crossed its boundary.'
    'PASS: maintenance preview, ownership, retention, references, drift, locked files, offline cache and Bee cleanup.'
} finally {
    if ((Get-YLTestPath $sandbox) -ine $sandbox -or [IO.Path]::GetDirectoryName($sandbox) -ine $parent) { throw 'Unexpected test fixture.' }
    [IO.Directory]::Delete($sandbox, $true)
}
