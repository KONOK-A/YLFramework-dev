# 只处理面向使用者的入口。共享手册保持随包路径，汇总页按读取任务重新组织。
function Get-YLManualPath([string]$Path) {
    if ($Path -cnotmatch '^Packages/([^/]+)/Documentation~/(.+\.md)$') { return }
    $id=$Matches[1]; $leaf=$Matches[2]
    if ($id -cne 'com.kano.ylframework') {
        return 'Documentation/Manual/Extensions/' + $id.Substring('com.kano.ylframework.'.Length) + '/' + $leaf
    }
    switch -Regex ($leaf) {
        '^README.md$' { return 'Documentation/Manual/README.md' }
        '^(Installation|QuickStart)\.md$' { return "Documentation/GettingStarted/$leaf" }
        '^Architecture.md$' { return 'Documentation/Architecture/README.md' }
        '^CodingStyle.md$' { return 'Documentation/Architecture/CodingStyle.md' }
        '^Modules/(.+)$' {
            $module=$Matches[1]
            $area=switch -Regex ($module.Split('/')[0].Split('.')[0]) {
                '^UI$' { 'Core' }
                '^(Audio|Resource|Action|Http|Logging|Debugger)$' { 'Systems' }
                '^(Extensions|FSM|Grid|Json|Table|ZipTool|UIList|Dialog)$' { 'Utilities' }
                '^(Help|Editor|UIAuthoring)$' { 'Editor' }
                '^(AssemblyTool|Async|Attributes|Binding|Events|IOC|Pool|Serialization|Singleton|Timing|Update)$' { 'Foundation' }
                default { throw "Choose a guide section for $module" }
            }
            return "Documentation/Manual/$area/$module"
        }
        default { throw "Unmapped main-package page $leaf" }
    }
}

function Add-YLProductFrontPages($Packages,$Pages,$TemplateRoot) {
    $version=$Packages[0].version
    $rows=@(); $sampleRows=@()
    foreach ($p in $Packages) {
        $id=$p.id
        $index=Get-YLManualPath "Packages/$id/Documentation~/README.md"
        $deps=@($p.dependencies.Keys | Where-Object {$_ -like 'com.kano.*'} | ForEach-Object { "``$_``" }) -join '、'
        if (!$deps) { $deps='无' }
        if ($id -cne 'com.kano.ylframework') {
            $link=Get-YLProductRelative 'Documentation/README.md' $index
            $rows+="| [``$id``]($link) | $($p.manifest.displayName) | $deps |"
        }
        foreach ($sample in $p.manifest['samples']) {
            $purpose=switch ($sample.path) {
                'Samples~/BasicPanels' { '[打开窗口与验证会话](../Manual/Core/UI.md#打开第一个窗口)' }
                'Samples~/UIList' { '[滚动任务列表并体验背包删除确认](../Manual/Utilities/UIList.md#第一次运行)' }
                'Samples~/Dialog' { '[等待确认与取消结果](../Manual/Utilities/Dialog.md#第一次运行)' }
                'Samples~/PanelTransitions' { '[演示窗口过渡与可见性](../Manual/Core/UI.md#窗口过渡与可见性)' }
                'Samples~/ResourceStartup' { '[初始化资源服务并加载资产](../Manual/Systems/Resource/Authoring.md#运行资源样例)' }
                'Samples~/BasicUI' { '[切换语言和刷新 UI](../Manual/Extensions/localization/README.md#样例)' }
                'Samples~/DataAssetsExcel' { '[从工作簿创建配置](../Manual/Extensions/localization/README.md#样例)' }
                'Samples~/HybridCLR' { '[导入并启动热更新模块](../Manual/Extensions/hybridclr/README.md#导入并运行样例)' }
                default { throw "Add sample guidance for $($sample.path)" }
            }
            $sampleRows+="| [$($sample.displayName)](../../Packages/$id/$($sample.path)/) | ``$id`` | $purpose |"
        }
    }
    $head="| 包 ID | 名称 | 依赖的自有包 |`n| --- | --- | --- |`n"
    $templates=@{'CHANGELOG.md'='Changes';'Documentation/README.md'='Home';'Documentation/Samples/README.md'='Samples'}
    foreach($key in $templates.Keys){
        $body=[IO.File]::ReadAllText((Join-Path $TemplateRoot ($templates[$key]+'.md')))
        $table=$rows -join "`n"
        $Pages.Add($key,$body.Replace('{{version}}',$version).Replace('{{packages}}',$head+$table).Replace('{{samples}}',($sampleRows -join "`n")))
    }
}
