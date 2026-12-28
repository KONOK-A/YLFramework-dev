# HybridCLR 集成使用手册

> [包入口](../README.md)

本适配将官方 HybridCLR 代码产物作为 Addressables Entries 交付，验证实际字节后用 Core 启动精确的热更 Module。不提供第二套下载器、SDK 安装器、全局密钥系统或可卸载程序集运行时。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 选装包 `com.kano.ylframework.hybridclr` 依赖 `com.kano.ylframework`、`com.code-philosophy.hybridclr` `9.0.3` 和 `com.unity.nuget.newtonsoft-json`。代码交付使用主包依赖的 `com.unity.addressables`。 |
| 程序集 | 宿主显式引用 `YLFramework.HybridCLR` 和 `YLFramework.Runtime`，Editor 构建脚本引用 `YLFramework.HybridCLR.Editor`。适配程序集关闭自动引用，受 SDK 版本定义约束。 |
| 命名空间 | 加载器用 `YLFramework.Integrations.HybridCLR`，构建用 `YLFramework.Integrations.HybridCLR.Editor`，资源和 Module 分别用 `YLFramework.Resource`、`YLFramework.Core`。 |
| 初始化 | 应用先启动资源服务，按需完成 Catalog 更新，再在主线程创建 `HybridCLRLoader`。启动 Module 前绑定 Core 资源 Provider。 |
| 生命周期与释放 | 应用等待请求结束，关闭入口 Module，释放实例和租约，再 `Dispose()` 加载器，最后等待自有 `ResourceStartup.StopAsync()`。已加载的 DLL 留在进程中。 |

## 前置与当前支持域

从源码使用时，为主包、本适配和 SDK 明确提供来源。

公共本地 UPM / Git 配置见[安装指南](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Installation.md)。本手册所有跨包链接均指向其他包的对应手册。

若构建脚本直接调用主包资源发布 API，还需引用 `YLFramework.Editor` 并导入 `YLFramework.Editor.Resource`。适配包运行时引用 `HybridCLR.Runtime`，Editor 引用本包运行时、`HybridCLR.Editor` 和主包 Runtime / Editor。

### SDK 与 Native 门禁

本包 asmdef 使用 SDK 版本定义 `YL_HYBRIDCLR_9_0_3`，表达式为 `[9.0.3,9.0.4)`；不要手工添加全局宏绕过。正式构建进一步要求解析包、Installer package version 与本地 libil2cpp version 都精确等于 `9.0.3`。

当前严格预检接受的 SDK 来源声明如下，合入使用工程 manifest 的 `dependencies`，保留其中其他依赖：

```json
{
  "dependencies": {
    "com.code-philosophy.hybridclr": "https://gitee.com/focus-creative-games/hybridclr_unity.git#v9.0.3"
  }
}
```

UPM 必须实际解析为 Git 来源，lock 的 URL 与上项一致，hash 必须是 `6cadd24d101f4cbd00cd80190106f6621132d24d`；可用的 PackageInfo revision/hash 也须一致。此 URL 是当前门禁的一部分，改成完整 commit URL、镜像、Registry 或同名本地包，即使字节或版本相同也不会通过该门禁。不要手工编辑 lock 伪造解析结果。

使用官方 Installer 显式准备项目本地 LocalIl2CppData，启用 HybridCLR 且 `useGlobalIl2cpp=false`。本适配不自动安装、切换后端或改共享 Editor。SDK/native、独立维护补丁及其许可证不在包内；若使用维护 native，应另外保留来源、patch、文件清单、安装树和最终 Player/AOT 指纹。版本标记相同不能单独证明 native 来源或可用性。

当前原生构建只接受 Windows Editor、已激活的 `StandaloneWindows64`、IL2CPP、`.NET Framework` API Compatibility、精确匹配的 `Development Build` 设置，以及已安装的 Windows IL2CPP build support、Visual Studio x64 C++ 工具和 Windows 10/11 SDK。生成可运行 Player 时 `Build Scripts Only` 与 Windows `Create Solution` 都必须为 false，导出 Visual Studio 工程不是 Player 成功。

这些是当前实现门禁，不是全部 Unity 补丁、High stripping、其他平台或任意动态泛型的通过承诺。每种 Editor/SDK/native/后端/裁剪组合仍需自己的真实验证。

Runtime 的 Native 入口也仅供 Windows IL2CPP 使用，Mono Player 或其他平台会被拒绝，不会自动转为 Editor 模拟。

## 配置 Profile

先在官方 HybridCLRSettings 登记热更 asmdef 或外部 DLL 的明确集合。不使用 Assembly-CSharp，不让 AOT 静态引用热更类型，也不手写 DLL 加载顺序。

打开 `YLFramework/HybridCLR 构建`，从顶栏选择已有配置，也可点击「新建」。临时配置只能用于检查，「新建」从默认值开始，不复制临时输入。单独创建配置的菜单是 `Assets/Create/YLFramework/HybridCLR 构建配置`。在配置区选择现有的「Addressables 设置」及其可写「代码分组」，然后点击顶栏「保存」。窄窗可通过「配置」「构建」「结果」页签切换。

「构建」页显示当前平台、构建模式和基座归属。未保存配置时可检查构建输入，构建新基座和内容更新暂不可用。先点击「保存配置」，再选择构建动作。保存只针对当前 Profile。若绑定的基座配置还有修改，需先单独保存该配置才能更新内容。分组和官方设置仍须分别保存。修改当前配置或所引用的基座后，「结果」页顶部显示过期原因，下方淡化显示上一次的报告。保存前后的检查前提也可能不同。「结果」会合并同一级别的重复提示，复制报告仍保留原始诊断内容。只读检查过期时，点击「重新检查」可再次执行原检查，不会自动保存、构建或登记资产。仅修改 SDK 设置或 Addressables 分组后，如果当前报告没有过期标记，可回到「构建」手动执行对应检查。点击「复制上次报告」可保留完整诊断和过期提示。

`HybridCLRBuildProfile` 当前字段如下，不用其他拼写推断数据：

| 字段 | 当前含义 |
| --- | --- |
| `schemaVersion` | Addressables 构建配置的格式版本，必须为 `2` |
| `addressableSettings` / `codeGroup` | 当前官方默认 Settings 及其明确选择的可写代码 Group |
| `projectId` | Project ID，用于生成 Addressables 代码地址和校验代码清单的项目归属 |
| `target` / `appContentCompatibilityId` | 构建目标和原生基座兼容身份 |
| `development` | 与当前 Unity 构建设置和 Player 选项匹配的 Development Build 标记 |
| `generatedAssetDirectory` | 本配置拥有的 Assets 相对生成根 |
| `baselineDirectory` | 持久冻结基线绝对目录；不在 Assets、Packages、Library、Temp 内 |
| `hotUpdateAssemblies` | 项目入口的精确程序集简单名称；空集合表示官方全量 |
| `baseProfile` | 可选的直接基座拥有者，仅允许一层绑定 |

构建前保存 Profile、官方 Settings、Groups、Schemas 与被绑定的基座配置。Unity 2022.3 使用官方 Packed，Unity 6 使用官方 Schema Driven；Player 使用已构建的内容，不在构建 Player 时再次隐式 Build。Validate 不替用户保存或修正设置。

### 代码分组设置

在登记生成资产或检查构建输入前，选中 Profile 的 `codeGroup`。按 Addressables 版本核对以下设置，确保代码条目的规范地址写入 Catalog，且允许内容更新。

| 设置 | Addressables 1.29.0（Unity 2022.3） | Addressables 5.0.0（Unity 6） |
| --- | --- | --- |
| 参与构建 | 在 `Content Packing & Loading` 中开启 `Include in Build` | 在分组上开启 `Include in Build`，启用 `Content Packing & Loading (AssetBundle)` 和 `Content Update Restriction` 两个 Schema |
| 发布地址 | 开启 `Include Addresses in Catalog` | 在 `Included in Catalog` 下勾选 `Addresses` |

两版都要在代码分组的 `Content Update Restriction` 中关闭 `Prevent Updates`，在 `Build & Load Paths` 中选择非本地 Load Path，并在 Addressables Settings 中开启 `Build Remote Catalog`。保存分组、Schema 和 Settings。跨组移动后仍关联原文件夹的成员，继续遵从原文件夹的单项地址发布策略。

### 生成资源映射与归属

按生成文件 GUID 登记到代码 Group，使用 `projectId` 加以下相对地址。选择官方 Entries，不使用文件夹别名或私有分包规则。需要手动登记已有生成资产时，在「构建」页点击「登记已生成的 Addressables 条目」，完成后保存对应分组和设置。

```text
hybridclr/manifest.json
hybridclr/assemblies/*.dll.bytes
hybridclr/metadata/*.dll.bytes
```

owner 记录、原生生成目录及原始 `.dll` 不进入 Entries。其他 Group 和未知资产保持不变；规范地址已被另一资产占用时，先处理冲突，不删除文件或静默合并映射。

生成目录由具体 Profile 持有，拒绝未知文件、链接和认领已有用户目录。受管输出由生成器维护，写入保留现有 GUID，manifest 最后提交；不要手改生成文件或把中断目录当作已经完成、可恢复的成功产物。

## 构建新基座

1. 在专用构建工程准备上述 SDK/native、目标与工具链，保存所有输入。
2. 完成[代码分组设置](#代码分组设置)。在 Addressables Settings 中将 `Build Addressables on Player Build` 设为 `Do not Build Addressables content on Player build`。若要由应用控制更新，或验证安装包自带的基线 Catalog，在构建前开启 `Only update catalogs manually`（`DisableCatalogUpdateOnStartup = true`）。保存设置。
3. 在「构建」页点击「检查构建输入（只读）」，查看入口、当前 Player 脚本图/外部 DLL、目录与映射。这个检查可在 Mono Editor 执行，不代表正式编译或原生可用。
4. 点击「检查原生构建环境」，即 `HybridCLRBuildPipeline.Validate(profile)`，处理严格 Preflight 的首因。
5. 点击「构建新基座」，选择新建或空目录中的 Player 输出路径并确认。脚本使用 `HybridCLRBuildPipeline.BuildBasePlayer`，提交相同的输出要求及与 enabled scenes 完全一致的场景列表。使用基座所属配置执行此操作。
6. 在自动打开的「结果」页核对中文阶段结果、Player 路径和最终冻结基线。失败时先查看首个失败阶段，可展开「异常与诊断」或点击「复制报告」。切换配置后结果清空。

编译和生成原生桥接后提交 manifest/metadata 与 DLL，并通过 `BuildPlayerContent` 生成正式内容。若官方内容新增了链接根，基座以其 `link.xml` 再剥离一次；不能稳定到相同链接输入就拒绝构建。最终 Player 的 AOT 字节和身份必须与准备阶段匹配，才冻结基线。

任一阶段失败不产生可用基座。内容不由工具隐式上传；应用保留官方构建产物并负责交付。参见[作者手册](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Modules/Resource/Authoring.md)与[交付手册](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Modules/Resource/Delivery.md)。

`BuildBasePlayer` 的 CancellationToken 在阶段边界检查，并传入资源流程；不强制中断同步 native 步骤，也不回滚之前已经生成、发布或部署的内容。应按报告处理真实状态，不把取消包装为成功。

## 冻结基线与补丁

持久基线不是可变补丁工作区。当前基线 schema 为 `2`，冻结 AOT、热更输入、原生生成文件、全局登记、设置指纹、PlayerBuildHash 与正式 `addressables_content_state.bin`。`baseline.json`、完成标记和全部实际文件必须匹配；旧基座不可原地升级。

PlayerBuildHash 是构建输出身份，不是运行成功证明。AOT / native / 程序集 API、泛型或裁剪输入变化时，即使程序集名称相同也不代表基座兼容。

热更代码改变后，在「构建」页点击「构建内容更新」，或调用 `HybridCLRBuildPipeline.PublishPatch`。它针对冻结 AOT 校验新编译输出，提交代码资源，并用该基座的内容状态执行官方 Content Update。运行中的应用需要重启以加载更新后的代码。这个流程不会重新剥离 AOT、构建 Player、改写冻结基线或自动部署。

以下情况须使用新目录、新兼容号与新基座，不覆盖冻结制品：

- 增加官方全局热更登记，或出现未登记的 AOT metadata、泛型/native bridge、反向回调、calli、P/Invoke 需求。
- 基座 owner、工具/设置身份、平台、`Development Build`、兼容号不符，或冻结基线缺失、损坏、混入未知文件。
- 应用改变 native / AOT 输入，不能再证明补丁属于现有基座的冻结能力集合。

静态分析只覆盖静态可见需求，不承诺任意反射/动态泛型安全。项目入口可以在同一基座已经登记的集合内重新选择，但选择必须明确。

加密、私有签名、事务版本切换和回滚不是当前交付能力。Runtime 关闭资源责任不撤销已装载的代码。

## 项目选择与共享基座

`hotUpdateAssemblies` 是项目入口，不是第二份编译登记。空集合发布官方全量；非空从实际编译 DLL 的引用展开热更依赖闭包，只发布该闭包与其需要的 metadata。动态反射入口不能从静态引用推断，须显式选择。

原生编译、剥离、桥接与冻结登记覆盖官方全局并集。基线的 `InitialManifest` 表示全局登记，不等于某个项目实际发布的 manifest。

项目 B 可把 `baseProfile` 指向未绑定其他配置的拥有者 A。两者共享规范基线目录、目标、`Development Build` 与兼容号，各自保留 `projectId` 和生成目录。拒绝自引用、链式绑定或错误 owner。

B 首发也走 PublishPatch，不再次构建 Player；其热更集合、metadata 与 native 需求必须是 A 冻结登记的子集。目录中存在某个 AOT DLL 不等于它已经登记为可用 metadata。

共享 DLL 保留完整 identity、MVID、hash 和 length。同一编译快照的投影使用相同字节；不同时间发布改变了共享 DLL 时，由应用协调版本，不能任意混用。Runtime 在不可逆加载前拒绝共享程序集冲突，不通过项目名前缀绕过身份。

## 窗口操作边界

打开、绘制和切换 Profile 不会安装、生成、改写官方配置或自动保存。构建阶段与原始错误分列报告。

在「配置」中填写生成目录和冻结基线目录。按名称列出入口程序集，留空时使用官方登记的全部热更新程序集。未登记的名称会导致预检失败。点击「保存」仅保存当前 Profile。

在「构建」中先检查构建输入和原生构建环境。构建新基座时另选 Player 输出文件。内容更新使用已冻结的基线。切到「结果」核对报告所属配置和生成阶段，输入变更后应重新检查。

## Runtime 加载

先启动并挂载 `ResourceSystem`，再在主线程构造 `new HybridCLRLoader(resources, appContentCompatibilityId)`。启动 Core Module 前还需完成 Core resource provider 绑定，资源接入见[Resource 手册](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Modules/Resource.md)。

| API | 责任 |
| --- | --- |
| `LoadAsync(manifestAddress)` | 验证并加载代码包，地址必须是明确 ProjectId 下的规范 `hybridclr/manifest.json` |
| `StartModuleAsync(manifestAddress, entryAssemblyName, moduleTypeFullName)` | 加载代码后，仅在精确入口程序集内解析具体 Module 类型并用 Core 启动 |
| `Dispose()` | 请求结束且本入口 Module 已关闭后，释放 manifest 屏障；不关闭借用的资源服务 |

请求可以 yield，提供 IsDone / Progress / Error、原始 Exception、Stage、AssemblyName、NativeErrorCode 和 RequiresRestart。Module 启动进度单调映射代码加载 0 到 0.8、Core 启动 0.8 到 1，终态为 1；Stage 区分读取、metadata/native 与 Core 阶段，不为同步 native 调用伪造时间平滑。

代码加载和模块启动请求只提供等待与结果通知，不提供取消入口。实际 native 加载无法撤销。关闭流程必须先等请求终态。loader 按每次启动的登记识别归属，直到该轮 Module 清理完成才允许释放。外部随后重启同一实例时，新登记由外部负责，原 loader 不能认领。`HybridCLRModuleRequest.Module` 保留本轮的历史引用，`IsCurrent` 表示本轮登记是否仍有效。样例的 `CloseCode()` 和 `CloseAsync()` 仅在 `IsCurrent` 为真且模块处于 `Running` 时关闭该模块。启动失败时，`Stage` 会指出实际的 `Module/OnRegister`、`Module/LoadScene`、`Module/AttachViews` 或 `Module/OnStart` 等阶段。

### Manifest 与进程身份

当前 manifest schema 为 `2`，目标是 StandaloneWindows64，HybridCLRVersion 为 9.0.3，并校验 ProjectId、应用兼容号、精确 UnityVersion 与 Development。代码清单上限 1 MiB，热更与 metadata 集合各最多 128 个程序集，单 DLL 最多 64 MiB、总载荷最多 256 MiB。

全部代码 bytes 在不可逆调用前验证 identity、引用关系、长度、SHA256、MVID 与 CodePackageId，然后主线程加载 SuperSet metadata 和依赖优先程序集。MVID 从已校验 PE/CLR Module metadata 读取，不依赖 Runtime dnlib，也不用 IL2CPP 未实现的 CLR ManifestModule/GUID 反射空值当验证通过。

IL2CPP 显式 neutral culture 的解析差异只作 invariant culture 规范化，其余版本、公钥、完整身份、hash、MVID 与 CodePackageId 仍严格比较。

### 版本屏障与关闭顺序

loader 借用 ResourceSystem，只保留小 manifest lease 作为活动代码版本屏障，不长期持有大 DLL 资源租约。应用须在首次业务资源请求前完成 Catalog 更新；启动 loader 后不能重开该窗口。

应用必须按此顺序结束自己的责任：

1. 等待代码/Module 启动请求终态，停止使用入口，关闭本 loader 启动的 Module，并释放应用持有的热更实例/资源。
2. Dispose loader，释放 manifest 版本屏障；仍有请求或 Starting / Running / Closing Module 时拒绝 Dispose。
3. 最后由应用关闭自己拥有的 ResourceStartup，等待并检查关闭请求；不能让 loader 关闭共享服务。

Dispose 不卸载 DLL、不清理进程代码身份，也不能允许同进程切换版本。同名不同内容、未知来源已加载程序集或部分 native 失败会要求重启进程，释放全部资源也不消除 RequiresRestart。替换代码后须在新进程执行，不能靠关闭 Domain Reload 或重建 loader 换版。

## Editor 两种模式

`HybridCLRLoadResult.Mode` 区分 `Native`、`EditorSimulation`、`EditorFast`；当前 `IsSimulation` 在两种 Editor 模式中都为 true。

普通 EditorSimulation 验证 manifest 和全部代码 bytes，再复用 AppDomain 已加载的精确程序集，不调用 native。外部独立 DLL 不因此自动变成可模拟，metadata 返回 OK 也不证明 IL2CPP 路径可用。

仅在 `UNITY_EDITOR` 可调用 `StartEditorModuleAsync(projectId, entryAssemblyName, moduleTypeFullName)` 显式选择 EditorFast。它要求 ResourceSystem 与 Core provider 已绑定，只使用 AppDomain 中唯一且精确的入口程序集/类型，不读 manifest、DLL、metadata，不调用 native、不登记进程代码身份，CodePackageId 为空。

EditorFast 不在正式加载失败后自动启用，不能证明发布产物可用。它仍由 loader 持有 Module 责任，必须先关闭 Module 再 Dispose，单纯关闭借用 ResourceSystem 不能绕过门禁。

## 导入并运行样例

样例位于本包 [Samples~/HybridCLR](../Samples~/HybridCLR/)，安装后默认不编译。操作顺序如下：

1. 在 Package Manager 的 Samples 显式 Import `HybridCLR Module`。
2. 调用 `HybridCLRExampleAssets.Create(newAssetsDirectory, persistentBaselineDirectory, settings, codeGroup, sampleGroup)`，生成自有 Profile 和样例内容，登记到显式选择的两个现有官方 Group。
3. 在官方设置把 `YLFramework.HybridCLR.Sample.Entry`、`YLFramework.HybridCLR.Sample.Support` 登记为热更程序集，再按前述流程建立新基座。
4. 由应用持有 `YLFramework.Samples.HybridCLR.HybridCLRExample`，在应用协程中等待 `Run(configuration, projectId, compatibilityId)`，读取 Result；关闭时等待 `CloseAsync()` 并检查结果。

Host 只保存入口字符串，不静态引用热更类型。Entry 引用 Support，通过 Core 配表路径创建 Model、执行支持程序集的泛型/async；作者工具还生成附加真实 `ExampleBehaviour` 的 Prefab。Host 加载 DLL 后才通过 Resource 实例化并检查该 Prefab，不在初始化 Catalog 时推断尚未加载的热更 ScriptableObject 类型。

省略 `startupCatalogId` 时，样例跳过主动检查和应用更新。Addressables 初始化仍遵循 Player 的启动设置，可能自动检查远端 Catalog，也可能使用已有缓存。要验证安装包自带的基线 Catalog，按[构建新基座](#构建新基座)关闭启动自动检查，使用没有旧 Catalog 缓存的独立测试环境，并确保其他入口没有提前初始化或更新目录。

样例不扫描全场景或接管现有游戏。失败后仍由应用关闭已经创建的入口。

验证补丁时使用同一基座的全新 Player 进程，向 `Run` 传入 `enableStartupCatalogUpdates: true` 的配置和明确的 `startupCatalogId`。样例先检查，只对所选且确有更新的 Catalog 执行 Apply，再加载代码。不能靠关闭 `CloseCode()` 或重启 Resource 会话在同一进程换版。

## 所有权与验证边界

导入样例副本、场景、Profile、官方作者配置、SDK、LocalIl2CppData、生成资源、冻结基线与 Player 均由使用工程明确持有。安装、升级或卸载不改写这些数据。

本包不携带 Tests、官方 SDK/native、dnlib 副本、生成 DLL、基线、StreamingAssets 制品、私钥或仓库测试工具。不要手改 Library、PackageCache、Editor 安装或冻结制品，需要改变 native/AOT 时明确建立新的输入与基座。

配置检查、编译、Player 构建、原生运行、官方内容更新、裁剪和平台结果是不同证据，均须绑定实际源码、依赖、基座与制品。Editor 模拟或目录中存在 metadata 不等于原生 Module 与 Prefab 执行通过，也不能外推任意反射、泛型或平台。
