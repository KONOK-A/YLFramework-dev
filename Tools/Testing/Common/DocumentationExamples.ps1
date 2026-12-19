#requires -Version 7.6
#requires -PSEdition Core

# 共用导航检查的 Markdig 语法树。只认紧邻围栏的说明段落。
function Get-YLDocExampleLabel($Paragraph) {
    $first = $Paragraph.Inline.FirstChild
    if ($first -is [Markdig.Syntax.Inlines.EmphasisInline] -and $first.DelimiterCount -eq 2 -and
        $first.FirstChild -is [Markdig.Syntax.Inlines.LiteralInline]) {
        $label = $first.FirstChild.Content.ToString()
        if ($label -cin '完整示例', '方法片段', 'API 示意') { return $label }
    }
}

# 程序集列的简写基于同一单元格中最近一个完整名称，例如 YLFramework.DataAssets / .Editor。
function Read-YLDocAssemblyColumns($Table, $Declarations) {
    if (!$Table.Count -or !$Table[0].IsHeader) { return }
    for ($column = 0; $column -lt $Table[0].Count; $column++) {
        $header = $Table[0][$column]
        if (!$header.Count -or $header[0].Inline.FirstChild -isnot [Markdig.Syntax.Inlines.LiteralInline] -or
            !$header[0].Inline.FirstChild.Content.ToString().EndsWith('程序集', [StringComparison]::Ordinal)) { continue }
        foreach ($row in $Table) {
            if ($row.IsHeader -or $column -ge $row.Count) { continue }
            $prefix = ''
            foreach ($part in [Markdig.Syntax.MarkdownObjectExtensions]::Descendants($row[$column])) {
                if ($part -isnot [Markdig.Syntax.Inlines.CodeInline]) { continue }
                $name = $part.Content
                if ($name.StartsWith('.')) { $name = $prefix + $name } else { $prefix = $name }
                $Declarations.Add(@{ name = $name; line = $part.Line + 1 })
            }
        }
    }
}

function Read-YLDocAccessTable($Table) {
    if (!$Table.Count -or $Table[0].Count -ne 2) { return }
    $header = $Table[0][0]
    if (!$header.Count -or $header[0].Inline.FirstChild -isnot [Markdig.Syntax.Inlines.LiteralInline] -or
        $header[0].Inline.FirstChild.Content.ToString() -cne '接入项') { return }

    $rows = foreach ($row in $Table) {
        if ($row.IsHeader) { continue }
        $title = ''
        $codes = @()
        if ($row.Count -eq 2 -and $row[0].Count -and $row[1].Count -and
            $row[0][0].Inline.FirstChild -is [Markdig.Syntax.Inlines.LiteralInline]) {
            # Markdig 会在空白、代码和链接前保留空的 LiteralInline。检查整格的可见内容。
            $hasText = $false
            $codes = @(foreach ($part in [Markdig.Syntax.MarkdownObjectExtensions]::Descendants($row[1])) {
                if ($part -is [Markdig.Syntax.Inlines.CodeInline]) {
                    if (-not [string]::IsNullOrWhiteSpace($part.Content)) { $part.Content }
                } elseif ($part -is [Markdig.Syntax.Inlines.LiteralInline] -and
                    -not [string]::IsNullOrWhiteSpace($part.Content.ToString())) {
                    $hasText = $true
                }
            })
            if ($hasText -or $codes.Count) { $title = $row[0][0].Inline.FirstChild.Content.ToString() }
        }
        @{ name = $title; code = $codes; line = $row.Line + 1 }
    }
    return @{ line = $Table.Line + 1; rows = @($rows) }
}

function Get-YLDocAssemblies($Catalog, $Files, [scriptblock] $ReadText) {
    $definitions = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($package in $Catalog.packages) {
        foreach ($assembly in $package.assemblies) {
            $path = "PackageSources/$($package.id)/$($assembly.path)"
            if (!$Files.Contains($path)) { throw "${path}: missing catalog asmdef." }
            $asmdef = ConvertFrom-Json -InputObject (& $ReadText $path) -AsHashtable -NoEnumerate
            if ($asmdef['name'] -isnot [string] -or $asmdef['name'] -cne $assembly.name) {
                throw "${path}: asmdef name must match $($assembly.name)."
            }
            $definitions.Add($assembly.name, @{ path = $path; player = $assembly.player; data = $asmdef })
            $null = $names.Add($assembly.name)
            foreach ($ref in @($asmdef['references']) + @($asmdef['precompiledReferences'])) {
                if ($ref -and $ref -cnotmatch '^YLFramework\.') { $null = $names.Add($ref) }
            }
        }
    }
    foreach ($def in $definitions.Values) {
        foreach ($ref in $def.data['references']) {
            if ($ref -match '^YLFramework\.' -and !$definitions.ContainsKey($ref)) {
                throw "$($def.path): unknown framework assembly '$ref'."
            }
        }
    }
    return @{ definitions = $definitions; names = $names }
}

function Get-YLDocAccessReferences($Path, $Page, $AssemblyNames, $PackageIds, $Problems) {
    $refs = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $isGuide = $Path -cmatch '^PackageSources/(com\.kano\.ylframework(?:\.[\w-]+)?)/Documentation~/(.+)\.md$' -and
        ($Matches[1] -cne 'com.kano.ylframework' -or $Matches[2] -cmatch '^(Modules/|QuickStart$)')
    if (!$Page.access.Count -and !$isGuide) { return ,$refs }
    if ($Page.access.Count -ne 1) {
        $Problems.Add("${Path}:1: expected one module access table (接入项).")
        return ,$refs
    }

    $card = $Page.access[0]
    $rowNames = @($card.rows | ForEach-Object { $_.name })
    if (($rowNames -join ',') -cne '所属包与依赖,程序集,命名空间,初始化,生命周期与释放') {
        $Problems.Add("${Path}:$($card.line): invalid or incomplete module access table.")
        return ,$refs
    }
    $packageRow = $card.rows[0]
    if ($isGuide -and $Path.Split('/')[1] -cnotin $packageRow.code) {
        $Problems.Add("${Path}:$($packageRow.line): missing owning package ID.")
    }
    foreach ($id in $packageRow.code) {
        if ($id -cmatch '^com\.kano\.' -and $id -cnotin $PackageIds) {
            $Problems.Add("${Path}:$($packageRow.line): unknown package '$id'.")
        }
    }

    $row = $card.rows[1]
    foreach ($item in $row.code) {
        if ($AssemblyNames.Contains($item)) { $null = $refs.Add($item) }
        elseif ($item -cmatch '^[A-Z]\w*\.[\w.]+$' -or $item -match '^YLFramework\.|\.dll$') {
            $Problems.Add("${Path}:$($row.line): unknown assembly '$item' in 程序集.")
        }
    }
    if (!$refs.Count) { $Problems.Add("${Path}:$($row.line): no assembly reference in 程序集.") }
    return ,$refs
}

function Format-YLDocDiagnostic($Diagnostic, [string] $Path, [int] $Offset) {
    # 用物理位置，忽略示例中可能出现的 #line 重定位。
    $line = $Offset + 1
    if ($Diagnostic.Location.IsInSource) { $line += $Diagnostic.Location.GetLineSpan().StartLinePosition.Line }
    $message = $Diagnostic.GetMessage([Globalization.CultureInfo]::InvariantCulture) -replace ', Version=[^'']+', ''
    return "${Path}:${line}: $($Diagnostic.Id) $message"
}

function Get-YLDocSyntaxErrors($Source, $Path, $Offset, $Full, $Parse, $Compiler) {
    $hasType = $false
    $profiles = @($Parse)
    if ($Source -match '(?m)^\s*#\s*(if|elif)\b') {
        $editorSymbols = @('UNITY_EDITOR','UNITY_EDITOR_WIN')
        $profiles += $Parse.WithPreprocessorSymbols([string[]]$editorSymbols)
        if ($Source -cmatch '(?m)^\s*#\s*(if|elif)\b[^\r\n]*\bDOTWEEN\b') {
            $profiles += $Parse.WithPreprocessorSymbols([string[]]@('DOTWEEN'))
            $profiles += $Parse.WithPreprocessorSymbols([string[]]($editorSymbols + 'DOTWEEN'))
        }
    }
    foreach ($profile in $profiles) {
        $tree = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($Source, $profile, $Path)
        foreach ($diagnostic in $tree.GetDiagnostics()) {
            if ($diagnostic.Severity -eq 'Error') { Format-YLDocDiagnostic $diagnostic $Path $Offset }
        }
        # Roslyn 在绑定阶段才报告部分 C# 9 不支持的语法。此处没有 Unity 引用，仅提取语言版本诊断。
        foreach ($diagnostic in $Compiler.AddSyntaxTrees($tree).GetDiagnostics()) {
            if ($diagnostic.Id -ceq 'CS8773') { Format-YLDocDiagnostic $diagnostic $Path $Offset }
        }
        if ($Full) {
            $root = $tree.GetRoot()
            $globals = [Linq.Enumerable]::OfType[Microsoft.CodeAnalysis.CSharp.Syntax.GlobalStatementSyntax]($root.Members)
            if ([Linq.Enumerable]::Any($globals)) { "${Path}:${Offset}: complete example cannot contain top-level statements." }
            $types = [Linq.Enumerable]::OfType[Microsoft.CodeAnalysis.CSharp.Syntax.BaseTypeDeclarationSyntax]($root.DescendantNodes())
            if ([Linq.Enumerable]::Any($types)) { $hasType = $true }
        }
    }
    if ($Full -and !$hasType) { "${Path}:${Offset}: complete example must declare a type." }
}

# 解析参数和只读元数据在所有页面和自检用例之间复用，不共享示例的语法树。
$docParseOptions = [Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithLanguageVersion(
    [Microsoft.CodeAnalysis.CSharp.LanguageVersion]::CSharp9)
$docSyntaxCompiler = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('SyntaxCheck').AddReferences(
    [Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile([object].Assembly.Location))

function Get-YLDocExampleReport($Pages, $Assemblies, [string[]] $PackageIds) {
    $problems = [Collections.Generic.List[string]]::new()
    $programs = [Collections.Generic.List[object]]::new()
    $counts = @{ cards = 0; declarations = 0; complete = 0; fragments = 0; illustrations = 0; diagnostic = 0 }

    foreach ($path in $Pages.Keys) {
        $page = $Pages[$path]
        $available = Get-YLDocAccessReferences $path $page $Assemblies.names $PackageIds $problems
        $counts.cards += $page.access.Count
        $counts.declarations += $page.declarations.Count
        foreach ($entry in $page.declarations) {
            if (!$Assemblies.names.Contains($entry.name)) {
                $problems.Add("${path}:$($entry.line): unknown assembly '$($entry.name)' in 程序集 column.")
            }
        }
        foreach ($line in $page.missingFences) {
            $problems.Add("${path}:${line}: expected a C# fence after the example label.")
        }
        foreach ($sample in $page.asmdefSamples) {
            if (!$sample.closed) {
                $problems.Add("${path}:$($sample.line): unclosed asmdef fence.")
                continue
            }
            # 可复制的配置必须是严格 JSON，不能让重复键覆盖前一组引用。
            $options = [Text.Json.JsonDocumentOptions]::new()
            $options.AllowDuplicateProperties = $false
            try {
                $json = [Text.Json.JsonElement]::Parse($sample.source, $options)
                $declared = [string[]]@(foreach ($ref in $json.GetProperty('references').EnumerateArray()) { $ref.GetString() })
            } catch {
                $problems.Add("${path}:$($sample.line): invalid asmdef JSON or references array.")
                continue
            }
            if (!$available.Count -or $available.Count -ne $declared.Count -or !$available.SetEquals($declared)) {
                $problems.Add("${path}:$($sample.line): asmdef references must match the 程序集 row.")
            }
        }
        $groups = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
        foreach ($example in $page.examples) {
            $at = "${path}:$($example.line)"
            $full = $example.kind -ceq '完整示例'
            $illustration = $example.kind -ceq 'API 示意'
            if (!$example.closed -or [string]::IsNullOrWhiteSpace($example.source)) {
                $problems.Add("${at}: empty or unclosed C# fence.")
                continue
            }
            if ($full) { $counts.complete++ }
            elseif ($illustration) { $counts.illustrations++ }
            elseif ($example.kind -ceq '方法片段') { $counts.fragments++ }
            else {
                $problems.Add("${at}: missing **完整示例**, **方法片段** or **API 示意** before C# fence.")
                continue
            }

            # 只有明确标注的诊断示意可以包含故意写错的代码。其余未知或错用选项均报错。
            if ($illustration -and $example.options -ceq 'diagnostic') {
                $counts.diagnostic++
                continue
            }
            $source = $example.source
            $offset = $example.line
            $refs = @($available)
            $group = "single-$($example.line)"
            $seen = @{ member = $false; group = $false; refs = $false }
            foreach ($option in $example.options.Split(' ', [StringSplitOptions]::RemoveEmptyEntries)) {
                if ($option -cmatch '^refs=([\w.-]+(?:,[\w.-]+)*)$' -and !$seen.refs) {
                    $seen.refs = $true
                    $refs = $Matches[1].Split(',')
                } elseif ($full -and $option -cmatch '^group=([\w-]+)$' -and !$seen.group) {
                    $seen.group = $true
                    $group = 'group-' + $Matches[1]
                } elseif (!$full -and $option -ceq 'member' -and !$seen.member) {
                    $seen.member = $true
                } elseif ($full) {
                    $problems.Add("${at}: invalid or duplicate C# fence option.")
                } else {
                    $problems.Add("${at}: invalid C# fragment option.")
                }
            }
            foreach ($ref in $refs) {
                if (!$available.Contains($ref)) { $problems.Add("${at}: '$ref' not declared in the 程序集 row.") }
            }
            if ($full) {
                if (!$refs.Count) { $problems.Add("${at}: no declared references for complete example.") }
                $refs = @($refs | Sort-Object -CaseSensitive -Unique)
                if (!$groups.ContainsKey($group)) {
                    $groups[$group] = @{ path = $path; refs = $refs; blocks = [Collections.Generic.List[object]]::new() }
                    $programs.Add($groups[$group])
                } elseif (($groups[$group].refs -join ',') -cne ($refs -join ',')) {
                    $problems.Add("${at}: examples in one group need identical references.")
                }
            } else {
                if ($seen.member) {
                    $source = "class Example {`n$source`n}"
                } else {
                    $source = "class Example { void Run() {`n$source`n} }"
                }
                $offset--
            }

            $issues = Get-YLDocSyntaxErrors $source $path $offset $full $docParseOptions $docSyntaxCompiler
            foreach ($issue in @($issues | Sort-Object -Unique)) { $problems.Add($issue) }
            if ($full) {
                $groups[$group].blocks.Add(@{ line = $example.line; source = $example.source })
            }
        }
    }
    return @{ problems = $problems; counts = $counts; programs = $programs }
}
