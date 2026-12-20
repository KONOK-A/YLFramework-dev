# 同一份 Markdown 同时用于 Git 仓库阅读、目标校验和单文件离线预览。
function New-YLProductReader($Pages,$Content,$Pipeline,$Version,$Stats,$Packages) {
    $documents=[ordered]@{}
    $anchors=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    $links=[Collections.Generic.List[object]]::new()
    $targets=[Collections.Generic.HashSet[string]]::new([string[]]$Content.Keys,[StringComparer]::Ordinal)
    $null=$targets.Add('Documentation/index.html')
    foreach ($path in $Content.Keys) {
        $dir=[IO.Path]::GetDirectoryName($path)
        while ($dir) {
            if (!$targets.Add($dir.Replace('\','/'))) { break }
            $dir=[IO.Path]::GetDirectoryName($dir)
        }
    }
    foreach($path in ($Pages.Keys | Sort-Object -CaseSensitive)) {
        $body=$Pages[$path]
        $doc=[Markdig.Markdown]::Parse($body,$Pipeline)
        $ids=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $anchors.Add($path,$ids)
        foreach($m in [regex]::Matches($body,'<a (?:id|name)="([^"]+)"')) { $null=$ids.Add($m.Groups[1].Value) }
        foreach($part in [Markdig.Syntax.MarkdownObjectExtensions]::Descendants($doc)) {
            if ($part -is [Markdig.Syntax.HeadingBlock]) {
                $null=$ids.Add([Markdig.Renderers.Html.HtmlAttributesExtensions]::GetAttributes($part).Id)
            } elseif ($part -is [Markdig.Syntax.Inlines.LinkInline]) {
                $url=$part.Url
                if ($url -match '^(https?://|mailto:)') {continue}
                $split=$url.Split('#',2)
                $target=$path
                if ($split[0]) {
                    $dest=Join-Path $repository ([IO.Path]::GetDirectoryName($path)) ([uri]::UnescapeDataString($split[0]))
                    $target=[IO.Path]::GetRelativePath($repository,$dest).Replace('\','/').TrimEnd('/')
                }
                $links.Add(@{page=$path;target=$target;url=$url;anchor=[uri]::UnescapeDataString([string]$split[1])})
            }
        }
        if (!$path.EndsWith('/LICENSE.md')) {
            $title=[regex]::Match($body,'(?m)^# (.+)$').Groups[1].Value.Trim()
            $documents[$path]=[ordered]@{html=[Markdig.Markdown]::ToHtml($doc,$Pipeline);title=$title}
        }
    }
    $issues=@(foreach($l in $links) {
        if (!$targets.Contains($l.target) -or ($l.anchor -and $anchors.ContainsKey($l.target) -and !$anchors[$l.target].Contains($l.anchor))) {
            "$($l.page) => $($l.url)"
        }
    })
    if ($issues.Count) {throw "$($issues.Count) invalid product links: `n$(($issues | Select-Object -First 15) -join "`n")"}
    $payload=ConvertTo-Json -InputObject $documents -Depth 5 -Compress
    $shell=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Reader.html'))
    $shell=$shell.Replace('{{packages}}',[string]$Packages.Count).Replace('{{samples}}',[string]@($Packages.manifest.samples | Where-Object { $_ }).Count)
    $html=$shell.Replace('{{version}}',$Version).Replace('{{types}}',[string]$Stats.Types).Replace('/*PAGES*/',$payload.Replace('<','\u003c'))
    return @{html=$html;links=$links.Count}
}
