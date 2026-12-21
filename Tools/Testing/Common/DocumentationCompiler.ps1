#requires -Version 7.6
#requires -PSEdition Core

# DOTween 适配要求 Standalone 显式启用宏。只读该设置段，其他平台与 DLL 的存在均不能代替它。
function Test-YLDocDotweenDefine([string] $Settings) {
    if ($Settings -cnotmatch '(?m)^  scriptingDefineSymbols:[ \t]*\r?\n(?:    [^\r\n]*\r?\n)*?    Standalone:[ \t]*([^\r\n]*)') {
        return $false
    }
    return $Matches[1].Split(';', [StringSplitOptions]::TrimEntries) -ccontains 'DOTWEEN'
}

# 从当前源码建立产品程序集引用，只读取依赖的元数据，不启动 Unity、加载用户程序集或执行示例。
function New-YLDocCompiler($Repository, $Unity, $Assemblies, $Files) {
    $exe = Get-YLTestPath -Path $Unity -ReadOnly
    $profiles = (Get-Content -Raw -LiteralPath (Join-Path $Repository 'Tools/Testing/TestSuites.json') | ConvertFrom-Json).editors
    $editor = Get-YLTestEditorProfile -Editors $profiles -VersionInfo ([Diagnostics.FileVersionInfo]::GetVersionInfo($exe))
    $resources = Get-YLUnityResourcePackageProfile $editor
    $versionText = [IO.File]::ReadAllText((Join-Path $Repository 'ProjectSettings/ProjectVersion.txt'))
    if ($versionText -cnotmatch '(?m)^m_EditorVersion: (\S+)' -or $Matches[1] -cne $editor.version) {
        throw 'Use the Editor version of this development project for documentation compilation.'
    }
    $lock = Read-YLPackageEvidenceJson (Join-Path $Repository 'Packages/packages-lock.json')
    $resolution = Read-YLPackageEvidenceJson (Join-Path $Repository 'Library/PackageManager/projectResolution.json')
    if ($resolution.context.unityVersion -cne $editor.version -or
        (Get-YLTestPath $resolution.context.projectPath -ReadOnly) -ine (Join-Path $Repository 'Packages')) {
        throw 'UPM resolution is not from this project and Editor.'
    }
    $upm = @{}
    foreach ($id in 'com.unity.addressables','com.unity.scriptablebuildpipeline','com.unity.ugui','com.unity.localization') {
        $entry = $lock.dependencies[$id]
        $resolved = $resolution.outputs["$id@$($entry.version)"]
        if (!$resolved -or $resolved.name -cne $id -or $resolved.version -cne $entry.version -or $resolved.source -ine $entry.source) {
            throw "Missing or mismatched local UPM resolution: $id"
        }
        $upm[$id] = $resolved.version
    }
    if ($upm['com.unity.addressables'] -cne $resources.addressables -or
        $upm['com.unity.scriptablebuildpipeline'] -cne $resources.scriptableBuildPipeline -or $upm['com.unity.ugui'] -cne $editor.ugui) {
        throw 'Installed package versions do not match the test profile for this Editor.'
    }
    $data = Join-Path ([IO.Path]::GetDirectoryName($exe)) 'Data'
    $base = [Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
    $engine = [Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
    foreach ($pattern in 'NetStandard/ref/2.1.0/netstandard.dll', 'NetStandard/compat/2.1.0/shims/netstandard/*.dll',
            'NetStandard/compat/2.1.0/shims/netfx/*.dll', 'Managed/UnityEngine/*.dll', 'NetStandard/EditorExtensions/System.CodeDom.dll') {
        $paths = @(Get-ChildItem -File -Path (Join-Path $data $pattern))
        if (!$paths.Count) { throw "Missing Unity reference set: $pattern" }
        foreach ($path in $paths) {
            $reference = [Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($path.FullName)
            $base.Add($reference)
            if ($path.Name -notlike 'UnityEditor*' -and $path.Name -ne 'System.CodeDom.dll') { $engine.Add($reference) }
        }
    }

    $hybrid = @($resolution.outputs.Values | Where-Object {
        $_.name -ceq 'com.code-philosophy.hybridclr' -and $_.version -ceq '9.0.3'
    })
    $hybridRoot = if ($hybrid.Count -eq 1) { $hybrid[0].resolvedPath }
    $sources = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
    foreach ($definition in $Assemblies.definitions.Values) {
        $directory = $definition.path.Substring(0, $definition.path.LastIndexOf('/'))
        $definition.directory = $directory
        $sources.Add($directory, [Collections.Generic.List[string]]::new())
    }
    foreach ($file in $Files) {
        if ($file -cnotmatch '^PackageSources/.+\.cs$') { continue }
        # 嵌套的 asmdef 接管自己的子树，例如 DOTween 适配不能混入主包 Runtime。
        $dir = $file.Substring(0, $file.LastIndexOf('/'))
        while ($dir.Contains('/')) {
            if ($sources.ContainsKey($dir)) { $sources[$dir].Add($file); break }
            $dir = $dir.Substring(0, $dir.LastIndexOf('/'))
        }
    }

    $symbols = @('UNITY_STANDALONE', 'UNITY_STANDALONE_WIN', 'UNITY_2020_1_OR_NEWER', 'UNITY_2021_3_OR_NEWER', 'UNITY_2022_3_OR_NEWER')
    if ($editor.version.StartsWith('6000.')) {
        $symbols += 'UNITY_2023_1_OR_NEWER','UNITY_2023_2_OR_NEWER','UNITY_6000_0_OR_NEWER','UNITY_6000_1_OR_NEWER','UNITY_6000_2_OR_NEWER','UNITY_6000_3_OR_NEWER'
    }
    $settings = [IO.File]::ReadAllText((Join-Path $Repository 'ProjectSettings/ProjectSettings.asset'))
    if ($settings -cnotmatch '(?m)^\s*activeInputHandler:\s*([012])\s*$') { throw 'Unknown Unity input profile.' }
    if ($Matches[1] -ne '0') { $symbols += 'ENABLE_INPUT_SYSTEM' }
    if ($Matches[1] -ne '1') { $symbols += 'ENABLE_LEGACY_INPUT_MANAGER' }
    if (Test-YLDocDotweenDefine $settings) { $symbols += 'DOTWEEN' }
    return @{
        readSource = { param($root, $path) [IO.File]::ReadAllText((Join-Path $root $path)) }
        root = $Repository; editor = $editor; upm = $upm; definitions = $Assemblies.definitions; sources = $sources
        cache = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
        pending = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        base = $base; engine = $engine; editorData = $data; hybridRoot = $hybridRoot
        parse = $docParseOptions.WithPreprocessorSymbols([string[]]$symbols)
        editorParse = $docParseOptions.WithPreprocessorSymbols([string[]]($symbols + @('UNITY_EDITOR', 'UNITY_EDITOR_WIN')))
        options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary)
    }
}

function Get-YLDocMetadata($Context, [string] $Name) {
    $path = switch -CaseSensitive ($Name) {
        'Newtonsoft.Json.dll' {
            (Get-YLInstalledPackageReference -Repository $Context.root -PackageId 'com.unity.nuget.newtonsoft-json' -RelativePath 'Runtime/Newtonsoft.Json.dll' -UnityVersion $Context.editor.version).path
        }
        'MiniExcel.dll' { Join-Path $Context.root 'PackageSources/com.kano.ylframework.excel/Editor/Plugins/MiniExcel.dll' }
        'DOTween.dll' { Join-Path $Context.root 'Assets/Plugins/Demigiant/DOTween/DOTween.dll' }
        'dnlib.dll' { Join-Path $Context.hybridRoot 'Plugins/dnlib.dll' }
        'UnityEditor.WindowsStandalone.Extensions' { Join-Path $Context.editorData 'PlaybackEngines/WindowsStandaloneSupport/UnityEditor.WindowsStandalone.Extensions.dll' }
        'Microsoft.Win32.Registry' { Join-Path $Context.editorData 'NetStandard/EditorExtensions/Microsoft.Win32.Registry.dll' }
        default {
            if ($Name -cnotmatch '^(Unity(?:Engine)?\.[A-Za-z0-9_.]+|HybridCLR\.(Editor|Runtime))$') { throw "Unsupported external reference: $Name" }
            Join-Path $Context.root "Library/ScriptAssemblies/$Name.dll"
        }
    }
    if (![IO.File]::Exists($path)) { throw "Missing local reference '$Name' at '$path'." }
    $path = Get-YLTestPath -Path $path -ReadOnly
    $expected = $Name -creplace '\.dll$', ''
    if ([Reflection.AssemblyName]::GetAssemblyName($path).Name -cne $expected) { throw "Assembly identity mismatch: $Name" }
    return [Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($path)
}

function Resolve-YLDocReference($Context, [string] $Name, [bool] $EditorOnly) {
    # 运行时与编辑器须分别解析整棵引用树，避免 UNITY_EDITOR 成员泄漏到运行时示例。
    $key = if ($Context.definitions.ContainsKey($Name)) { "$EditorOnly/$Name" } else { $Name }
    if ($Context.cache.ContainsKey($key)) { return $Context.cache[$key] }
    if (!$Context.definitions.ContainsKey($Name)) {
        $Context.cache[$Name] = Get-YLDocMetadata $Context $Name
        return $Context.cache[$Name]
    }
    if (!$Context.pending.Add($Name)) { throw "Cyclic asmdef reference: $Name" }
    $def = $Context.definitions[$Name]
    if (!$EditorOnly -and !$def.player) { throw "Runtime cannot reference Editor assembly: $Name" }
    $asm = $def.data
    $paths = $Context.sources[$def.directory]
    if (!$paths.Count -or $def.path.Contains('/Samples~/')) { throw "No installed product sources for $Name." }

    $references = [Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
    if ($EditorOnly) {
        $references.AddRange($Context.base)
        $parse = $Context.editorParse
    } else {
        $references.AddRange($Context.engine)
        $parse = $Context.parse
    }
    # 仅为使用这些类型的产品程序集补齐 Unity 平台和基类元数据，不扩大业务示例的直接引用。
    $extra = switch -CaseSensitive ($Name) {
        'YLFramework.Localization.TMP' { 'UnityEngine.UI' }
        'YLFramework.Resource.Encryption.Editor' { 'UnityEditor.WindowsStandalone.Extensions' }
        'YLFramework.HybridCLR.Editor' { 'UnityEditor.WindowsStandalone.Extensions'; 'Microsoft.Win32.Registry' }
    }
    foreach ($dep in @($asm['references']) + @($asm['precompiledReferences']) + @($extra)) {
        if ($dep) { $references.Add((Resolve-YLDocReference $Context $dep $EditorOnly)) }
    }

    # 此模式使用开发宿主的包组合。仅启用当前程序集声明且有对应输入的条件。
    $symbols = @($parse.PreprocessorSymbolNames)
    foreach ($condition in $asm['versionDefines']) {
        if ($condition.name -ceq 'com.unity.addressables' -and $Context.upm['com.unity.addressables'].StartsWith('5.')) {
            $symbols += $condition.define
        } elseif ($condition.name -ceq 'com.code-philosophy.hybridclr' -and $condition.expression -ceq '[9.0.3,9.0.4)' -and $Context.hybridRoot) {
            $symbols += $condition.define
        } elseif ($condition.name -clike 'com.kano.ylframework.*' -and $condition.expression -ceq '0.0.0' -and
            [IO.File]::Exists((Join-Path $Context.root "PackageSources/$($condition.name)/package.json"))) {
            $symbols += $condition.define
        }
    }
    foreach ($required in $asm['defineConstraints']) {
        if ($required -cnotin $symbols) { throw "Unavailable asmdef condition for ${Name}: $required" }
    }
    $parse = $parse.WithPreprocessorSymbols([string[]]$symbols)
    $trees = [Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
    foreach ($file in $paths) {
        $source = & $Context.readSource $Context.root $file
        $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($source, $parse, $file))
    }
    $options = $Context.options.WithAllowUnsafe([bool]$asm['allowUnsafeCode'])
    $compilation = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create($Name, $trees, $references, $options)
    $errors = @(foreach ($d in $compilation.GetDiagnostics()) {
        if ($d.Severity -eq 'Error') { Format-YLDocDiagnostic $d $d.Location.GetLineSpan().Path 0 }
    })
    if ($errors.Count) { throw "Unable to compile prerequisite $Name.`n$($errors -join "`n")" }
    $Context.cache[$key] = $compilation.ToMetadataReference()
    $null = $Context.pending.Remove($Name)
    return $Context.cache[$key]
}

function Get-YLDocProgramErrors($Program, $References, $Parse, $Options) {
    $trees = [Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
    $offsets = @{}
    foreach ($block in $Program.blocks) {
        $tree = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($block.source, $Parse, $Program.path)
        $types = [Linq.Enumerable]::OfType[Microsoft.CodeAnalysis.CSharp.Syntax.BaseTypeDeclarationSyntax]($tree.GetRoot().DescendantNodes())
        if (![Linq.Enumerable]::Any($types)) { "$($Program.path):$($block.line): no type active for selected compilation symbols." }
        $trees.Add($tree)
        $offsets[$tree] = $block.line
    }
    $consumer = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('DocumentationExample', $trees, $References, $Options)
    foreach ($d in $consumer.GetDiagnostics()) {
        if ($d.Severity -ne 'Error') { continue }
        $offset = if ($d.Location.IsInSource) { $offsets[$d.Location.SourceTree] } else { $Program.blocks[0].line }
        Format-YLDocDiagnostic $d $Program.path $offset
    }
}

function Test-YLDocCompilation($Repository, $Unity, $Programs, $Assemblies, $Files) {
    $context = New-YLDocCompiler $Repository $Unity $Assemblies $Files
    $errors = [Collections.Generic.List[string]]::new()
    foreach ($program in $Programs) {
        $editorOnly = $false
        $references = [Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
        foreach ($name in $program.refs) {
            if ($context.definitions.ContainsKey($name) -and !$context.definitions[$name].player) { $editorOnly = $true }
        }
        foreach ($name in $program.refs) {
            try { $references.Add((Resolve-YLDocReference $context $name $editorOnly)) }
            catch { throw "$($program.path):$($program.blocks[0].line): $($_.Exception.Message)" }
        }
        if ($editorOnly) {
            $references.AddRange($context.base)
            $parse = $context.editorParse
        } else {
            $references.AddRange($context.engine)
            $parse = $context.parse
        }
        foreach ($errorText in (Get-YLDocProgramErrors $program $references $parse $context.options)) {
            $errors.Add($errorText)
        }
    }
    if ($errors.Count) { throw ($errors -join "`n") }
    "PASS: $($Programs.Count) complete example groups compiled in memory using Unity $($context.editor.version) references. No scripts executed."
}
