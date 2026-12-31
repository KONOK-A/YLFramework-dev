#requires -Version 7.6
#requires -PSEdition Core
. (Join-Path $PSScriptRoot 'Workspace.ps1')

# 离线清单和执行器使用相同的源码范围。可编译测试、辅助脚本和仅需装入宿主的资产保持分开。
function Get-YLTestSourceRoots([object] $Definition, [switch] $Native) {
    $tests = @($Definition.editTests)
    $support = @()
    $assets = @($Definition.runtimeSources) + @($Definition.assemblyMetadata)
    if ($Native) {
        $tests += $Definition.playTests
        $assets += $Definition.nativeSources
        # 目录元数据由首次导入的宿主管理，只同步明确接管的文件及其元数据。
        $assets += @('Assets/Tests/YLFramework/Infrastructure/Editor/YLTestEntry.cs',
            'Assets/Tests/YLFramework/Infrastructure/Editor/PlayerProcess.cs',
            'Assets/Tests/YLFramework/Infrastructure/Editor/PlayerAcceptance.cs',
            'Assets/Tests/YLFramework/Infrastructure/Editor/YLFramework.Tests.Infrastructure.Editor.asmdef')
        $omitClipboard = $false
        if ('executionInputs' -cin $Definition.PSObject.Properties.Name -and 'omitTestClipboard' -cin $Definition.executionInputs.PSObject.Properties.Name) {
            $omitClipboard = $Definition.executionInputs.omitTestClipboard
            if ($omitClipboard -isnot [bool]) { throw 'omitTestClipboard must be a boolean.' }
        }
        if (-not $omitClipboard) { $assets += 'Assets/Tests/YLFramework/Infrastructure/Editor/TestClipboard.cs' }
        $assets += if ('nativeFixtureInputs' -cin $Definition.PSObject.Properties.Name) { @($Definition.nativeFixtureInputs) }
            else { 'Assets/Tests/YLFramework/Fixtures/Shared' }
    } else {
        if ('testSupport' -cin $Definition.PSObject.Properties.Name) { $support += $Definition.testSupport }
        $pathSupport = 'Assets/Tests/YLFramework/Fixtures/Shared/PackageTestPaths.cs'
        if ($pathSupport -cnotin $support) { $support += $pathSupport }
    }
    # 显式声明与共享夹具可能指向同一目录。只合并完全相同的根，保留首次顺序和子路径的元数据检查。
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $assets = @(foreach ($path in $assets) { if ($seen.Add($path)) { $path } })
    return [pscustomobject]@{ tests = $tests; support = $support; assets = $assets }
}

function Get-YLOmittedTestSources([object] $Definition, [string] $Suite) {
    if ('executionInputs' -cnotin $Definition.PSObject.Properties.Name) { return }
    $other = if ($Suite -ceq 'Daily') { 'specialOnly' } else { 'dailyOnly' }
    if ($other -cin $Definition.executionInputs.PSObject.Properties.Name) { $Definition.executionInputs.$other }
}

function Test-YLOfflineSuite([object] $Definition, [string] $Suite) {
    return $Suite -ceq 'Quick' -or ($Suite -ceq 'Special' -and 'offlineRuntime' -cin $Definition.PSObject.Properties.Name -and
        $Definition.offlineRuntime.kind -ceq 'DotNet')
}

function Test-YLInteractiveSuite([object] $Definition, [string] $Suite) {
    return $Suite -ceq 'Special' -and 'interactiveDesktop' -cin $Definition.PSObject.Properties.Name -and $Definition.interactiveDesktop
}

# Run、Discover、Check 共用同一套运行身份。这里不创建宿主、不解析外部 SDK。
function Get-YLTestProfile {
    param([object] $Definition, [string] $Suite, [string] $Module, [object] $EditorProfile, [string] $Repository, [switch] $InputSystemOnly)
    if (Test-YLOfflineSuite $Definition $Suite) {
        if ('offlineRuntime' -cin $Definition.PSObject.Properties.Name -and $Definition.offlineRuntime.kind -ceq 'DotNet') {
            return "DotNet-$($Definition.offlineRuntime.version)-$($EditorProfile.version)-SDK$($Definition.offlineRuntime.sdk)-NUnit3.14"
        }
        $sdk = ([IO.File]::ReadAllText((Join-Path $Repository 'Tools/YLFramework.Analyzers/global.json')) | ConvertFrom-Json).sdk.version
        return "Mono-$($EditorProfile.version)-SDK$sdk-NUnit3.14"
    }
    $profile = "Unity-$($EditorProfile.version)-UTF$($EditorProfile.testFramework)-UGUI$($EditorProfile.ugui)-$Suite-$($Definition.nativeLayout)-Graphics$($Definition.graphics)-IsolatedModes"
    if ($Definition.nativeLayout -ceq 'Framework') { $profile += '-AA' + (Get-YLUnityAddressablesVersion $EditorProfile) }
    $packed = Get-YLPackedCatalogProfile $Module $EditorProfile
    if ($packed) { $profile += $packed.keySuffix }
    if ('prepareSessionScene' -cin $Definition.PSObject.Properties.Name -and $Definition.prepareSessionScene) { $profile += '-SessionScenes' }
    if ($InputSystemOnly) { $profile += '-InputSystemOnly' }
    if (Test-YLInteractiveSuite $Definition $Suite) { $profile += '-Desktop' }
    if ('nativeSdk' -cin $Definition.PSObject.Properties.Name) {
        if ($Definition.nativeSdk -ceq 'DOTween') { $profile += '-ApprovedDOTween-InitializeOnce' }
        if ($Definition.nativeSdk -ceq 'HybridCLR') { $profile += '-ApprovedHybridCLR-Git' }
    }
    return $profile
}

# 运行和回执核对共用实际引用展开，目录里增加 DLL 同样会改变输入。
function Get-YLOfflineToolchain {
    param([string] $Repository, [object] $Definition, [object] $Editor, [string] $Unity,
        [string] $Dotnet, [string] $NUnitAssembly, [string] $UpmReport, [object] $Workspace)
    $dotnetProfile = 'offlineRuntime' -cin $Definition.PSObject.Properties.Name -and $Definition.offlineRuntime.kind -ceq 'DotNet'
    $data = Join-Path ([IO.Path]::GetDirectoryName($Unity)) 'Data'
    $mono = Join-Path $data 'MonoBleedingEdge/bin/mono.exe'
    $framework = Join-Path $data 'MonoBleedingEdge/lib/mono/4.8-api'
    $managed = Join-Path $data 'Managed/UnityEngine'
    $core = Join-Path $managed 'UnityEngine.CoreModule.dll'
    $shared = Join-Path $managed 'UnityEngine.SharedInternalsModule.dll'
    $sdk = ([IO.File]::ReadAllText((Join-Path $repository 'Tools/YLFramework.Analyzers/global.json')) | ConvertFrom-Json).sdk.version
    $offlineRunner = $mono
    $runtimeConfig = $null
    if ($dotnetProfile) {
        $sdk = $definition.offlineRuntime.sdk
        $offlineRunner = $Dotnet
        $runtimeConfig = @{ runtimeOptions = @{ tfm = 'net10.0'; framework = @{ name = 'Microsoft.NETCore.App'; version = $definition.offlineRuntime.version }; rollForward = 'Disable' } }
    }
    $compiler = Join-Path ([IO.Path]::GetDirectoryName($Dotnet)) "sdk/$sdk/Roslyn/bincore/csc.dll"
    $references = @('mscorlib.dll', 'System.dll', 'System.Core.dll', 'Facades/netstandard.dll') | ForEach-Object { Join-Path $framework $_ }
    if ($dotnetProfile) {
        $referenceRoot = Join-Path ([IO.Path]::GetDirectoryName($Dotnet)) "packs/Microsoft.NETCore.App.Ref/$($definition.offlineRuntime.version)/ref/net10.0"
        $references = @([IO.Directory]::EnumerateFiles($referenceRoot, '*.dll'))
    }
    $runtimeReferences = @($core)
    $runtimeFrameworkReferences = @($references)
    $installedReferenceEvidence = @()
    if ('offlineReferences' -cin $definition.PSObject.Properties.Name) {
        $runtimeFrameworkReferences = @((Join-Path $data 'NetStandard/ref/2.1.0/netstandard.dll')) +
            @([IO.Directory]::EnumerateFiles((Join-Path $data 'NetStandard/compat/2.1.0/shims/netstandard'), '*.dll'))
        $runtimeReferences += @([IO.Directory]::EnumerateFiles($managed, '*.dll'))
        $runtimeReferences += @($definition.offlineReferences | ForEach-Object { Get-YLTestPath -Path (Join-Path $repository $_) -ReadOnly })
    }
    if ('offlinePackageReferences' -cin $definition.PSObject.Properties.Name) {
        foreach ($reference in $definition.offlinePackageReferences) {
            $declaredReference = ConvertFrom-Json -InputObject (ConvertTo-Json -InputObject $reference -Depth 5) -AsHashtable
            Assert-YLPackageFields $declaredReference @('package', 'path')
            $resolvedReference = Get-YLInstalledPackageReference -Repository $repository -PackageId $declaredReference.package -RelativePath $declaredReference.path -UnityVersion $editor.version `
                -UpmReport $UpmReport -Workspace $workspace -Unity $Unity
            $runtimeReferences += $resolvedReference.path
            $installedReferenceEvidence += $resolvedReference.evidence
        }
    }
    $runtimeReferences = @($runtimeReferences | Sort-Object -Unique)
    $toolFiles = @($Unity, $Dotnet, $compiler, $mono, $core, $shared, $NUnitAssembly) + $references
    $toolFiles += $runtimeReferences
    $toolFiles += $runtimeFrameworkReferences
    $toolFiles += $installedReferenceEvidence
    if ($dotnetProfile) {
        $toolFiles += Join-Path ([IO.Path]::GetDirectoryName($Dotnet)) "shared/Microsoft.NETCore.App/$($definition.offlineRuntime.version)/System.Private.CoreLib.dll"
    }
    $toolFiles = @($toolFiles | Sort-Object -Unique)
    return [pscustomobject]@{
        files = $toolFiles; sdk = $sdk; compiler = $compiler; runner = $offlineRunner; shared = $shared
        references = $references; runtimeConfig = $runtimeConfig; runtimeReferences = $runtimeReferences
        runtimeFrameworkReferences = $runtimeFrameworkReferences; dotnetProfile = $dotnetProfile
    }
}

function Get-YLOfflineBinaryNames([object] $Definition, [string] $NUnitAssembly, [string] $Shared,
    [string[]] $RuntimeReferences, [bool] $DotnetProfile) {
    $runtimeName = if ('offlineAssemblyName' -cin $definition.PSObject.Properties.Name) { $definition.offlineAssemblyName } else { 'YLFramework.Runtime' }
    if ($runtimeName -cnotmatch '^YLFramework\.[A-Za-z0-9_.]+$') { throw 'Invalid declared offline runtime assembly identity.' }
    $expectedBinaries = @(@(($runtimeName + '.dll'), 'YLFramework.Tests.EditMode.exe') + @(@($NUnitAssembly, $shared) + $runtimeReferences | ForEach-Object { [IO.Path]::GetFileName($_) }) | Sort-Object -Unique)
    if ($dotnetProfile) { $expectedBinaries += 'YLFramework.Tests.EditMode.runtimeconfig.json' }
    return $expectedBinaries
}

function Read-YLOfflineDiscovery([string] $Path, [object] $InputIdentity) {
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $reader = [Xml.XmlReader]::Create((Get-YLTestPath $Path), $settings)
    try { $document = [Xml.XmlDocument]::new(); $document.XmlResolver = $null; $document.Load($reader) }
    finally { $reader.Dispose() }
    $tests = @($document.SelectNodes('//test-case') | ForEach-Object {
        $node = $_
        $state = $node.GetAttribute('runstate')
        $assemblyNode = $node.ParentNode
        while ($null -ne $assemblyNode -and $assemblyNode.GetAttribute('type') -cne 'Assembly') {
            if ($assemblyNode.GetAttribute('runstate') -cne 'Runnable') { $state = $assemblyNode.GetAttribute('runstate') }
            $assemblyNode = $assemblyNode.ParentNode
        }
        if ($null -eq $assemblyNode) { throw 'Discovery has no assembly identity.' }
        [pscustomobject]@{
            assembly = [IO.Path]::GetFileNameWithoutExtension($assemblyNode.GetAttribute('name'))
            fullName = $node.GetAttribute('fullname'); mode = 'Offline'; runState = $state
        }
    })
    return New-YLTestSelection -InputIdentity $InputIdentity -Tests $tests
}

function Get-SelectedSources {
    param(
        [Parameter(Mandatory)][string] $Repository,
        [Parameter(Mandatory)][object] $Definition,
        [Parameter(Mandatory)][ValidateSet('Quick', 'Daily', 'Special', IgnoreCase = $false)][string] $Suite,
        [Parameter(Mandatory)][object] $EditorProfile,
        [switch] $Window
    )
    $Native = -not (Test-YLOfflineSuite $Definition $Suite)
    $tests = [Collections.Generic.List[string]]::new()
    $roots = Get-YLTestSourceRoots $Definition -Native:$Native
    $runtimeSources = @($Definition.runtimeSources)
    $runtime = [Collections.Generic.List[string]]::new()
    foreach ($relative in $runtimeSources) {
        $path = Get-YLTestPath (Join-Path $Repository $relative)
        $paths = if ([IO.Directory]::Exists($path)) { @(Get-YLTestTreeFiles $path) } else { @($path) }
        foreach ($file in $paths) {
            if ($file.EndsWith('.cs', [StringComparison]::OrdinalIgnoreCase)) {
                $source = [IO.Path]::GetRelativePath($Repository, $file).Replace('\', '/')
                if (-not $Native -and ($source.StartsWith('PackageSources/com.kano.ylframework/Runtime/Systems/Action/Integration/DOTween/', [StringComparison]::Ordinal) -or
                    $source.StartsWith('PackageSources/com.kano.ylframework.reddot/Runtime/Integration/Save/', [StringComparison]::Ordinal))) { continue }
                $runtime.Add($source)
            }
        }
    }
    foreach ($folder in $roots.tests) {
        $path = Get-YLTestPath (Join-Path $Repository $folder)
        foreach ($file in @(Get-YLTestTreeFiles $path)) {
            if ($file.EndsWith('.cs', [StringComparison]::OrdinalIgnoreCase)) { $tests.Add([IO.Path]::GetRelativePath($Repository, $file).Replace('\', '/')) }
        }
    }
    $inputs = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $assetSources = $roots.assets + $roots.tests + $roots.support
    foreach ($relative in $roots.support) { $tests.Add($relative) }
    if ($Native) {
        $ids = if ('packageInputs' -cin $Definition.PSObject.Properties.Name) { @($Definition.packageInputs) } else { @('com.kano.ylframework') }
        $assetSources += @(Get-YLUpmPackages -Repository $Repository -Ids $ids | ForEach-Object relative)
    }
    foreach ($relative in $assetSources) {
        $path = Get-YLTestPath (Join-Path $Repository $relative)
        if ([IO.Directory]::Exists($path)) {
            foreach ($file in @(Get-YLTestTreeFiles $path)) {
                $name = [IO.Path]::GetRelativePath($Repository, $file).Replace('\', '/')
                $null = $inputs.Add($name)
                if ([IO.Path]::GetExtension($file) -cin @('.cs', '.asmdef', '.asmref', '.dll') -and -not [IO.File]::Exists($file + '.meta')) {
                    throw "Missing participating asset metadata: $name.meta"
                }
            }
        } else { $null = $inputs.Add($relative) }
        $meta = $relative + '.meta'
        if ([IO.File]::Exists((Join-Path $Repository $meta))) { $null = $inputs.Add($meta) }
        elseif (-not $relative.StartsWith('PackageSources/', [StringComparison]::Ordinal)) { throw "Missing participating asset metadata: $meta" }
    }
    foreach ($relative in @('Tools/Testing/TestSuites.json', 'Tools/Testing/Invoke-YLTests.ps1',
        'Tools/Testing/Common/Workspace.ps1', 'Tools/Testing/Common/Process.ps1', 'Tools/Testing/Common/Results.ps1',
        'Tools/Testing/Common/Packages.ps1', 'Tools/Packaging/PackageCatalog.json')) { $null = $inputs.Add($relative) }
    if ($Native -and 'nativeSdk' -cin $Definition.PSObject.Properties.Name -and $Definition.nativeSdk -ceq 'HybridCLR') {
        foreach ($relative in (Get-YLIntegrationHybridSdk -Repository $Repository).inputs) { $null = $inputs.Add($relative) }
    }
    if ($Native) {
        $null = $inputs.Add('Tools/Testing/UnityHost.ps1')
        if ($Window) {
            $null = $inputs.Add('Tools/Testing/WindowCapture.cs')
        }
        if ($Window -or (Test-YLInteractiveSuite $Definition $Suite)) {
            $null = $inputs.Add('Tools/Testing/Common/WindowLayout.ps1')
        }
        if ('sourceInputs' -cin $Definition.PSObject.Properties.Name) {
            foreach ($relative in $Definition.sourceInputs) {
                $path = Get-YLTestPath (Join-Path $Repository $relative)
                if (-not [IO.Path]::Exists($path)) {
                    throw "PrerequisiteNotMet: missing author input $relative. Run Tools/YLFramework.Analyzers/build.ps1 -VerifyDeployment."
                }
                foreach ($file in Get-YLTestTreeFiles $path) {
                    $null = $inputs.Add([IO.Path]::GetRelativePath($Repository, $file).Replace('\', '/'))
                }
            }
        }
        if ($Definition.nativeLayout -ceq 'Framework') {
            foreach ($relative in @(Get-YLUnityPackageInputs -EditorProfile $EditorProfile)) { $null = $inputs.Add($relative) }
        }
    }
    else { $null = $inputs.Add('Tools/Testing/NUnitHost.cs'); $null = $inputs.Add('Tools/YLFramework.Analyzers/global.json') }
    $projection = if ($Native -and 'executionInputs' -cin $Definition.PSObject.Properties.Name) {
        Select-YLUnityInputs -Repository $Repository -Definition $Definition -EditorProfile $EditorProfile `
            -Suite $Suite -Inputs $inputs -Tests $tests
    }
    $selected = @($inputs)
    return [pscustomobject]@{
        tests = $tests.ToArray(); runtime = $runtime.ToArray(); inputs = $selected
        hostInputs = $(if ($projection) { $projection.hostInputs } else { $selected })
        configurationHash = $(if ($projection) { $projection.configurationHash } else { '' })
    }
}

# 运行身份只覆盖此模块实际使用的包内容。宿主仍安装完整 UPM 包，源码与 .meta 成对选入。
function Select-YLUnityInputs {
    param([string] $Repository, [object] $Definition, [object] $EditorProfile, [string] $Suite,
        [Collections.Generic.HashSet[string]] $Inputs, [Collections.Generic.List[string]] $Tests)
    $scope = $Definition.executionInputs
    if ($Suite -cnotin @('Daily', 'Special') -or $scope.packageContent -cne 'CodeAndAssets' -or
        ('sampleInputs' -cin $Definition.PSObject.Properties.Name -and @($Definition.sampleInputs).Count -gt 0)) {
        throw 'Sample imports and unknown profiles require the full package input.'
    }

    $declared = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $omitted = @(Get-YLOmittedTestSources $Definition $Suite)
    foreach ($group in 'dailyOnly', 'specialOnly') {
        if ($group -cnotin $scope.PSObject.Properties.Name) { continue }
        foreach ($relative in $scope.$group) {
            if ($relative -isnot [string] -or $relative -cnotmatch '^Assets/Tests/YLFramework/.+\.cs$' -or
                -not $declared.Add($relative) -or -not $Inputs.Contains($relative) -or -not $Inputs.Contains($relative + '.meta')) {
                throw "Unknown, duplicated or incomplete suite-only test input: $relative"
            }
            if ($relative -cin $omitted) {
                $null = $Inputs.Remove($relative)
                $null = $Inputs.Remove($relative + '.meta')
                $null = $Tests.Remove($relative)
            }
        }
    }

    $hostInputs = @($Inputs)
    $keep = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    if ('includePackageFiles' -cin $scope.PSObject.Properties.Name) {
        foreach ($relative in $scope.includePackageFiles) {
            if ($relative -isnot [string] -or $relative -cnotmatch '^PackageSources/' -or $relative -cnotin $hostInputs) { throw "Missing required package input: $relative" }
            $null = $keep.Add($relative)
        }
    }
    foreach ($relative in $hostInputs) {
        if ($relative -cmatch '^PackageSources/[^/]+/(Documentation~|Samples~)/' -and
            $relative -notmatch '/[^/]*(licen[cs]e|third-?party-?notice)[^/]*$' -and -not $keep.Contains($relative)) {
            $null = $Inputs.Remove($relative)
        }
    }

    # 重新读取当前配置，防止运行中更改本模块、目标 Editor 或执行器时沿用旧选集。
    $configPath = 'Tools/Testing/TestSuites.json'
    $config = Get-Content -LiteralPath (Join-Path $Repository $configPath) -Raw | ConvertFrom-Json -DateKind String
    $modules = @($config.modules | Where-Object name -CEQ $Definition.name)
    $editors = @($config.editors | Where-Object productVersion -CEQ $EditorProfile.productVersion)
    $suites = @($config.suites | Where-Object name -CEQ $Suite)
    if ($modules.Count -ne 1 -or $editors.Count -ne 1 -or $suites.Count -ne 1) { throw 'Current test input configuration is missing or ambiguous.' }
    $selected = [ordered]@{ schemaVersion = $config.schemaVersion; editor = $editors[0]; suite = $suites[0]; module = $modules[0] }
    $bytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $selected -Depth 40 -Compress))
    $null = $Inputs.Remove($configPath)
    return [pscustomobject]@{
        hostInputs = $hostInputs
        configurationHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
    }
}

function Assert-YLRequiredCategories([object] $Definition, [string] $Suite, [string[]] $Categories) {
    $field = "required${Suite}Categories"
    if ($field -cnotin $Definition.PSObject.Properties.Name) { return }
    foreach ($required in $Definition.$field) {
        if ($required -cnotin $Categories) { throw "Missing required $Suite/$($Definition.name) test category: $required" }
    }
}

function Get-YLTestInputIdentity {
    param(
        [string] $Repository,
        [string[]] $Paths,
        [string[]] $Toolchain = @(),
        [ValidateNotNullOrEmpty()][string] $Profile,
        [string] $ConfigurationHash = ''
    )
    $Repository = Get-YLTestPath $Repository
    if ($Paths.Count -eq 0) { throw 'An empty input set cannot identify a test selection.' }
    $sources = [Collections.Generic.SortedDictionary[string, string]]::new([StringComparer]::Ordinal)
    foreach ($relative in $Paths) {
        if ([IO.Path]::IsPathRooted($relative)) { throw 'Source input paths must be repository-relative.' }
        $path = Get-YLTestPath (Join-Path $Repository $relative)
        if (-not $path.StartsWith($Repository + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Source input is outside its repository.' }
        $name = [IO.Path]::GetRelativePath($Repository, $path).Replace('\', '/')
        $stream = [IO.File]::OpenRead($path)
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() }
        finally { $stream.Dispose() }
        if ($sources.ContainsKey($name)) { throw "Duplicate source input: $name" }
        $sources.Add($name, $hash)
    }
    $baseline = [ordered]@{
        schemaVersion = 1; repository = $Repository; profile = $Profile
        files = @($sources.GetEnumerator() | ForEach-Object { [ordered]@{ path = $_.Key; sha256 = $_.Value } })
        toolchain = @()
    }
    if ($ConfigurationHash) {
        if ($ConfigurationHash -cnotmatch '^[0-9a-f]{64}$') { throw 'Invalid scoped configuration digest.' }
        $baseline['configuration'] = [ordered]@{ path = 'Tools/Testing/TestSuites.json'; sha256 = $ConfigurationHash }
    }
    return Complete-YLTestInputIdentity -Baseline ([pscustomobject]$baseline) -Artifacts $Toolchain
}

# 编译或发现后只能补充产物。重读源码或基础工具会把旧 DLL 误记到新输入下。
function Complete-YLTestInputIdentity([object] $Baseline, [string[]] $Artifacts) {
    $tools = [Collections.Generic.SortedDictionary[string, string]]::new([StringComparer]::Ordinal)
    foreach ($item in $Baseline.toolchain) { $tools.Add($item.path, $item.sha256) }
    foreach ($tool in $Artifacts) {
        $path = Get-YLTestPath -Path $tool -ReadOnly
        $stream = [IO.File]::OpenRead($path)
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() }
        finally { $stream.Dispose() }
        if ($tools.ContainsKey($path)) { throw "Duplicate toolchain input: $path" }
        $tools.Add($path, $hash)
    }
    $identity = [ordered]@{
        schemaVersion = $Baseline.schemaVersion; repository = $Baseline.repository; profile = $Baseline.profile
        files = $Baseline.files
        toolchain = @($tools.GetEnumerator() | ForEach-Object { [ordered]@{ path = $_.Key; sha256 = $_.Value } })
    }
    if ('configuration' -cin $Baseline.PSObject.Properties.Name) { $identity['configuration'] = $Baseline.configuration }
    $bytes = [Text.UTF8Encoding]::new($false).GetBytes((ConvertTo-Json -InputObject $identity -Depth 10 -Compress))
    $identity['sha256'] = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
    return [pscustomobject]$identity
}

function New-YLTestSelection {
    param([object] $InputIdentity, [AllowEmptyCollection()][object[]] $Tests)
    if ($InputIdentity.schemaVersion -ne 1 -or $InputIdentity.sha256 -cnotmatch '^[0-9a-f]{64}$') { throw 'Invalid input identity.' }
    if ($Tests.Count -eq 0) { throw 'An empty/zero discovered selection cannot run.' }
    $selected = [Collections.Generic.SortedDictionary[string, object]]::new([StringComparer]::Ordinal)
    foreach ($test in $Tests) {
        if ($test.assembly -cnotmatch '^[A-Za-z0-9_.-]+$' -or [string]::IsNullOrWhiteSpace($test.fullName) -or
            $test.mode -cnotin @('Offline', 'EditMode', 'PlayMode')) { throw 'Invalid discovered test identity.' }
        if ($test.runState -cne 'Runnable') { throw "An unapproved skipped/non-runnable leaf was selected: $($test.fullName)" }
        $key = $test.mode + '|' + $test.assembly + '|' + $test.fullName
        if ($selected.ContainsKey($key)) { throw "Duplicate discovered test identity: $key" }
        $selected.Add($key, [pscustomobject]@{
            assembly = $test.assembly; fullName = $test.fullName; mode = $test.mode; runState = $test.runState
        })
    }
    return [pscustomobject][ordered]@{
        schemaVersion = 1; purpose = 'YLTesting.Selection'; inputIdentity = $InputIdentity
        discoveredUtc = [DateTime]::UtcNow.ToString('o'); tests = @($selected.Values)
    }
}

# 先校验完整发现结果，再对可运行叶项做字面匹配。方法名命中其全部参数，完整叶名只命中该行。
function Select-YLTestFocus {
    param([object] $Selection, [string[]] $TestClass = @(), [string[]] $TestName = @())
    if ($TestClass.Count -and $TestName.Count) { throw 'Use one filter: TestClass or TestName.' }
    if (-not ($TestClass.Count -or $TestName.Count)) { return $Selection }
    $leaves = [Collections.Generic.HashSet[object]]::new()
    foreach ($query in @($TestClass) + @($TestName)) {
        if ([string]::IsNullOrWhiteSpace($query)) { throw 'A test filter cannot be empty.' }
        $target = $null
        foreach ($test in $Selection.tests) {
            $name = $test.fullName
            # NUnit 参数化夹具形如 Shape(True).Inspect(1)。完整叶名始终按原文匹配。
            $symbolName = $name -creplace '^([^()]+)\([^()]*\)\.(?=[^().]+(?:\(|$))', '$1.'
            $method = $symbolName.Split('(')[0]
            $separator = $method.LastIndexOf('.')
            $class = if ($separator -ge 0) { $method.Substring(0, $separator) } else { '' }
            $symbol = if ($TestClass.Count) { $class } else { $method }
            $exactCase = $TestName.Count -and $name -ceq $query
            if (-not $exactCase -and $symbol -cne $query -and -not $symbol.EndsWith(".$query", [StringComparison]::Ordinal)) {
                continue
            }
            $key = "$($test.mode)|$($test.assembly)|$symbol"
            if ($null -ne $target -and $key -cne $target) { throw "Ambiguous test filter '$query'. Use a fully qualified name." }
            $target = $key
            $null = $leaves.Add($test)
        }
        if ($null -eq $target) { throw "No test matched '$query' in the discovered selection." }
    }
    $result = New-YLTestSelection -InputIdentity $Selection.inputIdentity -Tests @($leaves)
    $result | Add-Member -NotePropertyName scope -NotePropertyValue 'Focused'
    return $result
}

function Assert-YLSavedSelection([object] $Saved, [object] $Current) {
    Assert-YLTestSelection -Selection $Saved -InputIdentity $Current.inputIdentity
    $focused = 'scope' -cin $Current.PSObject.Properties.Name -and $Current.scope -ceq 'Focused'
    $savedScope = if ('scope' -cin $Saved.PSObject.Properties.Name) { $Saved.scope } else { 'Full' }
    if ($savedScope -cnotin 'Full','Focused' -or ($savedScope -ceq 'Focused') -ne $focused) {
        throw 'Saved selection scope does not match this request.'
    }
    $savedKeys = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($test in $Saved.tests) { $null = $savedKeys.Add($test.mode + '|' + $test.assembly + '|' + $test.fullName) }
    $currentKeys = [string[]]@($Current.tests | ForEach-Object { $_.mode + '|' + $_.assembly + '|' + $_.fullName })
    if (-not $savedKeys.SetEquals($currentKeys)) { throw 'Saved selection does not match current category discovery.' }
}

function Assert-YLTestSelection {
    param([object] $Selection, [object] $InputIdentity)
    if ($Selection.schemaVersion -ne 1 -or $Selection.purpose -cne 'YLTesting.Selection' -or
        $Selection.inputIdentity.sha256 -cne $InputIdentity.sha256 -or
        $Selection.inputIdentity.repository -ine $InputIdentity.repository -or
        $Selection.inputIdentity.profile -cne $InputIdentity.profile) {
        throw 'Stale test selection: current input/profile identity does not match discovery.'
    }
    $null = New-YLTestSelection -InputIdentity $InputIdentity -Tests $Selection.tests
}

function Assert-YLTestProcessSucceeded {
    param([object] $ProcessResult, [switch] $AllowOwnedUnityHubCleanup)
    $required = @('status', 'observedExit', 'exitCode', 'timedOut', 'cancelled', 'forcedCleanup',
        'observerError', 'cleanupError', 'jobAssigned', 'activeProcesses', 'streamsDrained')
    foreach ($name in $required) {
        if ($null -eq $ProcessResult -or $null -eq $ProcessResult.PSObject.Properties[$name]) { throw "Incomplete process outcome: $name" }
    }
    $ownedHubExit = $AllowOwnedUnityHubCleanup -and $ProcessResult.status -ceq 'ExitedWithOwnedHubCleanup'
    if (($ProcessResult.status -cne 'Exited' -and -not $ownedHubExit) -or
        ($ProcessResult.exitCode -isnot [int] -and $ProcessResult.exitCode -isnot [long]) -or $ProcessResult.exitCode -ne 0 -or
        ($ProcessResult.activeProcesses -isnot [int] -and $ProcessResult.activeProcesses -isnot [uint32] -and $ProcessResult.activeProcesses -isnot [long]) -or
        $ProcessResult.activeProcesses -ne 0 -or -not [string]::IsNullOrEmpty($ProcessResult.observerError) -or
        -not [string]::IsNullOrEmpty($ProcessResult.cleanupError)) { throw 'The process has no ordinary successful exit/cleanup outcome.' }
    foreach ($name in @('observedExit', 'jobAssigned', 'streamsDrained')) {
        if ($ProcessResult.$name -isnot [bool] -or -not $ProcessResult.$name) { throw "Incomplete process observation: $name" }
    }
    foreach ($name in @('timedOut', 'cancelled')) {
        if ($ProcessResult.$name -isnot [bool] -or $ProcessResult.$name) { throw "Nonordinary process outcome: $name" }
    }
    if ($ProcessResult.forcedCleanup -isnot [bool] -or $ProcessResult.forcedCleanup -ne $ownedHubExit) {
        throw 'Nonordinary process outcome: forcedCleanup'
    }
    if ($ownedHubExit) {
        foreach ($name in @('ownedUnityHubCleanup', 'activeProcessesAtGrace', 'pid', 'exe', 'startUtc')) {
            if ($null -eq $ProcessResult.PSObject.Properties[$name]) { throw 'Incomplete owned Unity Hub cleanup evidence.' }
        }
        $hub = [pscustomobject]$ProcessResult.ownedUnityHubCleanup
        if ($null -eq $hub -or ($ProcessResult.activeProcessesAtGrace -isnot [uint32] -and
                $ProcessResult.activeProcessesAtGrace -isnot [int] -and $ProcessResult.activeProcessesAtGrace -isnot [long]) -or
            $ProcessResult.activeProcessesAtGrace -ne 1) { throw 'Only a sole owned Unity Hub can use this exit outcome.' }
        foreach ($name in @('pid', 'parentPid', 'packageFamilyName', 'executablePath', 'registeredExecutablePath',
                'startUtc', 'editorExitUtc', 'error', 'terminationRequested', 'exited', 'jobEmpty')) {
            if ($null -eq $hub.PSObject.Properties[$name]) { throw "Incomplete owned Unity Hub cleanup evidence: $name" }
        }
        foreach ($processId in @($ProcessResult.pid, $hub.parentPid, $hub.pid)) {
            if (($processId -isnot [int] -and $processId -isnot [long]) -or $processId -le 0) {
                throw 'Incomplete owned Unity Hub process identity.'
            }
        }
        if ($hub.parentPid -ne $ProcessResult.pid -or $hub.pid -eq $hub.parentPid -or
            $hub.packageFamilyName -cne 'UnityTechnologies.UnityHub_2vrhnee42bhxm' -or -not [string]::IsNullOrEmpty($hub.error)) {
            throw 'Incomplete owned Unity Hub cleanup evidence.'
        }
        if ($ProcessResult.exe -isnot [string] -or -not [IO.Path]::IsPathFullyQualified($ProcessResult.exe) -or
            [IO.Path]::GetFileName($ProcessResult.exe) -ine 'Unity.exe') { throw 'Incomplete Unity Editor executable evidence.' }
        foreach ($path in @($hub.executablePath, $hub.registeredExecutablePath)) {
            if ($path -isnot [string] -or -not [IO.Path]::IsPathFullyQualified($path) -or
                [IO.Path]::GetFileName($path) -ine 'Unity Hub.exe') { throw 'Incomplete owned Unity Hub executable evidence.' }
        }
        $times = foreach ($timestamp in @($ProcessResult.startUtc, $hub.startUtc, $hub.editorExitUtc)) {
            $parsed = [DateTimeOffset]::MinValue
            if ($timestamp -isnot [string] -or -not [DateTimeOffset]::TryParseExact($timestamp, 'o',
                    [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$parsed)) {
                throw 'Invalid owned Unity Hub cleanup timestamp.'
            }
            $parsed
        }
        if ($times[1] -lt $times[0] -or $times[1] -gt $times[2]) { throw 'The owned Unity Hub was started outside the Editor lifetime.' }
        foreach ($name in @('terminationRequested', 'exited', 'jobEmpty')) {
            if ($hub.$name -isnot [bool] -or -not $hub.$name) { throw "Incomplete owned Unity Hub cleanup: $name" }
        }
    }
}

# 从同一只单调时钟切分互斥阶段。合并发现和运行时，即使 Editor 进程未退出也能切换阶段。
function New-YLTestClock {
    return @{
        watch = [Diagnostics.Stopwatch]::StartNew()
        name = 'Initialize'
        startMs = 0L
        phases = [Collections.Generic.List[object]]::new()
        players = [Collections.Generic.List[object]]::new()
        playerTimingsIncomplete = $false
    }
}

function Set-YLTestPhase([object] $Clock, [string] $Name) {
    $now = $Clock.watch.ElapsedMilliseconds
    $Clock.phases.Add([ordered]@{ name = $Clock.name; startMs = $Clock.startMs; elapsedMs = $now - $Clock.startMs })
    $Clock.startMs = $now
    $Clock.name = $Name
}

function Complete-YLTestClock([object] $Clock) {
    $Clock.watch.Stop()
    Set-YLTestPhase $Clock 'Complete'
    return [ordered]@{
        totalMs = $Clock.startMs; phases = $Clock.phases.ToArray()
        players = $Clock.players.ToArray(); playerTimingsIncomplete = $Clock.playerTimingsIncomplete
    }
}

function Get-YLNUnitMilliseconds([Xml.XmlElement] $Node) {
    $seconds = 0.0
    if ([double]::TryParse($Node.GetAttribute('duration'), [Globalization.NumberStyles]::Float,
        [Globalization.CultureInfo]::InvariantCulture, [ref]$seconds) -and $seconds -ge 0 -and [double]::IsFinite($seconds * 1000)) {
        return [Math]::Round($seconds * 1000, 4)
    }
}

function Read-YLTestXml {
    param(
        [string] $Path,
        [object] $Selection,
        [object] $InputIdentity,
        [ValidateSet('Offline', 'EditMode', 'PlayMode')][string] $Mode,
        [object] $ProcessResult,
        [switch] $AllowOwnedUnityHubCleanup
    )
    Assert-YLTestSelection -Selection $Selection -InputIdentity $InputIdentity
    Assert-YLTestProcessSucceeded $ProcessResult -AllowOwnedUnityHubCleanup:($AllowOwnedUnityHubCleanup -and $Mode -cne 'Offline')
    $Path = Get-YLTestPath $Path
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $settings.MaxCharactersInDocument = 64MB
    $reader = $null
    try {
        $reader = [Xml.XmlReader]::Create($Path, $settings)
        $document = [Xml.XmlDocument]::new()
        $document.XmlResolver = $null
        $document.Load($reader)
    } catch { throw "Invalid/incomplete test XML: $($_.Exception.Message)" }
    finally { if ($null -ne $reader) { $reader.Dispose() } }
    $root = $document.DocumentElement
    if ($null -eq $root -or $root.LocalName -cnotin @('test-run', 'test-suite') -or
        ($root.LocalName -ceq 'test-suite' -and $root.GetAttribute('type') -cnotin @('Assembly', 'TestSuite'))) { throw 'Unexpected test XML result root.' }
    if ($root.GetAttribute('result') -cne 'Passed') { throw 'The XML root result is not Passed.' }
    foreach ($suite in $document.SelectNodes('//*[local-name()="test-suite"]')) {
        if ($suite.GetAttribute('result') -cne 'Passed') { throw 'The XML contains a failed/non-passed suite result.' }
    }
    $expected = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($test in $Selection.tests) {
        if ($test.mode -ceq $Mode) { $null = $expected.Add($test.assembly + '|' + $test.fullName) }
    }
    if ($expected.Count -eq 0) { throw "Zero selected leaves for mode: $Mode" }
    $actual = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $durations = [Collections.Generic.List[object]]::new()
    foreach ($test in $document.SelectNodes('//*[local-name()="test-case"]')) {
        $name = $test.GetAttribute('fullname')
        if ([string]::IsNullOrWhiteSpace($name)) { throw 'Missing XML test identity.' }
        if ($test.GetAttribute('result') -cne 'Passed') { throw "Unapproved skip/failed test result: $name" }
        $assemblyNode = $test.ParentNode
        while ($null -ne $assemblyNode -and ($assemblyNode -isnot [Xml.XmlElement] -or $assemblyNode.GetAttribute('type') -cne 'Assembly')) {
            $assemblyNode = $assemblyNode.ParentNode
        }
        if ($null -eq $assemblyNode) { throw "Missing XML assembly identity: $name" }
        $assembly = [IO.Path]::GetFileName($assemblyNode.GetAttribute('name'))
        if ($assembly.EndsWith('.dll', [StringComparison]::OrdinalIgnoreCase) -or $assembly.EndsWith('.exe', [StringComparison]::OrdinalIgnoreCase)) {
            $assembly = $assembly.Substring(0, $assembly.Length - 4)
        }
        $key = $assembly + '|' + $name
        if (-not $actual.Add($key)) { throw "Duplicate XML test identity: $key" }
        $elapsed = Get-YLNUnitMilliseconds $test
        if ($null -ne $elapsed) {
            $durations.Add([pscustomobject]@{ assembly = $assembly; fullName = $name; durationMs = $elapsed })
        }
    }
    if ($actual.Count -eq 0) { throw 'Zero executed XML leaves.' }
    if (-not $expected.SetEquals($actual)) {
        $missing = @($expected | Where-Object { -not $actual.Contains($_) })
        $extra = @($actual | Where-Object { -not $expected.Contains($_) })
        throw "XML selection mismatch. Missing: $($missing -join ', '); extra: $($extra -join ', ')"
    }
    foreach ($counter in @('total', 'passed', 'failed', 'skipped', 'inconclusive')) {
        $number = 0
        if (-not [int]::TryParse($root.GetAttribute($counter), [Globalization.NumberStyles]::None,
            [Globalization.CultureInfo]::InvariantCulture, [ref]$number)) { throw "Invalid XML count: $counter" }
        $wanted = if ($counter -cin @('total', 'passed')) { $actual.Count } else { 0 }
        if ($number -ne $wanted) { throw "XML count mismatch: $counter=$number, expected $wanted" }
    }
    return [pscustomobject]@{
        status = 'Passed'; total = $actual.Count; passed = $actual.Count; failed = 0; skipped = 0; mode = $Mode
        durationMs = Get-YLNUnitMilliseconds $root
        timedCases = $durations.Count
        caseMs = if ($durations.Count) { [Math]::Round(($durations | Measure-Object durationMs -Sum).Sum, 4) }
        slowest = @($durations | Sort-Object durationMs -Descending -Top 10)
    }
}

function Assert-YLDebuggerWindowCapture {
    param([string] $Directory, [object] $Shot, [int] $Width, [int] $Height)
    if ($Shot.name -cnotmatch '^[a-z]+(-[a-z]+)*$' -or $Shot.width -ne $Width -or $Shot.height -ne $Height -or
        $Shot.frame -isnot [long] -or $Shot.frame -le 0) { throw 'Invalid Debugger capture metadata.' }
    $file = Get-YLTestPath (Join-Path $Directory ($Shot.name + '.png'))
    if (![IO.File]::Exists($file)) { throw "Missing Debugger capture: $($Shot.name)" }
    $bytes = [IO.File]::ReadAllBytes($file)
    if ($bytes.Length -lt 12 -or [Convert]::ToHexString($bytes, $bytes.Length - 12, 12) -cne '0000000049454E44AE426082') {
        throw 'Invalid Debugger PNG ending.'
    }
    $stream = [IO.MemoryStream]::new($bytes, $false)
    $image = $null
    try {
        $image = [Drawing.Image]::FromStream($stream, $false, $true)
        if ($image.RawFormat.Guid -ne [Drawing.Imaging.ImageFormat]::Png.Guid -or
            $image.Width -ne $Width -or $image.Height -ne $Height) { throw 'Invalid Debugger PNG dimensions.' }
        $first = $image.GetPixel(0, 0)
        for ($y = 0; $y -lt $Height; $y += 13) {
            for ($x = 0; $x -lt $Width; $x += 13) {
                if ($image.GetPixel($x, $y).ToArgb() -ne $first.ToArgb()) { return }
            }
        }
        throw 'The Debugger screenshot is blank.'
    } finally {
        if ($image) { $image.Dispose() }
        $stream.Dispose()
    }
}

function Assert-YLDebuggerWorkload {
    param([Collections.IDictionary] $Group, [int] $SampleFrames, [int] $InitialLeaseCount)
    $enabled = $Group.name -cin 'hidden','visible','log-hidden','log-visible','snapshot-view'
    $visible = $Group.name -cin 'visible','log-visible'
    $logs = $Group.name -clike 'log-*'
    $snapshot = $Group.name -clike 'snapshot-*'
    $messages = if ($logs) { 200 * $SampleFrames } else { 0 }
    $seed = if ($snapshot -or $logs) { 0 } else { 512 }
    $count = if ($enabled -and !$snapshot) { 512 } else { 0 }
    $dropped = if ($logs -and $enabled) { $messages - $count } else { 0 }
    $captures = if ($snapshot) { $SampleFrames } else { 0 }
    $leases = if ($snapshot) { $InitialLeaseCount + 512 } else { 0 }
    $requests = if ($Group.name -ceq 'snapshot-unclaimed') { 1 } else { 0 }
    if ($Group.enabled -isnot [bool] -or $Group.visible -isnot [bool] -or
        $Group.enabled -ne $enabled -or $Group.visible -ne $visible -or $Group.seedCount -ne $seed -or
        $Group.logCount -ne $messages -or $Group.retainedCount -ne $count -or $Group.evicted -ne $dropped -or
        $Group.textBytes -isnot [long] -or $Group.textBytes -lt 0 -or $Group.textBytes -gt 2097152 -or
        ($Group.textBytes -gt 0) -ne ($count -gt 0) -or $Group.snapshotCount -ne $captures -or
        $Group.leaseCount -ne $leases -or
        ($snapshot -and ($Group['requestCount'] -isnot [long] -or $Group.requestCount -ne $requests))) {
        throw "Debugger workload mismatch: $($Group.name)"
    }
}

function Assert-YLDebuggerResourceInputs {
    param([object[]] $Samples, [switch] $Rows)
    $steps = @('capture') + @('partial','empty','clear','previous','latest') * 5
    if ($Rows) { $steps = @('expand','fold') }
    $matchesPerStep = @{ capture = 514; partial = 128; empty = 0; clear = 514; previous = 1; latest = 514; expand = 514; fold = 514 }
    if ($Samples.Count -ne $steps.Count) { throw 'Missing Debugger resource input results.' }
    for ($i = 0; $i -lt $steps.Count; $i++) {
        $sample = $Samples[$i]
        $step = $steps[$i]
        if ($sample.step -cne $step -or $sample.matches -isnot [long] -or $sample.matches -ne $matchesPerStep[$step] -or
            $sample.frames -isnot [long] -or $sample.frames -lt 1 -or $sample.frames -gt 20 -or
            $sample.microseconds -isnot [long] -or $sample.microseconds -le 0 -or
            $sample.resultFrameBytes -isnot [long] -or $sample.resultFrameBytes -lt 0 -or
            $sample.nextFrameBytes -isnot [long] -or $sample.nextFrameBytes -lt 0) {
            throw "Invalid Debugger resource input: $step"
        }
    }
}

function Assert-YLDebuggerWindowEvidence {
    param([string] $Directory, [object] $Player, [string[]] $Log)
    $directoryPath = Get-YLTestPath $Directory
    $window = Read-YLPackageEvidenceJson (Join-Path $directoryPath 'window.json')
    $benchmark = Read-YLPackageEvidenceJson (Join-Path $directoryPath 'benchmark.json')
    foreach ($item in @($window, $benchmark)) {
        if ($item.pid -isnot [long] -or $item.pid -ne $Player.pid -or $item.resultId -cne $Player.resultId) {
            throw 'Debugger Player identity mismatch.'
        }
    }
    if ($window.blockers.Count -ne 2 -or $window.blockers[0] -eq $window.blockers[1] -or
        @($window.blockers | Where-Object { $_ -isnot [long] -or $_ -le 0 }).Count -ne 0) {
        throw 'Invalid Debugger blocker evidence.'
    }
    $checks = @('FOLLOW','SHARE','REBIND','LOG','RESOURCE','SYSTEM','RECOVERY','SIZES','FRAME','MEASURED')
    if (($window.checks -join ',') -cne ($checks -join ',')) { throw 'Incomplete Debugger window actions.' }
    $last = -1
    foreach ($name in $checks + 'WINDOW') {
        $marker = "UI34 DEBUGGER_${name}_PASS"
        $index = [Array]::IndexOf($Log, $marker)
        if ($index -le $last -or [Array]::LastIndexOf($Log, $marker) -ne $index) { throw "Invalid Debugger marker: $name" }
        $last = $index
    }
    if ($last -ge [Array]::IndexOf($Log, 'UI34 PLAYER_READY_FOR_QUIT')) { throw 'Late Debugger window evidence.' }
    $required = @{
        '1280x720' = @('no-logger','log-list','log-options','log-selected','log-return','text-selection','log-wheel','paused','resumed','no-matches','search','share-menu','share-original','confirm',
            'export-error','log-dragged','eviction','resources-middle','resources-middle-return')
        '1920x1080' = @('resources-off','resources-pending','resources-ready','resources-busy','resources-row','resources-stats','resources-closed','system','system-expanded','log-detail','ui-panels')
        '800x600' = @('empty','long-text','compact-list','log-stack','restore')
        '480x480' = @('small-square','resources-compact','resources-middle-compact')
        '464x444' = @('ui-compact')
        '1080x2400' = @('phone-portrait')
        '2400x1080' = @('phone-landscape')
    }
    $count = 0
    foreach ($size in $required.Keys) {
        $width, $height = $size -split 'x'
        foreach ($name in $required[$size]) {
            $shot = @($window.shots | Where-Object name -CEQ $name)
            if ($shot.Count -ne 1) { throw "Missing or repeated Debugger capture: $name" }
            Assert-YLDebuggerWindowCapture $directoryPath $shot[0] $width $height
            $count++
        }
    }
    if ($window.shots.Count -ne $count) { throw 'Unexpected Debugger captures.' }
    Assert-YLDebuggerResourceInputs $window['resourceInputs']
    Assert-YLDebuggerResourceInputs $window['rowInputs'] -Rows
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    foreach ($name in @('summary','filtered')) {
        $file = Get-YLTestPath (Join-Path $directoryPath "$name.txt")
        $body = $utf8.GetString([IO.File]::ReadAllBytes($file))
        if (!$body.StartsWith('YLFramework 诊断摘要') -or $body.Contains('new-private') -or
            ($name -eq 'filtered' -and (!$body.Contains('level-42') -or !$body.Contains('level private-late'))) -or
            ($name -eq 'summary' -and $body -match 'private|level-42|ownership/')) {
            throw "Invalid Debugger export: $name"
        }
    }
    $groups = 'disabled','hidden','visible','log-control','log-hidden','log-visible','snapshot-control','snapshot-view'
    if ($benchmark.schemaVersion -ne 1 -or $benchmark.unityVersion -cne $Player.unityVersion -or
        $benchmark.width -ne 1280 -or $benchmark.height -ne 720 -or $benchmark.textBudgetBytes -ne 2097152 -or
        $benchmark.initialLeaseCount -ne 1 -or $benchmark.initialLeaseCount -ne $benchmark.finalLeaseCount -or
        ($benchmark.scenarios.name -join ',') -cne ($groups -join ',')) { throw 'Invalid Debugger benchmark profile.' }
    if ($benchmark['unclaimedSnapshot'].name -cne 'snapshot-unclaimed') { throw 'Missing unclaimed request benchmark.' }
    Assert-YLDebuggerBenchmarkSamples $benchmark
    return $window
}

function Assert-YLDebuggerBenchmarkSamples {
    param([Collections.IDictionary] $Benchmark)
    # 与 DebuggerBenchmark 的固定对照一致，不能混用不同预热期或采样长度。
    if ($benchmark.sampleFrames -isnot [long] -or $benchmark.sampleFrames -ne 50 -or
        $benchmark.warmupFrames -isnot [long] -or $benchmark.warmupFrames -ne 12) {
        throw 'Invalid Debugger benchmark profile.'
    }
    foreach ($group in $benchmark.scenarios + $benchmark.unclaimedSnapshot) {
        Assert-YLDebuggerWorkload $group $benchmark.sampleFrames $benchmark.initialLeaseCount
        $series = @('frameNanoseconds','gcAllocatedBytes')
        if ($group.name -cmatch '^(log|snapshot)-') { $series += 'workNanoseconds' }
        foreach ($field in $series) {
            $sample = $group[$field]
            $ordered = @($sample.frames | Sort-Object)
            $minimum = if ($field -ceq 'gcAllocatedBytes') { 0 } else { 1 }
            if ($ordered.Count -ne $benchmark.sampleFrames -or
                @($ordered | Where-Object { $_ -isnot [long] -or $_ -lt $minimum }).Count -or
                $sample.p50 -ne $ordered[[math]::Ceiling(0.5 * $ordered.Count) - 1] -or
                $sample.p95 -ne $ordered[[math]::Ceiling(0.95 * $ordered.Count) - 1]) {
                throw "Invalid Debugger benchmark series: $($group.name)/$field"
            }
        }
    }
}

function Assert-YLUIPlayerEvidence {
    param([Collections.IDictionary] $Process, [Collections.IDictionary] $Report, [string[]] $Log,
        [string] $ResultId, [string] $UnityVersion)
    if ($ResultId -cnotmatch '^[0-9a-f]{32}$' -or [string]::IsNullOrWhiteSpace($UnityVersion)) { throw 'Invalid UI Player identity.' }
    foreach ($item in @($Process, $Report)) {
        if ($item.schemaVersion -isnot [long] -or $item.schemaVersion -ne 1 -or
            $item.pid -isnot [long] -or $item.pid -le 0 -or $item.pid -ne $Process.pid -or
            $item.resultId -isnot [string] -or $item.resultId -cne $ResultId -or
            $item.unityVersion -isnot [string] -or $item.unityVersion -cne $UnityVersion -or
            $item.backend -isnot [string] -or $item.backend -cne 'IL2CPP') {
            throw 'UI Player build and process identity mismatch.'
        }
    }
    if ($Process.exitCode -isnot [long] -or $Process.exitCode -ne 0 -or $Process.stripping -isnot [string] -or
        $Process.stripping -cne 'Medium' -or $Process.target -isnot [string] -or $Process.target -cne 'StandaloneWindows64') {
        throw 'UI Player build or process exit did not match the required profile.'
    }
    if ($Report.platform -isnot [string] -or $Report.platform -cne 'WindowsPlayer' -or $Report.development -isnot [bool] -or
        -not $Report.development -or $Report.batchMode -isnot [bool] -or $Report.batchMode -or
        $Report.graphicsDevice -isnot [string] -or [string]::IsNullOrWhiteSpace($Report.graphicsDevice) -or
        $Report.graphicsDevice -ieq 'Null' -or $Report.status -isnot [string] -or $Report.status -cne 'PLAYER_PASS') {
        throw 'UI Player did not report a successful graphical Development Player.'
    }
    if ($Log -cmatch '^(UI34 FAILED|Unhandled Exception|[\w.]*Exception:|Assertion failed)') {
        throw 'UI Player reported a failure.'
    }
    $required = @('LIST pass round=1', 'AUTHORED_CONTROLS_PASS', 'ROOT_HUD_MODAL_PASS', 'NESTED_PANEL_OWNERSHIP_PASS', 'OPEN_CLOSE_ORDER_PASS',
        'INPUT_TEXT_FIELD_PASS InputField', 'INPUT_DROPDOWN_PASS InputSystemUIInputModule Dropdown',
        'INPUT_HANDOFF_PASS', 'INPUT_HANDOFF_FOCUS_PASS', 'INPUT_ROUTING_PASS', 'INPUT_TEXT_PASS',
        'BUTTON_REPARENT_PASS', 'INPUT_REBOUND_PASS', 'INPUT_REENTRANT_GATE_PASS',
        'INPUT_DROPDOWN_PASS StandaloneInputModule Dropdown',
        'INPUT_LEGACY_PASS StandaloneInputModule', 'INPUT_LEGACY_PASS TouchInputModule', 'DEBUGGER_WINDOW_PASS')
    if ($UnityVersion.StartsWith('6000.', [StringComparison]::Ordinal)) {
        $required += 'INPUT_TEXT_FIELD_PASS TMP_InputField', 'INPUT_DROPDOWN_PASS InputSystemUIInputModule TMP_Dropdown', 'TMP_HANDOFF_END_EDIT_PASS',
            'INPUT_DROPDOWN_PASS StandaloneInputModule TMP_Dropdown'
    }
    $ready = [Array]::IndexOf($Log, 'UI34 PLAYER_READY_FOR_QUIT')
    $passed = [Array]::IndexOf($Log, 'UI34 PLAYER_PASS')
    $quit = [Array]::IndexOf($Log, 'UI34 QUIT_PENDING_PASS')
    if ($ready -lt 0 -or $passed -le $ready -or $quit -le $passed) {
        throw 'UI Player quit evidence is missing or out of order.'
    }
    foreach ($marker in $required) {
        $index = [Array]::IndexOf($Log, "UI34 $marker")
        if ($index -lt 0 -or $index -ge $ready) { throw "Missing UI Player marker: $marker" }
    }
}

function Read-YLPlayerSmoke {
    param([string] $Path, [string] $ResultId, [string] $HostId, [string] $UnityVersion, [object] $ProcessResult,
        [ValidateSet('Mono', 'IL2CPP')][string] $Backend = 'Mono', [object] $HybridCLR,
        [Parameter(Mandatory)][string] $InputHash, [Parameter(Mandatory)][string] $ContentHash,
        [Parameter(Mandatory)][string] $AddressablesVersion)
    Assert-YLTestProcessSucceeded $ProcessResult
    $report = [IO.File]::ReadAllText((Get-YLTestPath $Path)) | ConvertFrom-Json -AsHashtable -DateKind String
    foreach ($name in @('purpose', 'status', 'resultId', 'hostId', 'unityVersion', 'backend', 'platform', 'inputHash', 'contentHash', 'addressablesVersion', 'resourceState')) {
        if ($report[$name] -isnot [string]) { throw 'Player smoke string identity fields must not use coercible JSON types.' }
    }
    $stages = @('Started', 'ResourceLoaded', 'EventLifecycle', 'BusyOwnerProtected', 'ResourceReleased', 'Shutdown')
    if ($null -ne $HybridCLR) { $stages = @('Started', 'HybridCLRMetadata', 'HybridCLRModule', 'HybridCLRReflection', 'HybridCLRShutdown') }
    foreach ($name in @('leaseCount', 'scopeCount', 'requestCount', 'pendingWorkCount', 'drainingHandleCount')) {
        if ($report[$name] -isnot [long] -or $report[$name] -ne 0) { throw "Player schema2 ownership ledger is missing or nonzero: $name" }
    }
    if ($report['schemaVersion'] -isnot [long] -or $report['schemaVersion'] -ne 2 -or $report['purpose'] -cne 'YLTesting.PlayerSmoke' -or
        $report['status'] -cne 'Passed' -or $report['resultId'] -cne $ResultId -or $report['hostId'] -cne $HostId -or
        $report['backend'] -cne $Backend -or
        $report['unityVersion'] -cne $UnityVersion -or $report['pid'] -isnot [long] -or $report['pid'] -ne $ProcessResult.pid -or
        $report['isEditor'] -isnot [bool] -or $report['isEditor'] -or $report['platform'] -cne 'WindowsPlayer' -or
        $report['frames'] -isnot [long] -or $report['frames'] -lt 1 -or
        $report['resourceState'] -cne 'Closed' -or
        $report['ledgerMeasured'] -isnot [bool] -or -not $report['ledgerMeasured'] -or
        $report['cleanupErrors'] -isnot [array] -or $report['cleanupErrors'].Count -ne 0 -or
        $report['inputHash'] -cne $InputHash -or $report['contentHash'] -cne $ContentHash -or $report['addressablesVersion'] -cne $AddressablesVersion -or
        $InputHash -cnotmatch '^[0-9a-f]{64}$' -or $ContentHash -cnotmatch '^[0-9a-f]{64}$' -or
        $report['error'] -isnot [string] -or $report['error'].Length -ne 0 -or
        $report['stages'] -isnot [array] -or $report['stages'].Count -ne $stages.Count) {
        throw 'Player smoke identity, runtime state or behavior evidence is invalid.'
    }
    for ($i = 0; $i -lt $stages.Count; $i++) {
        if ($report['stages'][$i] -isnot [string] -or $report['stages'][$i] -cne $stages[$i]) { throw 'Player smoke behavior stages are incomplete or out of order.' }
    }
    if ($null -ne $HybridCLR) {
        if ($report['startupCatalogUpdated'] -isnot [bool] -or $report['startupCatalogUpdated'] -ne ($HybridCLR.sampleVersion -ceq 'v2')) {
            throw 'HybridCLR startup catalog evidence must show an explicit update in the patch process only.'
        }
        $detail = $report['hybridClr']
        if ($detail -isnot [Collections.IDictionary]) { throw 'HybridCLR native evidence must be an object.' }
        foreach ($name in @('mode', 'codePackageId', 'nativeVariant', 'message', 'asyncResult', 'prefabMarker', 'sampleVersion', 'manifestAddress', 'manifestSha256')) {
            if ($detail[$name] -isnot [string]) { throw 'HybridCLR string evidence must not use coercible JSON types.' }
        }
        if ($Backend -cne 'IL2CPP' -or $detail -isnot [Collections.IDictionary] -or $detail['mode'] -cne 'Native' -or
            $detail['isSimulation'] -isnot [bool] -or $detail['isSimulation'] -or
            $detail['codePackageId'] -cne $HybridCLR.codePackageId -or $detail['codePackageId'] -cnotmatch '^[0-9a-f]{64}$' -or
            $detail['nativeVariant'] -cne $HybridCLR.nativeVariant -or
            $detail['reflectionCount'] -isnot [long] -or $detail['reflectionCount'] -ne 3 -or
            $HybridCLR.sampleVersion -cnotin @('v1', 'v2') -or $detail['sampleVersion'] -cne $HybridCLR.sampleVersion -or
            $detail['message'] -cne "$($HybridCLR.sampleVersion): YL Resource configuration; dependency-count=2" -or
            $detail['asyncResult'] -cne "$($HybridCLR.sampleVersion)-async" -or $detail['prefabMarker'] -cne "$($HybridCLR.sampleVersion)-prefab" -or
            $detail['manifestSchemaVersion'] -isnot [long] -or $detail['manifestSchemaVersion'] -ne 2 -or
            $detail['manifestAddress'] -cne $HybridCLR.manifestAddress -or $detail['manifestSha256'] -cne $HybridCLR.manifestSha256 -or
            $detail['repeatedLoadReused'] -isnot [bool] -or -not $detail['repeatedLoadReused'] -or
            $detail['wrongBaseRejected'] -isnot [bool] -or -not $detail['wrongBaseRejected'] -or
            $report['graphicsDevice'] -isnot [string] -or $report['graphicsDevice'] -cin @('', 'Null')) {
            throw 'HybridCLR native identity, sample/reflection or lifecycle evidence is invalid.'
        }
        foreach ($name in @('metadataAssemblies', 'assemblies')) {
            $expected = [string[]]$HybridCLR.$name
            $actual = $detail[$name]
            if ($expected.Count -eq 0 -or $actual -isnot [array] -or $actual.Count -ne $expected.Count -or
                @($actual | Where-Object { $_ -isnot [string] -or $_.Length -eq 0 }).Count -ne 0 -or
                @($actual | Sort-Object -Unique).Count -ne $actual.Count -or
                -not [Collections.Generic.HashSet[string]]::new($expected, [StringComparer]::Ordinal).SetEquals([string[]]$actual)) {
                throw "HybridCLR exact $name evidence is incomplete, duplicate or foreign."
            }
        }
        if ($detail['payloads'] -isnot [array] -or $detail['payloads'].Count -ne $HybridCLR.payloads.Count -or
            $HybridCLR.payloads.Count -ne ($HybridCLR.metadataAssemblies.Count + $HybridCLR.assemblies.Count)) { throw 'Native assembly payload observations are incomplete.' }
        foreach ($expected in $HybridCLR.payloads) {
            $observed = @($detail['payloads'] | Where-Object { $_.role -ceq $expected.role -and $_.name -ceq $expected.name })
            if ($observed.Count -ne 1) { throw 'Native assembly payload observations are duplicated or foreign.' }
            foreach ($field in @('address', 'sha256', 'mvid', 'fullName', 'length')) {
                if ($observed[0][$field] -cne $expected.$field) { throw "Actual native payload differs from the published assembly bytes: $field" }
            }
            if ($observed[0]['sha256'] -cnotmatch '^[0-9a-f]{64}$' -or $observed[0]['length'] -isnot [long] -or $observed[0]['length'] -le 0) {
                throw 'Actual native assembly byte-SHA evidence is absent.'
            }
        }
    }
    return [pscustomobject]$report
}

function Get-YLTestRotation {
    param(
        [object] $Workspace,
        [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$')][string] $Key
    )
    Assert-YLTestWorkspace $Workspace
    $group = Get-YLTestPath (Join-Path (Join-Path $Workspace.root 'Results') $Key)
    if (-not [IO.Directory]::Exists($group)) { return }
    $null = New-YLTestContainer -Workspace $Workspace -Path $group -Kind ResultGroup -Key $Key -ExistingOnly
    $plan = [Collections.Generic.List[object]]::new()
    $eligible = [Collections.Generic.List[object]]::new()
    foreach ($path in [IO.Directory]::EnumerateDirectories($group)) {
        try {
            $owner = Get-YLTestDirectory -Workspace $Workspace -Path $path
            if ($owner.kind -cne 'Result' -or $owner.key -cne $Key) { throw 'Not a result of this rotation group.' }
            $summaryPath = Get-YLTestPath (Join-Path $path 'summary.json')
            if (-not [IO.File]::Exists($summaryPath)) { throw 'Incomplete result: no terminal summary.' }
            $summary = [IO.File]::ReadAllText($summaryPath) | ConvertFrom-Json -AsHashtable -DateKind String
            foreach ($field in @('ownerId', 'status', 'action', 'endUtc')) {
                if ($summary[$field] -isnot [string]) { throw 'Summary identity/status fields must be strings.' }
            }
            $end = [DateTimeOffset]::MinValue
            if ($summary['schemaVersion'] -isnot [long] -or $summary['schemaVersion'] -ne 1 -or $summary['ownerId'] -cne $owner.id -or
                -not [DateTimeOffset]::TryParseExact($summary['endUtc'], 'o', [Globalization.CultureInfo]::InvariantCulture,
                    [Globalization.DateTimeStyles]::None, [ref]$end)) { throw 'Summary identity or terminal timestamp is invalid.' }
            $ordinary = $summary['status'] -ceq 'Passed' -and ($summary['action'] -ceq 'Run' -or
                ($Key.StartsWith('Probe-', [StringComparison]::Ordinal) -and $summary['action'] -ceq 'Probe'))
            $completed = $summary['status'] -ceq 'Completed' -and $summary['action'] -cin @('Discover', 'Compile', 'Check')
            if (-not $ordinary -and -not $completed -and $summary['status'] -cnotin @('Failed', 'PrerequisiteNotMet', 'Accepted')) {
                throw 'Unknown/inconsistent summary outcome is not automatically rotated.'
            }
            $null = Remove-YLTestDirectory -Workspace $Workspace -Path $path
            $eligible.Add([pscustomobject]@{ path = $path; end = $end; ordinary = ($ordinary -or $completed) })
        } catch { $plan.Add([pscustomobject]@{ path = $path; canRemove = $false; reason = 'Excluded: ' + $_.Exception.Message }) }
    }
    $successes = 0
    $failures = 0
    foreach ($item in @($eligible | Sort-Object -Property @{ Expression = { $_.end }; Descending = $true }, 'path')) {
        if ($item.ordinary) { $successes++; $obsolete = $successes -gt 1 }
        else { $failures++; $obsolete = $failures -gt 3 }
        $reason = if ($obsolete) { 'Beyond ordinary-success=1 / nonordinary=3 retention.' } else { 'Within retention window.' }
        $plan.Add([pscustomobject]@{ path = $item.path; canRemove = $obsolete; reason = $reason })
    }
    return $plan.ToArray()
}

function Invoke-YLTestRotation {
    param([object] $Workspace, [string] $Key)
    foreach ($candidate in @(Get-YLTestRotation -Workspace $Workspace -Key $Key)) {
        if ($candidate.canRemove) {
            Remove-YLTestDirectory -Workspace $Workspace -Path $candidate.path -Apply
        }
    }
}
