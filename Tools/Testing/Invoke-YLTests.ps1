#requires -Version 7.6
#requires -PSEdition Core

<#
.SYNOPSIS
运行 YL 测试。实拍前用 -Action List 查看 hostGuide，复用工作根和隔离宿主。
.DESCRIPTION
已有窗口用例选 -Action Run -Suite Daily -Window -Capture，独立驱动选 -Action Probe。
同批探针仅中间轮用 -KeepWarm，收尾核对 retention。Clean 只轮换结果。
.LINK
Tools/Testing/README.md#独立实拍宿主
#>
[CmdletBinding()]
param(
    [ValidateSet('List', 'Discover', 'Run', 'Clean', 'Check', 'Probe')][string] $Action = 'List',
    [ValidateSet('Quick', 'Daily', 'Special')][string] $Suite = 'Quick',
    [string] $Module = 'Reddot',
    [string] $Unity,
    [string] $WorkspaceRoot = $env:YL_TEST_WORKSPACE,
    [string] $Selection,
    [string] $DOTweenArchive,
    [switch] $InputSystemOnly,
    [ValidateNotNullOrEmpty()][string] $UpmReport,
    [ValidateRange(1, 86400)][int] $TimeoutSeconds = 600,
    [string] $Dotnet = (Get-Command dotnet -CommandType Application -TotalCount 1 -ErrorAction SilentlyContinue).Source,
    [string] $NUnitAssembly = (Join-Path $env:USERPROFILE '.nuget/packages/nunit/3.14.0/lib/net45/nunit.framework.dll'),
    [switch] $KeepArtifacts,
    [switch] $KeepReport,
    [switch] $Apply,
    [string] $Report,
    [ValidateNotNullOrEmpty()][string[]] $TestClass = @(),
    [ValidateNotNullOrEmpty()][string[]] $TestName = @(),
    [switch] $Window,
    [switch] $Capture,
    [string] $ProbeRoot,
    [string] $ProbeMethod,
    [switch] $Baseline,
    [switch] $KeepWarm,
    [switch] $RetryProbe
)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Common/Process.ps1')
. (Join-Path $PSScriptRoot 'Common/Results.ps1')
. (Join-Path $PSScriptRoot 'Common/Packages.ps1')
$suiteClock = New-YLTestClock
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$summary = [ordered]@{
    schemaVersion = 1; action = $Action; suite = $Suite; module = $Module; profile = $null
    status = 'PrerequisiteNotMet'; reason = $null; workspace = $null; ownerId = $null; endUtc = $null
    unity = $null; toolchain = $null; inputIdentity = $null; selection = $null; xml = @()
    processes = @(); testResult = [ordered]@{ status = 'NotRun' }; summary = $null
}
$exitCode = 2
$run = $null
$runLease = $null
$cacheLease = $null
$workspace = $null
$script:processStep = 0

function Invoke-TestingProcess([string] $Exe, [string[]] $Arguments, [switch] $CleanupOwnedUnityHub, [scriptblock] $OnPoll) {
    $script:processStep++
    $start = [Diagnostics.ProcessStartInfo]::new($Exe)
    $start.UseShellExecute = $false
    $start.WorkingDirectory = $run.path
    $start.Environment['YL_TEST_OUTPUT_ROOT'] = $run.path
    if ('sourceEnvironment' -cin $definition.PSObject.Properties.Name) {
        foreach ($name in $definition.sourceEnvironment) { $start.Environment[$name] = $repository }
    }
    if ('outputEnvironment' -cin $definition.PSObject.Properties.Name) {
        foreach ($name in $definition.outputEnvironment) { $start.Environment[$name] = $run.path }
    }
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    # 合并发现与首模式时，首次导入和用例写入的资产都可能留下正在正常退出的导入进程。
    $importsAssets = $null -ne $OnPoll -or $definition.name -cin @('Core', 'CoreUIPlayer', 'Probe') -or
        ($Suite -ceq 'Special' -and $definition.name -ceq 'ResourceUpdates')
    $grace = if ($importsAssets -and '-batchmode' -cin $Arguments) { 45000 } else { 2000 }
    $fact = Invoke-YLTestProcess -StartInfo $start -Log (Join-Path $run.path "process-$script:processStep.log") `
        -TimeoutMilliseconds ($TimeoutSeconds * 1000) -DescendantGraceMilliseconds $grace -CleanupOwnedUnityHub:$CleanupOwnedUnityHub -OnPoll $OnPoll
    $summary.processes += $fact
    Assert-YLTestProcessSucceeded $fact -AllowOwnedUnityHubCleanup:$CleanupOwnedUnityHub
    return $fact
}

function Compile-OfflineAssembly([string] $Output, [string[]] $Sources, [string[]] $References, [switch] $Executable) {
    $arguments = @('/nologo', '/nostdlib+', '/langversion:9.0', '/deterministic+', ('/define:' + ($compileDefines -join ';')), "/out:$Output")
    $arguments += $(if ($Executable) { '/target:exe' } else { '/target:library' })
    $arguments += $References | ForEach-Object { "/reference:$_" }
    $arguments += $Sources
    $response = Join-Path $run.path ([IO.Path]::GetFileName($Output) + '.rsp')
    [IO.File]::WriteAllLines($response, [string[]]@($arguments | ForEach-Object { '"' + $_ + '"' }), [Text.UTF8Encoding]::new($false))
    $null = Invoke-TestingProcess -Exe $Dotnet -Arguments @($compiler, '/noconfig', ('@' + $response))
}

function Get-OfflineSelection([string] $Executable, [object] $InputIdentity) {
    $null = Invoke-TestingProcess -Exe $offlineRunner -Arguments @($Executable, '--yl-discover', $definition.category, $run.path)
    return Read-YLOfflineDiscovery (Join-Path $run.path 'discovery.xml') $InputIdentity
}

try {
    if ($Action -cne 'Probe' -and ($ProbeRoot -or $ProbeMethod -or $Baseline -or $KeepWarm -or $RetryProbe)) {
        throw 'Probe options require -Action Probe.'
    }
    $focused = [bool]($TestClass.Count -or $TestName.Count)
    if ($TestClass.Count -and $TestName.Count) { throw 'Use one filter: TestClass or TestName.' }
    if ($focused -and ($Action -cnotin 'Run','Discover' -or $Suite -ceq 'Special')) {
        throw 'Focused tests require Quick or Daily Run/Discover. Special runs keep their complete contract.'
    }
    if ($focused -and @($TestClass + $TestName | Where-Object { [string]::IsNullOrWhiteSpace($_) }).Count) {
        throw 'A test filter cannot be empty.'
    }
    if ($focused -and $Selection -and -not [IO.Path]::IsPathFullyQualified($Selection)) {
        throw 'Selection requires an absolute path. To pass several filters, invoke the script with a PowerShell array.'
    }
    if ($Capture -and -not $Window) { throw 'Capture requires Window.' }
    if ($Window -and $Action -cne 'Probe' -and (-not $IsWindows -or $Action -cne 'Run' -or $Suite -cne 'Daily' -or -not $focused -or $InputSystemOnly)) {
        throw 'Window requires a focused Daily Run on Windows, without a separate input profile.'
    }
    if ($PSBoundParameters.ContainsKey('Report') -and $Action -cne 'Check') { throw 'Report is only for Check.' }
    if ($Action -ceq 'Check' -and ($KeepArtifacts -or $Apply -or $Selection)) { throw 'Check is read-only and uses a Run summary.' }
    $summary['scope'] = if ($focused) { 'Focused' } else { 'Full' }
    if ($focused) { $summary['filter'] = @{ testClass = $TestClass; testName = $TestName } }
    if ($KeepReport -and ($KeepArtifacts -or $Action -cnotin @('Discover','Run','Probe'))) {
        throw 'Use KeepReport for Run or Discover without KeepArtifacts.'
    }
    if ($UpmReport -and $Action -cnotin @('Discover','Run')) { throw 'UpmReport requires offline discovery or execution.' }
    if ($InputSystemOnly -and ($Module -cne 'Core' -or $Suite -cne 'Daily' -or $Action -cnotin @('Discover','Run','Check'))) {
        throw 'InputSystemOnly is available only for Daily/Core discovery or execution.'
    }
    if ($PSBoundParameters.ContainsKey('DOTweenArchive') -and ($Module -cne 'DOTween' -or $Suite -cne 'Special' -or $Action -cnotin @('Run', 'Discover'))) {
        throw 'DOTweenArchive is accepted only by the explicit Special DOTween native module.'
    }
    $configuration = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'TestSuites.json')) | ConvertFrom-Json -DateKind String
    if ($configuration.schemaVersion -ne 1) { throw 'Unsupported suite definition schema.' }
    if ($Action -ceq 'List') {
        # 放在模块列表之前，终端只展示前几行时也能看到宿主选法。
        $summary = [ordered]@{
            action = 'List'; status = 'Completed'
            hostGuide = [ordered]@{
                reuse = '复用同一 -WorkspaceRoot。不要按窗口、截图、主题或修复轮次另建工程。'
                window = '已有 YL.Window 用例用 -Action Run -Suite Daily -Window -Capture，指定 -Module 和 -TestClass 或 -TestName。'
                probe = '独立实拍用 -Action Probe -Window -Capture，指定 -ProbeRoot 和 -ProbeMethod。改造前对照加 -Baseline。'
                finish = '探针仅中间轮用 -KeepWarm，末轮去掉。仅留证据用 -KeepReport。检查 host.created 和 retention，未回收先看原因。'
                preview = '中途结束或回收失败时，在原工作根用 Tools/Testing/Invoke-YLTestMaintenance.ps1 -ProbeCache 预览。'
                guide = 'Tools/Testing/README.md#独立实拍宿主'
            }
            suites = @($configuration.suites)
            modules = @($configuration.modules | Select-Object name, category, description, suites)
        }
        $exitCode = 0
    } elseif ($Action -ceq 'Probe') {
        if (!$IsWindows -or !$ProbeRoot -or !$ProbeMethod -or $Apply -or $Selection -or $InputSystemOnly -or
            $PSBoundParameters.ContainsKey('Suite') -or $PSBoundParameters.ContainsKey('Module') -or ($KeepArtifacts -and $KeepWarm)) {
            throw 'Probe requires Windows, ProbeRoot and ProbeMethod. Do not mix suite options or KeepWarm with KeepArtifacts.'
        }
        . (Join-Path $PSScriptRoot 'UnityHost.ps1')
        . (Join-Path $PSScriptRoot 'Common/Check.ps1')
        . (Join-Path $PSScriptRoot 'Common/ProbeCache.ps1')
        . (Join-Path $PSScriptRoot 'Common/Probe.ps1')
        $Unity = Get-YLTestPath $Unity -ReadOnly
        if ([IO.Path]::GetFileName($Unity) -ine 'Unity.exe') { throw 'Probe requires Unity.exe.' }
        $editor = Get-YLTestEditorProfile $configuration.editors ([Diagnostics.FileVersionInfo]::GetVersionInfo($Unity))
        $summary = [ordered]@{
            schemaVersion = 1; action = 'Probe'; status = 'PrerequisiteNotMet'; reason = $null
            retentionFile = $null; processes = @()
        }
        $definition = [pscustomobject]@{ name = 'Probe' }
        Invoke-YLWindowProbe -Repository $repository -WorkspaceRoot $WorkspaceRoot -EditorProfile $editor -Unity $Unity `
            -ProbeRoot $ProbeRoot -ProbeMethod $ProbeMethod -Summary $summary -Baseline:$Baseline -Window:$Window -Capture:$Capture `
            -KeepWarm:$KeepWarm -KeepReport:$KeepReport -KeepArtifacts:$KeepArtifacts -RetryProbe:$RetryProbe
        $exitCode = if ($summary.retention.reason -eq 'CleanupFailed') { 1 } else { 0 }
    } else {
        $definitions = @($configuration.modules | Where-Object { $_.name -ceq $Module })
        if ($definitions.Count -ne 1 -or $Suite -cnotin $definitions[0].suites) { throw "No defined $Suite selection for module $Module." }
        $definition = $definitions[0]
        $root = if ($Action -ceq 'Clean') {
            (Get-YLTestWorkspacePaths -WorkspaceRoot $WorkspaceRoot -Repository $repository).root
        } else { Get-YLTestPath $WorkspaceRoot }
        $summary.workspace = $root
        if ($Action -ceq 'Clean') {
            $rows = [Collections.Generic.List[object]]::new()
            if ([IO.Directory]::Exists($root)) {
                $marker = Get-YLTestPath (Join-Path $root '.yl-workspace.json')
                if (-not [IO.File]::Exists($marker)) { throw 'Unknown workspace ownership; cleanup is refused.' }
                $workspace = [IO.File]::ReadAllText($marker) | ConvertFrom-Json -DateKind String
                if ($workspace.root -ine $root -or $workspace.repository -ine $repository) { throw 'Workspace source identity does not match.' }
                Assert-YLTestWorkspace $workspace
                foreach ($group in [IO.Directory]::EnumerateDirectories((Join-Path $root 'Results'))) {
                    $key = [IO.Path]::GetFileName($group)
                    if (-not ($key.StartsWith("Run-$Suite-$Module-", [StringComparison]::Ordinal) -or
                        $key.StartsWith("Discover-$Suite-$Module-", [StringComparison]::Ordinal))) { continue }
                    foreach ($candidate in @(Get-YLTestRotation -Workspace $workspace -Key $key)) {
                        if ($Apply -and $candidate.canRemove) { $null = Remove-YLTestDirectory -Workspace $workspace -Path $candidate.path -Apply }
                        $rows.Add($candidate)
                    }
                }
            }
            $summary = [ordered]@{
                action = 'Clean'; suite = $Suite; module = $Module; workspace = $root; status = 'Completed'
                scope = 'Results'
                hint = 'Clean 只轮换结果。探针 Library 用 Tools/Testing/Invoke-YLTestMaintenance.ps1 -ProbeCache 在同一工作根预览。'
                apply = [bool]$Apply; candidates = $rows.ToArray()
            }
            $exitCode = 0
        } else {
            $Unity = Get-YLTestPath -Path $Unity -ReadOnly
            $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Unity)
            $editor = Get-YLTestEditorProfile -Editors $configuration.editors -VersionInfo $version
            $dotnetProfile = 'offlineRuntime' -cin $definition.PSObject.Properties.Name -and $definition.offlineRuntime.kind -ceq 'DotNet'
            $offline = Test-YLOfflineSuite $definition $Suite
            if ($Window -and ($offline -or $definition.nativeLayout -cne 'Framework' -or -not $definition.graphics -or
                'nativeSdk' -cin $definition.PSObject.Properties.Name -or
                ('sampleInputs' -cin $definition.PSObject.Properties.Name -and @($definition.sampleInputs).Count))) {
                throw 'Window requires a graphical Framework module without SDK or sample preparation.'
            }
            if ($UpmReport -and (-not $offline -or 'offlinePackageReferences' -cnotin $definition.PSObject.Properties.Name -or
                $editor.version -cnotlike '2022.*')) { throw 'UpmReport is only for 2022 offline suites with installed package references.' }
            if ($dotnetProfile -and -not $PSBoundParameters.ContainsKey('NUnitAssembly')) {
                $NUnitAssembly = Join-Path $env:USERPROFILE '.nuget/packages/nunit/3.14.0/lib/netstandard2.0/nunit.framework.dll'
            }
            if ($Action -ceq 'Check') {
                . (Join-Path $PSScriptRoot 'Common/Check.ps1')
                if (-not $offline) { . (Join-Path $PSScriptRoot 'UnityHost.ps1') }
                $summary = Get-YLTestCheck -Repository $repository -WorkspaceRoot $root -Definition $definition `
                    -Suite $Suite -Module $Module -EditorProfile $editor -Unity $Unity -Report $Report `
                    -Dotnet $Dotnet -NUnitAssembly $NUnitAssembly -InputSystemOnly:$InputSystemOnly
                $exitCode = 0
            } elseif (-not $offline) {
                . (Join-Path $PSScriptRoot 'UnityHost.ps1')
                $definition = Resolve-YLUnityDefinition $definition $Suite
                Invoke-YLUnitySuite -Repository $repository -Definition $definition -EditorProfile $editor -Unity $Unity -WorkspaceRoot $root `
                    -Action $Action -Suite $Suite -Module $Module -TimeoutSeconds $TimeoutSeconds -Selection $Selection -DOTweenArchive $DOTweenArchive -InputSystemOnly:$InputSystemOnly `
                    -KeepArtifacts ([bool]$KeepArtifacts) -KeepReport ([bool]$KeepReport) -Summary $summary -SuiteClock $suiteClock -TestClass $TestClass -TestName $TestName `
                    -Window:$Window -Capture:$Capture
                $exitCode = 0
            } else {
            $Dotnet = Get-YLTestPath -Path $Dotnet -ReadOnly
            if ($UpmReport) { $workspace = Initialize-YLTestWorkspace -WorkspaceRoot $root -Repository $repository }
            $tools = Get-YLOfflineToolchain $repository $definition $editor $Unity $Dotnet $NUnitAssembly $UpmReport $workspace
            $toolFiles = $tools.files
            $sdk = $tools.sdk
            $compiler = $tools.compiler
            $offlineRunner = $tools.runner
            $runtimeConfig = $tools.runtimeConfig
            $shared = $tools.shared
            $references = $tools.references
            $runtimeFrameworkReferences = $tools.runtimeFrameworkReferences
            $runtimeReferences = $tools.runtimeReferences
            foreach ($path in $toolFiles) { if (-not [IO.File]::Exists($path)) { throw "Prerequisite not met: $path" } }
            if ([Reflection.AssemblyName]::GetAssemblyName($NUnitAssembly).Version.ToString() -cne '3.14.0.0') { throw 'The offline profile requires the existing NUnit 3.14.0 dependency.' }
            $profile = Get-YLTestProfile $definition $Suite $Module $editor $repository
            $summary.profile = $profile
            $summary.unity = [ordered]@{ executable = $Unity; requestedVersion = $editor.version; reportedFileVersion = $version.FileVersion; execution = $(if ($dotnetProfile) { '.NET BCL only, not Unity native acceptance' } else { 'Mono only, not Unity native acceptance' }) }
            $compileDefines = @('UNITY_5_3_OR_NEWER', 'UNITY_2020_1_OR_NEWER')
            if ($version.FileMajorPart -ge 6000) { $compileDefines += 'UNITY_6000_0_OR_NEWER' }
            # 离线 csc 不解析 asmdef 的 versionDefines，按实际引用的 Addressables 包版本选用同一套 API。
            if ('offlineReferences' -cin $definition.PSObject.Properties.Name -and
                $definition.offlineReferences -ccontains 'Library/ScriptAssemblies/Unity.Addressables.dll') {
                $packageLock = Read-YLPackageEvidenceJson (Join-Path $repository 'Packages/packages-lock.json')
                $addressables = $packageLock.dependencies['com.unity.addressables']
                if ($addressables.version -cmatch '^5\.') { $compileDefines += 'YL_ADDRESSABLES_5' }
            }
            $summary.toolchain = [ordered]@{ sdk = $sdk; compiler = $compiler; executor = $offlineRunner; nunit = $NUnitAssembly; defines = $compileDefines; runtimeConfig = $runtimeConfig }
            Set-YLTestPhase $suiteClock 'Inputs'
            $sources = Get-SelectedSources -Repository $repository -Definition $definition -Suite $Suite -EditorProfile $editor
            $baseIdentity = Get-YLTestInputIdentity -Repository $repository -Paths $sources.inputs -Toolchain $toolFiles -Profile $profile
            $workspace ??= Initialize-YLTestWorkspace -WorkspaceRoot $root -Repository $repository
            $key = "$Action-$Suite-$Module-$($editor.version)"
            if ($focused) { $key += '-Focused' }
            $run = New-YLTestDirectory -Workspace $workspace -Kind Result -Key $key
            $runLease = Lock-YLTestDirectory -Workspace $workspace -Path $run.path
            $summary.ownerId = $run.id
            $summary.summary = Join-Path $run.path 'summary.json'
            if ($KeepArtifacts -or $KeepReport) {
                $message = if ($KeepArtifacts) { 'Explicit KeepArtifacts retention.' } else { 'Explicit KeepReport retention.' }
                [IO.File]::WriteAllText((Join-Path $run.path '.pinned'), $message)
            }
            $exitCode = 1
            $summary.status = 'Failed'
            $cache = New-YLTestDirectory -Workspace $workspace -Kind Cache -Key ('Offline-' + $baseIdentity.sha256.Substring(0, 32))
            $cacheLease = Lock-YLTestDirectory -Workspace $workspace -Path $cache.path
            $build = Join-Path $cache.path 'Build'
            $cacheHit = [IO.Path]::Exists($build)
            $summary['cacheHit'] = $cacheHit
            if (-not $cacheHit) {
                Set-YLTestPhase $suiteClock 'Compile'
                $staging = Join-Path $run.path 'Build'
                $null = [IO.Directory]::CreateDirectory($staging)
                $runtimeName = if ('offlineAssemblyName' -cin $definition.PSObject.Properties.Name) { $definition.offlineAssemblyName } else { 'YLFramework.Runtime' }
                if ($runtimeName -cnotmatch '^YLFramework\.[A-Za-z0-9_.]+$') { throw 'Invalid declared offline runtime assembly identity.' }
                $runtime = Join-Path $staging ($runtimeName + '.dll')
                Compile-OfflineAssembly -Output $runtime -Sources @($sources.runtime | ForEach-Object { Join-Path $repository $_ }) -References ($runtimeFrameworkReferences + $runtimeReferences)
                $executable = Join-Path $staging 'YLFramework.Tests.EditMode.exe'
                Compile-OfflineAssembly -Output $executable -Sources (@($sources.tests | ForEach-Object { Join-Path $repository $_ }) + (Join-Path $repository 'Tools/Testing/NUnitHost.cs')) -References ($references + $runtimeReferences + @($runtime, $NUnitAssembly)) -Executable
                if ($dotnetProfile) { Write-YLTestJson -Path (Join-Path $staging 'YLFramework.Tests.EditMode.runtimeconfig.json') -Value $runtimeConfig }
                foreach ($path in @(@($NUnitAssembly, $shared) + $runtimeReferences | Sort-Object -Unique)) { [IO.File]::Copy($path, (Join-Path $staging ([IO.Path]::GetFileName($path)))) }
                $manifest = [ordered]@{ sourceIdentity = $baseIdentity.sha256; files = @([IO.Directory]::EnumerateFiles($staging) | ForEach-Object { [ordered]@{ name = [IO.Path]::GetFileName($_); sha256 = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash } }) }
                Write-YLTestJson -Path (Join-Path $staging 'build.json') -Value $manifest
                $fresh = Get-SelectedSources -Repository $repository -Definition $definition -Suite $Suite -EditorProfile $editor
                $recheck = Get-YLTestInputIdentity -Repository $repository -Paths $fresh.inputs -Toolchain $toolFiles -Profile $profile
                if ($recheck.sha256 -cne $baseIdentity.sha256) { throw 'Source inputs drifted during compilation; refusing to publish the cache.' }
                [IO.Directory]::Move($staging, $build)
            }
            Set-YLTestPhase $suiteClock 'VerifyCache'
            $null = @(Get-YLTestTreeFiles $build)
            $manifest = [IO.File]::ReadAllText((Join-Path $build 'build.json')) | ConvertFrom-Json -DateKind String
            $expectedBinaries = @(Get-YLOfflineBinaryNames $definition $NUnitAssembly $shared $runtimeReferences $dotnetProfile)
            $manifestBinaries = [Collections.Generic.HashSet[string]]::new([string[]]@($manifest.files.name), [StringComparer]::OrdinalIgnoreCase)
            if ($manifest.sourceIdentity -cne $baseIdentity.sha256 -or $manifestBinaries.Count -ne $manifest.files.Count -or -not $manifestBinaries.SetEquals([string[]]$expectedBinaries)) { throw 'Owned build cache identity is invalid.' }
            $binaries = @($manifest.files | ForEach-Object {
                $path = Get-YLTestPath (Join-Path $build $_.name)
                if ([IO.Path]::GetDirectoryName($path) -ine $build -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $_.sha256) { throw 'Owned build cache content is invalid.' }
                $path
            })
            $identity = Complete-YLTestInputIdentity -Baseline $baseIdentity -Artifacts $binaries
            $summary.inputIdentity = $identity
            $executable = Join-Path $build 'YLFramework.Tests.EditMode.exe'
            Set-YLTestPhase $suiteClock 'Discover'
            $discovered = Get-OfflineSelection -Executable $executable -InputIdentity $identity
            $actualSelection = Select-YLTestFocus $discovered -TestClass $TestClass -TestName $TestName
            Set-YLTestPhase $suiteClock 'VerifySelection'
            if ($Selection) {
                $saved = [IO.File]::ReadAllText((Get-YLTestPath $Selection)) | ConvertFrom-Json -DateKind String
                Assert-YLSavedSelection $saved $actualSelection
            }
            $summary.selection = Join-Path $run.path 'selection.json'
            Write-YLTestJson -Path $summary.selection -Value $actualSelection
            if ($Action -ceq 'Run') {
                Set-YLTestPhase $suiteClock 'RunOffline'
                $filter = Join-Path $run.path 'filter.xml'
                $settings = [Xml.XmlWriterSettings]::new()
                $settings.OmitXmlDeclaration = $true
                $writer = [Xml.XmlWriter]::Create($filter, $settings)
                try {
                    $writer.WriteStartElement('filter'); $writer.WriteStartElement('or')
                    foreach ($test in $actualSelection.tests) { $writer.WriteElementString('test', $test.fullName) }
                    $writer.WriteEndElement(); $writer.WriteEndElement()
                } finally { $writer.Dispose() }
                $fact = Invoke-TestingProcess -Exe $offlineRunner -Arguments @($executable, '--yl-run', $filter, $run.path)
                Set-YLTestPhase $suiteClock 'VerifyOffline'
                $xml = Join-Path $run.path 'results.xml'
                $summary.xml = @($xml)
                $fresh = Get-SelectedSources -Repository $repository -Definition $definition -Suite $Suite -EditorProfile $editor
                $current = Get-YLTestInputIdentity -Repository $repository -Paths $fresh.inputs -Toolchain ($toolFiles + $binaries) -Profile $profile
                $summary.testResult = Read-YLTestXml -Path $xml -Selection $actualSelection -InputIdentity $current -Mode Offline -ProcessResult $fact
                $summary.status = 'Passed'
            } else { $summary.status = 'Completed' }
            $exitCode = 0
            }
        }
    }
} catch {
    $summary.reason = $_.Exception.Message
    if ($summary.status -ceq 'Failed') { $exitCode = 1 }
    [Console]::Error.WriteLine($_.Exception.Message)
} finally {
    if ($Action -cin @('Run', 'Discover') -and -not $summary.Contains('timings')) {
        $summary['timings'] = Complete-YLTestClock $suiteClock
    }
    if ($null -ne $run) {
        $summary.endUtc = [DateTime]::UtcNow.ToString('o')
        try { Write-YLTestJson -Path $summary.summary -Value $summary }
        finally {
            if ($null -ne $cacheLease) { $cacheLease.Dispose() }
            if ($null -ne $runLease) { $runLease.Dispose() }
        }
        try {
            $null = Invoke-YLTestRotation -Workspace $workspace -Key $run.key
        } catch { [Console]::Error.WriteLine('Retention was not applied: ' + $_.Exception.Message) }
    }
}
[Console]::Out.WriteLine((ConvertTo-Json -InputObject $summary -Depth 50))
exit $exitCode
