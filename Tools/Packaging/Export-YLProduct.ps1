#requires -Version 7.6
#requires -PSEdition Core
[CmdletBinding(DefaultParameterSetName='Export')]
param(
    [Parameter(Mandatory)][string] $Unity,
    [Parameter(Mandatory,ParameterSetName='Export')][string] $OutputRoot,
    [Parameter(Mandatory,ParameterSetName='Check')][switch] $CheckOnly
)

$ErrorActionPreference='Stop'
$repository=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$templates=Join-Path $PSScriptRoot 'Product'
. (Join-Path $PSScriptRoot 'Build-YLRegistryPackages.ps1')
. (Join-Path $PSScriptRoot '../Testing/Common/DocumentationExamples.ps1')
. (Join-Path $PSScriptRoot '../Testing/Common/DocumentationCompiler.ps1')
. (Join-Path $templates 'Pages.ps1')
. (Join-Path $templates 'Api.ps1')
. (Join-Path $templates 'Reader.ps1')

if (!$CheckOnly) {
    $OutputRoot=Get-YLTestPath $OutputRoot
    if ([IO.Path]::Exists($OutputRoot) -or ![IO.Directory]::Exists([IO.Path]::GetDirectoryName($OutputRoot)) -or
        $OutputRoot.StartsWith("$repository\",[StringComparison]::OrdinalIgnoreCase)) {
        throw 'Choose a new directory outside the development repository under an existing parent.'
    }
}

$utf8=[Text.UTF8Encoding]::new($false,$true)
$pipeline=New-YLProductMarkdownPipeline
$catalog=Read-YLPackageCatalog
$sources=@(Get-YLRegistryPackageSet (Join-Path $repository 'PackageSources') $catalog)
$guides=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$packages=@(New-YLProductPackageSet -Sources $sources -Catalog $catalog -Guides $guides)
$content=[Collections.Generic.Dictionary[string,byte[]]]::new([StringComparer]::Ordinal)
$pages=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$manuals=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$files=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach($package in $packages) {
    foreach ($file in $package.content.GetEnumerator()) {
        $rel="$($package.id)/$($file.Key)"
        $null=$files.Add("PackageSources/$rel")
        $content.Add("Packages/$rel",$file.Value)
    }
}
$content.Add('LICENSE',[IO.File]::ReadAllBytes((Join-Path $repository 'LICENSE')))
$content.Add('.gitattributes',$utf8.GetBytes("* text=auto eol=lf`nPackages/** -text`n*.dll binary`n"))
foreach($key in $guides.Keys) { $manuals.Add($key,(Get-YLManualPath $key)) }
foreach($key in $guides.Keys) {
    $target=$manuals[$key]
    $translated=Convert-YLProductLinks $key $target $guides[$key] $manuals $pipeline
    $homeLink=Get-YLProductRelative $target 'Documentation/README.md'
    $api=Get-YLProductRelative $target 'Documentation/API/README.md'
    $pages.Add($target,"[文档中心]($homeLink) · [API 参考]($api)`n`n$translated")
}
Add-YLProductFrontPages $packages $pages $templates
$apiStats=Add-YLProductApi $repository $Unity $catalog $files $content $pages
foreach($page in $pages.GetEnumerator()) {
    if ($page.Value -cmatch '\{\{(packages|samples|version)\}\}') {
        throw "Unconverted development reference: $($page.Key)"
    }
    $pages[$page.Key]=$page.Value.Replace("`r`n","`n").TrimEnd()+"`n"
    $content[$page.Key]=$utf8.GetBytes($pages[$page.Key])
}
# 只读引用包内页面，禁止由阅读器重新序列化已冻结的文件。
foreach ($key in $content.Keys) {
    if ($key.StartsWith('Packages/') -and $key.EndsWith('.md')) { $pages.Add($key,$utf8.GetString($content[$key])) }
}
$reader=New-YLProductReader $pages $content $pipeline $packages[0].version $apiStats $packages
$content.Add('Documentation/index.html',$utf8.GetBytes($reader.html))

# 校验完成后才创建目录，拒绝接管已有输出。只允许逐个创建新文件。
$paths=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach($file in $content.Keys){
    if ($file -match '(^|/)\.{1,2}(/|$)|[:\\]|^/' -or !$paths.Add($file)){ throw "Invalid product path: $file" }
}
if (!$CheckOnly) {
    $null=New-Item -ItemType Directory -Path $OutputRoot -ErrorAction Stop
    foreach($file in $content.GetEnumerator()) {
        $path=Get-YLTestPath (Join-Path $OutputRoot $file.Key)
        if (!$path.StartsWith("$OutputRoot\",[StringComparison]::OrdinalIgnoreCase)){throw "Path outside output: $path"}
        $null=[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
        $stream=[IO.File]::Open($path,'CreateNew','Write','None')
        try { $stream.Write($file.Value,0,$file.Value.Length) } finally { $stream.Dispose() }
    }
}
[pscustomobject]@{
    output=$OutputRoot;version=$packages[0].version;packages=$packages.Count;packageFiles=$files.Count
    manuals=$manuals.Count;links=$reader.links;files=$content.Count;api=$apiStats
} | ConvertTo-Json
