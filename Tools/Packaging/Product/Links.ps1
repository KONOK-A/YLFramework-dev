#requires -Version 7.6

function New-YLProductMarkdownPipeline {
    $null = ConvertFrom-Markdown -InputObject '# YL'
    $builder = [Markdig.MarkdownPipelineBuilder]::new()
    $null = [Markdig.MarkdownExtensions]::UsePipeTables($builder, $null)
    $null = [Markdig.MarkdownExtensions]::UsePreciseSourceLocation($builder)
    $null = [Markdig.MarkdownExtensions]::UseAutoIdentifiers($builder, 'GitHub')
    return $builder.Build()
}

function Get-YLProductRelative([string] $From, [string] $To) {
    $parent = [IO.Path]::GetDirectoryName($From)
    if (!$parent) { $parent = '.' }
    return [IO.Path]::GetRelativePath($parent, $To).Replace('\', '/')
}

# 同一链接有两个阅读位置。独立包不能依赖兄弟包的物理位置，汇总文档则能跳到另一包。
# 只替换 Markdig 识别的链接节点，普通段落、代码、标题和未涉及的 URL 保持原字节。
function Convert-YLProductLinks($Source, $Dest, $Text, $Map, $Pipeline, $Targets = $null) {
    $standalone = $Source -ceq $Dest
    $owner = $Source.Split('/')[1]
    $doc = [Markdig.Markdown]::Parse($Text, $Pipeline)
    $changes = [Collections.Generic.Dictionary[int,object]]::new()
    foreach ($link in [Markdig.Syntax.MarkdownObjectExtensions]::Descendants($doc)) {
        if ($link -isnot [Markdig.Syntax.Inlines.LinkInline]) { continue }
        $url = $link.Url
        if (!$url -or $url.StartsWith('#')) { continue }
        $pair = $url.Split('#', 2)
        $file = [uri]::UnescapeDataString($pair[0])
        $suffix = if ($pair.Length -eq 2) { '#' + $pair[1] } else { '' }
        $repositoryLink = $file.StartsWith('https://github.com/KONOK-A/YLFramework-dev/', [StringComparison]::OrdinalIgnoreCase)
        if ($repositoryLink) {
            $uri = [uri]$file
            $parts = $uri.AbsolutePath.TrimStart('/').Split('/', 6)
            if ($parts.Count -ne 6 -or $parts[2] -cnotin 'blob','tree' -or $parts[3] -cne 'main' -or $parts[4] -cne 'PackageSources') {
                throw "Unsupported development link in $Source at line $($link.Line + 1)"
            }
            $to = 'Packages/' + [uri]::UnescapeDataString($parts[5])
        } elseif ($url.StartsWith('https://') -or $url.StartsWith('http://') -or $url.StartsWith('mailto:')) {
            continue
        } else {
            $base = Join-Path $PSScriptRoot ([IO.Path]::GetDirectoryName($Source))
            $to = [IO.Path]::GetRelativePath($PSScriptRoot, [IO.Path]::GetFullPath($file, $base)).Replace('\','/')
        }
        if ($null -ne $Targets -and !$Targets.Contains($to.TrimEnd('/'))) {
            throw "Missing package link target in $Source at line $($link.Line + 1): $to"
        }
        if (!$to.StartsWith('Packages/', [StringComparison]::Ordinal)) {
            throw "Link outside product packages in $Source at line $($link.Line + 1)"
        }
        if ($standalone -and !$to.StartsWith("Packages/$owner/", [StringComparison]::Ordinal)) {
            if ($link.IsImage -or !$link.FirstChild) { throw "External package asset in $Source at line $($link.Line + 1)" }
            $span = $link.Span
            $start = $link.FirstChild.Span.Start
            $label = $Text.Substring($start, $link.LastChild.Span.End - $start + 1)
            $location = $to.Substring('Packages/'.Length) + $suffix
            $new = "$label (``$location``)"
            # 引用式链接的地址写在独立定义里。多个链接共用定义时只移除一次。
            if ($null -ne $link.Reference) {
                $definition = $link.Reference.Span
                $changes[$definition.Start] = @{ length = $definition.Length; value = '' }
            }
        } else {
            if ($standalone -and !$repositoryLink) { continue }
            if ($Map.ContainsKey($to)) { $to = $Map[$to] }
            $new = (Get-YLProductRelative $Dest $to).Replace(' ', '%20')
            if ($file.EndsWith('/') -and !$new.EndsWith('/')) { $new += '/' }
            $new += $suffix
            $span = $link.UrlSpan
        }
        if ($span.IsEmpty) { throw "Missing Markdown source span in $Source" }
        $changes[$span.Start] = @{ length = $span.Length; value = $new }
    }
    foreach ($offset in ($changes.Keys | Sort-Object -Descending)) {
        $Text = $Text.Remove($offset, $changes[$offset].length).Insert($offset, $changes[$offset].value)
    }
    return $Text
}
