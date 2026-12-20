# 使用现有文档编译器和已核对的包源码。只解析符号，不加载或执行产品程序集。
function Get-YLProductDoc($Symbol,$Compilation,$Visited) {
    $id=$getId.Invoke($Symbol,$null)
    if (!$id -or !$Visited.Add($id)) { return }
    $xml=$getDoc.Invoke($Symbol,$docArgs)
    if (!$xml) { return }
    $doc=([xml]$xml).DocumentElement
    if (!$doc) { return }
    foreach($link in $doc.SelectNodes('.//see|.//paramref|.//typeparamref|.//seealso')){
        if (!$link.InnerText) {
            $link.InnerText=($link.GetAttribute('name')+$link.GetAttribute('langword')+$link.GetAttribute('cref')) -replace '^[A-Z]:',''
        }
    }
    foreach ($inherit in $doc.SelectNodes('inheritdoc')) {
        if ($inherit.HasAttribute('path')) { continue }
        $parent=$null
        if ($inherit.HasAttribute('cref')) {
            $parent=[Microsoft.CodeAnalysis.DocumentationCommentId]::GetFirstSymbolForDeclarationId($inherit.GetAttribute('cref'),$Compilation)
        } elseif ($Symbol.Kind -eq 'NamedType') {
            $parent=$Symbol.BaseType
        } else {
            $parent=switch ($Symbol.Kind) {
                'Method' { $Symbol.OverriddenMethod }
                'Property' { $Symbol.OverriddenProperty }
                'Event' { $Symbol.OverriddenEvent }
            }
            if (!$parent) {
                foreach ($intf in $Symbol.ContainingType.AllInterfaces) {
                    foreach ($slot in $getMembers.Invoke($intf,$null)) {
                        if ($Symbol.Equals($Symbol.ContainingType.FindImplementationForInterfaceMember($slot))) {
                            $parent=$slot
                            break
                        }
                    }
                    if ($parent) { break }
                }
            }
        }
        if (!$parent) { continue }
        $base=Get-YLProductDoc $parent.OriginalDefinition $Compilation $Visited
        if (!$base) { continue }
        foreach ($node in $base.SelectNodes('summary|remarks|returns|value|param|typeparam|exception')) {
            $key=$node.LocalName
            foreach($attr in 'name','cref'){
                if ($node.HasAttribute($attr)) { $key+="[@$attr='$($node.GetAttribute($attr))']" }
            }
            if (!$doc.SelectSingleNode($key)) {
                $null=$doc.AppendChild($doc.OwnerDocument.ImportNode($node,$true))
            }
        }
    }
    return $doc
}

function Get-YLApiSignature($Symbol) {
    $sig=[Microsoft.CodeAnalysis.CSharp.SymbolDisplay]::ToDisplayString($Symbol,$format)
    if ($Symbol.Kind -ne 'NamedType') { return $sig }
    $access=if($Symbol.DeclaredAccessibility -eq 'Public'){'public'}elseif($Symbol.DeclaredAccessibility -eq 'Protected'){'protected'}else{'protected internal'}
    $modifier=if($Symbol.IsStatic){'static '}elseif($Symbol.TypeKind -eq 'Class' -and $Symbol.IsSealed){'sealed '}elseif($Symbol.TypeKind -eq 'Class' -and $Symbol.IsAbstract){'abstract '}else{''}
    $sig="$access $modifier$sig"
    $bases=@($Symbol.Interfaces)
    if ($Symbol.BaseType -and $Symbol.TypeKind -eq 'Class' -and $Symbol.BaseType.SpecialType -ne 'System_Object') {
        $bases=@($Symbol.BaseType)+$bases
    }
    if ($bases.Count) {
        $parts=$sig -split ' where ',2
        $sig=$parts[0]+' : '+(($bases | ForEach-Object {
            [Microsoft.CodeAnalysis.CSharp.SymbolDisplay]::ToDisplayString($_,[Microsoft.CodeAnalysis.SymbolDisplayFormat]::MinimallyQualifiedFormat)
        }) -join ', ')
        if ($parts.Count -gt 1) { $sig+=' where '+$parts[1] }
    }
    return $sig
}

function Add-YLApiDeclaration($Page,$Symbol,$Compilation) {
    $sig=Get-YLApiSignature $Symbol
    $null=$Page.AppendLine("`n``````csharp`n$sig`n```````n")
    $doc=Get-YLProductDoc $Symbol $Compilation ([Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal))
    if (!$doc -or !$doc.SelectSingleNode('summary')) {
        $stats.NoSummary++
        $null=$Page.AppendLine('> 当前源码未提供摘要。')
    }
    if (!$doc) { return }
    foreach($node in $doc.SelectNodes('summary|typeparam|param|returns|value|exception|remarks')){
        $text=[Net.WebUtility]::HtmlEncode(($node.InnerText.Trim() -replace '\s+',' ')).Replace('`','&#96;')
        if (!$text) { continue }
        $lead=switch ($node.LocalName) {
            'summary' { '' }
            'param' { "- 参数 ``$($node.GetAttribute('name'))``　" }
            'typeparam' { "- 类型参数 ``$($node.GetAttribute('name'))``　" }
            'returns' { '- **返回**　' }
            'value' { '- **取值**　' }
            'exception' { "- 异常 ``$($node.GetAttribute('cref') -replace '^T:','')``　" }
            'remarks' { "`n**说明**　" }
        }
        $null=$Page.AppendLine($lead+$text)
        if ($node.LocalName -eq 'summary') { $null=$Page.AppendLine() }
    }
}

function Add-YLProductApi($Repository,$Unity,$Catalog,$Files,$Content,$Pages) {
    $asm=Get-YLDocAssemblies $Catalog $Files {param($p) $utf8.GetString($Content[$p.Replace('PackageSources/','Packages/')])}
    $ctx=New-YLDocCompiler $Repository $Unity $asm $Files
    $ctx.readSource={param($root,$p) $utf8.GetString($Content[$p.Replace('PackageSources/','Packages/')])}
    $getMembers=[Microsoft.CodeAnalysis.INamespaceOrTypeSymbol].GetMethod('GetMembers',[type[]]@())
    $getId=[Microsoft.CodeAnalysis.ISymbol].GetMethod('GetDocumentationCommentId')
    $getDoc=[Microsoft.CodeAnalysis.ISymbol].GetMethod('GetDocumentationCommentXml')
    $docArgs=[object[]]@($null,$false,[Threading.CancellationToken]::None)
    $format=[Microsoft.CodeAnalysis.SymbolDisplayFormat]::new(
        'Omitted','NameAndContainingTypes','IncludeTypeParameters,IncludeTypeConstraints',
        'IncludeAccessibility,IncludeModifiers,IncludeType,IncludeParameters,IncludeRef,IncludeConstantValue',
        'NameAndSignature','Default','IncludeModifiers,IncludeType,IncludeName,IncludeDefaultValue',
        'ShowReadWriteDescriptor','None','IncludeTypeKeyword','UseSpecialTypes,EscapeKeywordIdentifiers,IncludeNullableReferenceTypeModifier'
    )
    $stats=[ordered]@{Assemblies=0;Types=0;Members=0;NoSummary=0}
    $root=[Text.StringBuilder]::new("# API 参考`n`n[文档中心](../README.md) · [使用手册](../Manual/README.md) · [离线搜索](../index.html)`n`n")
    $null=$root.AppendLine("当前索引按 Unity $($ctx.editor.version) 的 Windows 独立播放器和 Editor 编译条件生成，包含开发宿主启用的选装适配。仅列出各类型自行声明的公开成员和受保护成员。SDK、平台与宏的前置要求见[安装指南](../GettingStarted/Installation.md)。")
    foreach($package in $Catalog.packages) {
        $guide=Get-YLManualPath "Packages/$($package.id)/Documentation~/README.md"
        $guideLink=Get-YLProductRelative 'Documentation/API/README.md' $guide
        $null=$root.AppendLine("`n## $($package.id)`n`n[使用指南]($guideLink)`n")
        foreach($entry in $package.assemblies){
            $name=$entry.name
            if ($entry.path.StartsWith('Samples~/')) { continue }
            $stats.Assemblies++
            $compilation=(Resolve-YLDocReference $ctx $name (!$entry.player)).Compilation
            $types=[Collections.Generic.SortedDictionary[string,object]]::new([StringComparer]::Ordinal)
            $stack=[Collections.Generic.Stack[object]]::new()
            $stack.Push($compilation.Assembly.GlobalNamespace)
            while ($stack.Count) {
                $container=$stack.Pop()
                foreach ($s in $getMembers.Invoke($container,$null)){
                    if ($s.Kind -eq 'Namespace') { $stack.Push($s); continue }
                    if ($s.Kind -ne 'NamedType' -or $s.IsImplicitlyDeclared -or
                        $s.DeclaredAccessibility -notin 'Public','Protected','ProtectedOrInternal') { continue }
                    if ($s.Locations[0].SourceTree.FilePath.Contains('/ICSharpCode.SharpZipLib/')) { continue }
                    $types.Add($getId.Invoke($s,$null).Substring(2),$s)
                    $stack.Push($s)
                }
            }
            $pagePath="Documentation/API/$name/README.md"
            $guideLink=Get-YLProductRelative $pagePath $guide
            $mode=if ($entry.player) { 'Runtime' } else { 'Editor' }
            $index=[Text.StringBuilder]::new("# $name`n`n[全部程序集](../README.md) · [随包指南]($guideLink)`n`n$mode · $($types.Count) 个对外类型`n`n")
            $null=$root.AppendLine("- [$name]($name/README.md)　$mode · $($types.Count) 个类型")
            if (!$types.Count) { $null=$index.AppendLine('此程序集在当前配置下没有对外声明的类型。') }
            foreach ($pair in $types.GetEnumerator()) {
                $stats.Types++
                $t=$pair.Value; $id=$pair.Key
                $leaf=$id.Replace('`','-')+'.md'
                $source=$t.Locations[0].SourceTree.FilePath.Replace('PackageSources/','Packages/')
                $src=Get-YLProductRelative $pagePath $source
                $qualified=[Microsoft.CodeAnalysis.CSharp.SymbolDisplay]::ToDisplayString($t,[Microsoft.CodeAnalysis.SymbolDisplayFormat]::CSharpErrorMessageFormat)
                $null=$index.AppendLine("- [``$qualified``]($leaf)")
                $page=[Text.StringBuilder]::new("# $($t.Name)`n`n[$name](README.md) · [使用指南]($guideLink) · [查看声明]($src)`n`n``$qualified`` · $mode`n")
                Add-YLApiDeclaration $page $t $compilation
                $members=@(foreach($s in $getMembers.Invoke($t,$null)){
                    if ($s.Kind -eq 'NamedType' -or $s.IsImplicitlyDeclared -or
                        $s.DeclaredAccessibility -notin 'Public','Protected','ProtectedOrInternal') {continue}
                    if ($s.Kind -eq 'Method' -and $s.MethodKind -notin 'Constructor','Ordinary','UserDefinedOperator','Conversion'){continue}
                    $s
                })
                foreach($m in ($members|Sort-Object Name,{$getId.Invoke($_,$null)} -CaseSensitive)) {
                    $stats.Members++
                    $title=if ($m.Name -ceq '.ctor') { $t.Name } else { $m.Name }
                    $null=$page.AppendLine("`n## $title")
                    Add-YLApiDeclaration $page $m $compilation
                }
                $Pages.Add("Documentation/API/$name/$leaf",$page.ToString())
            }
            $Pages.Add($pagePath,$index.ToString())
        }
    }
    $Pages.Add('Documentation/API/README.md',$root.ToString())
    return $stats
}
