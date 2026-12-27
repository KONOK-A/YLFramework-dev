#requires -Version 7.6
#requires -PSEdition Core

function Read-YLCheckJson([string] $Path) {
    return [IO.File]::ReadAllText((Get-YLTestPath $Path)) | ConvertFrom-Json -DateKind String -NoEnumerate
}
function Find-YLCheckRun {
    param([object] $Workspace, [string] $Suite, [string] $Module, [string] $Version, [string] $Report, [object] $Result)
    $root = $Workspace.root
    $key = "Run-$Suite-$Module-$Version"
    $group = Get-YLTestPath (Join-Path $root "Results/$key")
    if ($Report) {
        $Report = Get-YLTestPath $Report
        if ([IO.Path]::GetFileName($Report) -cne 'summary.json' -or
            [IO.Path]::GetDirectoryName([IO.Path]::GetDirectoryName($Report)) -inotIn @($group, "$group-Focused")) { return }
    }
    # 两类回执各取最新终态。显式路径也不能绕过更新的失败轮次。
    $latest = $null
    $focus = $null
    $lastFocusedFailure = $null
    $explicit = $null
    $result.reason = 'Run 回执缺失、目录归属或终态时间无效，无法确认最近一轮。'
    foreach ($name in $key, "$key-Focused") {
        $folder = Get-YLTestPath (Join-Path $root "Results/$name")
        if (-not [IO.Directory]::Exists($folder)) { continue }
        $null = New-YLTestContainer $workspace (Join-Path $root 'Results') Area Results -ExistingOnly
        $null = New-YLTestContainer $workspace $folder ResultGroup $name -ExistingOnly
        foreach ($directory in [IO.Directory]::EnumerateDirectories($folder)) {
            $owner = Get-YLTestDirectory $workspace $directory
            $path = Join-Path $directory 'summary.json'
            $row = Read-YLCheckJson $path
            if ($owner.kind -cne 'Result' -or $owner.key -cne $name -or $row.ownerId -cne $owner.id -or
                $row.schemaVersion -ne 1 -or $row.summary -ine $path -or $row.workspace -ine $root -or
                $row.action -cne 'Run' -or $row.module -cne $Module -or $row.suite -cne $Suite -or
                $row.status -cnotin @('Passed', 'Failed', 'PrerequisiteNotMet')) { return }
            $time = [DateTimeOffset]::ParseExact($row.endUtc, 'o', [Globalization.CultureInfo]::InvariantCulture)
            $item = @{ time = $time; run = $row; path = $path }
            if ($Report -ieq $path) { $explicit = $item }
            if ($name -cne $key -or ('scope' -cin $row.PSObject.Properties.Name -and $row.scope -ceq 'Focused') -or
                ('focused' -cin $row.PSObject.Properties.Name -and $row.focused)) {
                if ($row.status -cne 'Passed' -and (-not $lastFocusedFailure -or $time -gt $lastFocusedFailure.time)) {
                    $lastFocusedFailure = $item
                }
                if ($focus -and $time -eq $focus.time) { return }
                if (-not $focus -or $time -gt $focus.time) { $focus = $item }
            } elseif ($latest -and $time -eq $latest.time) { return }
            elseif (-not $latest -or $time -gt $latest.time) { $latest = $item }
        }
    }
    if ($focus) {
        $result.focusedReport = $focus.path
        $result.focusedStatus = $focus.run.status
    }
    if ($Report -and -not $explicit) { $result.reason = '指定的回执不在本入口已验证的结果中。'; return }
    if (-not $latest) {
        $result.verdict = if ($focus) { 'NeedsRun' } else { 'NoReport' }
        $result.reason = '未找到完整 Run 回执，请运行完整入口。'
        return
    }
    $result.report = $latest.path
    $run = $latest.run
    $result.runStatus = $run.status
    $result.verdict = 'NeedsRun'
    if ($Report -and $Report -ine $latest.path) { $result.reason = '指定的回执不是最新完整 Run。'; return }
    if ($run.status -cne 'Passed') { $result.reason = '最新完整 Run 未通过，请查明原因并补跑。'; return }
    if ($focus -and $focus.time -ge $latest.time -and $focus.run.status -cne 'Passed') {
        $result.reason = '完整 Run 后有未通过的定向回归，请查明原因并补跑。'
        return
    }
    if ($lastFocusedFailure -and $lastFocusedFailure.time -ge $latest.time) {
        $result.verdict = 'NeedsReview'
        $result.reason = '另有定向失败。先核实后续修复是否覆盖同一问题。'
        $result | Add-Member -NotePropertyName failedReport -NotePropertyValue $lastFocusedFailure.path
        return
    }
    return $run
}

function Test-YLCheckExecution {
    param([object] $Run, [object] $Selection, [object] $Current, [string[]] $Modes, [bool] $Offline, [object] $Result)
    $directory = [IO.Path]::GetDirectoryName($Result.report)
    $desktop = $Result.profile.EndsWith('-Desktop', [StringComparison]::Ordinal)
    $result.reason = '进程退出、清理或回执身份无法核实。'
    if ($run.processes.Count -lt $modes.Count) { return $false }
    $index = 0
    foreach ($process in $run.processes) {
        $index++
        $log = Join-Path $directory "process-$index.log"
        $exit = Read-YLTestProcessResult $log
        Assert-YLTestProcessSucceeded $process -AllowOwnedUnityHubCleanup:$desktop
        Assert-YLTestProcessSucceeded $exit -AllowOwnedUnityHubCleanup:$desktop
        if ($process.log -ine $log -or $process.invocationId -cne $exit.invocationId -or $process.pid -ne $exit.pid -or
            $process.exe -ine $exit.exe -or $process.status -cne $exit.status) { return $false }
    }
    $result.reason = 'XML、选集和汇总的完整模式或用例结果不一致。'
    $total = $selection.tests.Count
    if ($run.testResult.status -cne 'Passed' -or $run.testResult.total -ne $total -or $run.testResult.passed -ne $total -or
        $run.testResult.failed -ne 0 -or $run.testResult.skipped -ne 0 -or $run.xml.Count -ne $modes.Count) { return $false }
    $outcomes = if ($offline) { $run.testResult } else { $run.testResult.modes }
    if (@($outcomes).Count -ne $modes.Count) { return $false }
    # 各模式按固定顺序运行，准备与独立发现进程都在它们之前。
    $index = $run.processes.Count - $modes.Count
    foreach ($mode in $modes) {
        $result.reason = "$mode 的 XML、选集或执行结果不一致。"
        $relative = if ($offline) { 'results.xml' } else { "Run-$mode/results-$mode.xml" }
        $xml = Join-Path $directory $relative
        $declared = @($outcomes | Where-Object mode -CEQ $mode)
        if ($xml -inotIn $run.xml -or $declared.Count -ne 1) { return $false }
        $process = $run.processes[$index++]
        $executor = if ($offline) { $run.toolchain.executor } else { $run.unity.executable }
        if ($process.exe -ine $executor) { return $false }
        $actual = Read-YLTestXml $xml $selection $current $mode $process -AllowOwnedUnityHubCleanup:$desktop
        foreach ($field in 'status', 'total', 'passed', 'failed', 'skipped') {
            if ($actual.$field -cne $declared[0].$field) { return $false }
        }
    }
    return $true
}

function Get-YLTestCheck {
    param([string] $Repository, [string] $WorkspaceRoot, [string] $Suite, [string] $Module, [object] $Definition,
        [object] $EditorProfile, [string] $Unity, [string] $Report, [switch] $InputSystemOnly, [string] $Dotnet, [string] $NUnitAssembly)
    $result = [pscustomobject][ordered]@{
        action = 'Check'; status = 'Completed'; suite = $Suite; module = $Module; workspace = $WorkspaceRoot
        report = $null; runStatus = $null; focusedReport = $null; focusedStatus = $null; profile = $null
        verdict = 'NeedsReview'; reason = '工作根或回执归属无法核实。'; changedPaths = @()
    }
    try {
        $root = (Get-YLTestWorkspacePaths $WorkspaceRoot $Repository).root
        if ([IO.Directory]::Exists($root)) {
            $workspace = Read-YLCheckJson (Join-Path $root '.yl-workspace.json')
            if ($workspace.root -ine $root -or $workspace.repository -ine $Repository) { return $result }
            Assert-YLTestWorkspace $workspace
        } else {
            $result.verdict = 'NoReport'
            $result.reason = '工作根不存在，请运行完整入口。'
            return $result
        }
        $run = Find-YLCheckRun $workspace $Suite $Module $EditorProfile.version $Report $result
        if (-not $run) { return $result }
        $result.verdict = 'NeedsReview'
        $result.reason = '当前运行配置或 Editor 身份无法核实。'
        $offline = Test-YLOfflineSuite $Definition $Suite
        if (-not $offline) { $Definition = Resolve-YLUnityDefinition $Definition $Suite }
        $profile = Get-YLTestProfile $Definition $Suite $Module $EditorProfile $Repository -InputSystemOnly:$InputSystemOnly
        $result.profile = $profile
        $identity = $run.inputIdentity
        if ($run.unity.executable -ine $Unity -or $run.unity.requestedVersion -cne $EditorProfile.version -or
            $run.profile -cne $profile -or $identity.profile -cne $profile -or $identity.repository -ine $Repository) {
            $result.verdict = 'NeedsRun'
            $result.reason = '当前仓库、Editor 或运行配置与回执不符。'
            return $result
        }
        $directory = [IO.Path]::GetDirectoryName($result.report)
        $result.reason = '选集路径或输入身份与汇总不一致。'
        $selectionPath = Join-Path $directory 'selection.json'
        if ($run.selection -ine $selectionPath) { return $result }
        $selection = Read-YLCheckJson $selectionPath
        foreach ($record in $run, $selection) {
            if (('scope' -cin $record.PSObject.Properties.Name -and $record.scope -cne 'Full') -or
                ('focused' -cin $record.PSObject.Properties.Name -and $record.focused)) {
                $result.verdict = 'NeedsRun'
                $result.reason = '定向或未知范围的选集不能覆盖完整入口。'
                return $result
            }
        }
        Assert-YLTestSelection $selection $identity
        if ((ConvertTo-Json $selection.inputIdentity -Depth 10 -Compress) -cne (ConvertTo-Json $identity -Depth 10 -Compress)) { return $result }

        $result.reason = '无法核实已记录的工具链路径或宿主归属。'
        $tools = @($identity.toolchain.path)
        $editorData = Join-Path ([IO.Path]::GetDirectoryName($Unity)) 'Data'
        $dllRoots = @($editorData)
        $required = @($Unity)
        if ($offline) {
            $result.reason = '离线发现清单与完整选集不一致。'
            $discovered = Read-YLOfflineDiscovery (Join-Path $directory 'discovery.xml') $identity
            Assert-YLSavedSelection $selection $discovered
            if ('offlinePackageReferences' -cin $Definition.PSObject.Properties.Name -and $EditorProfile.version -like '2022.*') {
                $result.reason = '需另行核实 Unity 2022 的 Daily/UPM 回执与安装包。'
                return $result
            }
            $result.reason = '当前离线工具链或缓存归属无法核实。'
            $resolved = Get-YLOfflineToolchain $Repository $Definition $EditorProfile $Unity (Get-YLTestPath $Dotnet -ReadOnly) $NUnitAssembly
            if ($run.toolchain.sdk -cne $resolved.sdk -or $run.toolchain.compiler -ine $resolved.compiler -or
                $run.toolchain.executor -ine $resolved.runner -or $run.toolchain.nunit -ine $NUnitAssembly) { return $result }
            $executables = @($tools | Where-Object { [IO.Path]::GetFileName($_) -ceq 'YLFramework.Tests.EditMode.exe' })
            if ($executables.Count -ne 1) { return $result }
            $build = [IO.Path]::GetDirectoryName($executables[0])
            $cache = Get-YLTestDirectory $workspace ([IO.Path]::GetDirectoryName($build))
            if ($cache.kind -cne 'Cache' -or $cache.key -cnotmatch '^Offline-[a-f0-9]{32}$' -or $build -ine (Join-Path $cache.path 'Build')) { return $result }
            $names = Get-YLOfflineBinaryNames $Definition $NUnitAssembly $resolved.shared $resolved.runtimeReferences $resolved.dotnetProfile
            $tools = @($resolved.files) + @($names | ForEach-Object { Join-Path $build $_ })
            $modes = @('Offline')
        } else {
            if ('nativeSdk' -cin $Definition.PSObject.Properties.Name -and $Definition.nativeSdk) {
                $result.reason = '外部 SDK 安装及来源需要另行核实。'
                return $result
            }
            $owned = Get-YLTestDirectory $workspace $run.host.path
            if ($owned.kind -cne 'Host' -or $owned.id -cne $run.host.id -or $run.unity.actualVersion -cne $EditorProfile.version) { return $result }
            $dllRoots += $owned.path
            $required += @((Join-Path $owned.path 'Packages/manifest.json'), (Join-Path $owned.path 'Packages/packages-lock.json'))
            $handler = if ($InputSystemOnly) { 1 } elseif ($Module -cin 'Core', 'CoreUIPlayer') { 2 } else { 0 }
            $disableReload = $Suite -ceq 'Special' -and 'disableDomainReload' -cin $Definition.PSObject.Properties.Name -and $Definition.disableDomainReload
            if (-not (Test-YLUnityHostProfile $owned $handler $disableReload)) {
                $result.verdict = 'NeedsRun'
                $result.reason = '宿主输入后端或 Domain Reload 设置已变化。'
                return $result
            }
            $result.reason = '完整模式、程序集、用例名或发现回执不匹配。'
            Assert-YLUnitySelectionModes $selection $Definition $Suite
            $modes = @(Get-YLUnityExpectedModes $Definition $Suite | Sort-Object)
            $discovery = Read-YLCheckJson (Join-Path $directory 'Discover/response.json')
            $request = Read-YLCheckJson (Join-Path $directory 'Discover/request.json')
            if ($request.action -cne 'Discover' -or $request.hostId -cne $owned.id -or $request.resultId -cne $run.ownerId) { return $result }
            Assert-YLUnityResponseIdentity $discovery $request $EditorProfile.version
            Assert-YLRequiredCategories $Definition $Suite $discovery.selectedCategories
            $discovered = New-YLTestSelection $identity $discovery.tests
            Assert-YLSavedSelection $selection $discovered
            foreach ($relative in 'ProjectSettings/TagManager.asset', 'ProjectSettings/EditorSettings.asset', 'ProjectSettings/SceneTemplateSettings.json',
                'Assets/YLTestingProfile/Empty.unity', 'Assets/YLTestingProfile/Empty.unity.meta') {
                $path = Join-Path $owned.path $relative
                if ($path -iin $discovery.compiledInputs) { $required += $path }
            }

            # 只重读当前入口指定的文件和已知编译目录中的 DLL，不按旧回执任意读取文件。
            $result.reason = '已记录的工具链范围不完整或含有未知路径。'
            $known = [Collections.Generic.HashSet[string]]::new([string[]]$required, [StringComparer]::OrdinalIgnoreCase)
            $recorded = [Collections.Generic.HashSet[string]]::new([string[]]$tools, [StringComparer]::OrdinalIgnoreCase)
            if (-not $recorded.IsSupersetOf($known) -or
                -not $recorded.IsSupersetOf([string[]]$discovery.compiledInputs)) { return $result }
            foreach ($tool in $tools) {
                $path = Get-YLTestPath $tool
                if ($known.Contains($tool)) { continue }
                if ([IO.Path]::GetExtension($path) -ine '.dll') { return $result }
                foreach ($base in $dllRoots) {
                    if ($path.StartsWith($base + '\', [StringComparison]::OrdinalIgnoreCase)) { $null = $known.Add($tool); break }
                }
                if (-not $known.Contains($tool)) { return $result }
            }
        }
        $result.reason = '无法重算当前源码、配置或工具链，请检查输入文件。'
        $sources = Get-SelectedSources $Repository $Definition $Suite $EditorProfile
        $missing = @($tools | Where-Object { -not [IO.File]::Exists($_) })
        $current = Get-YLTestInputIdentity -Repository $Repository -Paths $sources.inputs -Profile $profile `
            -ConfigurationHash $sources.configurationHash -Toolchain @($tools | Where-Object { $_ -notin $missing })
        if ($current.sha256 -cne $identity.sha256) {
            $result.changedPaths = @(foreach ($name in 'files', 'toolchain') {
                $old = @($identity.$name)
                $new = @($current.$name | ForEach-Object { [pscustomobject]$_ })
                Compare-Object $old $new -CaseSensitive -Property path, sha256 | Select-Object -ExpandProperty path -Unique
            })
            $previous = if ('configuration' -cin $identity.PSObject.Properties.Name) { $identity.configuration.sha256 } else { '' }
            if ($previous -cne $sources.configurationHash) { $result.changedPaths += 'Tools/Testing/TestSuites.json' }
            $result.verdict = 'NeedsRun'
            $result.reason = '输入发生变化。请按 changedPaths 核实影响范围，补验受影响的部分。'
            return $result
        }

        if (-not (Test-YLCheckExecution $run $selection $current $modes $offline $result)) { return $result }
        if ($Suite -ceq 'Special' -and -not $offline) {
            $result.reason = '已核对 Editor 证据，专项环境、Player 或外部输入仍需按入口复核。'
            return $result
        }
        $result.verdict = 'ReuseCandidate'
        $result.reason = '已记录的输入、选集、XML 和进程退出一致。请确认覆盖范围及未记录的外部条件。'
    } catch {
        # 回执和日志可能包含外部数据。仅返回当前核对步骤，不回显异常原文。
        $result.verdict = 'NeedsReview'
    }
    return $result
}
