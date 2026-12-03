#requires -Version 7.6
#requires -PSEdition Core
[CmdletBinding()]
param()

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$tracked = @(& git -C $repository -c core.quotepath=false ls-files --cached --full-name)
if ($LASTEXITCODE -ne 0) { throw 'Cannot read the Git index.' }
$ignored = @(& git -C $repository -c core.quotepath=false ls-files --cached --ignored --exclude-standard)
if ($LASTEXITCODE -ne 0) { throw 'Cannot check tracked paths against Git ignore rules.' }

$sdkProjects = @(
    'Tools/YLFramework.Analyzers/Analyzer/YLFramework.Analyzers.csproj'
    'Tools/YLFramework.Analyzers/Tests/YLFramework.Analyzers.Tests.csproj'
)
$localOnly = @(
    '^(Library|Temp|Obj|Logs|UserSettings|Build|Builds|AssetBundles|MemoryCaptures|Recordings|UIElementsSchema|\.vs|\.idea)/'
    '^\.kilo/'
    '^LocalDocs(?:/|$)'
    '^LocalArchives(?:/|$)'
    '^(AGENTS\.md|kilocodeignore)$'
    '^Assets/YLFramework/AGENTS\.md(?:\.meta)?$'
    '^Assets/YLFramework(?:/|\.meta$)'
    '^PackageSources/[^/]+/(?:Assets|Packages|ProjectSettings|Tests|Tools|Library|Temp|\.kilo|\.kilocode)(?:/|$)'
    '^PackageSources/(?:.*/)?AGENTS\.md(?:\.meta)?$'
    '^(\.mcp\.json|opencode\.json|\.vscode/mcp\.json)$'
    '^Assets/Plugins/Editor Enhancers Bundle(?:/|\.meta$)'
    '^Assets/Plugins/NuGet(?:/|\.meta$)'
    '^Assets/Tests/YLFramework/Integrations/HybridCLR/PlayMode/Resources/YLHybridCLRTests/(?!\.gitkeep$)'
)
$forbidden = @(
    foreach ($path in $tracked) {
        if ($path -match '\.(sln|slnx|csproj|unityproj|booproj|suo|user|userprefs|pidb|opendb)$' -and $path -cnotin $sdkProjects) {
            $path
            continue
        }
        foreach ($pattern in $localOnly) {
            if ($path -match $pattern) {
                $path
                break
            }
        }
    }
)
$problems = @()
# 本机可额外安装 MCP。检查将随仓库发布的索引版本，只报告文件名。
$hostInputs = @(
    'Packages/manifest.json', 'Packages/packages-lock.json',
    'ProjectSettings/PackageManagerSettings.asset', 'ProjectSettings/ProjectSettings.asset'
)
$localTools = @(& git -C $repository grep --cached -ilE 'com[.]ivanmurzak|UNITY_MCP_' -- @hostInputs)
if ($LASTEXITCODE -notin @(0, 1)) { throw 'Cannot inspect staged development host settings.' }
foreach ($path in $localTools) {
    $problems += "Local MCP configuration in shared host input: $path"
}
# 用尚未入库的代表路径验证共享规则；本机私有排除项不能代替仓库规则。
$localPaths = @(
    '.ai-game-dev/snippets/local.cs'
    'Assets/AddressableAssetsData/ProfileDataSourceSettings.asset'
    'Assets/AddressableAssetsData/ProfileDataSourceSettings.asset.meta'
    'ProjectSettings/VisualScriptingSettings.asset'
    'ProjectSettings/Packages/com.unity.probuilder/Settings.json'
    'Assets/ResourceWorkbenchAcceptance/Settings/AcceptanceSettings.asset'
    'Assets/ResourceWorkbenchAcceptance.meta'
    'ServerData/StandaloneWindows64/catalog.bin'
    'Assets/AddressableAssetsData/Windows/addressables_content_state.bin'
    'Assets/AddressableAssetsData/Windows/addressables_content_state.bin.meta'
    'Assets/AddressableAssetsData/Android/addressables_content_state.bin'
    'LocalArchives/ResourceLegacy/snapshot.txt'
    'LocalArchives/workbench/review.md'
    'LocalDocs/plans/active/plan.md'
    'PackageSources/com.kano.ylframework/Editor/Systems/Resource/AGENTS.md'
    'PackageSources/com.kano.ylframework/Editor/Systems/Resource/AGENTS.md.meta'
)
$sharedPaths = @(
    'ProjectSettings/PackageManagerSettings.asset'
    'ProjectSettings/Packages/example/Settings.json'
    'Packages/manifest.json'
    'Packages/packages-lock.json'
    'ProjectSettings/ProjectSettings.asset'
    'Assets/AddressableAssetsData/AddressableAssetSettings.asset'
    'Assets/AddressableAssetsData/AssetGroups'
    'Assets/AddressableAssetsData/AssetGroups.meta'
    'Assets/AddressableAssetsData/AssetGroups/Example.asset.meta'
    'Assets/AddressableAssetsData/Windows/Example.asset'
    'Assets/Tests/YLFramework/Fixtures/ResourceCurrent/addressables_content_state.bin'
    'Assets/Tests/YLFramework/Fixtures/ResourceWorkbenchAcceptance/Settings.asset'
    'PackageSources/com.kano.ylframework/package.json'
    'Assets/Tests/YLFramework/Integrations/ResourceEncryption/Editor/ResourceWorkbenchEncryptionTests.cs'
    'PackageSources/com.kano.ylframework/Samples~/ResourceStartup/Runtime/YLFramework.ResourceStartup.Sample.asmdef'
    'PackageSources/com.kano.ylframework.resource-encryption/Editor/EncryptedBundleGroupSchema.cs'
    'PackageSources/com.kano.ylframework.resource-encryption/Editor/EncryptedBundleGroupSchema.cs.meta'
) + $sdkProjects
$probePaths = $localPaths + $sharedPaths
$matchesByPath = @(& git -C $repository -c core.quotepath=false check-ignore --no-index --verbose --non-matching -- @probePaths)
if ($LASTEXITCODE -notin @(0, 1) -or $matchesByPath.Count -ne $probePaths.Count) {
    throw 'Cannot verify the repository ignore rules for all probe paths.'
}
foreach ($match in $matchesByPath) {
    $rule, $path = $match -csplit "`t", 2
    if ($path -cin $localPaths) {
        if ($rule -cnotmatch '^\.gitignore:\d+:(?!!).+') {
            $problems += "Expected a shared .gitignore exclusion for $path (matched: $rule)."
        }
    } elseif ($path -cin $sharedPaths) {
        if ($rule -cne '::' -and $rule -cnotmatch ':\d+:!') {
            $problems += "Expected a visible project input: $path (matched: $rule)."
        }
    } else {
        throw "Unexpected git check-ignore result: $match"
    }
}
if ($forbidden.Count -ne 0) {
    $problems += "Local or generated paths are tracked:`n$($forbidden -join "`n")"
}
if ($ignored.Count -ne 0) {
    $problems += "Tracked paths match ignore rules:`n$($ignored -join "`n")"
}
if ($problems.Count -ne 0) {
    [Console]::Error.WriteLine($problems -join [Environment]::NewLine)
    exit 1
}
"PASS: Git hygiene ($($tracked.Count) indexed paths, $($localPaths.Count) local exclusions and $($sharedPaths.Count) visible project inputs)."
