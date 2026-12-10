# 测试工具说明

[测试入口](Invoke-YLTests.ps1) · [模块清单](TestSuites.json) · [专项](#专项运行) · [结果](#结果解释) · [清理](#保留与清理)

## 快速开始

在仓库根目录使用 Windows PowerShell Core `7.6+`。先列出入口，再选一个层级和模块运行。将 `$unity` 设为实际的 `Unity.exe`。示例读取当前进程的 `YL_TEST_UNITY`。

```powershell
$runner = 'Tools/Testing/Invoke-YLTests.ps1'
$workspace = 'G:/Unity/Tests'
$unity = $env:YL_TEST_UNITY

pwsh -NoLogo -NoProfile -NonInteractive -File $runner -Action List
pwsh -NoLogo -NoProfile -NonInteractive -File $runner -Action Run -Suite Daily -Module Save -Unity $unity -WorkspaceRoot $workspace
```

`Run` 自动发现当前用例。只有事先要核对选集时才单独跑 `Discover`。`Run -Selection` 会重新核对当前输入和用例。单次操作的默认超时为 `600` 秒，可用 `-TimeoutSeconds` 调整。

本机用仓库外的测试工作根，由工具管理 `Hosts`、`Cache`、`Results` 和所有权标记。标准 Editor 为 `2022.3.62f3` 与 `6000.3.27f1`，完整 ProductVersion 以 [TestSuites.json](TestSuites.json) 为准。

离线测试使用 .NET SDK `10.0.404` 和 NUnit `3.14.0`。Quick 由 Unity Mono 执行，`Special/Save` 的 BCL 用例使用 .NET Runtime `10.0.15`。离线引用来自来源工程在对应 Editor 下的真实包解析结果。

## 模块范围

| 要验证的内容 | 常用入口 |
| --- | --- |
| 离线逻辑 | `Quick/Reddot`、`Quick/Domain`、`Quick/Behavior` |
| 框架基础、UI、HTTP、资源生命周期 | `Daily/Foundation`、`Daily/Core`、`Daily/Action`、`Daily/Audio` |
| 游戏逻辑、物理与创作 | `Daily/Gameplay`、`Daily/Movement2D`、`Daily/StateMachine`、`Daily/Overlap` |
| 存档、数据、本地化、工作簿 | `Daily/Save`、`Daily/DataAssets`、`Daily/Localization`、`Daily/Excel` |
| Addressables、生成器与帮助工具 | `Daily/ResourceAddressables`、`Daily/ResourceAddressablesRuntime`、`Daily/Generators`、`Daily/Help` |
| Player、正式内容构建和组合验收 | `Special/SavePlayer`、`Special/ActionTimingIL2CPP`、`Special/ResourcePackedCatalog`、`Special/ExcelGameplay` 等 |
| 安装、卸载、组合包与发行 | [打包与发行准备](../Packaging/README.md) |

按改动选择单个入口，完整列表以 `-Action List` 为准。Core、Audio、DataAssets 和 Gameplay 各跑自身的资源回归。DataAssets 与 Gameplay 的同宿主交互用 `Daily/ResourceAddressablesConsumers`。

### 模块结项必需项

框架模块开发或功能改动结项，须用受支持的 Unity 在实际目标平台**构建并运行 IL2CPP Player**，确认正常退出。分列 Editor、Player 构建和运行结果，并记录版本、后端、裁剪、输入与退出状态。前置不足记为未完成，交付前核对[本轮测试缓存清理](#本轮测试缓存清理)。

## 结果解释

常规入口用终端 JSON 的 `summary` 找到 `Results` 下的本轮目录。先看 `status` 和 `reason`，再核对 `selection.json`、NUnit XML 和进程日志。`Completed` 表示发现完成，`Passed` 需实际用例、程序集、模式与结果匹配，且进程和清理正常收尾。缺前置、超时和取消按实际状态报告。

| 专项 | 终态回执 |
| --- | --- |
| Addressables Player | `Results/ResourceAAIL2CPP/<run-id>/execution.json` |
| 加密交付 | `Results/FrozenEncryption/<run-id>/frozen.json` |
| 固定提交安装／移除 | `Results/NativeDeliveryFinal/<run-id>/p0-c.json` |
| ResourceUpdates Player | `Results/ResourceUpdates/<run-id>/summary.json`，大包和空间等专项有各自的结果组 |

## 保留与清理

### 本轮测试缓存清理

本轮通过、失败或中止后，先保全日志、回执和验收输入。核对归属、进程、租约及原路径依赖后，回收本轮可重建且已无用途的缓存和 Player。固定现场、仍用于验收或复现的原件、唯一或归属不明的数据保留原位。交付时复核实际清理结果和保留原因。

### 常规结果轮换

`Clean` 默认预览。核对候选后加 `-Apply`，仅处理当前工作根内所选模块与层级的 `Run` 和 `Discover` 结果。

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File $runner -Action Clean -Suite Daily -Module Save -WorkspaceRoot $workspace
```

轮换按 Action、Suite、模块和 Editor 身份分组，每组留最新 1 份普通通过或发现完成记录，以及 3 份非普通终态。常规入口的 `-KeepArtifacts` 固定结果。使用中和无法确认归属或完整性的目录受保护。

### 专项产物回收

- 一次性 Player 专项普通通过后保留回执并回收宿主。固定提交验收、显式 `-KeepArtifacts` 和未通过的轮次保留已有现场。
- ResourceUpdates 普通通过后回收 Player、应用数据、缓存和构建产物。`RU` 原位留下 `.yl-inputs.json` 与 `PackageSources` 供 `-CompareBaselineHost` 重建，配对的 `RP` 宿主随本轮回收。需要原安装时加 `-KeepArtifacts`，失败轮次也保留已有现场。
- 用 `retention.json` 核对回收。`Pruned` 表示保留冻结源码，`Removed` 表示宿主已移除，`Pinned` 表示现场已固定。出现 `CleanupFailed` 或只有 `retirement-intent.json` 时，按宿主身份复核。历史 `Archive` 按原归属管理。

## 专项运行

### 专项条件

- `Special/DOTween` 用 `-DOTweenArchive` 提供批准的完整 Standard SDK。`Special/HybridCLR` 和 `Special/ResourceAddressablesHybridCLR` 用批准的 Git SDK。原生安装和热更见[打包说明](../Packaging/README.md)。
- `Special/CoreClipboard` 与 `Special/Behavior` 的原生窗口用例需要真实桌面并串行执行（原生窗口事件不代替完整拖拽、缩放与主题等人工交互；Behavior 另有离线 `Quick/Behavior` 与物理/作者资产 `Daily/Behavior` 入口）。`Special/AudioNative` 需要实际音频输出和 DSP。
- `Special/PoolingPlayer` 和 `Special/PoolingIL2CPP` 分别用 Mono 与 IL2CPP 测同一负载。Release 记录耗时，Development 记录校准后的 `GC.Alloc` 事件数。详见[Pooling 验收夹具](../../Assets/Tests/YLFramework/Fixtures/Pooling/Editor/PoolingPlayerTests.cs)。
- 实建 Catalog 合同（`ResourcePackedCatalog`）覆盖 Unity 2022 Packed 的 JSON 和 Unity 6 Schema Driven 的二进制编码。Unity 2022 的显式二进制用 `Special/ResourcePackedCatalogBinary`。

### UI 窗口与原生输入

通过 `Invoke-YLTests.ps1` 运行的 Windows 图形 Editor 测试可在 Editor 正常退出后清理本轮唯一残留的 Unity Hub。运行器核对 Windows Job 成员、父进程、创建时间和已登记的 Microsoft Store 安装路径，再通过进程句柄结束该实例。回执用 `ExitedWithOwnedHubCleanup` 记录这一结果。宽限期到点时发现其他残留，或收尾仍需整组清理时，结果为 `DescendantsAlive`。已有 Hub 位于本轮 Job 之外。

`Daily/Core` 执行开窗、资源、排序和作者工具的 EditMode / PlayMode 用例。`Special/Core` 在禁用 Domain Reload 的独立宿主中进入和退出 Play 两次。新宿主先保存 Both 输入设置，下一次 Editor 启动按实际编译的输入后端发现用例。两类入口的 `summary.json` 均给出本轮 `host.path`。

在该测试宿主关闭 Editor 后，可用同版本 Unity 加 `-batchmode -quit -buildTarget Win64 -projectPath <host> -executeMethod YLFramework.Editor.UIPanelAcceptanceBuild.BuildWindows64IL2CPP` 构建图形验收。向该进程传入 `YL_TEST_OUTPUT_ROOT`，将 Player 写入指定结果目录下的 `UI.Panel.IL2CPP/UIAcceptance.exe`。构建器设置 Development、IL2CPP、Medium stripping 和场景探针符号。已安装 TMP 时，验收使用官方 TMP Essential Resources。`Special/Core` 在工具自己的宿主中等待官方资源导入完成。单独构建时，先在构建宿主导入已安装包的 `TMP Essential Resources.unitypackage`。普通运行使用图形窗口，核对 `ROOT_HUD_MODAL_PASS`、`NESTED_PANEL_OWNERSHIP_PASS`、`OPEN_CLOSE_ORDER_PASS`、实际下拉框点击、文本焦点与输入系统交接记录、`UI34 PLAYER_PASS`、`UI34 QUIT_PENDING_PASS` 和自然退出码 0。 [构建入口](../../Assets/Tests/YLFramework/EditMode/Editor/Core/UIPanelAcceptanceBuild.cs)

另外启动同一 Player，传入 `-ylUiBenchmark <新的绝对 JSON 路径>`。基准分别记录 8、32、128 个窗口处于稳定显示、每窗一个控件且无手势捕获时的 `YL.UI.Display`、`YL.UI.Reconcile` 和每帧 GC 分配字节数，输出原始帧、P50 与 P95。比较时固定场景、分辨率和设备，轮流运行两个版本。 [性能夹具](../../Assets/Tests/YLFramework/Acceptance/Core/UIPanelReconcileBenchmark.cs)

### Resource 工作台

`Daily/ResourceAddressables` 在仅安装主包的独立宿主中验证工作台、诊断和扩展边界，`Daily/ResourceWorkbenchEncryption` 在同时安装主包和加密包的独立宿主中验证加密概览、提醒和只读性。`Special/ResourceCurrentPublication` 使用仅主包宿主覆盖关闭 Domain Reload 的录制、停止后首开、脱敏以及既有内容和 Player 验收。场景退出用例分别启用和禁用场景重载，检查持有租约、延迟激活与尚未交付的请求在回到编辑模式后均完成清理。

两版宿主使用 `6000.3.27f1` / Addressables `5.0.0` 与 `2022.3.62f3` / Addressables `1.29.0`。在 `G:/Unity/Tests` 串行运行，按版本与入口核对实际包集合、测试选集、结果 XML 和 `summary.json` 中的输入哈希。

### Resource Addressables Win64 Player

[Player 入口](Invoke-YLResourceAddressablesPlayer.ps1)默认执行 Win64 Release IL2CPP。`-Profile Unity2022` 和 `-Profile Unity6` 各自配对应 Editor。`-ScopeCloseBenchmark` 和 `-EncryptedRemoteGroup` 都使用 `Release -Graphics`。加密交付按需选后端与布局。Unity 2022.3 还可单独传 `-BinaryCatalog` 验证启用 `ENABLE_BINARY_CATALOG` 后的实际 Player，默认 JSON 仍需单独运行。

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

测试工具合同见 [Test-YLTesting.ps1](Tests/Test-YLTesting.ps1)，格式和分析器见[代码规范](../../PackageSources/com.kano.ylframework/Documentation~/CodingStyle.md#格式工具)。

### 离线文档检查

```powershell
pwsh -NoProfile -NonInteractive -File Tools/Testing/Tests/Test-YLDocumentationNoUnity.ps1
```

## CI 边界

[Repository Tooling (No Unity)](../../.github/workflows/dotnet.yml) 校验仓库工具和包合同，并核对固定提交打包。Unity、Player 和设备验收走本页对应入口。合入证据应标明实际运行范围和结果路径。
