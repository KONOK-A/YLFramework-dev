#requires -Version 7.6
#requires -PSEdition Core

# 只用内存中的手册和引用。自检不依赖 Unity、Library、Git 工作区或本机 SDK 插件。
function Test-YLDocExamples {
    $id = 'com.kano.ylframework'
    $page = "PackageSources/$id/Documentation~/Modules/Example.md"
    $asm = @{ name = 'YLFramework.Runtime'; path = 'Runtime/YLFramework.Runtime.asmdef'; player = $true }
    $catalog = @{ packages = @(@{ id = $id; assemblies = @($asm) }) }
    $files = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $null = $files.Add("PackageSources/$id/$($asm.path)")
    $assemblies = Get-YLDocAssemblies $catalog $files { '{"name":"YLFramework.Runtime","references":["UnityEngine.UI"]}' }
    $mismatch = $false
    try { $null = Get-YLDocAssemblies $catalog $files { '{"name":"YLFramework.runtime"}' } }
    catch { if ($_.Exception.Message -notlike '*asmdef name*') { throw }; $mismatch = $true }
    if (!$mismatch) { throw 'A mismatched asmdef was accepted.' }

    $missing = $false
    try { $null = Get-YLDocAssemblies $catalog $files { '{"name":"YLFramework.Runtime","references":["YLFramework.Missing"]}' } }
    catch { if ($_.Exception.Message -notlike '*unknown framework assembly*') { throw }; $missing = $true }
    if (!$missing) { throw 'An unresolved internal assembly reference was accepted.' }

    $source = @'
# Example

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | `com.kano.ylframework` |
| 程序集 | `YLFramework.Runtime` |
| 命名空间 | `YLFramework.Events` |
| 初始化 | 直接创建 |
| 生命周期与释放 | 调用者释放 |

**完整示例** 两个独立文件一起编译。

```csharp group=demo
public class Parent { }
```

**完整示例** 依赖同一组的类型。

~~~cs group=demo refs=YLFramework.Runtime
public class Child : Parent { }
~~~

**方法片段** 循环内的局部值。

```C# refs=YLFramework.Runtime
int value = 1;
```

**方法片段** 类成员。

```csharp member
public void ExampleMethod() { }
```

**API 示意** 故意保留的反例。

```csharp diagnostic
void Broken(;
```

**API 示意** 赋值。

```csharp
value = 2;
```
'@

    function Read-FixtureReport([string] $Text) {
        Get-YLDocExampleReport @{ $page = Read-YLDocumentationPage $Text } $assemblies @($id)
    }
    $valid = Read-FixtureReport $source
    if ($valid.problems.Count -or $valid.programs.Count -ne 1 -or $valid.programs[0].blocks.Count -ne 2 -or
        $valid.counts.complete -ne 2 -or $valid.counts.fragments -ne 2 -or $valid.counts.illustrations -ne 2 -or
        $valid.counts.diagnostic -ne 1) { throw "Invalid positive documentation fixture: $($valid.problems -join '; ')" }

    foreach ($value in @('`Dispose()`', '[调用者释放](./Example.md)', '**调用者释放**')) {
        $report = Read-FixtureReport ($source.Replace('调用者释放', $value))
        if ($report.problems.Count) { throw "Visible access cell rejected: $($report.problems -join '; ')" }
    }
    $cases = @(
        @('**完整示例**', '完整示例', 'missing **完整示例**'),
        @('~~~cs group=demo', '~~~cshapr group=demo', ':17: expected a C# fence'),
        @('C# refs=YLFramework.Runtime', 'C# refs=UnityEngine.UI', ':25: ''UnityEngine.UI'' not declared'),
        @('C# refs=YLFramework.Runtime', 'C# group=demo', 'invalid C# fragment option'),
        @('`YLFramework.Runtime`', '`YLFramework.Runtimex`', ':6: unknown assembly'),
        @('`com.kano.ylframework`', '`com.kano.other`', ':5: missing owning package'),
        @('生命周期与释放', '说明', 'incomplete module access table'),
        @('调用者释放', '', 'incomplete module access table'),
        @('调用者释放', '   ', 'incomplete module access table'),
        @('调用者释放', '<!-- TODO -->', 'incomplete module access table'),
        @('int value = 1;', 'int[] values = [1,2];', ':26: CS8773'),
        @('int value = 1;', "#if UNITY_EDITOR`nint broken = ;`n#endif", ':27: CS'),
        @('int value = 1;', "#if DOTWEEN`nint broken = ;`n#endif", ':27: CS'),
        @('refs=YLFramework.Runtime', 'refs=UnityEngine.UI', 'not declared'),
        @('group=demo refs=YLFramework.Runtime', 'group=demo group=second', 'duplicate'),
        @('public class Parent { }', 'public class Parent { int x = ; }', ':14: CS'),
        @('public class Parent { }', 'Write();', 'top-level statements'),
        @('int value = 1;', 'int value = ;', ':26: CS'),
        @('int value = 1;', '', 'empty or unclosed'),
        @('csharp group=demo', 'csharp diagnostic', 'invalid or duplicate'),
        @('csharp member', 'csharp diagnostic', 'invalid C# fragment option'),
        @('csharp diagnostic', 'csharp', ':38: CS'),
        @('value = 2;', 'value = ;', ':44: CS')
    )
    foreach ($case in $cases) {
        $report = Read-FixtureReport ($source.Replace($case[0], $case[1]))
        if (!($report.problems -join "`n").Contains($case[2], [StringComparison]::Ordinal)) {
            throw "Documentation fixture expected '$($case[2])', got: $($report.problems -join '; ')"
        }
    }

    $overview = @'
| 说明 | 主要 Runtime 程序集 |
| --- | --- |
| 主包 | `YLFramework.Runtime`、`.Editor` |
| UI | `UnityEngine.UI` |
| 接上行 | 同上 |
'@
    $null = $assemblies.names.Add('YLFramework.Runtime.Editor')
    $summary = Read-FixtureReport ($source + "`n`n" + $overview)
    if ($summary.problems.Count -or $summary.counts.declarations -ne 3) { throw 'Invalid assembly column or shorthand.' }
    $badColumn = Read-FixtureReport ($source + "`n`n" + $overview.Replace('.Editor', '.Missing'))
    if (!($badColumn.problems -match "unknown assembly 'YLFramework.Runtime.Missing'")) { throw 'Incorrect assembly suffix was accepted.' }

    $jsonSample = "`n`n~~~json asmdef`n" + '{"references":["YLFramework.Runtime"]}' + "`n~~~"
    if ((Read-FixtureReport ($source + $jsonSample)).problems.Count) { throw 'Valid asmdef snippet rejected.' }
    $wrongJson = Read-FixtureReport ($source + $jsonSample.Replace('YLFramework.Runtime', 'YLFramework.Missing'))
    if (!($wrongJson.problems -match 'asmdef references')) { throw 'Incorrect asmdef snippet was accepted.' }

    foreach ($badSample in @(
        $jsonSample.Replace('"]', '",]')
        $jsonSample.Replace('"references":', '"references": [], "references":')
        $jsonSample.Substring(0, $jsonSample.Length - 3)
    )) {
        $invalid = Read-FixtureReport ($source + $badSample)
        if (!($invalid.problems -match 'invalid asmdef JSON|unclosed asmdef fence')) {
            throw 'Malformed asmdef sample was accepted.'
        }
    }

    # 同一声明可以通过语法检查，但拆成两个程序集时不再可见。
    $core = [Microsoft.CodeAnalysis.MetadataReference[]]@(
        [Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile([object].Assembly.Location))
    $parse = $docParseOptions
    $options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary)
    $ok = @(Get-YLDocProgramErrors $valid.programs[0] $core $parse $options)
    if ($ok.Count) { throw "Grouped example failed to compile: $ok" }
    $different = Read-FixtureReport ($source.Replace('group=demo refs=', 'group=demo refs=UnityEngine.UI,'))
    if (!($different.problems -match 'identical references')) { throw 'Inconsistent reference groups were accepted.' }
    $separate = Read-FixtureReport ($source.Replace('group=demo', ''))
    if ($separate.problems.Count -or $separate.programs.Count -ne 2) { throw 'Independent examples were not isolated.' }
    $bad = @(Get-YLDocProgramErrors $separate.programs[1] $core $parse $options)
    if (!($bad -join "`n").Contains("${page}:20: CS0246")) { throw "Expected an unresolved type at line 20: $bad" }
    # 同一 Runtime 源码在 Editor 下提供额外成员。先检查 Editor，再检查运行时，不能复用错误的引用。
    $context = @{
        root = ''; base = $core; engine = $core; options = $options; parse = $parse
        editorParse = $parse.WithPreprocessorSymbols([string[]]@('UNITY_EDITOR'))
        cache = @{}; pending = [Collections.Generic.HashSet[string]]::new()
        sources = @{ Runtime = @('Api.cs') }
        definitions = @{ 'YLFramework.Runtime' = @{ path = $asm.path; directory = 'Runtime'; player = $true; data = @{} } }
        readSource = { "public class Api {`n#if UNITY_EDITOR`npublic int InEditor;`n#endif`n}" }
    }
    $program = @{ path = $page; blocks = @(@{ line = 8; source = 'class Demo { int Read(Api api) => api.InEditor; }' }) }
    foreach ($editorOnly in $true, $false) {
        $api = Resolve-YLDocReference $context 'YLFramework.Runtime' $editorOnly
        $refs = [Microsoft.CodeAnalysis.MetadataReference[]]@($core[0], $api)
        $errors = @(Get-YLDocProgramErrors $program $refs $parse $options)
        if (($editorOnly -and $errors.Count) -or (!$editorOnly -and !($errors -match ':9: CS1061'))) {
            throw "Editor/runtime reference isolation failed: $errors"
        }
    }
    $settings = "  scriptingDefineSymbols:`n    Android: DOTWEEN`n    Standalone: OTHER;DOTWEEN;MORE`n  otherSettings:`n    Standalone: DOTWEEN"
    if (!(Test-YLDocDotweenDefine $settings) -or (Test-YLDocDotweenDefine $settings.Replace(';DOTWEEN;', ';NO_DOTWEEN;'))) {
        throw 'Expected only the exact Standalone DOTWEEN symbol to enable the integration.'
    }
    $conditional = Read-FixtureReport ($source.Replace('public class Parent { }', "#if DOTWEEN`npublic class Parent { }`n#endif"))
    if ($conditional.problems.Count) { throw 'Valid conditional example was rejected.' }
    $context.cache.Clear()
    $context.cache['DOTween.dll'] = $core[0]
    $context.definitions['YLFramework.Runtime'].data = @{ precompiledReferences = @('DOTween.dll'); defineConstraints = @('DOTWEEN') }
    $rejected = $false
    try { $null = Resolve-YLDocReference $context 'YLFramework.Runtime' $false }
    catch { if ($_.Exception.Message -notlike '*Unavailable asmdef condition*DOTWEEN*') { throw }; $rejected = $true }
    if (!$rejected) { throw 'A DLL alone must not enable the DOTWEEN constraint.' }

    "PASS: documentation examples (access table, asmdef, syntax, explicit exceptions, isolation and source lines)."
}
