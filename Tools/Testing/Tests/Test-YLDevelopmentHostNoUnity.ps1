#requires -Version 7.6
#requires -PSEdition Core
[CmdletBinding()]
param([Parameter(Mandatory)][string] $TemporaryRoot)
Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../Common/Results.ps1')
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$controller = Join-Path $PSScriptRoot 'Test-YLDevelopmentHost.ps1'
if (-not [IO.File]::Exists($controller)) { throw 'The explicit owned development-host controller is missing.' }
. $controller -WorkspaceRoot $TemporaryRoot -Unity 'NotExecuted'
$configuration = [IO.File]::ReadAllText((Join-Path $repository 'Tools/Testing/TestSuites.json')) | ConvertFrom-Json -DateKind String
$editor = @($configuration.editors | Where-Object productVersion -CEQ '6000.3.27f1_672d562a42a7')[0]
$definition = Get-YLDevelopmentHostDefinition -Repository $repository -Editor $editor
$checks = 0
foreach ($path in @($controller, $PSCommandPath, (Join-Path $PSScriptRoot 'Test-YLDevelopmentHostEntryNoUnity.ps1'))) {
    $tokens = $null; $errors = $null
    $null = [Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
    if ($errors.Count -ne 0) { throw "Invalid PowerShell syntax: $path" }; $checks++
}
if ($definition.sourceProfile -cne 'YLFrameworkDev-6000.3.27f1_672d562a42a7' -or $definition.jsonVersion -cne '3.2.2') { throw 'The source-specific Editor/JSON profile is not exact.' }; $checks++
if (-not (Get-Command $controller).Parameters.ContainsKey('DOTweenArchive')) { throw 'The author host must accept an explicit approved DOTween archive without clearing source defines or copying user plugins.' }; $checks++
$unsupported = @($configuration.editors | Where-Object productVersion -CEQ '2022.3.62f3_96770f904ca7')[0]
$rejected = $false
try { $null = Get-YLDevelopmentHostDefinition -Repository $repository -Editor $unsupported } catch { $rejected = $_.Exception.Message.StartsWith('PrerequisiteNotMet:', [StringComparison]::Ordinal) }
if (-not $rejected) { throw 'A Unity 2022 consumer profile must not impersonate the real Unity 6 author scene.' }; $checks++
$inputs = @(Get-YLDevelopmentHostInputs -Repository $repository)
foreach ($required in @('Assets/Scenes/YLFrameworkDev.unity', 'Assets/Scenes/YLFrameworkDev.unity.meta',
    'Assets/Tests/YLFramework/EditMode/Editor/Distribution/FrameworkStructureTests.cs',
    'Assets/Tests/YLFramework/EditMode/Editor/Distribution/DevelopmentHostBoundaryTests.cs',
    'Assets/Tests/YLFramework/Infrastructure/Editor/YLTestEntry.cs',
    'ProjectSettings/ProjectSettings.asset', 'ProjectSettings/EditorBuildSettings.asset',
    'ProjectSettings/GraphicsSettings.asset', 'ProjectSettings/QualitySettings.asset',
    'Assets/Settings/UniversalRP.asset', 'Assets/Settings/Renderer2D.asset',
    'Assets/Settings/UniversalRenderPipelineGlobalSettings.asset', 'Packages/manifest.json', 'Packages/packages-lock.json')) {
    if ($required -cnotin $inputs) { throw "A real author input is missing: $required" }; $checks++
}
if (@($inputs | Where-Object { $_ -match '^(?:Assets/(?:Plugins|Resources|YLFrameworkData|Editor)|Library|UserSettings)/|(?:Mcp|ReflectorNet|\.kilo)' }).Count -ne 0) { throw 'Commercial/MCP/user data must not be staged or read as source payload.' }; $checks++
if (@($inputs | Where-Object { $_ -like '*NamespaceMigration/ProductMoves.json*' }).Count -ne 0) { throw 'The current author host must not stage a retired movement ledger.' }; $checks++
# 从真实包路径与元数据验证可选脚本的归属，英文断言提示不属于契约。
$main = @(Get-YLUpmPackages -Repository $repository -Ids @('com.kano.ylframework'))
$optional = 'PackageSources/com.kano.ylframework.overlap/Runtime/Detection/OverlapDetector2D.cs'
if ($main.Count -ne 1 -or $main[0].id -cne 'com.kano.ylframework' -or $optional -cin $inputs -or
    ($optional + '.meta') -cin $inputs -or [IO.Path]::Exists((Join-Path $main[0].root 'Runtime/Detection/OverlapDetector2D.cs'))) {
    throw 'The optional Overlap script must belong to its own package and stay out of the main-only closure.'
}
$guid = '78540f8a7d3054b47a96a10cbefaae8b'
$owners = @(foreach ($package in Get-YLUpmPackages -Repository $repository -Ids @('com.kano.ylframework.overlap')) {
    foreach ($path in Get-YLTestTreeFiles $package.root) {
        if ($path.EndsWith('.cs.meta', [StringComparison]::Ordinal) -and [IO.File]::ReadAllText($path) -cmatch "(?m)^guid: $guid\r?$") {
            [IO.Path]::GetRelativePath($repository, $path).Replace('\', '/')
        }
    }
})
if ($owners.Count -ne 1 -or $owners[0] -cne ($optional + '.meta')) { throw 'Unexpected Overlap script GUID ownership.' }
$checks++

$boundary = Join-Path $repository 'Assets/Tests/YLFramework/EditMode/Editor/Distribution/DevelopmentHostBoundaryTests.cs'
$syntax = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($boundary)).GetRoot()
$approved = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($field in [Linq.Enumerable]::OfType[Microsoft.CodeAnalysis.CSharp.Syntax.FieldDeclarationSyntax]($syntax.DescendantNodes())) {
    foreach ($variable in $field.Declaration.Variables) {
        if ($variable.Initializer -and $variable.Initializer.Value -is [Microsoft.CodeAnalysis.CSharp.Syntax.InitializerExpressionSyntax]) {
            foreach ($item in $variable.Initializer.Value.Expressions) {
                if ($item -is [Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax]) { $null = $approved.Add($item.Token.ValueText) }
            }
        }
    }
}
foreach ($relative in @('Packages/manifest.json', 'Packages/packages-lock.json')) {
    $manifest = [IO.File]::ReadAllText((Join-Path $repository $relative)) | ConvertFrom-Json -AsHashtable -DateKind String
    foreach ($name in $manifest['dependencies'].Keys) { if (-not $approved.Contains($name)) { throw "An actual source dependency is not explicitly approved: $name" } }
    $checks++
}
foreach ($id in @('com.kano.ylframework', 'com.kano.ylframework.data-assets', 'com.kano.ylframework.localization', 'com.kano.ylframework.save', 'com.kano.ylframework.state-machine', 'com.kano.ylframework.movement2d', 'com.kano.ylframework.overlap', 'com.kano.ylframework.gameplay', 'com.kano.ylframework.reddot', 'com.kano.ylframework.excel', 'com.kano.ylframework.hybridclr', 'com.kano.ylframework.resource-encryption')) {
    if (-not $approved.Contains($id)) { throw "An owned package is not explicitly approved: $id" }; $checks++
}
$boundary = Get-YLDevelopmentHostBoundary -Repository $repository
if ($boundary.packageDirectories.Count -or $boundary.forbiddenLocations.Values -contains $true) {
    throw 'Embedded package overrides or retired host paths remain in the source project.'
}
$checks++
"DevelopmentHost NoUnity source guards: $checks passed. NOT Unity compilation, GUID, Prefab or UTF execution."
