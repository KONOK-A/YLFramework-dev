# YLFramework 开发工具

[仓库首页](../README.md) · [框架手册](../PackageSources/com.kano.ylframework/Documentation~/README.md) · [测试](Testing/README.md) · [打包](Packaging/README.md)

本页供维护开发仓库时使用。产品源码、模板和随包手册在 [PackageSources](../PackageSources)。[开发宿主](../Assets/Scenes/YLFrameworkDev.unity)、[作者工具](../Assets/Editor/YLFrameworkDev)、[仓库测试](../Assets/Tests/YLFramework) 和本目录不随 UPM 包分发。

## 按任务找入口

在仓库根目录用 Windows PowerShell Core 7.6+ 执行。用下方命令查看宿主选择提示 `hostGuide`、测试层级和模块。命令只读清单，不启动 Unity。

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File Tools/Testing/Invoke-YLTests.ps1 -Action List
```

| 要做的事 | 入口与核对重点 |
| --- | --- |
| 验证本次改动 | 按[分级验证](Testing/README.md#分级验证)选择入口，按[快速开始](Testing/README.md#快速开始)运行。先看 [`summary.json` 的终态](Testing/README.md#结果解释)，再对照选集与 XML。 |
| Unity 窗口验收与实拍 | 先看[宿主选择](Testing/README.md#快速开始)，复用同一工作根。批末核对[探针缓存回收](Testing/README.md#空间盘点与缓存回收)。 |
| 新增或调整测试 | 先查[测试与夹具归属](#测试与夹具归属)，更新 [TestSuites.json](Testing/TestSuites.json)，执行[测试入口完整性检查](Testing/README.md#测试入口完整性)。 |
| 排查测试工具 | [工具自检](Testing/README.md#工具自检)覆盖运行器和回执规则。[CI 工作流](../.github/workflows/dotnet.yml)列出仓库离线检查。 |
| 检查 C# 改动 | [格式工具](Packaging/README.md#格式工具)的 `Check` 模式检查编码与排版。按[代码规范](../PackageSources/com.kano.ylframework/Documentation~/CodingStyle.md)复核命名、调用顺序与契约。 |
| 更新 API、示例或图标 | 按[文档编写规范](Documentation/README.md)维护手册与 XML，执行[离线文档检查](Testing/README.md#离线文档检查)。图标从 [SVG 原件](EditorIcons/README.md)导出，保留许可与现有资产 GUID。 |
| 预览或打包产品 | 按[包清单与文件规则](Packaging/README.md#清单与包内容)核对源码。[本地预览](Packaging/README.md#本地产品仓库原型)读取当前工作区，[固定提交候选](Packaging/README.md#构建固定提交候选)从指定提交构建。 |
| 查旧结果、回收空间 | 先查[结果复用](Testing/README.md#结果复用)，再[预览工作根占用和缓存候选](Testing/README.md#空间盘点与缓存回收)。[常规结果轮换](Testing/README.md#常规结果轮换)单独管理历史报告。 |

## 测试与夹具归属

| 位置 | 维护内容 |
| --- | --- |
| [EditMode](../Assets/Tests/YLFramework/EditMode) / [PlayMode](../Assets/Tests/YLFramework/PlayMode) | 框架行为和 Editor 工具的用例。[Integrations](../Assets/Tests/YLFramework/Integrations) 放包间适配或外部 SDK 组合测试。 |
| [Fixtures](../Assets/Tests/YLFramework/Fixtures) | 按模块存放测试资产、探针和构建辅助代码。跨模块共用的路径解析和探针在 [Shared](../Assets/Tests/YLFramework/Fixtures/Shared)。 |
| [Infrastructure/Editor](../Assets/Tests/YLFramework/Infrastructure/Editor) / [Acceptance](../Assets/Tests/YLFramework/Acceptance) | 前者对接 Unity Test Framework、管理 Player 进程和回执。后者提供专项验收的场景、脚本和资源。 |
| [Testing/Common](Testing/Common) / [Testing/Tests](Testing/Tests) | 前者实现测试工作根、进程、输入和结果管理，后者验证这些工具的行为。独立的内容更新与加密验收分别见 [ResourceUpdates](Testing/ResourceUpdates) 和 [ResourceEncryption](Testing/ResourceEncryption)。 |

**用例选择和宿主输入分开核对。** [运行器](Testing/Invoke-YLTests.ps1)与[离线入口检查](Testing/Tests/Test-YLTestInventory.ps1)共用[源码范围](Testing/Common/Results.ps1)。`editTests`、`playTests` 指定测试源码，`nativeSources` 和 `nativeFixtureInputs` 决定还需带入哪些 Unity 资产。最终选集还受程序集、模式、分类和排除项影响。改动后核对实际宿主中的文件和 `selection.json` 中的完整用例名。

### 容易混淆的入口

- **Core 资源回归**　[YLCoreSmokeModule.FixtureRoot](../Assets/Tests/YLFramework/Fixtures/Shared/YLCoreSmokeModule.cs) 指向 [YLCoreResourceModule](../Assets/Tests/YLFramework/Fixtures/Core/YLCoreResourceModule)。在这里维护 Prefab、表格和场景，由 [CoreSmokeAssetFixture](../Assets/Tests/YLFramework/Fixtures/Core/Editor/CoreSmokeAssetFixture.cs) 校验并登记资源。定向验证用 `Daily/Core` 的 `-TestClass CoreResourcePlayModeTests`。
- **两份同名场景**　旧目录 [YLCoreSmokeModule](../Assets/Tests/YLFramework/Fixtures/Core/YLCoreSmokeModule) 仅保留场景及其元数据。[发布边界用例](../Assets/Tests/YLFramework/EditMode/Editor/Resource/ResourceCurrentPublicationTests.cs) 同时检查新旧场景和默认 UI Prefab，防止引入资源自动启动组件。用 `Daily/Generators` 的 `-TestName FrameworkPrefabsAndScenesDoNotContainResourceBootstrapComponents` 验证。
- **UI 与原生音频**　[Acceptance/Core](../Assets/Tests/YLFramework/Acceptance/Core) 的脚本共用 [YLFramework.UI.Acceptance](../Assets/Tests/YLFramework/Acceptance/Core/YLFramework.UI.Acceptance.asmdef) 的编译条件。界面和调试器的 Player 验收用 [Special/CoreUIPlayer](Testing/README.md#ui-窗口与原生输入)，同目录的 [AudioAcceptanceEntry](../Assets/Tests/YLFramework/Acceptance/Core/AudioAcceptanceEntry.cs) 用 [Special/AudioNative](Testing/README.md#专项条件) 验证。

## 专项维护与输出

| 入口 | 何时使用、写到哪里 |
| --- | --- |
| [Analyzer 构建](YLFramework.Analyzers/build.ps1) | 改规则后按[源码校验](Testing/README.md#analyzer-源码校验)核实部署。输出在 `Temp/YLFramework.Analyzers/`，仅显式 `-Deploy` 会替换主包 Analyzer DLL。 |
| [MiniExcel 恢复](Excel/Restore-MiniExcel.ps1) | 仅恢复锁定版本时使用。`-DownloadOnly` 下载到 `Temp/Extensions.Data.Excel/Dependency/`，默认执行还会在校验后写入 Excel 包的插件和许可证目录。 |
| [HybridCLR 原生源码](HybridCLR/Prepare-HybridCLRNativeSource.ps1) | 按[原生前置](Packaging/README.md#hybridclr-原生前置)准备或验证指定工作根中的源码与清单。保留冻结基座和原始输入。 |
| [产品导出](Packaging/Export-YLProduct.ps1) | 先用 `-CheckOnly` 校验，再导出到仓库外的新目录。调整产品导航和阅读器时修改 [Product](Packaging/Product) 下的模板与脚本，再重新导出。 |
