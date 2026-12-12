#requires -Version 7.6
#requires -PSEdition Core
[CmdletBinding()]
param()

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

# 只检查声明能否到达入口。参数展开、编译条件和最终叶用例数仍由 NUnit / UTF 发现。
function Get-YLTestDeclarations([string] $Source) {
    $symbols = [regex]::Matches($Source, '(?m)^\s*#(?:if|elif)\s+([^\r\n]+)') |
        ForEach-Object { foreach ($symbol in [regex]::Matches($_.Groups[1].Value, '\b[A-Z_][A-Z_0-9]*\b')) { $symbol.Value } }
    $options = @([Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default)
    if ($symbols) {
        $options += $options[0].WithPreprocessorSymbols([string[]]$symbols)
        if ('UNITY_EDITOR' -cin $symbols -and $symbols -cmatch 'UNITY_6000_') {
            $options += $options[0].WithPreprocessorSymbols([string[]]@($symbols -cnotmatch '^UNITY_6000_'))
        }
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($option in $options) {
        $root = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($Source, $option).GetRoot()
        foreach ($method in [Linq.Enumerable]::OfType[Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax]($root.DescendantNodes())) {
            if ($method.AttributeLists.Count -eq 0 -or $seen.Contains([string]$method.SpanStart)) { continue }
            $categories = [Collections.Generic.List[string]]::new()
            $isTest = $false
            $isExplicit = $false
            $partial = ''
            foreach ($modifier in $method.Parent.Modifiers) {
                if ($modifier.ValueText -ceq 'partial') {
                    $partial = $method.Parent.Identifier.ValueText
                    foreach ($outer in $method.Parent.Ancestors()) {
                        if ($outer -is [Microsoft.CodeAnalysis.CSharp.Syntax.BaseNamespaceDeclarationSyntax]) { $partial = $outer.Name.ToString() + '.' + $partial }
                        if ($outer -is [Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax]) { $partial = $outer.Identifier.ValueText + '.' + $partial }
                    }
                }
            }
            $fixtureCategories = @()
            for ($node = $method; $node -is [Microsoft.CodeAnalysis.CSharp.Syntax.MemberDeclarationSyntax]; $node = $node.Parent) {
                foreach ($list in $node.AttributeLists) {
                    foreach ($attribute in $list.Attributes) {
                        $name = $attribute.Name.ToString().Split('.')[-1] -creplace 'Attribute$', ''
                        if ($node -eq $method -and $name -cin @('Test', 'TestCase', 'TestCaseSource', 'UnityTest', 'Theory')) { $isTest = $true }
                        if ($name -ceq 'Explicit') { $isExplicit = $true }
                        if ($name -ceq 'TestCase' -and $attribute.ArgumentList) {
                            foreach ($arg in $attribute.ArgumentList.Arguments) {
                                if ($arg.NameEquals -and $arg.NameEquals.Name.Identifier.ValueText -ceq 'Category' -and
                                    $arg.Expression -is [Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax]) {
                                    $categories.Add($arg.Expression.Token.ValueText)
                                }
                            }
                        }
                        if ($name -ceq 'Category' -and $attribute.ArgumentList.Arguments.Count) {
                            $arg = $attribute.ArgumentList.Arguments[0].Expression
                            if ($arg -is [Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax]) {
                                $categories.Add($arg.Token.ValueText)
                                if ($partial -and $node -ne $method) { $fixtureCategories += $arg.Token.ValueText }
                            }
                        }
                    }
                }
            }
            if ($isTest) {
                $null = $seen.Add([string]$method.SpanStart)
                [pscustomobject]@{ method = $method.Identifier.ValueText; categories = $categories.ToArray()
                    partial = $partial; fixtureCategories = $fixtureCategories; isExplicit = $isExplicit }
            }
        }
    }
}

function Get-YLInventoryProfiles([object[]] $Modules) {
    foreach ($module in $Modules) {
        $properties = $module.PSObject.Properties.Name
        foreach ($suite in $module.suites) {
            $offline = $suite -ceq 'Quick' -or ($suite -ceq 'Special' -and 'offlineRuntime' -cin $properties -and $module.offlineRuntime.kind -ceq 'DotNet')
            $roots = Get-YLTestSourceRoots $module -Native:(-not $offline)
            $paths = $roots.tests + $roots.support
            $category = $module.category
            $assemblies = @()
            $excluded = @()
            $modes = @('EditMode')
            $omit = @()
            if (-not $offline) {
                $paths += $roots.assets
                $native = Resolve-YLUnityDefinition $module $suite
                $modes = @(Get-YLUnityExpectedModes $native $suite)
                $category = $native.category
                $assemblies = @($native.assemblies)
                $excluded = @($native.excludedCategories)
                $omit = @(Get-YLOmittedTestSources $module $suite)
            }
            [pscustomobject]@{ entry = "$suite/$($module.name)"; roots = [Collections.Generic.HashSet[string]]::new([string[]]$paths, [StringComparer]::Ordinal)
                offline = $offline; modes = $modes; category = $category; assemblies = $assemblies; excluded = $excluded; omit = $omit }
        }
    }
}

function Test-YLInventoryPath($Profile, [string] $Path) {
    for ($cursor = $Path; -not $Profile.roots.Contains($cursor); $cursor = $cursor.Substring(0, $cursor.LastIndexOf('/'))) {
        if (-not $cursor.Contains('/')) { return $false }
    }
    return $Path -cnotin $Profile.omit
}

function Test-YLInventorySelection($Profile, [string] $Path, [string] $Mode, [string] $Assembly,
    [string[]] $Categories, [string] $AssemblyPath) {
    if ($Mode -cnotin $Profile.modes -or -not (Test-YLInventoryPath $Profile $Path)) { return $false }
    if (-not $Profile.offline -and $AssemblyPath -and -not (Test-YLInventoryPath $Profile $AssemblyPath)) { return $false }
    foreach ($name in $Categories) { if ($name -cin $Profile.excluded) { return $false } }
    return $Assembly -cin $Profile.assemblies -or ($Profile.category -and $Profile.category -cin $Categories)
}

if ($MyInvocation.InvocationName -eq '.') { return }
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
. (Join-Path $PSScriptRoot 'Test-YLDevelopmentHost.ps1') -WorkspaceRoot $repository -Unity 'NotExecuted'
$config = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../TestSuites.json') -Raw | ConvertFrom-Json -DateKind String
$profiles = @(Get-YLInventoryProfiles $config.modules)
# 仅生成的开发宿主测试程序集有独立执行入口。被复制的基础设施和夹具仍须检查。
$authorTests = Get-YLDevelopmentHostTests
$testRoot = Join-Path $repository 'Assets/Tests/YLFramework'
$files = @(Get-YLTestTreeFiles $testRoot)
$owners = @{}
$assemblies = @{}
$assemblyPaths = @{}
foreach ($file in $files) {
    $extension = [IO.Path]::GetExtension($file)
    if ($extension -cnotin @('.asmdef', '.asmref')) { continue }
    $metadata = [IO.File]::ReadAllText($file) | ConvertFrom-Json -DateKind String
    $parent = [IO.Path]::GetDirectoryName($file)
    if ($extension -ceq '.asmref') { $owners.Add($parent, $metadata.reference); continue }
    $owners.Add($parent, $metadata.name)
    $assemblyPaths.Add($metadata.name, [IO.Path]::GetRelativePath($repository, $file).Replace('\', '/'))
    $assemblies.Add($metadata.name, $(if ('Editor' -cin $metadata.includePlatforms) { 'EditMode' } else { 'PlayMode' }))
}
$missing = [Collections.Generic.List[string]]::new()
$declarations = @{}
$partials = @{}
foreach ($file in $files) {
    if (-not $file.EndsWith('.cs', [StringComparison]::Ordinal)) { continue }
    $source = [IO.File]::ReadAllText($file)
    if ($source -cnotmatch 'Test|Theory') { continue }
    $cases = @(Get-YLTestDeclarations $source)
    if (-not $cases.Count) { continue }
    $path = [IO.Path]::GetRelativePath($repository, $file).Replace('\', '/')
    $cursor = [IO.Path]::GetDirectoryName($file)
    while ($cursor -and -not $owners.ContainsKey($cursor)) { $cursor = [IO.Path]::GetDirectoryName($cursor) }
    if (-not $cursor -or -not $assemblies.ContainsKey($owners[$cursor])) { throw "Missing assembly: $path" }
    $assembly = $owners[$cursor]
    $declarations[$path] = @{ cases = $cases; assembly = $assembly }
    foreach ($case in $cases) {
        if ($case.partial -and $case.fixtureCategories.Count) {
            $partials["$assembly/$($case.partial)"] = $case.fixtureCategories
        }
    }
}
$count = $declarations.Count
$manual = 0
$required = @{}
foreach ($module in $config.modules) {
    if ('requiredDailyCategories' -cin $module.PSObject.Properties.Name) {
        $required["Daily/$($module.name)"] = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    }
}
foreach ($path in ($declarations.Keys | Sort-Object)) {
    if ($path -cin $authorTests.sources) { continue }
    $cases = $declarations[$path].cases
    $assembly = $declarations[$path].assembly
    $mode = $assemblies[$assembly]
    $checked = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($case in $cases) {
        if ($case.isExplicit -and $case.categories -cmatch '^YL\.Manual\.') { $manual++; continue }
        $categories = $case.categories
        if ($case.partial -and $partials.ContainsKey("$assembly/$($case.partial)")) {
            $categories = @($categories + $partials["$assembly/$($case.partial)"] | Sort-Object -Unique)
        }
        if (-not $checked.Add(($categories -join '|'))) { continue }
        $matched = $false
        foreach ($profile in $profiles) {
            if (-not (Test-YLInventorySelection $profile $path $mode $assembly $categories $assemblyPaths[$assembly])) { continue }
            $matched = $true
            if ($required.ContainsKey($profile.entry)) { $required[$profile.entry].UnionWith([string[]]$categories) }
        }
        if (-not $matched) {
            $missing.Add("$path ($($case.method))")
            break
        }
    }
}
if ($missing.Count) { throw "Unreachable test files ($($missing.Count)):`n$($missing -join [Environment]::NewLine)" }
if (-not $count) { throw 'No test declarations were found.' }
foreach ($module in $config.modules) {
    $entry = "Daily/$($module.name)"
    if ($required.ContainsKey($entry)) { Assert-YLRequiredCategories $module Daily @($required[$entry]) }
}
"PASS: $count test files checked against $($profiles.Count) suite entries and the development host; $manual explicit manual method(s). Static inventory only."
