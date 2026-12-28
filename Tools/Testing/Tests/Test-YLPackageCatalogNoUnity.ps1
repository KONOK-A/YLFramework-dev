#requires -Version 7.6
#requires -PSEdition Core
[CmdletBinding()]
param([string] $TemporaryRoot = [IO.Path]::GetTempPath())
Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../../../Tools/Packaging/Build-YLRegistryPackages.ps1')
. (Join-Path $PSScriptRoot '../Common/Packages.ps1')
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$catalogPath = Join-Path $repository 'Tools/Packaging/PackageCatalog.json'
if (-not [IO.File]::Exists($catalogPath)) { throw 'RED: PackageCatalog is missing; package ownership is still hard-coded.' }
$parent = Get-YLTestPath $TemporaryRoot
if (-not [IO.Directory]::Exists($parent)) { throw 'TemporaryRoot must exist.' }
$root = Join-Path $parent ('yl-catalog-' + [Guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($root)
$checks = 0
$failures = [Collections.Generic.List[string]]::new()
function Check([bool] $Condition, [string] $Message) { if (-not $Condition) { throw $Message } }
function Reject([scriptblock] $Action, [string] $Pattern) {
    try { $null = & $Action } catch {
        if ($_.Exception -is [Management.Automation.CommandNotFoundException] -or $_.Exception.Message -notmatch $Pattern) { throw }
        return
    }
    throw "Expected rejection: $Pattern"
}
function Case([string] $Name, [scriptblock] $Body) {
    $script:checks++
    try { & $Body; "PASS: $Name" } catch { $failures.Add("${Name}: $($_.Exception.Message)"); "FAIL: ${Name}: $($_.Exception.Message)" }
}
function Clone([object] $Value) { return ,(ConvertFrom-Json -InputObject (ConvertTo-Json -InputObject $Value -Depth 40) -AsHashtable -NoEnumerate) }
function Bytes([string] $Text) { return ,([Text.Encoding]::UTF8.GetBytes($Text)) }
function Asset([Collections.Generic.Dictionary[string, byte[]]] $Contents, [string] $Path, [string] $Text) {
    $Contents.Add($Path, (Bytes $Text))
    $Contents.Add($Path + '.meta', (Bytes ("fileFormatVersion: 2`nguid: " + [Guid]::NewGuid().ToString('N') + "`n")))
}
function Fixture([string] $Id) {
    $contents = [Collections.Generic.Dictionary[string, byte[]]]::new([StringComparer]::Ordinal)
    $manifest = @{ name = $Id; version = '0.1.0-preview.1'; displayName = 'Catalog Probe'; description = 'Test-only optional package';
        unity = '2022.3'; unityRelease = '62f3'; license = 'MIT'; author = @{ name = 'Fixture' };
        repository = @{ type = 'git'; url = 'https://github.com/KONOK-A/YLFramework.git'; directory = "Packages/$Id" };
        files = @('package.json', 'package.json.meta', 'README.md', 'README.md.meta', 'LICENSE.md', 'LICENSE.md.meta', 'Runtime', 'Runtime.meta');
        dependencies = @{ 'com.kano.ylframework' = '0.1.0-preview.1' } }
    Asset $contents 'package.json' (ConvertTo-Json -InputObject $manifest -Depth 15)
    Asset $contents 'README.md' 'Test-only package, never a maintained product.'
    Asset $contents 'LICENSE.md' 'MIT License'
    $contents.Add('Runtime.meta', (Bytes ("fileFormatVersion: 2`nguid: " + [Guid]::NewGuid().ToString('N') + "`nfolderAsset: yes`n")))
    Asset $contents 'Runtime/YLFramework.CatalogProbe.asmdef' '{"name":"YLFramework.CatalogProbe","references":["YLFramework.Runtime"],"includePlatforms":[],"excludePlatforms":[],"defineConstraints":[],"versionDefines":[]}'
    Asset $contents 'Runtime/Probe.cs' 'namespace CatalogFixture { public sealed class Probe {} }'
    return ,$contents
}
try {
    $catalog = Read-YLPackageCatalog
    Case 'Overlap has its own Runtime and Editor and no reverse main dependency' {
        $entry = @($catalog.packages | Where-Object id -CEQ 'com.kano.ylframework.overlap')
        Check ($entry.Count -eq 1 -and $entry[0].assemblies.Count -eq 2) 'Overlap has not moved into its one independent installation unit.'
        Check (($entry[0].assemblies.name -join ',') -ceq 'YLFramework.Overlap,YLFramework.Overlap.Editor') 'The original Runtime and Editor owners must both move explicitly.'
        $closure = @(Get-YLUpmPackages -Repository $repository -Ids @('com.kano.ylframework.overlap') -Catalog $catalog)
        Check (($closure.id -join ',') -ceq 'com.kano.ylframework,com.kano.ylframework.overlap') 'Overlap must not install gameplay, movement2d or another feature.'
        Check (-not [IO.Directory]::Exists((Join-Path $repository 'PackageSources/com.kano.ylframework/Runtime/Utilities/Overlap'))) 'The old main path must not keep a duplicate implementation.'
    }
    Case 'RedDots owns the original path core with only its declared main dependency' {
        $entry = @($catalog.packages | Where-Object id -CEQ 'com.kano.ylframework.reddot')
        Check ($entry.Count -eq 1) 'The original RedDots runtime still has no independent package owner.'
        $core = @($entry[0].assemblies | Where-Object name -CEQ 'YLFramework.RedDots')
        $adapter = @($entry[0].assemblies | Where-Object name -CEQ 'YLFramework.RedDots.Save')
        $editor = @($entry[0].assemblies | Where-Object name -CEQ 'YLFramework.RedDots.Editor')
        Check ($entry[0].assemblies.Count -eq 3 -and $core.Count -eq 1 -and $adapter.Count -eq 1 -and $editor.Count -eq 1) 'RedDots must have exactly one core, its explicitly gated Save adapter and its read-only Editor, not arbitrary extra assemblies.'
        Check ($core[0].path -ceq 'Runtime/YLFramework.RedDots.asmdef' -and $core[0].defineConstraints.Count -eq 0 -and
            $core[0].versionDefines.Count -eq 0 -and $core[0].player) 'The original core must remain unconditional.'
        Check ($editor[0].path -ceq 'Editor/YLFramework.RedDots.Editor.asmdef' -and -not $editor[0].player -and
            $editor[0].defineConstraints.Count -eq 0 -and $editor[0].versionDefines.Count -eq 0) 'Only the declared diagnostic Editor may supplement the core and adapter.'
        $editorDefinition = Read-YLPackageEvidenceJson (Join-Path $repository ('PackageSources/com.kano.ylframework.reddot/' + $editor[0].path))
        Check ($editorDefinition.name -ceq 'YLFramework.RedDots.Editor' -and
            ($editorDefinition.references -join ',') -ceq 'YLFramework.RedDots,YLFramework.Editor' -and
            ($editorDefinition.includePlatforms -join ',') -ceq 'Editor' -and $editorDefinition.excludePlatforms.Count -eq 0 -and
            $editorDefinition.overrideReferences -and $editorDefinition.precompiledReferences.Count -eq 0 -and
            $editorDefinition.defineConstraints.Count -eq 0 -and $editorDefinition.versionDefines.Count -eq 0) 'Diagnostics must be Editor-only with just RedDots and the main Editor, without Save, plugins or defines.'
        Check ($adapter[0].path -ceq 'Runtime/Integration/Save/YLFramework.RedDots.Save.asmdef' -and
            ($adapter[0].defineConstraints -join ',') -ceq 'YL_SAVE_PACKAGE' -and $adapter[0].versionDefines.Count -eq 1 -and
            $adapter[0].versionDefines[0].name -ceq 'com.kano.ylframework.save' -and
            $adapter[0].versionDefines[0].expression -ceq '0.0.0' -and
            $adapter[0].versionDefines[0].define -ceq 'YL_SAVE_PACKAGE') 'Only the actual Save package may enable the adapter.'
        $adapterDefinition = Read-YLPackageEvidenceJson (Join-Path $repository ('PackageSources/com.kano.ylframework.reddot/' + $adapter[0].path))
        Check (($adapterDefinition.references -join ',') -ceq 'YLFramework.RedDots,YLFramework.Save' -and
            $adapterDefinition.overrideReferences -and $adapterDefinition.precompiledReferences.Count -eq 0 -and
            ($adapterDefinition.defineConstraints -join ',') -ceq 'YL_SAVE_PACKAGE' -and
            $adapterDefinition.versionDefines.Count -eq 1 -and
            $adapterDefinition.versionDefines[0].name -ceq 'com.kano.ylframework.save' -and
            $adapterDefinition.versionDefines[0].expression -ceq '0.0.0' -and
            $adapterDefinition.versionDefines[0].define -ceq 'YL_SAVE_PACKAGE') 'The maintained adapter must use only its explicit core/Save references and version gate, not implicit JSON or a global define.'
        $packages = @(Get-YLUpmPackages -Repository $repository -Ids @('com.kano.ylframework.reddot') -Catalog $catalog)
        Check (($packages.id -join ',') -ceq 'com.kano.ylframework,com.kano.ylframework.reddot') 'RedDots core must not force-install Save or another feature.'
        Check (-not [IO.Directory]::Exists((Join-Path $repository 'PackageSources/com.kano.ylframework/Runtime/Systems/Reddot'))) 'The main product must not retain a duplicate RedDots implementation.'
    }
    Case 'Action owns the original DOTween adapter without a separate installation unit or SDK dependency' {
        Check (@($catalog.packages | Where-Object id -CEQ 'com.kano.ylframework.dotween').Count -eq 0) 'The retired DOTween package is still an installation unit.'
        $main = @($catalog.packages | Where-Object id -CEQ 'com.kano.ylframework')[0]
        $adapter = @($main.assemblies | Where-Object name -CEQ 'YLFramework.Actions.DOTween')
        Check ($adapter.Count -eq 1 -and $adapter[0].path -ceq 'Runtime/Systems/Action/Integration/DOTween/YLFramework.Actions.DOTween.asmdef') 'Action must own the unchanged optional adapter assembly.'
        $manifest = Read-YLPackageEvidenceJson (Join-Path $repository 'PackageSources/com.kano.ylframework/package.json')
        Check (@($manifest.dependencies.Keys | Where-Object { $_ -match '(?i)dotween|demigiant' }).Count -eq 0) 'The main package must not install a vendor SDK or retired adapter package.'
        Check (-not [IO.Directory]::Exists((Join-Path $repository 'PackageSources/com.kano.ylframework.dotween'))) 'The unpublished adapter package must not remain as an empty shell.'
    }
    Case 'Excel is one authoring package with a Gameplay-conditional adapter and no retired package identity' {
        Check (@($catalog.packages | Where-Object id -CEQ 'com.kano.ylframework.domain-excel').Count -eq 0) 'The retired DomainExcel package is still advertised as an installation unit.'
        Check (-not [IO.Directory]::Exists((Join-Path $repository 'PackageSources/com.kano.ylframework.domain-excel'))) 'The unpublished DomainExcel package must not remain as an empty compatibility shell.'
        $root = Join-Path $repository 'PackageSources/com.kano.ylframework.excel'
        $manifest = Read-YLPackageEvidenceJson (Join-Path $root 'package.json')
        Check ($manifest.dependencies['com.kano.ylframework.data-assets'] -ceq '0.1.0-preview.1' -and
            -not $manifest.dependencies.Contains('com.kano.ylframework.gameplay')) 'Generic Excel must use DataAssets without forcing Gameplay.'
        $packages = @(Get-YLUpmPackages -Repository $repository -Ids @('com.kano.ylframework.excel') -Catalog $catalog)
        Check (($packages.id -join ',') -ceq 'com.kano.ylframework,com.kano.ylframework.data-assets,com.kano.ylframework.excel') 'Excel must install without Gameplay, Localization or any other feature.'
        $editor = Read-YLPackageEvidenceJson (Join-Path $root 'Editor/YLFramework.Excel.Editor.asmdef')
        Check ($editor.name -ceq 'YLFramework.Excel.Editor' -and
            ($editor.references -join ',') -ceq 'YLFramework.Runtime,YLFramework.Editor,YLFramework.DataAssets,YLFramework.DataAssets.Editor' -and
            ($editor.includePlatforms -join ',') -ceq 'Editor' -and $editor.excludePlatforms.Count -eq 0 -and
            $editor.overrideReferences -and ($editor.precompiledReferences -join ',') -ceq 'MiniExcel.dll,Newtonsoft.Json.dll' -and
            $editor.defineConstraints.Count -eq 0 -and $editor.versionDefines.Count -eq 0) 'Generic Excel must use only the main and DataAssets assemblies, MiniExcel and Json.NET, without a feature gate.'
        $adapter = Read-YLPackageEvidenceJson (Join-Path $root 'Editor/Gameplay/YLFramework.Domain.Excel.Editor.asmdef')
        Check ($adapter.name -ceq 'YLFramework.Domain.Excel.Editor' -and ($adapter.includePlatforms -join ',') -ceq 'Editor' -and
            ($adapter.defineConstraints -join ',') -ceq 'YL_GAMEPLAY_PACKAGE' -and $adapter.versionDefines.Count -eq 1 -and
            $adapter.versionDefines[0].name -ceq 'com.kano.ylframework.gameplay' -and $adapter.versionDefines[0].define -ceq 'YL_GAMEPLAY_PACKAGE') 'The original adapter assembly must be enabled only by the actual Gameplay package version define.'
        $memory = Join-Path $root 'Editor/DataAssetsWorkbookMemory.cs'
        Check ([IO.File]::Exists($memory) -and [IO.File]::ReadAllText($memory).Contains('YLFramework.DataAssets.LastWorkbook.')) 'Workbook memory must move to Excel without resetting its existing EditorPrefs keys.'
        Check (-not [IO.File]::ReadAllText((Join-Path $repository 'PackageSources/com.kano.ylframework.data-assets/Editor/Systems/DataAssets/ScriptableObjectConfigsInspector.cs')).Contains('DataAssetsWorkbookMemory')) 'The ordinary DataAssets Inspector must not call an optional Excel owner.'
    }
    Case 'Gameplay owns four independent runtimes and its shared Editor without an Excel dependency' {
        $gameplay = @($catalog.packages | Where-Object id -CEQ 'com.kano.ylframework.gameplay')
        Check ($gameplay.Count -eq 1) 'The complete Gameplay installation unit is missing from the maintained catalog.'
        $root = Join-Path $repository 'PackageSources/com.kano.ylframework.gameplay'
        $manifest = Read-YLPackageEvidenceJson (Join-Path $root 'package.json')
        Check ($manifest.dependencies.Count -eq 3 -and $manifest.dependencies['com.kano.ylframework'] -ceq '0.1.0-preview.1' -and
            $manifest.dependencies['com.unity.addressables'] -ceq '1.29.0' -and $manifest.dependencies['com.unity.nuget.newtonsoft-json'] -ceq '3.2.1') 'Gameplay must declare its main, Addressables and Newtonsoft dependencies only.'
        foreach ($domain in @('Skill', 'Buff', 'Mission', 'Equipment')) {
            $runtime = Read-YLPackageEvidenceJson (Join-Path $root "Runtime/$domain/YLFramework.$domain.asmdef")
            Check ($runtime.name -ceq "YLFramework.$domain" -and ($runtime.references -join ',') -ceq 'YLFramework.Runtime' -and $runtime.overrideReferences) "$domain must reference only the main runtime and explicitly declare any precompiled dependencies."
            $expected = if ($domain -cin @('Buff', 'Mission')) { 'Newtonsoft.Json.dll' } else { '' }
            Check (($runtime.precompiledReferences -join ',') -ceq $expected) "$domain must declare only its actual JSON binary consumption."
        }
        $editor = Read-YLPackageEvidenceJson (Join-Path $root 'Editor/YLFramework.Gameplay.Editor.asmdef')
        Check ($editor.name -ceq 'YLFramework.Gameplay.Editor' -and ($editor.includePlatforms -join ',') -ceq 'Editor' -and
            ($editor.references -join ',') -ceq 'YLFramework.Runtime,YLFramework.Editor,YLFramework.Skill,YLFramework.Buff,YLFramework.Mission,YLFramework.Equipment,Unity.Addressables.Editor' -and
            ($editor.precompiledReferences -join ',') -ceq 'Newtonsoft.Json.dll') 'Gameplay authoring must own all four domains, shared helpers and its actual clipboard JSON binary consumption.'
        $adapter = Read-YLPackageEvidenceJson (Join-Path $repository 'PackageSources/com.kano.ylframework.excel/Editor/Gameplay/YLFramework.Domain.Excel.Editor.asmdef')
        Check (@($adapter.references) -ccontains 'YLFramework.Gameplay.Editor') 'The optional ExcelGameplay authoring consumer must declare its real Gameplay Editor dependency.'
    }
    Case 'HybridCLR source approval and both assembly version defines retain the explicit supported SDK gate' {
        $approval = Read-YLPackageEvidenceJson (Join-Path $repository 'PackageSources/com.kano.ylframework.hybridclr/Dependencies.json')
        Check ($approval.package.name -ceq 'com.code-philosophy.hybridclr' -and $approval.package.version -ceq '9.0.3') 'The existing approval must retain the explicitly supported SDK identity and version.'
        foreach ($path in @('Runtime/YLFramework.HybridCLR.asmdef', 'Editor/YLFramework.HybridCLR.Editor.asmdef')) {
            $definition = Read-YLPackageEvidenceJson (Join-Path $repository "PackageSources/com.kano.ylframework.hybridclr/$path")
            $sdkConditions = @($definition.versionDefines | Where-Object name -CEQ $approval.package.name)
            $expectedCount = if ($path.StartsWith('Editor/', [StringComparison]::Ordinal)) { 2 } else { 1 }
            if ($path -ceq 'Editor/YLFramework.HybridCLR.Editor.asmdef') {
                Check (($definition.references -join ',') -ceq 'YLFramework.Runtime,YLFramework.Editor,YLFramework.HybridCLR,HybridCLR.Editor,Unity.Addressables,Unity.Addressables.Editor,Unity.ResourceManager' -and
                    ($definition.includePlatforms -join ',') -ceq 'Editor' -and $definition.excludePlatforms.Count -eq 0 -and
                    -not $definition.autoReferenced -and $definition.overrideReferences -and
                    ($definition.precompiledReferences -join ',') -ceq 'Newtonsoft.Json.dll,dnlib.dll') 'HybridCLR Editor must retain its explicit SDK and Addressables references and isolated plugins.'
            }
            Check ($definition.versionDefines.Count -eq $expectedCount -and $sdkConditions.Count -eq 1 -and
                $sdkConditions[0].expression -ceq '[9.0.3,9.0.4)' -and
                $sdkConditions[0].define -ceq 'YL_HYBRIDCLR_9_0_3' -and
                ($definition.defineConstraints -join ',') -ceq 'YL_HYBRIDCLR_9_0_3') 'Runtime and Editor must agree with the approved explicit SDK gate, not any later SDK version.'
        }
    }
    Case 'Movement2D owns two independent runtimes and one Editor with explicit physics dependency' {
        $movement = @($catalog.packages | Where-Object id -CEQ 'com.kano.ylframework.movement2d')
        Check ($movement.Count -eq 1) 'The combined movement2d package is missing from the maintained catalog.'
        $root = Join-Path $repository 'PackageSources/com.kano.ylframework.movement2d'
        $manifest = Read-YLPackageEvidenceJson (Join-Path $root 'package.json')
        Check ($manifest.dependencies.Count -eq 2 -and $manifest.dependencies['com.kano.ylframework'] -ceq '0.1.0-preview.1' -and
            $manifest.dependencies['com.unity.modules.physics2d'] -ceq '1.0.0') 'Movement2D must declare its real main and physics2d dependencies.'
        $character = Read-YLPackageEvidenceJson (Join-Path $root 'Runtime/Utilities/CharacterController2D/YLFramework.Character2D.asmdef')
        $platform = Read-YLPackageEvidenceJson (Join-Path $root 'Runtime/Utilities/MoveablePlatform/YLFramework.Platform2D.asmdef')
        Check ($character.name -ceq 'YLFramework.Character2D' -and ($character.references -join ',') -ceq 'YLFramework.Runtime') 'Character2D must not depend on Platform2D or another optional runtime.'
        Check ($platform.name -ceq 'YLFramework.Platform2D' -and ($platform.references -join ',') -ceq 'YLFramework.Runtime') 'Platform2D must not depend on Character2D or another optional runtime.'
        $editor = Read-YLPackageEvidenceJson (Join-Path $root 'Editor/YLFramework.Movement2D.Editor.asmdef')
        Check ($editor.name -ceq 'YLFramework.Movement2D.Editor' -and ($editor.includePlatforms -join ',') -ceq 'Editor' -and
            ($editor.references -join ',') -ceq 'YLFramework.Character2D,YLFramework.Platform2D,YLFramework.Editor') 'The common movement Editor must reference both independent runtimes and its actual common Editor dependency.'
    }
    Case 'Configured FSM owns its Runtime, Editor, template and stylesheet without the lightweight FSM' {
        $fsm = @($catalog.packages | Where-Object id -CEQ 'com.kano.ylframework.state-machine')
        Check ($fsm.Count -eq 1) 'The configured FSM package is missing from the maintained catalog.'
        $root = Join-Path $repository 'PackageSources/com.kano.ylframework.state-machine'
        $manifest = Read-YLPackageEvidenceJson (Join-Path $root 'package.json')
        Check ($manifest.dependencies.Count -eq 1 -and $manifest.dependencies['com.kano.ylframework'] -ceq '0.1.0-preview.1') 'The FSM package must declare its actual main-package dependency only.'
        $runtime = Read-YLPackageEvidenceJson (Join-Path $root 'Runtime/YLFramework.StateMachine.asmdef')
        $editor = Read-YLPackageEvidenceJson (Join-Path $root 'Editor/YLFramework.StateMachine.Editor.asmdef')
        Check ($runtime.name -ceq 'YLFramework.StateMachine' -and ($runtime.references -join ',') -ceq 'YLFramework.Runtime') 'Configured FSM runtime dependency is not explicit.'
        Check ($editor.name -ceq 'YLFramework.StateMachine.Editor' -and ($editor.includePlatforms -join ',') -ceq 'Editor' -and
            ($editor.references -join ',') -ceq 'YLFramework.StateMachine,YLFramework.Editor') 'FSM Editor must declare its configured runtime and actual package-path helper owner.'
        Check ([IO.File]::ReadAllText((Join-Path $root 'Editor/Systems/StateMachine/Template/FSMStateTemplate.txt.meta')).Contains('497ab7439af8a164a8a4dc6315fde458')) 'The existing state template GUID changed.'
        Check ([IO.File]::ReadAllText((Join-Path $root 'Editor/Systems/StateMachine/Styles/FSMGraph.uss.meta')).Contains('182916d1698abe740874ab8495e1b2b8')) 'The existing graph stylesheet GUID changed.'
        Check ([IO.Directory]::Exists((Join-Path $repository 'PackageSources/com.kano.ylframework/Runtime/Utilities/FSM')) -and
            -not [IO.Directory]::Exists((Join-Path $root 'Runtime/Utilities/FSM'))) 'The unrelated lightweight FSM moved with the configured FSM.'
    }
    Case 'Save is a real standalone package with explicit Newtonsoft and no main-package dependency' {
        $save = @($catalog.packages | Where-Object id -CEQ 'com.kano.ylframework.save')
        Check ($save.Count -eq 1) 'The Save package is missing from the maintained catalog.'
        $manifest = Read-YLPackageEvidenceJson (Join-Path $repository 'PackageSources/com.kano.ylframework.save/package.json')
        Check ($manifest.dependencies.Count -eq 1 -and $manifest.dependencies['com.unity.nuget.newtonsoft-json'] -ceq '3.2.1') 'Save must declare Newtonsoft directly, not inherit it from the main package.'
        $definition = Read-YLPackageEvidenceJson (Join-Path $repository 'PackageSources/com.kano.ylframework.save/Runtime/YLFramework.Save.asmdef')
        Check ($definition.name -ceq 'YLFramework.Save' -and $definition.references.Count -eq 0) 'Save acquired an implicit framework assembly dependency.'
        Check (($definition.precompiledReferences -join ',') -ceq 'Newtonsoft.Json.dll') 'Save must explicitly reference its actual JSON binary.'
    }
    $id = 'com.kano.ylframework.catalog-probe'
    $entry = @{ id = $id; assemblies = @(@{ name = 'YLFramework.CatalogProbe'; path = 'Runtime/YLFramework.CatalogProbe.asmdef';
        player = $true; defineConstraints = @(); versionDefines = @() }); requiredFiles = @('Runtime/Probe.cs'); samples = @() }
    $extended = Clone $catalog
    $extended.packages += $entry
    $contents = Fixture $id
    Case 'PackageCatalogRejectsUnknownOrPartialPayload: an unlisted package is refused' {
        Reject { Get-YLRegistryPayload -Contents $contents } 'identity|catalog|Unknown'
    }
    Case 'A declared additional package receives the complete payload audit' {
        $payload = Get-YLRegistryPayload -Contents $contents -Catalog $extended
        Check ($payload.id -ceq $id -and $payload.assemblies.Count -eq 1) 'The extra declared package was not audited.'
        Check (($payload.assemblies[0].sources -join ',') -ceq 'Runtime/Probe.cs') 'The declared assembly did not own its exact source set.'
        $mainGuid = @((Get-YLRegistryPackageSet -Root (Join-Path $repository 'PackageSources'))[0].guids.Keys)[0]
        $meta = $contents['Runtime/Probe.cs.meta']
        try {
            $contents['Runtime/Probe.cs.meta'] = Bytes "fileFormatVersion: 2`nguid: $mainGuid`n"
            $duplicate = Get-YLRegistryPayload -Contents $contents -Catalog $extended
            $batch = @(Get-YLRegistryPackageSet -Root (Join-Path $repository 'PackageSources')) + @($duplicate)
            Reject { Assert-YLRegistryPackageBatch -Packages $batch -Catalog $extended } 'GUID'
        } finally { $contents['Runtime/Probe.cs.meta'] = $meta }
    }
    foreach ($path in @('LICENSE.md', 'Runtime/Probe.cs', 'Runtime/Probe.cs.meta', 'Runtime/YLFramework.CatalogProbe.asmdef')) {
        Case "A newly declared package cannot omit $path" {
            $bytes = $contents[$path]
            try { $null = $contents.Remove($path); Reject { Get-YLRegistryPayload -Contents $contents -Catalog $extended } 'Missing|required|payload|assembly|source|Orphan' }
            finally { $contents[$path] = $bytes }
        }
    }
    foreach ($path in @('Runtime/Tests/Hidden.cs', 'Runtime/DOTween.dll', 'Runtime/SDK/Vendor.cs', 'Runtime/Extra.asmdef')) {
        Case "A newly declared package cannot hide $path" {
            Asset $contents $path $(if ($path.EndsWith('.asmdef')) { '{"name":"Unlisted.Assembly"}' } else { '// unapproved input' })
            try { Reject { Get-YLRegistryPayload -Contents $contents -Catalog $extended } 'Forbidden|unapproved|unauthorized|undeclared|assembly|catalog' }
            finally { $null = $contents.Remove($path); $null = $contents.Remove($path + '.meta') }
        }
    }
    Case 'Nested conditional source belongs to the adapter, not to the default Runtime' {
        $nested = 'Runtime/Integration/Adapter/YLFramework.CatalogProbe.Adapter.asmdef'
        $definition = Clone $entry
        $definition.assemblies += @{ name = 'YLFramework.CatalogProbe.Adapter'; path = $nested; player = $true;
            defineConstraints = @('DOTWEEN'); versionDefines = @() }
        $withAdapter = Clone $catalog; $withAdapter.packages += $definition
        $contents.Add('Runtime/Integration.meta', (Bytes ("fileFormatVersion: 2`nguid: " + [Guid]::NewGuid().ToString('N') + "`nfolderAsset: yes`n")))
        $contents.Add('Runtime/Integration/Adapter.meta', (Bytes ("fileFormatVersion: 2`nguid: " + [Guid]::NewGuid().ToString('N') + "`nfolderAsset: yes`n")))
        Asset $contents $nested '{"name":"YLFramework.CatalogProbe.Adapter","references":["YLFramework.Runtime"],"includePlatforms":[],"excludePlatforms":[],"defineConstraints":["DOTWEEN"],"versionDefines":[]}'
        Asset $contents 'Runtime/Integration/Adapter/Adapter.cs' 'namespace CatalogFixture { public sealed class Adapter {} }'
        try {
            $payload = Get-YLRegistryPayload -Contents $contents -Catalog $withAdapter
            $runtime = @($payload.assemblies | Where-Object name -CEQ 'YLFramework.CatalogProbe')[0]
            $adapter = @($payload.assemblies | Where-Object name -CEQ 'YLFramework.CatalogProbe.Adapter')[0]
            Check (($runtime.sources -join ',') -ceq 'Runtime/Probe.cs') 'The disabled adapter polluted the core source set.'
            Check (($adapter.sources -join ',') -ceq 'Runtime/Integration/Adapter/Adapter.cs') 'Adapter source disappeared from the payload audit.'
            $adapterBytes = $contents['Runtime/Integration/Adapter/Adapter.cs']
            $adapterMeta = $contents['Runtime/Integration/Adapter/Adapter.cs.meta']
            try {
                $null = $contents.Remove('Runtime/Integration/Adapter/Adapter.cs'); $null = $contents.Remove('Runtime/Integration/Adapter/Adapter.cs.meta')
                Reject { Get-YLRegistryPayload -Contents $contents -Catalog $withAdapter } 'source|empty|payload'
            } finally {
                $contents['Runtime/Integration/Adapter/Adapter.cs'] = $adapterBytes; $contents['Runtime/Integration/Adapter/Adapter.cs.meta'] = $adapterMeta
            }
        } finally {
            foreach ($path in @($nested, $nested + '.meta', 'Runtime/Integration/Adapter/Adapter.cs', 'Runtime/Integration/Adapter/Adapter.cs.meta', 'Runtime/Integration/Adapter.meta', 'Runtime/Integration.meta')) { $null = $contents.Remove($path) }
        }
    }
    Case 'MainHasNoOptionalAssemblyReferences rejects a main-to-leaf reference' {
        $main = [Collections.Generic.Dictionary[string, byte[]]]::new([StringComparer]::Ordinal)
        foreach ($file in @(Get-YLTestTreeFiles (Join-Path $repository 'PackageSources/com.kano.ylframework'))) {
            $relative = [IO.Path]::GetRelativePath((Join-Path $repository 'PackageSources/com.kano.ylframework'), $file).Replace('\', '/')
            if ($relative -cne '.gitattributes') { $main.Add($relative, [IO.File]::ReadAllBytes($file)) }
        }
        foreach ($path in @('Runtime/YLFramework.Runtime.asmdef', 'Editor/YLFramework.Editor.asmdef')) {
            $original = $main[$path]
            $asmdef = ConvertFrom-Json -InputObject ([Text.Encoding]::UTF8.GetString($original)) -AsHashtable
            $asmdef.references += 'YLFramework.Excel.Editor'
            $main[$path] = Bytes (ConvertTo-Json -InputObject $asmdef -Depth 20)
            Reject { Get-YLRegistryPayload -Contents $main } 'Missing/optional package assembly dependency'
            $main[$path] = $original
        }
    }
    Case 'MainWithoutSdkExcludesOnlyAdapter and refuses extra files under the approved adapter subtree' {
        $main = [Collections.Generic.Dictionary[string, byte[]]]::new([StringComparer]::Ordinal)
        $mainRoot = Join-Path $repository 'PackageSources/com.kano.ylframework'
        foreach ($file in @(Get-YLTestTreeFiles $mainRoot)) {
            $relative = [IO.Path]::GetRelativePath($mainRoot, $file).Replace('\', '/')
            if ($relative -cne '.gitattributes') { $main.Add($relative, [IO.File]::ReadAllBytes($file)) }
        }
        $payload = Get-YLRegistryPayload -Contents $main
        $adapter = @($payload.assemblies | Where-Object name -CEQ 'YLFramework.Actions.DOTween')[0]
        Check (($adapter.sources -join ',') -ceq 'Runtime/Systems/Action/Integration/DOTween/DOTweenAction.cs') 'The full adapter source must remain separately owned even when disabled.'
        $runtime = @($payload.assemblies | Where-Object name -CEQ 'YLFramework.Runtime')[0]
        Check (@($runtime.sources | Where-Object { $_ -match '/Integration/DOTween/' }).Count -eq 0) 'The conditional subtree entered the main Runtime.'
        foreach ($name in @('Vendor.cs', 'DOTweenModuleUI.cs')) {
            $path = 'Runtime/Systems/Action/Integration/DOTween/' + $name
            Asset $main $path '// Unapproved vendor-shaped payload fixture.'
            try { Reject { Get-YLRegistryPayload -Contents $main } 'Forbidden|unapproved|unauthorized' }
            finally { $null = $main.Remove($path); $null = $main.Remove($path + '.meta') }
        }
    }
    Case 'Package discovery rejects an unlisted source directory instead of silently skipping it' {
        $sourceRoot = Join-Path $root 'PackageSources'; $null = [IO.Directory]::CreateDirectory($sourceRoot)
        $unknown = Join-Path $sourceRoot 'com.kano.ylframework.unknown'; $null = [IO.Directory]::CreateDirectory($unknown)
        Reject { Get-YLRegistryPackageSet -Root $sourceRoot } 'Unknown|unlisted|catalog|unauthorized'
    }
    $tmpCatalog = Clone $catalog
    $tmpOwner = @($tmpCatalog.packages | Where-Object id -CEQ 'com.kano.ylframework.localization')[0]
    $tmpOwner.assemblies = @($tmpOwner.assemblies | Where-Object name -CNE 'YLFramework.Localization.TMP')
    $tmpOwner.assemblies += @{ name = 'YLFramework.Localization.TMP'; path = 'Runtime/Integrations/TMP/YLFramework.Localization.TMP.asmdef';
        player = $true; defineConstraints = @(); versionDefines = @(@{ name = 'com.unity.textmeshpro'; expression = '1.0.0'; define = 'YL_LOCALIZATION_TMP' }) }
    Case 'The official TMP code condition does not invent an assembly prerequisite' {
        $path = Join-Path $root 'TMPPackageCatalog.json'
        [IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject $tmpCatalog -Depth 40), [Text.UTF8Encoding]::new($false))
        $accepted = Read-YLPackageCatalog -Path $path
        Check ($accepted.packages.Count -eq $catalog.packages.Count) 'A code condition must not add an installation unit.'
    }
    foreach ($fault in @('unknown-external', 'different-expression', 'external-assembly-gate')) {
        Case "The TMP code condition refuses $fault" {
            $bad = Clone $tmpCatalog
            $adapter = @($bad.packages | Where-Object id -CEQ 'com.kano.ylframework.localization')[0].assemblies[-1]
            switch ($fault) {
                'unknown-external' { $adapter.versionDefines[0].name = 'com.unknown.sdk' }
                'different-expression' { $adapter.versionDefines[0].expression = '2.0.0' }
                'external-assembly-gate' { $adapter.defineConstraints = @('YL_LOCALIZATION_TMP') }
            }
            $path = Join-Path $root 'InvalidTMPPackageCatalog.json'
            [IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject $bad -Depth 40), [Text.UTF8Encoding]::new($false))
            Reject { Read-YLPackageCatalog -Path $path } 'catalog|condition|define|package'
        }
    }
    foreach ($fault in @('schema-type', 'unknown-field', 'duplicate-package', 'duplicate-assembly', 'unsafe-path', 'invalid-player', 'unknown-version-package', 'unmapped-define')) {
        Case "Catalog schema refuses $fault" {
            $bad = Clone $catalog
            switch ($fault) {
                'schema-type' { $bad.schemaVersion = $true }
                'unknown-field' { $bad['acceptAnyPackage'] = $true }
                'duplicate-package' { $bad.packages += (Clone $bad.packages[0]) }
                'duplicate-assembly' { $bad.packages[1].assemblies += (Clone $bad.packages[0].assemblies[0]) }
                'unsafe-path' { $bad.packages[0].assemblies[0].path = '../outside.asmdef' }
                'invalid-player' { $bad.packages[0].assemblies[0].player = 'true' }
                'unknown-version-package' { $bad.packages[0].assemblies[0].versionDefines = @(@{ name = 'com.kano.ylframework.unknown'; expression = '0.0.0'; define = 'UNKNOWN' }) }
                'unmapped-define' { $bad.packages[0].assemblies[0].defineConstraints = @('NEVER_COMPILE_WITHOUT_A_PROFILE') }
            }
            $path = Join-Path $root 'PackageCatalog.json'
            [IO.File]::WriteAllText($path, (ConvertTo-Json -InputObject $bad -Depth 40), [Text.UTF8Encoding]::new($false))
            Reject { Read-YLPackageCatalog -Path $path } 'catalog|schema|fields|duplicate|path|player|package'
        }
    }
    $contractSource = Join-Path $PSScriptRoot '../PackageCatalogContract.cs'
    if (-not [IO.File]::Exists($contractSource)) { throw 'RED: the compiled package catalog/source-set contract is missing.' }
    $references = @([IO.Directory]::EnumerateFiles((Join-Path $PSHOME 'ref'), '*.dll')) + @([Newtonsoft.Json.Linq.JObject].Assembly.Location)
    Add-Type -Path $contractSource -ReferencedAssemblies $references -CompilerOptions @('/langversion:9.0', '/nowarn:1701')
    $addressablesAssemblies = @('YLFramework.Runtime', 'YLFramework.Editor', 'YLFramework.Resource.Encryption',
        'YLFramework.Resource.Encryption.Editor', 'YLFramework.HybridCLR.Editor', 'YLFramework.ResourceStartup.Sample.Editor')
    Case 'Addressables 5 switches code without gating any assembly' {
        foreach ($definition in @($catalog.packages.assemblies | Where-Object { $_.name -cin $addressablesAssemblies })) {
            $conditions = @($definition.versionDefines | Where-Object name -CEQ 'com.unity.addressables')
            Check (($definition.defineConstraints -join ',') -ceq $(if ($definition.name -ceq 'YLFramework.HybridCLR.Editor') { 'YL_HYBRIDCLR_9_0_3' } else { '' }) -and
                $conditions.Count -eq 1 -and $conditions[0].expression -ceq '[5.0.0,6.0.0)' -and
                $conditions[0].define -ceq 'YL_ADDRESSABLES_5') 'Each affected assembly must have one Addressables 5 code condition and retain its assembly gate.'
        }
        $inputs = [Newtonsoft.Json.Linq.JArray]::Parse('[{"name":"com.kano.ylframework","version":"0.1.0-preview.1"},{"name":"com.kano.ylframework.resource-encryption","version":"0.1.0-preview.1"},{"name":"com.kano.ylframework.hybridclr","version":"0.1.0-preview.1"}]')
        $json = [Newtonsoft.Json.Linq.JObject]::Parse((ConvertTo-Json -InputObject $catalog -Depth 40))
        $plan = [YLFramework.Testing.PackageCatalogContract]::Definitions($json, $inputs, 'HybridCLR', '')
        $definitions = @($plan | Where-Object { [string]$_['name'] -cin $addressablesAssemblies })
        $disabled = @($definitions | Where-Object { -not [bool]$_['enabled'].Value })
        Check ($definitions.Count -eq $addressablesAssemblies.Count -and $disabled.Count -eq 1 -and
            [string]$disabled[0]['name'] -ceq 'YLFramework.ResourceStartup.Sample.Editor') 'Only the unimported sample can be absent.'
    }
    foreach ($assembly in $addressablesAssemblies) {
        foreach ($fault in @('other-package', 'other-assembly', 'other-version', 'other-symbol', 'missing', 'duplicate', 'assembly-gate', 'player')) {
            Case "Both catalog readers refuse Addressables condition $assembly / $fault" {
                $bad = Clone $catalog
                $definition = @($bad.packages.assemblies | Where-Object name -CEQ $assembly)[0]
                $condition = @($definition.versionDefines | Where-Object name -CEQ 'com.unity.addressables')[0]
                switch ($fault) {
                    'other-package' { $condition.name = 'com.unknown.sdk' }
                    'other-assembly' {
                        $adapter = @($bad.packages.assemblies | Where-Object name -CEQ 'YLFramework.Actions.DOTween')[0]
                        $adapter.versionDefines = @($condition)
                        $definition.versionDefines = @($definition.versionDefines | Where-Object name -CNE 'com.unity.addressables')
                    }
                    'other-version' { $condition.expression = '[4.0.0,6.0.0)' }
                    'other-symbol' { $condition.define = 'OTHER_MACRO' }
                    'missing' { $definition.versionDefines = @($definition.versionDefines | Where-Object name -CNE 'com.unity.addressables') }
                    'duplicate' { $definition.versionDefines += (Clone $condition) }
                    'assembly-gate' { $definition.defineConstraints += $condition.define }
                    'player' { $definition.player = -not $definition.player }
                }
                $path = Join-Path $root 'InvalidAddressablesCatalog.json'
                $content = ConvertTo-Json -InputObject $bad -Depth 40
                [IO.File]::WriteAllText($path, $content, [Text.UTF8Encoding]::new($false))
                Reject { Read-YLPackageCatalog -Path $path } 'catalog|condition|define'
                Reject { [YLFramework.Testing.PackageCatalogContract]::Validate([Newtonsoft.Json.Linq.JObject]::Parse($content)) } 'catalog|condition|define'
            }
        }
    }
    Case 'Localization Basic UI references the main Editor only in the imported sample Editor' {
        $root = Join-Path $repository 'PackageSources/com.kano.ylframework.localization'
        $packages = @(Get-YLUpmPackages -Repository $repository -Ids @('com.kano.ylframework.localization') -Catalog $catalog)
        Check (($packages.id -join ',') -ceq 'com.kano.ylframework,com.kano.ylframework.localization') 'Basic UI must work without additional YL packages.'
        $editor = Read-YLPackageEvidenceJson (Join-Path $root 'Samples~/BasicUI/Editor/YLFramework.Localization.Sample.Editor.asmdef')
        Check ($editor.name -ceq 'YLFramework.Localization.Sample.Editor' -and ($editor.includePlatforms -join ',') -ceq 'Editor' -and
            ($editor.references -join ',') -ceq 'YLFramework.Runtime,YLFramework.Editor,YLFramework.Localization,YLFramework.Localization.Sample,Unity.Localization,Unity.Localization.Editor,UnityEngine.UI,Unity.Addressables.Editor') 'Basic UI must use only its own sample, framework and Unity dependencies.'
        foreach ($path in @('Runtime/YLFramework.Localization.asmdef', 'Editor/YLFramework.Localization.Editor.asmdef', 'Samples~/BasicUI/Runtime/YLFramework.Localization.Sample.asmdef')) {
            $definition = Read-YLPackageEvidenceJson (Join-Path $root $path)
            Check (-not ($definition.references -match '^YLFramework\.(Editor$|.*\.Sample($|\.))')) "Unexpected main Editor or sample dependency in $path."
        }
        $inputs = [Newtonsoft.Json.Linq.JArray]::Parse('[{"name":"com.kano.ylframework","version":"0.1.0-preview.1"},{"name":"com.kano.ylframework.localization","version":"0.1.0-preview.1"}]')
        $json = [Newtonsoft.Json.Linq.JObject]::Parse((ConvertTo-Json -InputObject $catalog -Depth 40))
        $plan = [YLFramework.Testing.PackageCatalogContract]::Definitions($json, $inputs, 'Package', '')
        $sample = @($plan | Where-Object { [string]$_['name'] -cin @('YLFramework.Localization.Sample', 'YLFramework.Localization.Sample.Editor') })
        Check ($sample.Count -eq 2 -and @($sample | Where-Object { [bool]$_['enabled'].Value }).Count -eq 0) 'Neither Basic UI assembly may compile before import.'
    }
    Case 'Compiled catalog retains TMP as a code condition, not a fabricated package gate' {
        $inputs = [Newtonsoft.Json.Linq.JArray]::Parse('[{"name":"com.kano.ylframework","version":"0.1.0-preview.1"},{"name":"com.kano.ylframework.localization","version":"0.1.0-preview.1"}]')
        $json = [Newtonsoft.Json.Linq.JObject]::Parse((ConvertTo-Json -InputObject $tmpCatalog -Depth 40))
        $plan = [YLFramework.Testing.PackageCatalogContract]::Definitions($json, $inputs, 'Package', '')
        $adapter = @($plan | Where-Object { [string]$_['name'] -ceq 'YLFramework.Localization.TMP' })
        Check ($adapter.Count -eq 1 -and [bool]$adapter[0]['enabled'].Value) 'Code macros must not silently exclude the SDK adapter assembly.'
        $owner = @($json['packages'] | Where-Object { [string]$_['id'] -ceq 'com.kano.ylframework.localization' })[0]
        $definition = @($owner['assemblies'] | Where-Object { [string]$_['name'] -ceq 'YLFramework.Localization.TMP' })[0]
        $definition['defineConstraints'] = [Newtonsoft.Json.Linq.JArray]::new([object[]]@('YL_LOCALIZATION_TMP'))
        Reject { [YLFramework.Testing.PackageCatalogContract]::Validate($json) } 'catalog|condition|define'
    }
    foreach ($mode in @('Required', 'Absent', 'SdkOnly', 'DefineOnly')) {
        Case "DOTween conditional plan independently records SDK mode $mode" {
            $inputs = [Newtonsoft.Json.Linq.JArray]::Parse('[{"name":"com.kano.ylframework","version":"0.1.0-preview.1"}]')
            $json = [Newtonsoft.Json.Linq.JObject]::Parse((ConvertTo-Json -InputObject $catalog -Depth 40))
            $plan = [YLFramework.Testing.PackageCatalogContract]::Definitions($json, $inputs, 'DOTween', $mode)
            $adapter = @($plan | Where-Object { [string]$_['name'] -ceq 'YLFramework.Actions.DOTween' })
            Check ($adapter.Count -eq 1 -and [bool]$adapter[0]['enabled'].Value -eq ($mode -cin @('Required', 'DefineOnly'))) 'Only the explicit define, not SDK presence, may enable the adapter.'
        }
    }
    Case 'Compiled catalog cannot use an unknown macro to silently drop a required assembly' {
        $invalid = [Newtonsoft.Json.Linq.JObject]::Parse((ConvertTo-Json -InputObject $catalog -Depth 40))
        $invalid['packages'][0]['assemblies'][0]['defineConstraints'] = [Newtonsoft.Json.Linq.JArray]::new([object[]]@('NEVER_COMPILE_WITHOUT_A_PROFILE'))
        Reject { [YLFramework.Testing.PackageCatalogContract]::Validate($invalid) } 'catalog|condition|define'
    }
    $feature = 'com.kano.ylframework.fixture-feature'; $backend = 'com.kano.ylframework.fixture-backend'
    $addressablesCondition = @{ name = 'com.unity.addressables'; expression = '[5.0.0,6.0.0)'; define = 'YL_ADDRESSABLES_5' }
    $fixtureCatalog = @{ schemaVersion = 1; packages = @(
        @{ id = 'com.kano.ylframework'; requiredFiles = @(); samples = @(); assemblies = @(
            @{ name = 'YLFramework.Runtime'; path = 'Runtime/YLFramework.Runtime.asmdef'; player = $true; defineConstraints = @(); versionDefines = @($addressablesCondition) },
            @{ name = 'YLFramework.Editor'; path = 'Editor/YLFramework.Editor.asmdef'; player = $false; defineConstraints = @(); versionDefines = @($addressablesCondition) }) },
        @{ id = $feature; requiredFiles = @(); samples = @(); assemblies = @(
            @{ name = 'YLFramework.FixtureFeature'; path = 'Runtime/YLFramework.FixtureFeature.asmdef'; player = $true; defineConstraints = @(); versionDefines = @() },
            @{ name = 'YLFramework.FixtureAdapter'; path = 'Runtime/Integration/YLFramework.FixtureAdapter.asmdef'; player = $true;
                defineConstraints = @('YL_FIXTURE_BACKEND'); versionDefines = @(@{ name = $backend; expression = '0.0.0'; define = 'YL_FIXTURE_BACKEND' }) }) },
        @{ id = $backend; requiredFiles = @(); samples = @(); assemblies = @(
            @{ name = 'YLFramework.FixtureBackend'; path = 'Runtime/YLFramework.FixtureBackend.asmdef'; player = $true; defineConstraints = @(); versionDefines = @() }) }
    ) }
    Case 'A known fixture root set keeps the backend independent without accepting undeclared extra installs' {
        $manifests = @{
            'com.kano.ylframework' = @{ name = 'com.kano.ylframework'; version = '0.1.0-preview.1'; dependencies = @{} }
        }
        $manifests[$feature] = @{ name = $feature; version = '0.1.0-preview.1'; dependencies = @{ 'com.kano.ylframework' = '0.1.0-preview.1' } }
        $manifests[$backend] = @{ name = $backend; version = '0.1.0-preview.1'; dependencies = @{} }
        $catalogJson = [Newtonsoft.Json.Linq.JObject]::Parse((ConvertTo-Json -InputObject $fixtureCatalog -Depth 30))
        $manifestJson = [Newtonsoft.Json.Linq.JObject]::Parse((ConvertTo-Json -InputObject $manifests -Depth 20))
        [YLFramework.Testing.PackageCatalogContract]::AssertClosure($catalogJson, $manifestJson, [string[]]@('com.kano.ylframework', $feature, $backend))
        Reject { [YLFramework.Testing.PackageCatalogContract]::AssertClosure($catalogJson, $manifestJson, [string[]]@($feature)) } 'closure|selection|exceeds'
    }
    function Planned([string[]] $Ids, [string] $Fault = '') {
        $packages = @(foreach ($selected in $fixtureCatalog.packages | Where-Object { $_.id -cin $Ids }) {
            $files = @(); foreach ($assembly in $selected.assemblies) {
                $directory = $assembly.path.Substring(0, $assembly.path.LastIndexOf('/'))
                $files += @{ path = $assembly.path }; $files += @{ path = "$directory/$($assembly.name).cs" }
            }
            if ($Fault -ceq 'unknown-assembly' -and $selected.id -ceq $feature) { $files += @{ path = 'Runtime/Hidden.asmdef' } }
            if ($Fault -ceq 'unowned-source' -and $selected.id -ceq $feature) { $files += @{ path = 'Outside/Hidden.cs' } }
            if ($Fault -ceq 'empty-adapter' -and $selected.id -ceq $feature) { $files = @($files | Where-Object path -CNE 'Runtime/Integration/YLFramework.FixtureAdapter.cs') }
            @{ name = $selected.id; version = '0.1.0-preview.1'; files = $files }
        })
        $json = [Newtonsoft.Json.Linq.JObject]::Parse((ConvertTo-Json -InputObject $fixtureCatalog -Depth 30))
        $inputs = [Newtonsoft.Json.Linq.JArray]::Parse((ConvertTo-Json -InputObject @($packages) -Depth 30))
        return ,([YLFramework.Testing.PackageCatalogContract]::Plan($json, $inputs, 'Package', $null))
    }
    foreach ($combination in @(@{ feature = $false; backend = $false }, @{ feature = $true; backend = $false },
        @{ feature = $false; backend = $true }, @{ feature = $true; backend = $true })) {
        Case "Compiled conditional plan: feature=$($combination.feature), backend=$($combination.backend)" {
            $ids = @('com.kano.ylframework'); if ($combination.feature) { $ids += $feature }; if ($combination.backend) { $ids += $backend }
            $plan = Planned $ids
            $adapters = @($plan | Where-Object { [string]$_['name'] -ceq 'YLFramework.FixtureAdapter' })
            Check ($adapters.Count -eq [int]$combination.feature) 'The adapter payload owner does not follow feature installation.'
            if ($combination.feature) {
                Check ([bool]$adapters[0]['enabled'].Value -eq $combination.backend) 'Compiled expectation was inferred from the actual graph, not explicit package presence.'
                Check (@($adapters[0]['sources']).Count -eq 1) 'Disabled adapter sources disappeared from the complete payload.'
                $owner = @($plan | Where-Object { [string]$_['name'] -ceq 'YLFramework.FixtureFeature' })[0]
                Check ((@($owner['sources'] | ForEach-Object { $_.ToString() }) -join ',') -ceq 'Runtime/YLFramework.FixtureFeature.cs') 'The conditional subtree contaminated its parent Runtime source set.'
            }
        }
    }
    foreach ($fault in @('unknown-assembly', 'unowned-source', 'empty-adapter')) {
        Case "Compiled ownership refuses $fault, including when the adapter is disabled" {
            Reject { Planned @('com.kano.ylframework', $feature) $fault } 'assembly|source|payload|owner'
        }
    }
    if ($failures.Count) { throw "Package catalog contracts failed ($($failures.Count)/$checks):`n$($failures -join "`n")" }
    "PASS: $checks package catalog NoUnity contracts. Not Unity compilation, installation or Player acceptance."
} finally {
    if ($failures.Count -eq 0) { $null = @(Get-YLTestTreeFiles $root); [IO.Directory]::Delete($root, $true) }
    else { "Failed contract evidence retained: $root" }
}
