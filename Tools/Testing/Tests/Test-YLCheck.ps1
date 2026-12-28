#requires -Version 7.6
#requires -PSEdition Core
[CmdletBinding()]
param([Parameter(Mandatory)][string] $TemporaryRoot)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
foreach ($name in 'Common/Process', 'Common/Results', 'UnityHost', 'Common/Check') {
    . (Join-Path $PSScriptRoot "../$name.ps1")
}

function Assert-Verdict([string] $Expected, [string] $Report, [string] $Changed) {
    $result = Get-YLTestCheck @parameters -Report $Report
    if ($result.action -cne 'Check' -or $result.status -cne 'Completed' -or $result.verdict -cne $Expected -or
        -not $result.reason -or ($Changed -and $Changed -cnotin $result.changedPaths)) {
        throw "Expected $Expected ($Changed), got $($result.verdict) ($($result.reason))."
    }
    $script:cases++
    return $result
}

function New-Run([string] $Status, [string] $Scope = 'Full') {
    $key = 'Run-Quick-Example-6000.3.27f1'
    if ($Scope -ceq 'Focused') { $key += '-Focused' }
    $run = New-YLTestDirectory $workspace Result $key
    $path = Join-Path $run.path 'summary.json'
    $report = [ordered]@{
        schemaVersion = 1; action = 'Run'; suite = 'Quick'; module = 'Example'; workspace = $workspace.root
        ownerId = $run.id; endUtc = [DateTime]::UtcNow.AddSeconds($script:cases).ToString('o')
        profile = $profile; status = $Status; scope = $Scope; summary = $path
        unity = @{ executable = $unity; requestedVersion = $editor.version }
        toolchain = @{ executor = $mono; compiler = $compiler; nunit = $nunit; sdk = '10.0.404' }
        inputIdentity = $identity; selection = Join-Path $run.path 'selection.json'; xml = @(Join-Path $run.path 'results.xml')
        processes = @(); testResult = @{ mode = 'Offline'; status = 'Passed'; total = 1; passed = 1; failed = 0; skipped = 0 }
    }
    foreach ($index in 1, 2) {
        $log = Join-Path $run.path "process-$index.log"
        $record = @{
            purpose = 'YLTesting.Process'; schemaVersion = 1; invocationId = [guid]::NewGuid().ToString('N')
            pid = $index; exe = $mono; log = $log; status = 'Exited'; observedExit = $true; exitCode = 0
            timedOut = $false; cancelled = $false; forcedCleanup = $false; observerError = ''; cleanupError = ''
            jobAssigned = $true; activeProcesses = 0; streamsDrained = $true
        }
        Write-YLTestJson "$log.identity.json" $record
        Write-YLTestJson "$log.exit.json" $record
        $report.processes += $record
    }
    Write-YLTestJson $report.selection $selection
    [IO.File]::WriteAllText((Join-Path $run.path 'discovery.xml'), $discovery)
    [IO.File]::WriteAllText($report.xml[0], $xml)
    Write-YLTestJson $path $report
    return $path
}

$script:cases = 0
$base = Get-YLTestPath $TemporaryRoot
if (-not [IO.Directory]::Exists($base)) { throw 'TemporaryRoot must exist.' }
$sandbox = Join-Path $base ('yl-check-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $sandbox
try {
    $repository = Join-Path $sandbox 'Repository'
    $root = Join-Path $sandbox 'Workspace'
    $unity = Join-Path $sandbox 'Editor/Unity.exe'
    $mono = Join-Path $sandbox 'Editor/Data/MonoBleedingEdge/bin/mono.exe'
    $dotnet = Join-Path $sandbox 'Dotnet/dotnet.exe'
    $compiler = Join-Path $sandbox 'Dotnet/sdk/10.0.404/Roslyn/bincore/csc.dll'
    $nunit = Join-Path $sandbox 'nunit.framework.dll'
    $definition = [pscustomobject]@{ name = 'Example'; editTests = @('Assets/Tests'); runtimeSources = @(); assemblyMetadata = @() }
    $editor = [pscustomobject]@{ version = '6000.3.27f1' }
    $parameters = @{
        Repository = $repository; WorkspaceRoot = $root; Suite = 'Quick'; Module = 'Example'
        Definition = $definition; EditorProfile = $editor; Unity = $unity; Dotnet = $dotnet; NUnitAssembly = $nunit
    }
    $source = 'Assets/Tests/Example.cs'
    $support = 'Assets/Tests/YLFramework/Fixtures/Shared/PackageTestPaths.cs'
    foreach ($file in $source, $support, 'Assets/Tests') {
        $target = Join-Path $repository $file
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        if ($file.EndsWith('.cs')) { [IO.File]::WriteAllText($target, 'original') }
        [IO.File]::WriteAllText("$target.meta", 'fixture')
    }
    $null = Assert-Verdict NoReport
    if ([IO.Path]::Exists($root)) { throw 'Check created the workspace.' }
    $workspace = Initialize-YLTestWorkspace $root $repository
    $null = Assert-Verdict NoReport
    $sources = Get-SelectedSources $repository $definition Quick $editor
    $tools = @($unity, $mono, $dotnet, $compiler, $nunit)
    foreach ($dll in 'mscorlib.dll','System.dll','System.Core.dll','Facades/netstandard.dll') {
        $tools += Join-Path $sandbox "Editor/Data/MonoBleedingEdge/lib/mono/4.8-api/$dll"
    }
    foreach ($dll in 'UnityEngine.CoreModule.dll','UnityEngine.SharedInternalsModule.dll') {
        $tools += Join-Path $sandbox "Editor/Data/Managed/UnityEngine/$dll"
    }
    foreach ($file in $tools + @($sources.inputs | ForEach-Object { Join-Path $repository $_ })) {
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
        if (-not [IO.File]::Exists($file)) { [IO.File]::WriteAllText($file, 'fixture') }
    }
    [IO.File]::WriteAllText((Join-Path $repository 'Tools/YLFramework.Analyzers/global.json'), '{"sdk":{"version":"10.0.404"}}')
    $profile = 'Mono-6000.3.27f1-SDK10.0.404-NUnit3.14'
    $baseline = Get-YLTestInputIdentity $repository $sources.inputs $tools $profile
    $cache = New-YLTestDirectory $workspace Cache ('Offline-' + $baseline.sha256.Substring(0, 32))
    $null = [IO.Directory]::CreateDirectory((Join-Path $cache.path 'Build'))
    $binaries = foreach ($name in 'YLFramework.Tests.EditMode.exe','YLFramework.Runtime.dll','nunit.framework.dll',
        'UnityEngine.SharedInternalsModule.dll','UnityEngine.CoreModule.dll') {
        $binary = Join-Path $cache.path "Build/$name"
        [IO.File]::WriteAllText($binary, 'fixture')
        $binary
    }
    $identity = Complete-YLTestInputIdentity $baseline $binaries
    $selection = New-YLTestSelection $identity @([pscustomobject]@{
        mode = 'Offline'; assembly = 'YLFramework.Tests.EditMode'; fullName = 'Example.Case'; runState = 'Runnable'
    })
    $xml = '<test-suite type="Assembly" name="YLFramework.Tests.EditMode.exe" result="Passed" total="1" passed="1" failed="0" skipped="0" inconclusive="0"><test-case fullname="Example.Case" result="Passed"/></test-suite>'
    $discovery = '<test-suite type="Assembly" name="YLFramework.Tests.EditMode.exe"><test-case fullname="Example.Case" runstate="Runnable"/></test-suite>'
    $pass = New-Run Passed
    $before = @(Get-ChildItem -LiteralPath $sandbox -File -Recurse -Force | Select-Object FullName, LastWriteTimeUtc)
    $null = Assert-Verdict ReuseCandidate $pass
    $after = @(Get-ChildItem -LiteralPath $sandbox -File -Recurse -Force | Select-Object FullName, LastWriteTimeUtc)
    if (Compare-Object $before $after -Property FullName, LastWriteTimeUtc) { throw 'Check changed fixture files.' }
    $discoveryFile = Join-Path (Split-Path $pass) 'discovery.xml'
    [IO.File]::WriteAllText($discoveryFile, $discovery.Replace('</test-suite>', '<test-case fullname="Example.More" runstate="Runnable"/></test-suite>'))
    $null = Assert-Verdict NeedsReview
    [IO.File]::WriteAllText($discoveryFile, $discovery)
    [IO.File]::WriteAllText((Join-Path $repository $source), 'changed')
    $null = Assert-Verdict NeedsRun -Changed $source
    [IO.File]::WriteAllText((Join-Path $repository $source), 'original')
    [IO.File]::WriteAllText($compiler, 'changed')
    $null = Assert-Verdict NeedsRun -Changed $compiler
    [IO.File]::WriteAllText($compiler, 'fixture')
    $extra = Join-Path $sandbox 'Editor/Data/Managed/UnityEngine/UnityEngine.Additional.dll'
    $shims = Join-Path $sandbox 'Editor/Data/NetStandard/compat/2.1.0/shims/netstandard'
    $null = [IO.Directory]::CreateDirectory($shims)
    $usesShims = $definition.PSObject.Copy()
    $usesShims | Add-Member -NotePropertyName offlineReferences -NotePropertyValue @()
    $beforeAdd = Get-YLOfflineToolchain $repository $usesShims $editor $unity $dotnet $nunit
    [IO.File]::WriteAllText($extra, 'new assembly')
    $afterAdd = Get-YLOfflineToolchain $repository $usesShims $editor $unity $dotnet $nunit
    if ($extra -iin $beforeAdd.files -or $extra -inotIn $afterAdd.files) { throw 'Dynamic references were not expanded again.' }
    $directory = Split-Path -Parent $pass
    $resultPath = Join-Path $directory 'results.xml'
    [IO.File]::WriteAllText($resultPath, $xml.Replace('Example.Case', 'Example.Other'))
    $null = Assert-Verdict NeedsReview
    [IO.File]::WriteAllText($resultPath, $xml)
    $exitPath = Join-Path $directory 'process-2.log.exit.json'
    $exitText = [IO.File]::ReadAllText($exitPath)
    [IO.File]::WriteAllText($exitPath, $exitText.Replace('"exitCode": 0', '"exitCode": 1'))
    $null = Assert-Verdict NeedsReview
    [IO.File]::WriteAllText($exitPath, $exitText)
    $null = Assert-Verdict ReuseCandidate
    $selectionFile = Join-Path $directory 'selection.json'
    $selectionText = [IO.File]::ReadAllText($selectionFile)
    [IO.File]::WriteAllText($selectionFile, '{"scope":"Focused",' + $selectionText.Substring(1))
    $null = Assert-Verdict NeedsRun
    [IO.File]::WriteAllText($selectionFile, $selectionText)
    $summaryText = [IO.File]::ReadAllText($pass)
    [IO.File]::WriteAllText($pass, $summaryText.Replace('"scope": "Full",', ''))
    $null = Assert-Verdict ReuseCandidate
    [IO.File]::WriteAllText($pass, $summaryText.Replace('"ownerId": "', '"ownerId": "foreign-'))
    $null = Assert-Verdict NeedsReview
    [IO.File]::WriteAllText($pass, $summaryText)
    $focus = New-Run Passed Focused
    $result = Assert-Verdict ReuseCandidate
    if ($result.report -ine $pass -or $result.focusedReport -ine $focus) { throw 'Focused success replaced full coverage.' }
    $null = Assert-Verdict NeedsRun $focus
    $null = New-Run Failed Focused
    $null = Assert-Verdict NeedsRun
    $anotherFocus = New-Run Passed Focused
    $result = Assert-Verdict NeedsReview
    if ($result.focusedReport -ine $anotherFocus) { throw 'A new focused run masked an unresolved failure.' }
    $failed = New-Run Failed
    $result = Assert-Verdict NeedsRun
    if ($result.report -ine $failed) { throw 'An earlier success masked the latest failed run.' }
    $null = Assert-Verdict NeedsRun $pass
    $null = Assert-Verdict NeedsReview (Join-Path $sandbox 'summary.json')
    "PASS: $script:cases read-only Check cases."
} finally {
    if ((Get-YLTestPath $sandbox) -ine $sandbox -or [IO.Path]::GetDirectoryName($sandbox) -ine $base) { throw 'Unexpected fixture path.' }
    Remove-Item -LiteralPath $sandbox -Recurse -Force
}
