# 资源加密使用手册

> [包入口](../README.md) · [主包安装指南](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Installation.md#选装远端资源加密) · [主包资源交付](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Modules/Resource/Delivery.md)

本包为多个 Addressables 组交付加密 Bundle。密文可以随 Player 安装，也可以放到不可变 HTTPS 发布目录。应用可使用固定交付，也可接入主包的签名内容更新与重启回滚。Catalog 保持可读，普通组使用官方 Provider。能控制客户端的人仍可取得解密能力。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 选装包 `com.kano.ylframework.resource-encryption` 依赖 `com.kano.ylframework`、`com.unity.addressables` 和 `com.unity.nuget.newtonsoft-json`。 |
| 程序集 | 运行示例引用 `YLFramework.Resource.Encryption` 和 `YLFramework.Runtime`。固定交付构建引用 `YLFramework.Resource.Encryption.Editor`、`YLFramework.Resource.Encryption` 和 `Unity.Addressables.Editor`。 |
| 命名空间 | 加密 API 用 `YLFramework.Resource.Encryption`，导出器用 `YLFramework.Resource.Encryption.Editor`，主包资源用 `YLFramework.Resource`。 |
| 初始化 | 其他 Addressables 消费者启动前，固定交付先打开 `EncryptedDeliverySession` 再启动资源。签名交付把加密扩展传入 `ResourceContentUpdates`，由 `ResourceStartup` 启动。 |
| 生命周期与释放 | 应用先释放 Scope、Lease 和直接取得的官方句柄，再等待 `startup.StopAsync()`。固定交付还要等待 `delivery.CloseAsync()`。启动中途失败时按同一顺序关闭已创建的对象。 |

## 前置与支持范围

先安装同一批次的主包和本包。构建代码放入 Editor 专用程序集，签名内容构建还需引用 `YLFramework.Editor` 和 `YLFramework.Runtime`。直接使用官方运行时类型时按需引用 `Unity.Addressables`。

加密会话在 Windows x64 Release Player 中使用。下表列出固定交付的目标组合。Unity 6 工程需显式安装 Addressables 5.0.0。选装包在 Unity 6 使用 Schema Driven，在 Unity 2022.3 使用 Packed。Editor 程序集用于内容构建。

| Unity | Addressables / 默认 Catalog | 后端 / 裁剪 |
| --- | --- | --- |
| `6000.3.27f1` | `5.0.0` / `catalog.bin` | Mono / Disabled，IL2CPP / Medium |
| `2022.3.62f3` | `1.29.0` / `catalog.json` | Mono / Disabled，IL2CPP / Medium |

## 工作台只读概览

安装本包后，在 **工作台 → 构建与交付 → 加密交付概览** 核对当前 Settings 的保护组数量、参与构建数量、交付模式（随包 `Embedded`、远端 HTTPS `RemoteHttps`）、`keyId` 配置状态和公有依赖豁免数量。参与构建数量只统计实际启用保护的组。Unity 6 分别检查分组、Bundle Schema 和加密 Schema 的开关。报告显示标识是否缺失或符合格式，可通过行内按钮定位对应组或 Schema。面板只检查可只读确定的配置，依赖闭包、制品放置、密钥与签名交由正式发布流程核验。

在 Addressables 分组或 Schema 资产的 Inspector 可修改交付方式和 `keyId`。单选时，展开「公有依赖豁免」可按索引核对 GUID 和定位资产。「配置检查」显示当前分组的加密构建开关和本地字段问题。

存在保护组或加密 Provider 时，**全量构建**、**内容更新** 和确认窗口都会提醒普通构建不生成加密或签名制品。若 Provider 与 Schema 不匹配，查看对应组的提示并点 **定位**。由项目构建脚本调用 `EncryptedBundleExporter.Build` 生成固定交付，或按[签名内容更新与重启回滚](#签名内容更新与重启回滚)调用 `BuildVersionedBaseline`／`BuildVersionedUpdate`。

## 保护组设置

固定交付和签名内容更新都需要在项目默认 Addressables Settings 中配置保护组。为每个保护组添加「加密资源包交付」Schema，选择 `Embedded` 或 `RemoteHttps` 并填写组的 `keyId`。

| 版本 | 参与构建 | 本地加载与下载选项 |
| --- | --- | --- |
| Addressables 1.29.0 | 在 `Content Packing & Loading` 中开启 `Include in Build` | 在该组的 Bundle Schema 中关闭 `Use UnityWebRequest for Local Asset Bundles` |
| Addressables 5.0.0 | 在分组上开启 `Include in Build`，启用 Bundle Schema 和「加密资源包交付」Schema | 在 Addressables Settings 中关闭 `Use UnityWebRequest for Local Asset Bundles`，再在保护组的 Bundle Schema 中关闭 `Strip Bundle Download Options` |

Addressables 5 的本地加载开关影响项目中的其他分组。导出器逐组检查 `UseUnityWebRequestForLocalBundles` 是否为 `false`。若开启了 `Use Defaults`，还要核对继承的下载选项、压缩和缓存设置。

每个保护组使用 LZ4、`EncryptedAssetBundleProvider`、官方资产 Provider、带 hash 的 Bundle 名和 `Requested Asset and Dependencies`。关闭 `Use Asset Bundle Cache` 和 `Force Unique Provider`。组内使用显式的非场景资产。传递依赖默认受保护，公有依赖豁免需在对应组显式登记 GUID，且不能覆盖任何显式保护资产。随包资产的整个 Bundle 依赖闭包必须在安装内，即使远端依赖是通过一个普通本地包间接到达也不允许。

## 固定交付的配置与构建

1. 完成[保护组设置](#保护组设置)，保存分组和 Schema。
2. 启用 **Only update catalogs manually**（`DisableCatalogUpdateOnStartup`），最终关闭 **Build Remote Catalog**。若手动更新开关置灰，可先临时开启远端 Catalog 设置开关，勾选手动更新，再关闭远端 Catalog；不要在临时状态构建。选择 **Do not Build Addressables content on Player Build**，不要配置 Initialization Objects、**Compress Local Catalog** 或 **Extract TypeTree Data**。保留官方 `Library` / `Temp` 内部路径。激活 Windows x64 目标并保存要构建的场景；Unity 2022 若保留 `Built In Data` 的场景别名，Player 场景列表必须与已启用的 Build Settings 场景及顺序一致。
3. 选择尚不存在且不重叠的 `privateRoot`、`releaseRoot`，其父目录须已存在并位于同一 Windows 本地卷。为每个保护组指定 `privateRoot` 下不同的明文 BuildPath，官方内容状态也写在私有根内。普通远端组使用独立的新暂存目录、原有 URL 和带 hash 的 Bundle 名；普通本地组可保留官方 `NoHash`，但不允许文件名或路由冲突。`Embedded` 的 LoadPath 使用 `{UnityEngine.AddressableAssets.Addressables.RuntimePath}/yl-encrypted`；所有 `RemoteHttps` 组使用同一个不可覆盖的 HTTPS 发布子目录，末段与 `releaseRoot` 的目录名一致（即本次 `releaseId`）。实际保护包路由会加入组 GUID。
4. 由正式构建入口调用 `EncryptedBundleExporter.Build`，不要另用普通入口重建同一 Player 或 Catalog。`protectedGroups` 是全部启用的保护组，`options` 包含真实场景且 `locationPathName` 为 `<releaseRoot>/Player/<name>.exe`。`keys` 是构建应用显式提供的 `IEncryptedBundleKeySource`，Schema 不保存密钥。

**方法片段** 在 Editor 发布方法内调用，导入 `YLFramework.Resource.Encryption.Editor`。除第 3、4 步的目录字符串、保护组列表、构建选项和密钥源外，传入默认 `UnityEditor.AddressableAssets.Settings.AddressableAssetSettings settings` 与应用标识 `string applicationNamespace`。保护组列表元素类型为 `UnityEditor.AddressableAssets.Settings.AddressableAssetGroup`，构建选项类型为 `UnityEditor.BuildPlayerOptions`。构建抛错时中止发布。

```csharp
EncryptedBundleExporter.Build(settings, protectedGroups, options,
    applicationNamespace, privateRoot, releaseRoot, keys);
```

导出器校验 Win64 后端必需文件及官方 Player 构建报告记录的文件列表和大小；构建回调不得删改已记录的 Player 文件。只使用可信的应用回调：官方报告没有提供生成文件的原始摘要，不能用来识别任意等长替换。所有构建和密钥归还回调结束后，导出器复核来源和完整候选，再用一次同卷、不覆盖的目录改名产出 `releaseRoot`。用独占的发布账户和支持 Windows ACL 的本地卷；应用回调返回时须结束派生写入，不得改暂存区权限。暂存目录只授权给发布账户，改名不会把该权限变成安装权限；安装工具应另行复制 `Player/` 到目标安装目录。发布工具用预期的应用、版本及 URL 校验 `delivery.json` 和实物；只分发 `Player/`，只把 `uploads` 中列出的 `Upload/` 文件发到清单里的准确 URL（包括普通远端依赖）。服务器须原样返回完整密文（HTTP 200，不重定向、不添加内容编码）。经实际 CDN 地址核对每个对象的长度和摘要后再发 Player。普通签名补丁的断点续传不适用于此处的密文请求。不要上传私有明文、`ContentState/` 或调试产物。

把这套安装内容作为初始版本 A，保留其 `ContentState/addressables_content_state.bin`、Build Layout、清单，以及 `Player/.../StreamingAssets/aa` 中配套的 Catalog、settings 和 `yl-encrypted-bundles.json`。这些归档与游戏内容清单不能替代 UPM 发布回执。不要用另一次构建的内容状态替换 A 的归档。

## 固定交付的应用启动与关闭

**方法片段** 在组合根的主线程 `async` 方法中执行，导入 `YLFramework.Resource` 和 `YLFramework.Resource.Encryption`。类中声明 `EncryptedDeliverySession delivery` 和 `ResourceStartup startup` 两个字段。传入本地 `IEncryptedBundleKeySource keys` 和 Windows 专用缓存目录的绝对路径 `string dedicatedCipherCache`，不要与普通缓存或另一进程共享。

```csharp
delivery = await EncryptedDeliverySession.StartAsync(dedicatedCipherCache, keys);
startup = new ResourceStartup(bindCoreResourceProvider: false);
await startup.StartAsync();
// 两次启动均成功后，才向业务开放 startup.Resources。
```

`StartAsync` 不下载、解密或挂载业务资产。纯随包布局允许传 `null`，不接触远端缓存；纯远端布局要等专用缓存占有及无钥扫描完成。混合布局先开放本地章节，缓存路径无效或被另一 Player 占用也不阻止读取。在 Unity 主线程 `await delivery.PrepareRemoteAsync(token)` 成功后，`IsRemoteReady` 才为 `true`，并允许保护远端组预下载和加载。准备失败可以显式重试；取消某个等待者不取消其他等待者。普通远端组不由此开关管理。借用 YL 服务时，`resources.PrepareDependenciesAsync(keys)` 同样遵守此前置条件。可以通过返回请求的 `DownloadProgress` 观察 Provider 报告的密文字节。

应用按精确 `keyId` 在 `OpenReadKey` 提供 `EncryptedBundleKeyLease`（复制一份 32 字节密钥），缺失时返回 `null`。要让第一章离线，应用须能不联网提供该章及其保护依赖的密钥。取钥和归还均可能在工作线程发生，不在其中请求网络、调用 Unity API 或记录密钥。

加载仍用 `scope.LoadAssetAsync<T>(key)`、`resources.AcquireAssetAsync<T>(key)` 或官方异步 API；受保护资源使用异步等待。会话从安装内的固定 Catalog 启动。不要在会话中添加 Locator、更换 Provider 或覆盖 Web 请求 / 内部地址转换。Provider 会拒绝检测到漂移的新操作，但官方可能复用既有操作。会话进入验证后若启动失败，修正输入后重启 Player。

应用停止新请求并归还消费者持有的 Scope、Lease 和直接 Addressables 句柄（含预下载），再等待 `startup.StopAsync()`，最后在主线程等待 `delivery.CloseAsync()`。已启动加密会话但后续初始化失败时同样需要有序收尾。`CloseAsync()` 在仍有受保护句柄或加密 Provider 工作在途时拒绝关闭，归还并等其结束后再调用；接受后等待原生卸载和密钥归还。原生卸载失败或未完成时不强行释放仍可能被 Unity 读取的流，不能把它当作关闭成功。

## 固定交付的缓存、错误与重新交付

- 随包资源估算始终为零，不代表文件完好；混合布局未准备远端时，保护远端项保守报告整包大小。实际预下载只检查或保存密文，不取钥、不挂载。缺钥不意味着要重下；修复密钥后可用同一份有效密文。
- 挂载前从稳定只读句柄完整验证密文、AEAD 与明文摘要，Unity 回读仍走同一受保护流。损坏随包文件不会删除、改写或向 CDN 找替代，应修复安装。远端损坏使本次请求失败，后续独立请求才可重试。
- Mono 与 IL2CPP 使用相同 v2 绑定。不能混用不同构建的 Player、Catalog、描述和清单；v1 或旧 CNG 密文不兼容。改变绑定或密钥要重建到新地址；不要覆盖已交付 URL，更不能在其上改发明文。

## 签名内容更新与重启回滚

### 构建安装基线 A 和内容版本 B

沿用[保护组设置](#保护组设置)以及固定交付的构建目标和私有输出约束。事务构建启用 **Build Remote Catalog** 供官方内容更新使用，并为 A、B 保持相同的逻辑远端 Catalog 路径。A 的事务导出器在构建 Player 前封存启动设置，固定一个本地 Catalog 入口。

1. 调用 `EncryptedBundleExporter.BuildVersionedBaseline(settings, protectedGroups, playerOptions, applicationNamespace, privateRootA, releaseRootA, keys, configurePlayer)`。在 `configurePlayer` 中使用 `EncryptedContentBuild.CreateArtifacts()` 取得随包制品清单，有上传制品时传入形如 `https://cdn.example.com/releases/A/` 的本版发布根。用 `ResourceContentManifestWriter.Serialize` 写入 `SettingsSha256`、`CatalogRoute`、`DescriptionRoute`、完整制品表和启动必需路由，再用 `Sign` 签署载荷并返回 `(payload, signature)`。在 A 的 Player 固定发布公钥、应用、渠道、平台、兼容标识和这份启动设置的 SHA-256。首次离线启动所需的 Bundle 及其依赖随 Player 安装。
2. 封存 A 的完整发布根，包括安装内的签名清单和签名、`ContentState`、Build Layout、`delivery.json` 和 `Upload/` 实物。更新素材后调用 `EncryptedBundleExporter.BuildVersionedUpdate(settings, protectedGroups, trustA, releaseRootA, privateRootB, releaseRootB, keys)`，使用新的私有根和发布根。`trustA` 是 A 的 `ResourceContentManifestTrust`，用于验证 B 继续引用的 A 普通远端 Bundle。B 的保护包按 B 的发布身份重新封装。应用保留 A 回滚所需的旧密文和旧钥。
3. 用 B 的 `CreateArtifacts(immutableReleaseUrl)` 复核 B 的 `Upload/` 和 B 引用的 A 封存实物，再签署完整清单。复用的普通远端 Bundle 保留 A Catalog 路由、签名来源、发布身份和摘要，依赖按 B Catalog 生成。保持 A 的签名来源可访问，上传 B 的新对象并确认清单约定的来源均可访问后，再更新受信公告。官方内容状态、构建报告、明文和发布私钥留在发布端。

### 应用组合根与换钥

**方法片段** 签名交付时用本段替换[固定交付启动](#固定交付的应用启动与关闭)，沿用其主线程 `async` 方法、导入、`keys` 参数和 `startup` 字段。另传入预置的 `ResourceContentManifestTrust trust`、受信入口 `System.Uri announcementUri` 和独立于安装目录的应用自有路径 `string storageDirectory`。启动失败时保留 `startup` 并等待其停止。

```csharp
var encryption = new EncryptedResourceContentExtension(keys);
var updates = new ResourceContentUpdates(trust, announcementUri, storageDirectory, encryption);
startup = new ResourceStartup(configuration: null, bindCoreResourceProvider: true,
    contentUpdates: updates);
await startup.StartAsync();
```

- `CheckAsync` 返回可准备的候选后，将结果传给 `PrepareAsync`。准备受保护项时只收取密文、核对长度和 SHA-256，当前会话继续读取原内容。按需补齐当前版本的可选章节时，可用 `startup.Resources.PrepareDependenciesAsync(keys)` 传业务地址或 Label，也可将签名制品路由交给 `PrepareActiveAsync`。两者都保留冻结版本。
- 重启时先绑定清单、描述和 Catalog，按目标版本的 `keyId` 认证所有必需密文的完整明文摘要。此时尚未挂载 Bundle。应用提供的钥租约在启动验证期间归还，Provider 使用该次启动捕获的同一钥快照。缺少仅供可选章节使用的钥时仍可启动，提供钥后重启以取得新快照。
- 候选激活或回滚缺钥、认证失败时，启动尝试使用原已提交版本。`updates.LastStartup` 报告本次启动结果，`updates.ReadState()` 读取已提交状态。修复候选钥后可用已准备的制品再次验证。显式回滚先调用 `RequestRollbackAsync` 排定下一次启动。回滚时仍须提供上一版本所需的钥，成功后最高已激活序号保持原值。
- `KeyRents`、`KeyReturns`、`AuthenticatedBundles` 和 `MountAttempts` 可用于诊断启动与挂载。内容钥由应用按 `keyId` 提供，签名私钥留在发布端。停止时先释放业务 Scope、Lease 和直接持有的 Addressables 句柄，再等待 `startup.StopAsync()`。重新选版在新进程中完成。

[主包签名内容更新与重启回滚](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Modules/Resource/Delivery.md#签名内容更新与重启回滚)

## 查询固定交付的密文缓存

显式传入固定交付使用的专用缓存目录。可在会话启动前查询，传入已打开且匹配的会话时，
查询可用其受信描述和在途操作核对磁盘文件。

**方法片段** 在主线程 `async` 方法中使用，文件导入 `UnityEngine` 与 `YLFramework.Resource.Encryption`。传入 `string cipherCacheRoot`、匹配的 `EncryptedDeliverySession session`（冷查询传 `null`）和 `System.Threading.CancellationToken cancellationToken`。由调用方处理取消与查询异常。

~~~csharp
var report = await EncryptedDeliverySession.InspectCacheAsync(cipherCacheRoot, session, cancellationToken);
Debug.Log($"Owned {report.Owned.Bytes} ({report.Owned.Certainty})");
Debug.Log($"Retained {report.Retained.Bytes} ({report.Retained.Certainty})");
Debug.Log($"Candidates {report.CleanupCandidates.Bytes} ({report.CleanupCandidates.Certainty})");
Debug.Log($"Undetermined {report.Undetermined.Bytes} ({report.Undetermined.Certainty})");
foreach (var file in report.Files)
{
    Debug.Log($"{file.RelativePath} {file.Bytes} {file.Disposition} {file.Retention}");
}
foreach (var issue in report.Issues)
{
    Debug.Log(issue);
}
~~~

冷查询省略 `session`，无需密钥。缺少受信描述的密文和无法核对文件身份的暂存会报告为归属未确认，汇总按可核对的范围给出。
固定交付接收正文前把暂存文件的身份写入独立记录。重新打开缓存时只清理身份仍与记录吻合的暂存文件。缺少记录、记录损坏或被同名替换的文件会保留原位。记录不计入密文用量。
打开会话可以核对受信描述、已打开的文件和正在写入的暂存。如果传输跨过扫描边界，报告会降低相关字节数的可信程度。
此处的逻辑字节只来自固定交付专用根。事务通过主包仓库保存的密文由主包报告。

## 停用或移除

在扩展仍安装时，先移除加密 Schema，恢复官方 Bundle Provider、普通 BuildPath / LoadPath 以及标准构建和启动入口。移除应用和 Editor 上对扩展的程序集引用后再卸包。在新路径构建匹配的普通 Player、Catalog 和内容；不得在原加密 URL 改发明文，也不让旧 Player 回退到明文。

## 原生后端与来源

只使用本包提供的 Win64 原生后端；同名替换文件并不等同于受验证制品。后端身份见 [NativeBackend.json](NativeBackend.json)，第三方许可见 [Tink](Tink-LICENSE.txt)、[BoringSSL](BoringSSL-LICENSE.txt) 和 [Abseil](Abseil-LICENSE.txt)。上方跨包链接指向其他包的对应手册，不要求 UPM 包目录相邻。
