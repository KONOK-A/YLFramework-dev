# 打包与发行准备

本目录维护 UPM 产品清单、固定提交制品构建和后续发行准备。框架尚未正式发布；存在构建工具和 OpenUPM 模板不表示 Registry 已有可安装版本。日常源码接入见[安装指南](../../PackageSources/com.kano.ylframework/Documentation~/Installation.md)，测试隔离与结果约定见[测试工具说明](../Testing/README.md)。

## 本地产品仓库原型

[Export-YLProduct.ps1](Export-YLProduct.ps1) 把开发工作区的产品内容投影为独立目录。开发仓库是唯一维护源，预览目录供浏览、从磁盘安装和复核。工具不创建 Git 历史、不推送、不打 Tag，也不调用外部包源。

| 目标 | 来源及导出规则 |
| --- | --- |
| `CHANGELOG.md`、`LICENSE` | [版本记录](Product/Changes.md)使用同批版本。根许可证逐字节复制。导出器不生成产品根目录的 `README.md`。 |
| `Packages/<包 ID>/` | 以 [PackageCatalog.json](PackageCatalog.json) 和各包 `files` 为边界，沿用包清单、同版依赖、DLL、GUID 和样例校验。导出真实 DLL，保留源码、资产、`.meta`、第三方声明及 `Samples~/`。根属性防止换行转换，省去包内开发用 LFS 规则。 |
| `package.json` 和包内 Markdown | 清单直接声明目标仓库 `KONOK-A/YLFramework` 和 `Packages/<包 ID>`。预览和打包都保留同包链接，跨包引用在独立包里标明目标包 ID 和文件位置。目标仓库尚未发布。 |
| `Documentation/` | 从同一批手册生成入门、架构、主包及选装能力目录。[示例索引](Product/Samples.md)指向包内原件。[文档首页](Product/Home.md)连接使用指南和 API。跨包链接在汇总页内指向对应手册和章节。 |
| `Documentation/API/` 与 `Documentation/index.html` | Roslyn 按已解析的 Windows 开发宿主配置，从审核过的相同源码编译 Runtime 和 Editor。按程序集和类型生成 Markdown，标出缺失摘要，排除样例程序集、编译器合成成员与第三方 SharpZipLib 源码。HTML 内嵌手册、API 和搜索，源码及样例链接需要保留完整目录。 |

在开发工程根目录使用 PowerShell Core 7.6+，传入已完成包解析和编译的当前 Unity 6 Editor 路径。全量 API 需要 Windows Standalone 支持、HybridCLR 9.0.3、DOTween SDK 与对应宏。先校验输入、产品内链接和标题锚点，全部成功后才写出。单独运行 `-CheckOnly` 可在内存中预检。`-OutputRoot` 须指向开发仓库外、父目录存在的新目录。已有输出一律拒绝，重新预览请选新路径。

```powershell
$unity = 'G:/Unity Editor/6000.3.27f1/Editor/Unity.exe'
$export = 'Tools/Packaging/Export-YLProduct.ps1'
pwsh -NoLogo -NoProfile -NonInteractive -File $export -Unity $unity -CheckOnly
pwsh -NoLogo -NoProfile -NonInteractive -File $export -Unity $unity -OutputRoot 'G:/Unity/Projects/YLFramework'
```

**交付规则**　开发目录 `PackageSources/<包 ID>` 仅作来源。[共享打包入口](Build-YLRegistryPackages.ps1) 的 `New-YLProductPackageSet` 审核输入后产生产品文件集合。预览直接读取这份集合，固定提交构建先把它写入隔离的 `Packages/<包 ID>`，再由 npm 打包。Git 依赖使用 `?path=/Packages/<包 ID>#<产品提交>`。来源提交和 CI 生产者仍归开发仓库。工作区预览可能包含未提交修改，不作为正式候选。

使用说明在所属包手册中维护。[链接处理](Product/Links.ps1)按 Markdown 链接节点及其源码位置转换。外部网址、代码示例和普通正文保持原样。开发工程的构建、测试和工具维护操作放在本页，避免导出时按标题删除段落。

## 清单与包内容

[PackageCatalog.json](PackageCatalog.json) 定义自有包 ID、程序集归属、显式门控和特殊负载；版本、直接依赖及文件白名单读取各包 `package.json`。

- 每个包保留包根 `README.md`、`LICENSE.md`、`package.json` 及其现有元数据。
- 顶层文件/目录必须获 `files` 明确允许且真实存在。新增手册应声明 `Documentation~`，不能仅在源码中看到文件就假定会打包。
- 普通 Unity 资产要求配套 `.meta`。`Documentation~` 整棵树免补 `.meta`；`Samples~` 只有根目录本身豁免，样例文件和子目录仍需各自的 `.meta`。移动已有资产时保留对应元数据，不复制 GUID。
- 产品包不能夹带 Tests、宿主 Assets/Packages/ProjectSettings、Tools、缓存或本机配置。样例隐藏输入与显式导入副本分别管理。
- 依赖 DLL、第三方许可证、MiniExcel 来源与条件适配源码都是实际负载，不能因默认未编译就漏包。

维护包清单时同时检查真实 asmdef、Version Define、Editor/Player 图和安装前置，不增加无实现的空包来满足引用。

## 验证工作区内容

新增/移动文档、修改 `files` 或元数据后，可在不启动 Unity 的情况下验证当前工作区：

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File Tools/Testing/Tests/Test-YLRegistryPackagesNoUnity.ps1 -TemporaryRoot $env:TEMP
```

入口要求 Windows PowerShell Core `7.6+`，将当前 `PackageSources` 复制到自有临时夹具，检查白名单、必需文档、依赖、元数据、GUID 与负载。它会创建工具自己的临时目录，不覆盖给定父目录的其他内容。

本地可用 `-NodeRoot` 为工作区夹具额外运行固定版本的真实 npm pack。CI 的 `Package registry contracts` 任务运行夹具合同和 [Test-YLUpmPackages.ps1](../Testing/Tests/Test-YLUpmPackages.ps1)，检查来源包的文档、元数据、资产 GUID 和样例布局。CI 在固定提交候选任务中执行真实 npm pack。

## 构建固定提交候选

[Build-YLRegistryPackages.ps1](Build-YLRegistryPackages.ps1) 使用 Git 提交构建候选，不直接打包未提交的工作区。要求固定 Node `22.23.3`、随附 npm `10.9.9`、PowerShell Core `7.6+`、Git 与 Git LFS；使用已准备的工具环境，不修改全局 Node/npm 配置或带入令牌。回执保留真实 PowerShell 完整 patch 版本，不把最低版本标签写成实际工具链；复现候选仍须核对同一回执和制品字节。

从仓库根执行，先把 `YL_PACKAGE_WORKSPACE` 设为仓库外、明确自有的绝对输出根：

```powershell
$repository = (git rev-parse --show-toplevel).Trim()
$commit = (git rev-parse --verify HEAD).Trim()
$packageWorkspace = $env:YL_PACKAGE_WORKSPACE
pwsh -NoLogo -NoProfile -NonInteractive -File Tools/Packaging/Build-YLRegistryPackages.ps1 -Repository $repository -SourceCommit $commit -OutputRoot $packageWorkspace
```

源提交须为真实完整 SHA，已有未知目录不会被领养。工具在独立 checkout 中取得该提交并物化 LFS，以隔离的 npm 配置和缓存各打包两次。两次均使用 `npm pack --ignore-scripts --offline`，核对交付包的内容摘要及 npm 报告的 SHA-512 integrity，并验证打包前后来源和暂存文件的原始字节。

输出 `artifacts/` 包含各包 `<包ID>-<manifest版本>.tgz` 和 `release-manifest.json`。同批版本和自有依赖精确一致，回执记录：

- 源提交、工具链及 Local/CI producer 身份。
- 包依赖、tarball SHA-256、SHA-512 integrity 与完整文件集合。
- 逐文件原始字节及语义摘要；仅 `package.json` 允许严格 JSON 的属性语义规范化，其他文件不能任意改字节。

解包前审计 `package/` 根、路径、大小写、重复项、链接、类型、数量、大小和完整性。不能拿同版本本地重包结果替换已固定候选，也不能复用改动前的 payload 摘要。

## 安装与组合检查

`Test-YLDistribution.ps1` 验证主包来源、内容、图及显式 Player 冒烟；`Test-YLIntegrationPackages.ps1` 验证指定自有闭包或 SDK 组合，共用工具自有 owner、lease、进程与结果约定。

最小包检查示例，从仓库根使用实际 `$unity` 与独立 `$workspace`：

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File Tools/Testing/Tests/Test-YLIntegrationPackages.ps1 -Unity $unity -WorkspaceRoot $workspace -PackageId com.kano.ylframework -PackageSource File
```

| 来源 | 前置与证据 |
| --- | --- |
| File | 当前受管本地源码，不证明 Git 或 Registry 解析 |
| Git | 工具 GitFixture 或明确 GitRemote；两者分别记录，不混称远端安装 |
| LocalTarball | `-ReleaseManifest` 指向真实冻结回执，闭包全部使用已校验 tgz；不证明 Registry |
| Registry | 先真实发布并具备 HTTPS metadata、tarball、CI Release 字节与 generated lock，再提供 Registry URL/version 与回执；当前未发布状态不能直接运行成功 |

Registry scopes 不接管 `com.unity`。包版本相同不代表来源相同；每轮联合核对实际 PackageInfo、manifest、锁图与完整 payload。首次安装使用空的新 host/cache，暖重开、移除或阴性重试不算另一轮冷安装。

`-PackageId` 从真实包依赖计算最小闭包，不强装可选适配；与 `-Integration` 互斥。`-Integration` 可选 `Excel`、`ExcelGameplay`、`ReddotSave`、`DOTween`、`HybridCLR`、`MovementOverlap`、`AllPackages`，由固定 profile 决定 roots，不接收任意多根。

- ExcelGameplay 与 ReddotSave 显式测试双方安装、单方移除/恢复和最终移除，验证适配程序集随包存在性变化，保留项目哨兵数据及 `.meta`。
- MovementOverlap 与 AllPackages 使用固定中立生命周期；AllPackages 安装清单全部 roots，启用真实包级适配但不暗中安装 DOTween SDK 或设置宏。
- [Test-YLOptionalAdapters.ps1](../Testing/Tests/Test-YLOptionalAdapters.ps1) 在自有夹具验证 neither、feature-only、backend-only、both 与移除 backend；NoUnity 清单检查不能代替此 Unity 编译矩阵。
- 示例导入单独在工具自有安装宿主进行；卸载用不引用框架/Json.NET/SDK 的中立探针，不以删用户数据或业务源码来制造通过。

DOTween SDK 专项与普通 Action 分开：`Required` 要求批准的完整 Standard archive、实际程序集与 `DOTWEEN`；`Absent` 不投放 SDK/宏；`SdkOnly` 投放 SDK 但验证宏及 Editor 导入状态；`DefineOnly` 缺 SDK，在启动 Unity 前报告前置不足。阴性结果不是 Required 正向通过。详情和行为入口见[测试专项条件](../Testing/README.md#专项条件)。

## Player 冒烟

默认分发检查验证安装和编译图，再做 Windows64 Mono 构建；显式 `-RunPlayer` 才加入两次真实运行，`-Backend IL2CPP` 选择独立后端前置：

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File Tools/Testing/Tests/Test-YLDistribution.ps1 -Unity $unity -WorkspaceRoot $workspace -RunPlayer
pwsh -NoLogo -NoProfile -NonInteractive -File Tools/Testing/Tests/Test-YLDistribution.ps1 -Unity $unity -WorkspaceRoot $workspace -Backend IL2CPP -RunPlayer -TimeoutSeconds 2400
```

消费宿主直接固定对应 Editor 的 Addressables，核对 Registry 来源、锁和实际加载版本。Unity 2022.3 的候选编译图可能列出官方测试框架 1.1.33 的 `UnityEngine.TestRunner`。分发检查仅在核实间接依赖来源、官方源码、禁用自动引用且其他候选程序集没有引用它时，单独记录这个 SDK 节点。实际 Player 仍拒绝 TestRunner、NUnit 和框架测试程序集。

运行模式向产品根外显式安装独立 probe，以 `BuildOptions.None` 构建，检查初始化、Resources、事件、Busy lease 保护、归还与关闭。IL2CPP 还检查实际 GameAssembly、metadata 和裁剪后程序集边界。

构建、首次运行、重复运行分别保存报告，要求普通退出、Job 后代清零、准确进程/版本/后端身份、完整阶段、无运行错误且产物摘要不变。`-batchmode -nographics` 逻辑冒烟不证明图形、真实音频、任意反射保留或其他平台。

## HybridCLR 原生前置

普通 IL2CPP 不自动安装 HybridCLR。只有显式 `-Backend IL2CPP -RunPlayer -HybridCLR -NativeSource` 才进入原生流程，SDK 来源必须符合适配包当前门禁，完整用户操作见 [HybridCLR 手册](../../PackageSources/com.kano.ylframework.hybridclr/Documentation~/README.md)。

- 原生来源准备与校验在 [Prepare-HybridCLRNativeSource.ps1](../HybridCLR/Prepare-HybridCLRNativeSource.ps1) 和 [Test-HybridCLRNativeSource.ps1](../HybridCLR/Test-HybridCLRNativeSource.ps1)。先核实脚本参数、来源许可与实际 Editor，不下载未授权工具链或修改用户 Editor。
- 原生流程只接受 File/Git 来源；Registry/LocalTarball native 被当前入口拒绝。Unity 6.3 额外要求与 NativeSource 匹配的 `-NativeSourceManifest`，维护变体不能冒充未修改官方源。
- 在新宿主中调用正式生成、Strip AOT、桥接、资源发布/部署和 Player 构建，之后冻结 baseline；不接管主工程配置、Library 或已有基座。
- Player 使用真实图形设备，两次独立进程复用同一冻结产物。先关闭业务 Module/实例，再释放 loader 与资源；Dispose 不表示程序集已卸载。
- 缺 Editor 模块、C++ 工具链、已核实原生源、设备或任何阶段失败均不是通过；不能外推移动平台、其他裁剪、任意 AOT 泛型或完整游戏发布。

## 维护开发工程

### 获取源码

在准备放置源码的父目录执行以下命令。

```powershell
git clone https://github.com/KONOK-A/YLFramework-dev.git YLFrameworkDev
git -C YLFrameworkDev lfs pull
```

如果已克隆仓库，先确认 LFS 下载完成。产品包位于 `YLFrameworkDev/PackageSources/`，不需要为了使用框架而打开完整开发宿主。

### 格式工具

在源码仓库根用 PowerShell Core `7.6+` 运行 `pwsh -NoLogo -NoProfile -NonInteractive -File Tools/CodeStyle/Format-YL.ps1 -Mode Check`。Apply 必须用 `-Paths` 限定本任务的仓库相对路径（多路径用空格分隔）。产品包不含 `Tools`。

Check 只查编码和排版，排除第三方实现、生成代码及 HybridCLR 本机测试输入。范围和 SDK 以脚本及版本锁为准。命名、结构、外部契约和可读性需另行审查，行为需测试。Analyzer 的构建与验证见 [Attributes](#重建与验证)。

### 重建与验证

以下命令仅适用于包含 `Tools/YLFramework.Analyzers/` 的**完整源码仓库**，从仓库根执行。默认分发包只有 Analyzer DLL 与导入配置，缺少 Tools 时不能在包内运行重建命令，应取得对应版本源码。

要求已安装 PowerShell 与 .NET SDK `10.0.404`。工具内 `global.json` 设置 `rollForward: disable`，脚本也核对精确 SDK 版本。Roslyn 固定 `3.8.0`，Analyzer 目标为 `netstandard2.0`，独立测试目标为 `net10.0`。脚本还要求仓库已有 `Temp/` 父目录。

```powershell
pwsh -NoLogo -NoProfile -NonInteractive -File "Tools/YLFramework.Analyzers/build.ps1"
pwsh -NoLogo -NoProfile -NonInteractive -File "Tools/YLFramework.Analyzers/build.ps1" -Deploy
```

默认执行锁定依赖还原、Release 构建和诊断测试，任一步失败即停止。显式传入 `-Deploy` 才会替换源码仓库的 `PackageSources/com.kano.ylframework/Runtime/Core/Analyzers/YLFramework.Analyzers.dll`，保留原 `.meta`。脚本会核对 GUID、标签、显式引用与平台设置，元数据缺失或不匹配时拒绝部署。部署期间请勿用其他工具写入该 DLL。

构建产物、测试结果与输入指纹放在 `Temp/YLFramework.Analyzers/`。不要向 `Assets` 复制 Roslyn、Immutable 或测试宿主 DLL，也不要直接修改包缓存。部署后还要核对包内 DLL 和哈希、Unity 实际编译诊断及 Player 引用隔离。SDK 测试不能验证 PlayMode 生命周期或目标平台裁剪结果。

## 未来发行步骤

[OpenUPM/](OpenUPM/) 目前只有主包、Excel、HybridCLR 三份登记模板，使用 `githubRelease`、Tag 前缀 `upm/` 与资产前缀 `<包ID>-`。模板是维护输入，不表示已登记；版本、Tag 和完整包集合须在实际发行时重新确认。

1. 固定准备发行的主线源提交，核对对应自动 CI 与原样下载的候选资产/回执，使用同一批字节完成实际安装与相关 Player/SDK 检查。
2. 核对所有包 ID、版本、依赖、许可证、OpenUPM 定义及精确 Tag/Release 目标。尚未实际完成的矩阵如实标示，不伪造成功状态。
3. 取得针对源提交、Tag、完整资产及摘要的明确公开写入授权后，再创建 Tag、Release 或登记。普通代码提交/推送不自动授权发布。
4. 发布附件必须与批准候选字节一致，不就地重包或覆盖同版本资产；Registry 就绪后再核验真实 metadata、冷安装、组合生命周期与 Player。

当前 GitHub 的工具层只证明对应检查本身，不证明 Unity 安装、Player 或公开渠道可用。未发布前不把这些准备步骤写成普通用户必经的安装流程。
