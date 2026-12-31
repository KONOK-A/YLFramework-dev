# 测试工具说明

[开发工具](../README.md) · [测试入口](Invoke-YLTests.ps1) · [模块清单](TestSuites.json) · [分级验证](#分级验证) · [结果复用](#结果复用) · [专项](#专项运行) · [结果](#结果解释) · [清理](#保留与清理)

## 快速开始

**Unity 编辑器实拍**　创建临时工程或写采集脚本前，先选宿主。沿用本轮的 `-WorkspaceRoot`，不要因切换窗口、主题、分辨率或修复轮次另建工程。`-Action List` 返回的 `hostGuide` 也列出了这些入口。

| 任务 | 入口 |
| --- | --- |
| 已有 `YL.Window` 用例 | [合并窗口验收](#合并窗口验收)，用 `-Action Run -Suite Daily -Window -Capture` |
| 需要独立驱动或改造前对照 | [独立实拍宿主](#独立实拍宿主)，用 `-Action Probe -Window -Capture` |
| 探针中途结束或回收失败 | 先看 `retention.reason` 和 `retention.nextStep`，按[缓存回收说明](#空间盘点与缓存回收)预览。普通 `Clean` 只轮换结果 |

在仓库根目录使用 Windows PowerShell Core `7.6+`。已知层级和模块时直接用 `Run`。将 `$unity` 设为实际的 `Unity.exe`。示例读取当前进程的 `YL_TEST_UNITY`。

```powershell
$runner = 'Tools/Testing/Invoke-YLTests.ps1'
$workspace = 'G:/Unity/Tests'
$unity = $env:YL_TEST_UNITY

pwsh -NoLogo -NoProfile -NonInteractive -File $runner -Action Run -Suite Daily -Module Save -Unity $unity -WorkspaceRoot $workspace
```

查找入口用 `-Action List`。`Run` 自动发现用例，只有事先核对选集时才单独跑 `Discover`。单次操作的默认超时为 `600` 秒，可用 `-TimeoutSeconds` 调整。

常规 Unity 批处理的 `Run` 会在同一个 Editor 里完成发现和首个模式。CLI 先核对程序集、输入、模式和选集，再发出首个运行请求。第二个模式仍使用独立 Editor。专项交互桌面、外部 SDK 和样例导入保留独立发现，Core 首次配置输入系统时仍会单独启动准备进程。

本机用仓库外的测试工作根，由工具管理 `Hosts`、`Cache`、`Results` 和所有权标记。标准 Editor 为 `2022.3.62f3` 与 `6000.3.27f1`，完整 ProductVersion 以 [TestSuites.json](TestSuites.json) 为准。

离线测试使用 .NET SDK `10.0.404` 和 NUnit `3.14.0`。Quick 由 Unity Mono 执行，`Special/Save` 的 BCL 用例使用 .NET Runtime `10.0.15`。离线引用来自来源工程在对应 Editor 下的真实包解析结果。

Unity 2022 不生成 Unity 6 的 `projectResolution.json`。对 `Quick/Behavior`、`Quick/Domain` 和 `Special/Save`，先在同一工作根运行 2022 的 `Daily/UPM`，再把通过的 `summary.json` 路径作为 `-UpmReport` 传给离线入口。工具复核宿主归属、Editor、清单、锁文件和实际参与编译的 DLL。换版、宿主被清理或文件变化时需重新取得对应证据。

### 定向回归

只验证当前改动时，在 `Quick` 或 `Daily` 的 `Run`、`Discover` 加 `-TestClass` 或 `-TestName`。正式完整回归去掉筛选。专项入口保留完整契约。

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File $runner -Action Run -Suite Quick -Module Reddot -TestName PathsMatchWholeSegments -Unity $unity -WorkspaceRoot $workspace
pwsh -NoLogo -NoProfile -NonInteractive -File $runner -Action Run -Suite Daily -Module Utilities -TestClass EditorSplitTests -Unity $unity -WorkspaceRoot $workspace
& $runner -Action Run -Suite Quick -Module Reddot -TestName PathsMatchWholeSegments,ResetNotifiesAfterClearingAndDuplicateAddDoesNotNotify -Unity $unity -WorkspaceRoot $workspace
```

- 先按模块检查完整发现结果和必需模式，再按发现名区分大小写匹配。类名、方法名可省略无歧义的命名空间前缀，方法包含所有参数行。要指定某一行，复制 `selection.json` 中的完整 `fullName`。自定义 `SetName` 用发现名。多个名称请在 PowerShell 内用 `&` 传数组，取并集去重。`pwsh -File` 只传一个名称。两种筛选互斥，空值、漏匹配和重名歧义均拒绝。
- 结果和选集用 `scope=Focused` 标记，单独轮换。即使恰好覆盖全部用例也只认定向范围。`-Selection` 会复核输入、范围和实际叶项，使用已保存的定向选集时仍要传相同筛选。定向验证不会放宽进程、清理、XML 或输入漂移检查。

## 模块范围

| 要验证的内容 | 常用入口 |
| --- | --- |
| 离线逻辑 | `Quick/Reddot`、`Quick/Domain`、`Quick/Behavior` |
| 框架基础、UI、HTTP、资源生命周期 | `Daily/Foundation`、`Daily/Core`、`Daily/Action`、`Daily/Audio` |
| 游戏逻辑、物理与创作 | `Daily/Gameplay`、`Daily/Movement2D`、`Daily/StateMachine`、`Daily/Overlap` |
| 扩展方法、抛物线、颜色选择器、编辑器树形控件 | `Daily/Utilities` |
| 存档、数据、本地化、工作簿 | `Daily/Save`、`Daily/DataAssets`、`Daily/Localization`、`Daily/Excel` |
| Addressables、生成器与帮助工具 | `Daily/ResourceAddressables`、`Daily/ResourceAddressablesRuntime`、`Daily/Generators`、`Daily/Help` |
| Player、正式内容构建和组合验收 | `Special/SavePlayer`、`Special/ActionTimingIL2CPP`、`Special/ResourcePackedCatalog`、`Special/ExcelGameplay` 等 |
| 安装、卸载、组合包与发行 | [打包与发行准备](../Packaging/README.md) |

每次运行指定一个层级和模块。Core、Audio、DataAssets 和 Gameplay 各跑自身的资源回归。DataAssets 与 Gameplay 的同宿主交互用 `Daily/ResourceAddressablesConsumers`。

- Addressables 内容由 [ResourceAddressablesTestContent.cs](../../Assets/Tests/YLFramework/EditMode/Systems/Resource/ResourceAddressablesTestContent.cs) 构建。消费方只在 `nativeSources` 中引入该夹具。按程序集发现用例时，夹具文件中的测试也会被选中，因此通用所有权和 Fast Mode 用例由 `Daily/ResourceAddressables` 单独收录。
- Core 和 Excel 各自检查所属包的许可文件。`Daily/Excel` 检查独立工作簿功能，`Special/ExcelGameplay` 检查玩法适配，`Daily/LocalizationExcel` 负责本地化与工作簿的集成。

- `Daily/StateMachine` 包含状态机编辑器实现类型的可见性验证。图形与原生物理用例需要在具备图形设备的独立宿主运行。
- `Daily/Help` 保留完整的引用路径过滤检查。`Special/DOTween` 排除 `YL.Help.ReferencePaths`，继续验证安装真实 SDK 后的程序集发现、帮助内容和 XML。

### 测试入口完整性

新增用例时，先查[测试与夹具归属](../README.md#测试与夹具归属)和[容易混淆的入口](../README.md#容易混淆的入口)，确认需要同步的资产和负责运行的模块。

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File Tools/Testing/Tests/Test-YLTestInventory.ps1
```

[离线入口检查](Tests/Test-YLTestInventory.ps1) 也包含在 `Test-YLTesting.ps1 -Group Workspace` 和 `-Group All` 中。它用 PowerShell 自带的 Roslyn 读取 `Assets/Tests/YLFramework` 下的 NUnit 与 UnityTest 声明，核对源码范围、程序集、模式、分类、分层排除项和开发宿主的测试类。清单检查与执行器共用源码范围。开发宿主复制的辅助脚本仍须有自己的测试入口。新增测试若无匹配入口，会报告文件和方法。带 `Explicit` 的 `YL.Manual.*` 用例单独手验。

`Daily/DataAssets` 的零值与空字符串冷读、`Daily/Data` 的跨模块冷读写入 Save 通过 `requiredDailyCategories` 保护。`Special/Core` 保留 `YL.Special.CoreSession` 作为选集分类，通过 `requiredSpecialCategories` 分别要求禁用 Domain Reload 时跨两轮 Play 的 UI 所有权和启动任务用例，以及协程宿主停用、销毁用例。标识应放在对应方法或具体的 `TestCase` 上。离线检查核对声明，CLI 还会在运行前核对 UTF 实际选中的叶用例分类。缺少必需场景时即使同一文件还有其他用例也会失败。

这一步不启动 Unity。宏组合、动态生成的参数、实际编译和最终可运行清单仍以目标环境的发现和执行结果为准。调整选择条件后，按模式、程序集和完整用例名对照 `selection.json`，再看 XML、`summary.json` 和耗时。

### 宿主与选集输入

- Unity 2022.3 会为只有版本和 GUID 的脚本元数据补全默认 `MonoImporter`。同步时只在独立宿主中生成这份默认内容，选集仍记录仓库原件的哈希。旧宿主仅接受与原 GUID 和默认设置逐字节一致的补全。移出范围的目录只在原有目录元数据可核对且目录为空时回收。
- Core、Gameplay、Movement2D、Localization、Excel、ExcelGameplay、DataAssets、StateMachine、Reddot、Audio、Utilities 和 ResourceAddressables 在 `executionInputs` 中声明范围。宿主安装完整 UPM 包。选集核对当前模块、层级和 Editor 的配置，保留代码、资产、元数据、包声明、许可证、执行工具和真实编译输入。未使用的 `Documentation~/` 与 `Samples~/` 内容不参与这些选集的哈希，测试会读取的文件须列入 `includePackageFiles`。未声明范围的模块继续核对完整输入。
- DataAssets、StateMachine、Reddot、Audio、Utilities 的原生宿主通过 `omitTestClipboard` 排除未引用的剪贴板夹具和配套元数据。新增依赖时移除此声明。公共菜单、样式和实际消费者代码仍计入输入。
- `dailyOnly` 和 `specialOnly` 只列明确由一个层级使用的测试源码，连同 `.meta` 一起从另一层级的宿主移出。新增和共享源码默认保留。调整清单时，按模式、程序集和完整用例名比对两层的实际发现结果。

## 分级验证

按受影响的行为、调用方和目标平台选择能覆盖它们的最小入口组合。日常使用[项目当前 Unity 版本](../../ProjectSettings/ProjectVersion.txt)，同时满足任务和模块的明确要求。

| 场景 | 如何选择验证 |
| --- | --- |
| 小修复、单批重构 | 修复先复现再回归，重构核对原有行为。纯托管逻辑可先跑对应 `Quick`。Unity 代码核对实际编译，按影响用 `Daily` 或专项覆盖生命周期和失败路径。 |
| 测试或工具改动 | 验证触发与未触发路径。改选集时按[测试入口完整性](#测试入口完整性)核对实际清单，改 Player 构建或运行流程时实跑相关专项。 |
| 兼容性、跨模块或平台风险 | 当批覆盖受影响的消费者。版本条件、依赖差异或兼容性承诺涉及两个标准 Editor 时跑双版本。涉及裁剪、反射或 AOT 时及时跑实际目标 Player。 |
| 多批次阶段结束 | 按最终输入补齐各批待验项和适用的跨模块、双版本及 Player 验证。影响遍及全框架或明确要求全量时跑全模块。 |
| 正式发行前 | 对[固定提交候选](../Packaging/README.md#构建固定提交候选)完成发行验收，核对制品、干净工程接入、目标平台及对应专项。 |

独立复审以当前 diff 为准。未改动且证据充分时可[沿用结果](#结果复用)，复审后有修复则补跑相关回归。仅提交已验改动时核对实际暂存差异，提交动作本身不触发整套重跑。

### 模块结项必需项

中间批次列明已验范围和待验项。单独交付的框架功能和多批开发的最终交付都按结项处理。

框架模块开发或功能改动结项，须用受支持的 Unity 在实际目标平台**构建并运行 IL2CPP Player**，确认正常退出。分列 Editor、Player 构建和运行结果，并记录版本、后端、裁剪、输入与退出状态。前置不足记为未完成，交付前核对[本轮测试缓存清理](#本轮测试缓存清理)。

## 结果解释

常规入口用终端 JSON 的 `summary` 找到 `Results` 下的本轮目录。先看 `status` 和 `reason`，再核对 `selection.json`、NUnit XML 和进程日志。`Completed` 表示当前操作完成，`Passed` 需实际用例、程序集、模式与结果匹配，且进程和清理正常收尾。缺前置、超时和取消按实际状态报告。

Unity 发现回执在 `Discover/response.json`。合并启动时，`Discover/ready` 表示发现已完成，完整运行的合并日志在首个模式的 `Run-<模式>/unity.log`，定向运行的合并日志在 `Discover/unity.log`。CLI 拒绝选集时会写入 `Discover/rejected`，拒绝原因见 `summary.json`。合并启动的发现、校验和首模式共用进程超时预算。发布首模式请求前会再次检查超时与取消，预算耗尽时不启动测试。单独执行 `Discover` 仍只发现用例。

| 专项 | 终态回执 |
| --- | --- |
| Addressables Player | `Results/ResourceAAIL2CPP/<run-id>/execution.json` |
| 加密交付 | `Results/FrozenEncryption/<run-id>/frozen.json` |
| 固定提交安装／移除 | `Results/NativeDeliveryFinal/<run-id>/p0-c.json` |
| ResourceUpdates Player | `Results/ResourceUpdates/<run-id>/summary.json`，大包和空间等专项有各自的结果组 |

### 结果复用

核对已有结果时运行只读 `Check`。可用 `-Report` 指定同一工作根的 `summary.json`。工具不会创建工作根、编译、启动 Unity 或替你跳过后续 `Run`。

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File $runner -Action Check -Suite Daily -Module Utilities -Unity $unity -WorkspaceRoot $workspace
```

退出码为 0 和 `Completed` 只说明检查完成，判断依据是 `verdict`、`reason` 和 `changedPaths`。

| verdict | 接下来做什么 |
| --- | --- |
| `ReuseCandidate` | 最近完整回执的输入、选集、XML 和进程记录一致。按下方清单确认实际需求及外部条件 |
| `NeedsRun` | 有变化、失败或缺少完整覆盖。先看差异文件和影响范围，补验受影响的部分。指定旧报告不能绕过新结果 |
| `NeedsReview` | 证据不完整、归属不清或涉及专项、外部 SDK 等，按具体原因检查 |
| `NoReport` | 无可核对的结果，运行需要的入口 |

`focusedReport` 单列最新定向回执。Player、冷热启动、真实输入和视觉效果仍分别验收。

选集保留本轮编译或缓存命中时核实的源码、配置及基础工具链摘要，再加入实际宿主包清单、锁文件与编译产物（按入口适用）。每个执行模式结束时独立重算完整输入，发现漂移即拒绝通过。

1. **确认终态和覆盖范围**。常规入口只沿用 `Run` 且 `summary.json` 为 `Passed` 的结果。即使用例全部通过，输入漂移导致整轮失败也不可复用。按模块、层级、模式、程序集和完整用例名核对选集与 XML。离线逻辑、Unity 编译、EditMode、PlayMode、Player 构建和运行分别取证。只有构建报告时，Player 运行仍待验证。
2. **核对输入**。对照上次验证后的变更，确认相关源码、资产、测试、配置、依赖和工具链未变。已有两份选集时比较 `inputIdentity.sha256` 和实际用例清单，另核对 Editor、平台、后端、裁剪及外部输入。仅靠提交号、用例总数或缓存命中无法确认等价。
3. **按缺口补验**。条件相同且覆盖充分时注明复用范围和回执路径。输入变化、覆盖不足或无法确认时补跑受影响的入口。偶发失败先查原因，指定复测和冷热对照须实际运行。

无需为复用额外跑 `Discover`。`Run -Selection` 仍会发现、校验并执行用例。分析耗时先看[已有记录](#耗时统计)，CLI 之外的研究和工具调用单独计时。

### 耗时统计

`Run` 和 `Discover` 在终端 JSON 和本轮 `summary.json` 中返回 `timings`，单位为毫秒。计时从入口加载公共脚本后开始，截止到准备写入汇总，不包含随后执行的结果轮换。失败时保留已经进入的阶段。

| 字段 | 统计范围 |
| --- | --- |
| `timings.totalMs`、`timings.phases` | 同一单调时钟的总时间和各个连续阶段。每段记录 `name`、`startMs`、`elapsedMs`，阶段耗时之和等于总时间 |
| `testResult.modes[]`（离线使用 `testResult`） | 通过校验的 NUnit XML 中，`durationMs` 为根节点耗时，`caseMs` 为有有效时长的 `timedCases` 个叶用例之和，`slowest` 列出最慢的 10 个用例及其程序集。无可用时长时对应耗时为 `null` |
| `timings.players` | 公共 Player 夹具记录的各次构建和进程运行。按 `backend` 和 `round` 区分，构建为 0，运行从 1 开始。原始记录在对应模式的 `player-timings.jsonl`。Editor 写入计时失败或 CLI 读到残缺记录时，`playerTimingsIncomplete` 为真 |

Unity 的 `StageHost` 包括准备宿主、复制输入与同步，`Discover` 包括启动 Editor 和发现测试，`VerifySelection` 包括输入复核。合并启动时按 CLI 收到发现结果和下发运行请求的时间切分。第二个模式的启动时间计在该模式内。离线命中编译缓存时 `cacheHit` 为真，省略 `Compile`。用例、Player 和进程耗时都包含在阶段内，不能重复相加。计时只用于诊断，通过与否仍以实际退出、报告和断言为准。

从已有回执找耗时最长的阶段和用例，无需重跑。将 `$summaryPath` 设为命令返回的 `summary` 路径。

```powershell
$result = Get-Content -LiteralPath $summaryPath -Raw | ConvertFrom-Json
$result.timings.phases | Sort-Object elapsedMs -Descending
$result.timings.players
$modes = if ('modes' -in $result.testResult.PSObject.Properties.Name) { $result.testResult.modes } else { $result.testResult }
$modes | ForEach-Object { $_.slowest } | Sort-Object durationMs -Descending | Select-Object -First 10
```

### 独立 Player 夹具

[PlayerAcceptance.cs](../../Assets/Tests/YLFramework/Infrastructure/Editor/PlayerAcceptance.cs) 统一检查宿主与回执归属，管理短构建目录并计时。[PlayerProcess.cs](../../Assets/Tests/YLFramework/Infrastructure/Editor/PlayerProcess.cs) 每轮启动独立进程，限时 90 秒，超时终止后最多等待 10 秒。每轮独立归档已写出的 JSON 与日志，拒绝链接路径和覆盖已有文件。任一归档失败仍会尝试另一份，执行异常和归档异常同时发生时一起报告，原始执行异常排在首位。SavePlayer、UnityJson、StateMachine、Movement2D 和 [StandaloneFixturePlayer.cs](../../Assets/Tests/YLFramework/Fixtures/Shared/Editor/StandaloneFixturePlayer.cs) 继续各自设置构建参数并验证报告语义。

## 保留与清理

### 本轮测试缓存清理

日常运行复用同一工作根和宿主。只有做冷启动对照或隔离输入时才另建工作根。阶段结束后，核对归属、进程、租约和回执路径，回收无用的临时工程与可重建缓存。保留仍在使用的冻结基座、未解决的故障现场和唯一或归属不明的输入。

常规入口 `Invoke-YLTests.ps1` 的 `Run` 和 `Discover` 按下表保留结果。两个开关不能同时使用。

| 用途 | 参数 | 结果目录 | 本轮生成的常规 Player |
| --- | --- | --- | --- |
| 日常验证 | 默认 | 自动轮换 | 整轮通过并核对归档后回收 |
| 跨批次引用报告 | `-KeepReport` | 固定报告、选集、XML 和日志 | 同默认 |
| 复跑或调试原构建 | `-KeepArtifacts` | 固定结果 | 保留 |

常规 Player 位于复用宿主的 `P/<8位编号>`。只有本轮新建、位置记录有效、运行报告和日志与结果副本逐字节一致的构建才会回收。失败、中止、已有构建和固定宿主不自动清理。此步骤保留宿主与增量编译缓存。结果目录中的 `player-retention.json` 记录回收状态，`removed` 列出实际移除的目录。清理异常会另行提示，测试结论不变。

### 空间盘点与缓存回收

[Invoke-YLTestMaintenance.ps1](Invoke-YLTestMaintenance.ps1) 按工作根统计 `Cache`、`Hosts` 和 `Results` 的文件逻辑字节数，分别列出占用最大的五项。平时复用增量编译，阶段结束需要腾出空间时执行。请选择空闲时段，检查期间工具会短暂持有候选目录的租约。工具不启动 Unity，不创建工作根，不定时执行。

```powershell
$tool = 'Tools/Testing/Invoke-YLTestMaintenance.ps1'
$options = @{ WorkspaceRoot = 'G:/Unity/Tests' }
$plan = & $tool @options | ConvertFrom-Json
$plan.areas
$plan.candidates | Format-Table kind, status, bytes, path, reason -AutoSize
```

默认只筛选 `Cache/Offline-*`。核实所有权、租约、构建清单、逐文件哈希及引用后，`Eligible` 表示可回收，`Protected` 的保留原因见 `reason`。如需同时回收**一个指定宿主**的 `Library/Bee`，在预览前将最近一次通过的 `Run` 的 `summary.json` 绝对路径赋给 `$options.BeeReport`。工具还核对宿主、发现请求、选集、进程退出和 XML。已有固定构建、较新的回执、未知文件、Unity 占用等情况会阻止回收。下次使用该宿主会重新生成相应的编译缓存。

先检查候选和 `eligibleBytes`，确认无需在其它工作根、外部脚本或未归档的复现流程中使用原路径。需要实际回收时使用同一组参数与本次预览编号。

```powershell
& $tool @options -Apply -PlanId $plan.planId
```

执行时重新盘点并比对候选身份和内容。候选变化会拒绝旧编号。按 `Removed` 和 `removedBytes` 核实本次回收，区域统计为操作前的值。中途遇到文件占用或权限错误时先重新预览，已经删除的缓存不会回滚。

仅检查所选工作根的索引、根目录记录、`Results` 和本仓库 `LocalDocs` 中的文本回执及显式路径引用。盘点跳过嵌套工作根和目录链接，记录在 `skippedWorkspaces` 和 `skippedLinks`。候选内有链接或嵌套标记时拒绝回收。工具保留宿主、选集、日志、回执、包缓存、`ScriptAssemblies`、Player 和历史归档。轮换常规结果仍用下方 `Clean`。

**独立探针批末回收**

如果中间轮次使用了 `-KeepWarm` 后决定不再复跑，或看到 `CleanupFailed`，在同一工作根单独预览。检查 `areas.Hosts.probes`、`eligibleCount`、`protectedCount` 和逐项原因。核实范围并取得清理授权后才执行第二条命令。

```powershell
$options = @{ WorkspaceRoot = 'G:/Unity/Tests'; ProbeCache = $true }
$plan = & $tool @options | ConvertFrom-Json
$plan.candidates | Format-Table status, bytes, path, reason -AutoSize
# 确认后执行
& $tool @options -Apply -PlanId $plan.planId
```

`-ProbeCache` 与 `-BeeReport` 互斥，不回收普通宿主、Offline 缓存、旧脚本自建工程或其它工作根。仅接纳有匹配成功记录的探针 Library。核对租约、进程、回执引用、固定标记以及目录清单（相对路径、大小和修改时间）。删除缓慢或异常时停止本批，保留未完成清单；重新预览只接受已核对文件的剩余子集。先核对 `removedCount`、`removedBytes` 和未处理项，不以用例通过代替回收成功。

### 常规结果轮换

`Clean` 默认预览。核对候选后加 `-Apply`，仅处理当前工作根内所选模块与层级的 `Run` 和 `Discover` 结果。

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File $runner -Action Clean -Suite Daily -Module Save -WorkspaceRoot $workspace
```

轮换按 Action、Suite、模块和 Editor 身份分组，每组留最新 1 份普通通过或发现完成记录，以及 3 份非普通终态。固定结果、使用中和无法确认归属或完整性的目录受保护。`Clean` 只轮换结果目录，不会移除宿主或单独清理旧 Player。

### 专项产物回收

- 一次性 Player 专项普通通过后保留回执并回收宿主。固定提交验收、显式 `-KeepArtifacts` 和未通过的轮次保留已有现场。
- ResourceUpdates 普通通过后回收 Player、应用数据、缓存和构建产物。`RU` 原位留下 `.yl-inputs.json` 与 `PackageSources` 供 `-CompareBaselineHost` 重建，配对的 `RP` 宿主随本轮回收。需要原安装时加 `-KeepArtifacts`，失败轮次也保留已有现场。
- 用 `retention.json` 核对回收。`Pruned` 表示保留冻结源码，`Removed` 表示宿主已移除，`Pinned` 表示现场已固定。出现 `CleanupFailed` 或只有 `retirement-intent.json` 时，按宿主身份复核。历史 `Archive` 按原归属管理。

## 专项运行

### Analyzer 源码校验

只在完整源码仓库运行。先按[Analyzer 重建说明](../Packaging/README.md#重建与验证)准备对应 SDK 和仓库 `Temp` 父目录，再从仓库根依次执行。

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File Tools/YLFramework.Analyzers/build.ps1 -VerifyDeployment
pwsh -NoLogo -NoProfile -NonInteractive -File $runner -Action Run -Suite Special -Module AnalyzerSource -Unity $unity -WorkspaceRoot $workspace
```

第一步验证部署并生成 `Temp/YLFramework.Analyzers/build-info.json`，不会覆盖包内 DLL。第二步校验部署 DLL、构建输入集合及文件哈希。新增文件的反向检查只操作独立宿主中的源码副本。普通模块无需这份回执。

### 专项条件

- `Special/DOTween` 用 `-DOTweenArchive` 提供批准的完整 Standard SDK。`Special/HybridCLR` 和 `Special/ResourceAddressablesHybridCLR` 用批准的 Git SDK。原生安装和热更见[打包说明](../Packaging/README.md)。
- `Special/CoreClipboard` 与 `Special/Behavior` 的原生窗口用例在[独立桌面](#ui-窗口与原生输入)串行执行（原生窗口事件不代替完整拖拽、缩放与主题等人工交互；Behavior 另有离线 `Quick/Behavior` 与物理/作者资产 `Daily/Behavior` 入口）。`Special/AudioNative` 需要实际音频输出和 DSP。
- `Special/Gameplay` 的默认消费组和四域组 `gp-gameplay` 使用固定的本地 Bundle 文件名。每次发布仍生成独立资产和内容标识，核对默认组条目、实际打包文件、部署字节及 Player 读取的四域数据。Mono 与 IL2CPP 各自全量发布并在新目录中运行两次。该命名策略仅用于本专项，不改变日常测试或正式内容更新的命名规则。
- `Special/StateMachine` 先生成并绑定用户程序集，重开验证后删除本轮资产。生成和清理各须一次真实域重载，清理使用增量编译并检查程序集已卸载。IL2CPP 与 Mono 每次构建前都按本轮 `selection.json` 比对当前编译图的 DLL 路径和 SHA-256，输入新增、缺失或内容变化会在创建构建目录前报错。通过预检仍须完成每个后端的两次独立 Player 运行与 CLI 最终完整输入校验。
- `Special/PoolingPlayer` 和 `Special/PoolingIL2CPP` 分别用 Mono 与 IL2CPP 测同一负载。Release 记录耗时，Development 记录校准后的 `GC.Alloc` 事件数。详见[Pooling 验收夹具](../../Assets/Tests/YLFramework/Fixtures/Pooling/Editor/PoolingPlayerTests.cs)。
- 实建 Catalog 合同（`ResourcePackedCatalog`）覆盖 Unity 2022 Packed 的 JSON 和 Unity 6 Schema Driven 的二进制编码。Unity 2022 的显式二进制用 `Special/ResourcePackedCatalogBinary`。
- 核对工作台分包时，检查 `Special/ResourcePackedCatalog` 的结果目录。一个 `Packing-*/` 目录保存两份独立的 `A/`、`B/` 构建，另一个保存 `Labels/`。每份包含状态归档、官方布局、Bundle、Catalog 和 `summary.json`。A 使用 Login、Shop 直接引用未登记背景图，B 在调用工作台提取及撤销、重做后构建。按各包成员和官方定位器复核引用与依赖。Labels 单独比较空标签、枚举顺序、拼接歧义、文件夹和显式例外。

### 合并窗口验收

同一模块、同一版 Editor 的独立界面用例一起交给 UTF。例如用一个图形 Editor 连续检查五个 Gameplay 配置窗口。

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File $runner -Action Run -Suite Daily -Module Gameplay -TestClass GameplayWindowTests -Window -Capture -Unity $unity -WorkspaceRoot $workspace
```

- 在 `-Action Run` 中，`-Window` 只支持 Windows 上的定向 `Daily` 图形 Framework 模块。只选在方法上明确标有 `[Category("YL.Window")]` 的 EditMode 用例。它们必须能用自有数据独立执行，无需导入样例、安装 SDK、切换输入、构建资源或操作用户状态。普通完整运行仍照常准备夹具。需要冷启动、跨 Play、重载或系统输入的场景按原专项执行。
- 使用工具自有宿主，在独立桌面合并发现和执行。每项在 `finally` 或 `TearDown` 中收尾。工具核对窗口集合、选择、活动场景、已加载场景的脏标记与根对象数及 Play 状态。窗口之间有残留即失败。独立桌面无法隔离剪贴板和全局偏好，不能借此扩大操作权限。
- `-Window`、`Special/CoreClipboard` 和 `Special/Behavior` 启动前需要关闭其他 Unity Editor，且当前版本的默认布局文件可读。每次非批处理 Editor 启动前，工具只在内存保存本版默认布局，退出后核对自有宿主与共享文件的内容和写入时间，确认归属后恢复并读回。并发、文件冲突或归属不清时拒绝覆盖。`windowLayout` 记录最后一次启动的核对结果。
- 默认只核对行为。需要实拍时加 `-Capture`。缩放、滚动或分栏切换后先确认数据、选中项和内容就绪，再用 `yield return YLFramework.Testing.Editor.YLTestEntry.CaptureSettledWindow(window, "selected-row", row)` 等待目标连续两次实际绘制边界一致。`row` 应是当前可见且属于该窗口的控件。已经确认窗口显示、布局稳定并完成绘制的用例可直接调用 `YLFramework.Testing.Editor.YLTestEntry.CaptureWindow(window, "selected-row")`。名称使用英文字母、数字、下划线或短横线，同一用例内唯一。只读当前用例新开的目标视图，独立弹窗需单独取图。未产出实拍、空帧、文件缺失、图片解码失败、尺寸或进程不符均失败。查看 `windowEvidence` 中的逐项记录、PNG 和布局 JSON，人工确认实际呈现。交互以断言和事件证据为准。

### 独立实拍宿主

已有窗口用例优先用 `-Action Run -Suite Daily -Window -Capture`。只有需要自定义启动、特定版本源码或特殊夹具时才使用 `-Action Probe`。两者都通过受控进程在独立桌面运行。探针不能代替正式套件，`Check` 不把它计入通过用例。

将实拍所需文件放进独立输入目录，示例使用 `G:/Unity/Tests/Inputs/Guard`。准备 `Packages/manifest.json`、`Assets/Editor` 下的入口脚本和必要的夹具。可将本地包放入 `PackageSources/<包 ID>`，清单用 `file:../PackageSources/<包 ID>`。只同步该清单、`Assets` 和可选的 `PackageSources`。不要使用已打开的工程或把待写入的成果放在输入目录里。

```powershell
$runner = 'Tools/Testing/Invoke-YLTests.ps1'
$probe = @{
    Action = 'Probe'
    WorkspaceRoot = 'G:/Unity/Tests'
    Unity = $unity
    ProbeRoot = 'G:/Unity/Tests/Inputs/Guard'
    ProbeMethod = 'GuardProbe.Run'
    Window = $true
    Capture = $true
}
# 同批中间轮次保留导入缓存。可在夹具中一次验证多个窗口状态。
& $runner @probe -KeepWarm
# 更新夹具或同步待验源码后，最后一轮只固定需要交付的报告。
& $runner @probe -KeepReport
```

- 入口为无参数静态方法。从命令行参数 `-ylProbeOutput` 取得本次独立结果目录，所有回执、截图和日志留在这里。先核对目标和断言，写完证据后再退出。图形入口自行在更新回调中结束并调用 `EditorApplication.Exit`。省略 `-Window` 时使用 batchmode、无图形和 `-quit`，仅供同步探针。
- `-Capture` 需要 `-Window`，工具把共用的 [WindowCapture](WindowCapture.cs) 投放到 `Assets/Editor/YLWindowCapture.cs`，该名称留给工具。默认 Editor 程序集中的驱动可调用 `YLFramework.Testing.Editor.WindowCapture.Save(window, output, "guard")`。目标窗口须已选中并绘制。工具核实本次目录中 PNG 和同名布局 JSON 的进程、版本、尺寸与解码，至少要有一对。
- 将终态写为 `probe.json`，字段为 `status`（通过时为 `Passed`）、`pid`（当前 Editor 进程号）、`unityVersion`（`Application.unityVersion`）、`isBatchMode`（`Application.isBatchMode`）。进程成功退出、桌面隔离、布局恢复、输入未漂移以及驱动断言均须通过。不要把单独的截图或退出码作为验收结论。

**方法片段**　放在驱动的成功路径，需引入 `System`、`System.Linq`、`System.IO`、`UnityEditor`、`UnityEngine` 和 `YLFramework.Testing.Editor`。图形模式下在 `EditorApplication.update` 回调里确认自己的 `window` 已绘制并通过断言，再执行以下操作。异常时关闭本次窗口，记录错误并以非零码退出。

```csharp
var args = Environment.GetCommandLineArgs();
string output = args.SkipWhile(arg => arg != "-ylProbeOutput").Skip(1).First();
WindowCapture.Save(window, output, "guard");
window.Close();
int pid = System.Diagnostics.Process.GetCurrentProcess().Id;
File.WriteAllText(Path.Combine(output, "probe.json"),
    $"{{\"status\":\"Passed\",\"pid\":{pid},\"unityVersion\":\"{Application.unityVersion}\",\"isBatchMode\":false}}");
EditorApplication.Exit(0);
```

**复用与收尾**

同一工作根按 Editor 版本、改造前后和依赖清单分开。对照组加 `-Baseline`，当前组不加。更换方法、窗口、主题、尺寸、源码和阶段名称不创建新宿主。只有显式 `-KeepArtifacts` 才另建固定工程。普通结果按宿主轮换，跨轮对照需要 `-KeepReport`。运行失败后先看 `summary.json`、`unity.log`，确认可以替换失败现场再加 `-RetryProbe` 复验。复验成功后才允许回收。

每轮查看 `host.created`、`host.libraryReused` 和 `host.beforeBytes`。结束时从 `summary.json` 的 `retentionFile` 打开回收记录，核对 `host.generatedBytes`（回收前的 Library 总量）、`removedBytes`、`retainedBytes` 和 `reason`。字节数为文件逻辑大小。默认通过后只清本宿主的 Library，保留工程输入和结果。用例通过但回收失败时，命令以非零码退出，测试结论与回收结果分开记录。缓存不能作为外部证据目录。复用和自动回收会检查历史索引、工作根文本、本组结果和宿主创建后写入的本机资料；其它工作根或手工调试仍要依赖原路径时，事先使用 `-KeepArtifacts`。常规 Run 和 Discover 的 `host.retention = Reusable` 表示保留增量缓存，供回执复核和离线测试使用。

### UI 窗口与原生输入

Windows 自动化通过 [Invoke-YLTestProcess](Common/Process.ps1) 启动。`Unity.exe`、带 `-batchmode` 的程序和同目录有 `UnityPlayer.dll` 的 Player 默认使用独立的 Windows 桌面。保持原来的图形、批处理及原生输入模式，不切换用户桌面。启动失败或无法在隔离桌面完成的操作按实际结果报告，不会回退到前台。隔离范围是窗口和焦点，系统剪贴板等资源仍可能共享。

[独立实拍宿主](#独立实拍宿主)和常规窗口测试复用以下进程入口。维护底层启动代码时，在自有宿主构造 `ProcessStartInfo`，指定工作目录，关闭 `UseShellExecute`，用 `ArgumentList` 传参。额外的图形探针显式传 `-IsolateDesktop`。使用新的日志路径。`isolatedDesktop` 表示请求隔离，需结合实际 PID、进程终态和交互结果判定。只捕获目标窗口，纯色、遮挡或未完成帧不得算通过。需要登录或操作用户桌面时报告阻塞。

```powershell
. ./Tools/Testing/Common/Process.ps1
. ./Tools/Testing/Common/Results.ps1
$fact = Invoke-YLTestProcess -StartInfo $start -Log $log -TimeoutMilliseconds 120000 -IsolateDesktop
Assert-YLTestProcessSucceeded -ProcessResult $fact
```

**实拍取舍**　同一输入和宿主能连续检查的场景合并执行。先用断言、几何或事件记录覆盖状态组合，实拍只保留能解释变化、风险或失败的代表画面。普通界面任务通常选 3～10 组前后对照，小改动可更少。交付先展示最关键的几组。明确要求、真实风险和必验覆盖优先，超出时说明原因。按[结果复用](#结果复用)标明旧图的输入与适用范围，交互逻辑改变时用当前输入验证行为。

通过 `Invoke-YLTests.ps1` 运行的 Windows 图形 Editor 测试可在 Editor 正常退出后清理本轮唯一残留的 Unity Hub。运行器核对 Windows Job 成员、父进程、创建时间和已登记的 Microsoft Store 安装路径，再通过进程句柄结束该实例。回执用 `ExitedWithOwnedHubCleanup` 记录这一结果。宽限期到点时发现其他残留，或收尾仍需整组清理时，结果为 `DescendantsAlive`。已有 Hub 位于本轮 Job 之外。

`Daily/Core` 执行开窗、资源、排序和作者工具的 EditMode / PlayMode 用例。`Special/Core` 在禁用 Domain Reload 的独立宿主中进入和退出 Play 两次。新宿主先保存 Both 输入设置，下一次 Editor 启动按实际编译的输入后端发现用例。两类入口的 `summary.json` 均给出本轮 `host.path`。

验证仅使用新版输入的项目时，在 `Daily/Core` 的 `Discover` 或 `Run` 命令后追加 `-InputSystemOnly`。它使用独立宿主，确认编译时已关闭旧输入后端，再执行包含 F1 快捷键的用例。该结果和默认 Both 配置各自记录，不能互用选集。

需要验证构建和真实窗口时，单独运行 `Special/CoreUIPlayer`。图形 Player 随测试 Editor 在独立桌面运行。

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File Tools/Testing/Invoke-YLTests.ps1 -Action Run -Suite Special -Module CoreUIPlayer -Unity $unity -WorkspaceRoot $workspace -TimeoutSeconds 1800
```

[构建入口](../../Assets/Tests/YLFramework/EditMode/Editor/Core/UIPanelAcceptanceBuild.cs) 在工具宿主准备 Both 输入和已安装的官方 TMP 资源，构建 Win64 IL2CPP Development Player，采用 Medium 裁剪。测试会打开独立的 1280 × 720 图形窗口。常规 `Daily/Core` 和 `Special/Core` 都不会构建此 Player。

核对 `summary.json` 中的 `uiPlayer`、`timings.players` 以及 `Run-EditMode` 下的原始回执。构建端记录在 `UIPlayer-process.json`，退出回调写入 `UIPlayer-1.json`，日志为 `UIPlayer-1.log`。若要复用原构建跑基准，在上面的命令中加 `-KeepArtifacts`，再按 `ui-player-path.txt` 查找可执行文件。CLI 核对本轮身份、PID、图形后端、输入路由、下拉框、焦点交接、`UI34 PLAYER_PASS`、`UI34 QUIT_PENDING_PASS` 和自然退出码 0。手动菜单只构建。真实剪贴板仍由 `Special/CoreClipboard` 独立验证。

如仅需手动构建，先在该版本的独立宿主准备好 UI 场景和 TMP 资源，退出 Editor 后以 `-batchmode -quit -buildTarget Win64 -projectPath <host> -executeMethod YLFramework.Editor.UIPanelAcceptanceBuild.BuildWindows64IL2CPP` 调用。通过 `YL_TEST_OUTPUT_ROOT` 为该进程指定新的输出目录，生成文件位于 `UI.Panel.IL2CPP/UIAcceptance.exe`。

另外启动同一 Player，传入 `-ylUiBenchmark <新的绝对 JSON 路径>`。基准分别记录 8、32、128 个窗口处于稳定显示、每窗一个控件且无手势捕获时的 `YL.UI.Display`、`YL.UI.Reconcile` 和每帧 GC 分配字节数，输出原始帧、P50 与 P95。比较时固定场景、分辨率和设备，轮流运行两个版本。 [性能夹具](../../Assets/Tests/YLFramework/Acceptance/Core/UIPanelReconcileBenchmark.cs)

### Resource 工作台

`Daily/ResourceAddressables` 在仅安装主包的独立宿主中验证工作台、诊断和扩展边界，`Daily/ResourceWorkbenchEncryption` 在同时安装主包和加密包的独立宿主中验证加密概览、提醒和只读性。`Special/ResourceCurrentPublication` 使用仅主包宿主覆盖关闭 Domain Reload 的录制、停止后首开、脱敏以及既有内容和 Player 验收。场景退出用例分别启用和禁用场景重载，检查持有租约、延迟激活与尚未交付的请求在回到编辑模式后均完成清理。

两版宿主使用 `6000.3.27f1` / Addressables `5.0.0` 与 `2022.3.62f3` / Addressables `1.29.0`。在 `G:/Unity/Tests` 串行运行，按版本与入口核对实际包集合、测试选集、结果 XML 和 `summary.json` 中的输入哈希。

### Resource Addressables Win64 Player

[Player 入口](Invoke-YLResourceAddressablesPlayer.ps1)默认执行 Win64 Release IL2CPP。`-Profile Unity2022` 和 `-Profile Unity6` 各自配对应 Editor。`-ScopeCloseBenchmark` 和 `-EncryptedRemoteGroup` 都使用 `Release -Graphics`。加密交付按需选后端与布局。Unity 2022.3 还可单独传 `-BinaryCatalog` 验证启用 `ENABLE_BINARY_CATALOG` 后的实际 Player，默认 JSON 仍需单独运行。

普通资源 Player 在独立宿主中先构建共享 Mesh 尚未登记的 A，再按工作台提取预览登记并构建 B。核对结果目录的 `SharedExtraction/A/summary.json`、`SharedExtraction/extraction.json` 和 `SharedExtraction/B/summary.json`。B 的 `contentHash` 必须与 `build.json`、实际运行及退出回执一致。冷启动的直接加载、单键准备各请求一个远端包，多键准备合计三个。对照 `player-content-http.json`、`player-1.json` 和 `player-2.json` 验证五次 GET 和暖启动零重复下载。两轮都要求 `shopRetainedSharedMesh` 和 `sharedScopesDrained` 为真，分别验证先关 Login 后 Shop 仍能读原 Mesh，以及两方退出后的资源清理。加密交付与独立关闭基准保留各自的夹具。

固定提交验收在干净 worktree 中同时给 `-ReleaseManifest` 和完整 `-SourceCommit`。安装和移除用 [Invoke-P0NativeDelivery.ps1](Invoke-P0NativeDelivery.ps1)，未提交诊断包用[本地打包入口](ResourceEncryption/Invoke-LocalEncryptionPack.ps1)。性能回放、读流测量和原生互读分别见[暖载门禁](ResourceEncryption/Compare-FrozenRemotePerformance.ps1)、[读流脚本](ResourceEncryption/Measure-EncryptionStreams.ps1)和[原生合同](ResourceEncryption/Invoke-Contracts.ps1)。暖载对照须匹配输入、环境和受控串行窗口。固定历史对照使用 Addressables 2.10.3。当前工具链与其比较时应得到 `NotComparable`，只能单独报告本次预算和测量值。恢复跨提交比较需先采集并登记同工具链的基准，保留历史回执原始身份。

### Resource 签名内容更新与离线回滚

`Special/ResourceUpdates` 跑 Editor 合同。真实 Player 用 [Invoke-ContentUpdates.ps1](ResourceUpdates/Invoke-ContentUpdates.ps1)。完整六格验收传 `-Unity2022` 和 `-Unity6`，需事后检查原安装时加 `-KeepArtifacts`。下面的单格示例使用 Unity 6 的 `Unity.exe`。

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File Tools/Testing/ResourceUpdates/Invoke-ContentUpdates.ps1 -WorkspaceRoot $workspace -Unity6 $unity -Cell Unity6-Plain-IL2CPP
```

专项参数包括 `-CacheUsage`、`-LargeDownload`、`-SpaceFaults` 和 `-ResumeContracts`。配对下载对照用一格、`-LargeDownload -ExpectTuned` 和对应的 `-CompareBaselineHost`。

### 公网内容交付专项

[公网 Player 验收](ResourceUpdates/Invoke-PublicContentUpdates.ps1)显式使用独立 HTTPS 发布目录。[离线合同检查](Tests/Test-YLPublicContentUpdatesNoUnity.ps1)在 CI 中用本地夹具检查导出范围和响应判定。日常测试、离线 CI 和本地故障模拟不访问交付服务器。每个版本、安装基线和测试组合分配不同目录，使用隔离测试身份。脚本不部署、不改服务器配置。

1. 在 Windows 运行 `-Action Prepare -Profile Unity6 -Cell Plain -Unity $unity -WorkspaceRoot $workspace -PublicBase https://cdn.example.com/tests/run-001/u6/plain/`。其余组合改用 `Unity2022` 或 `Encrypted` 及独立 URL。保留生成的回执、安装树和本轮输入，后续操作沿用同一工作根。
2. 只按 `public-export.json` 的 A 阶段清单发布不可变文件。用[两端对象核对](ResourceUpdates/Test-PublicDeliveryObjects.ps1)传入 `-Export $export -Origin https://origin.example.com/ -Stage A -Receipt $newReport`。源站与 CDN 使用相同相对路径。核对通过后更新本轮公告，再加 `-Announcement` 核对公告，另选新的检查回执路径。空制品列表会记录 `NoObjects`，仍需发布公告。
3. 使用 Player 回执运行 `-Action Baseline -Receipt $receipt -WorkspaceRoot $workspace`。成功后按相同顺序发布 B，核对时使用 `-Stage B`。保留 B 依赖的 A 对象。
4. 依次运行 `-Action Online`、`-Action Offline`，均传入同一 Player 回执和工作根。核对实际内容、重启版本、离线及回滚结果。普通补丁另核对真实断点偏移、HTTP 响应和最终摘要。完整下载回退与成功续传分列。普通补丁的整体 `Passed` 表示交付流程通过，只有 `restartedTransfer.resumeSucceeded` 为真才证明续传通过。
   - `206 Partial Content` 表示从持久偏移继续接收并验证了剩余字节。
   - `200 OK full body fallback` 表示存在检查点，最终安全回退到完整下载。
   - `200 OK full body without checkpoint` 表示源端或 CDN 缺少强 ETag。此时 `interruptedTransfer.checkpointAvailable` 为假，重启须从零下载并核对长度和摘要。续传前置不足应单列。
5. 公网专用 Player 通过构建参数启用 `YL_RESOURCE_PUBLIC_DELIVERY_PROBE`。离线轮次只在本进程为签名更新及对应密文客户端设置拒绝连接的本地代理。先核对本地资源操作没有发起连接，再让同一更新客户端请求公告，要求记录真实阻断和传输失败。该证据限于受测交付链路。常规 Player 不编入此代理入口，不需要修改系统网络设置。
6. 两端检查会读取源站对象一次、CDN 对象两次，可能预热边缘缓存。按实际响应记录命中情况，客户端空缓存与 CDN 未命中分别报告。未经确认不要发布整棵输出目录或清理其他轮次。

### Action 原生画面

先跑 `Special/Action` 准备自有宿主。确认宿主已关闭且使用干净场景，将 `$hostProject` 设为本轮宿主路径。交互 Editor 保持打开，XML 与画面写入宿主的 `Logs`。

```powershell
& $unity -projectPath $hostProject -ylTestInteractive -executeMethod YLFramework.Tests.Actions.ActionVisualTests.RunManualAcceptance -ylActionVisualRun ([guid]::NewGuid().ToString('N'))
```

## 工具自检

测试工具合同见 [Test-YLTesting.ps1](Tests/Test-YLTesting.ps1)，排版约定见[代码规范](../../PackageSources/com.kano.ylframework/Documentation~/CodingStyle.md)。[格式工具](../Packaging/README.md#格式工具)和[分析器重建](../Packaging/README.md#重建与验证)仅适用于开发仓库。

只检查定向范围、回执、缓存回收和窗口清理可用 `-Group Results`。完整自检已包括入口清单、[只读核对](Tests/Test-YLCheck.ps1)、[缓存回收](Tests/Test-YLTestMaintenance.ps1) 和[布局恢复](Tests/Test-YLWindowLayout.ps1)。

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File Tools/Testing/Tests/Test-YLTesting.ps1 -TemporaryRoot $workspace -Group All
```

### 离线文档检查

仓库首页应链接[开发工具导航](../README.md)。主包手册首页按 `package.json` 的 `samples` 逐项链接样例目录下的实际文件。目录链接和图片不计为样例入口。

编写手册和源码 XML 时遵循[文档编写规范](../Documentation/README.md)。[手册模板](../Documentation/ManualTemplate.md)中的完整示例参与下述检查。[API 模板](../Documentation/ApiTemplate.md)演示的 XML 注释需结合实际声明核对。

从仓库根目录运行 [Test-YLDocumentationNoUnity.ps1](Tests/Test-YLDocumentationNoUnity.ps1)。两种检查都不启动 Unity、不执行示例、不写出程序集。

```powershell
$check = 'Tools/Testing/Tests/Test-YLDocumentationNoUnity.ps1'
pwsh -NoLogo -NoProfile -NonInteractive -File $check
```

默认命令也由现有 CI 调用，只需要 Git 和 PowerShell Core 7.6+。除仓库链接、锚点和包导航外，它还检查模块手册与快速开始的五行接入表、所属包、清单与实际 asmdef 名称、程序集行和列中的声明、[示例分类](../../PackageSources/com.kano.ylframework/Documentation~/README.md#如何使用示例)及 C# 语法。Roslyn 按 C# 9 解析，含条件编译的代码另查 `UNITY_EDITOR` 分支，涉及 `DOTWEEN` 时也检查启用该宏的分支。没有 Unity 引用时不判断类型和成员是否存在。只跑内存自检用 `-SelfTest`。

**完整示例编译**　在已完成 UPM 解析与脚本编译的 Windows 开发宿主上，额外传入与 `ProjectSettings/ProjectVersion.txt` 一致的 Unity.exe 绝对路径。以下示例沿用本页的 `$unity` 变量。

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File $check -Unity $unity
```

该模式核对 Editor 版本和依赖解析，按实际 asmdef 从当前产品源码建立引用，区分运行时和 Editor 编译条件。使用本机 Unity 引用集、`Library/ScriptAssemblies` 中的外部包 DLL、UPM 的 Json.NET、随包 MiniExcel 及开发宿主的 DOTween SDK。DOTween 适配还要求宿主在 Standalone 下定义 `DOTWEEN`。依赖变更后须先让宿主完成编译。缺少引用、版本不匹配或源码编译失败会返回非零退出码。此检查不覆盖所有平台、脚本宏、Analyzer 诊断、场景运行或 Player 裁剪。

**维护 C# 示例**　在代码围栏前紧邻的说明段落开头写 `**完整示例**`、`**方法片段**` 或 `**API 示意**`。支持反引号和波浪号围栏，语言标记支持 `csharp`、`cs` 和 `c#`。在语言标记后用空格添加以下选项。

| 围栏开头 | 作用 |
| --- | --- |
| `csharp` | 完整示例默认单独编译，直接引用取自接入表「程序集」行的行内代码。方法片段和 API 示意按方法体检查语法，不编译业务上下文。 |
| `csharp refs=YLFramework.Runtime,UnityEngine.UI` | 指定接入表中引用的子集，逗号间不加空格。完整示例仅用这些直接引用编译，片段和 API 示意只核对所列引用是否已声明。 |
| `csharp group=ItemMenu` | 同一页同组的完整脚本一起编译，引用须一致。可与 `refs=` 合用。 |
| `csharp member` | 方法片段或 API 示意包含方法或字段声明时，按类成员解析。 |
| `csharp diagnostic` | 仅限有意展示诊断的 API 示意。单独统计，排除语法和编译检查。 |
| `json asmdef` | 可复制的程序集引用配置。`references` 必须与该页「程序集」行的引用集合一致。 |

表头以「程序集」结尾时，检查该列行内代码中的程序集名称。同一单元格内的 `.Editor`、`.TMP` 等简写接在前一个完整名称之后。

检查失败时按输出的 Markdown 路径和行号定位问题。完整示例应声明类型，避免顶层语句。需要 Unity 生命周期、外部资源或特定 SDK 的运行行为，按[分级验证](#分级验证)补相应检查。

## CI 边界

[Repository Tooling (No Unity)](../../.github/workflows/dotnet.yml) 校验仓库工具和包合同，并核对固定提交打包。Unity、Player 和设备验收走本页对应入口。合入证据应标明实际运行范围和结果路径。
