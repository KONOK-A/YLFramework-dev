# 内容交付与更新

> [资源管理](../Resource.md) · [作者构建](Authoring.md) · [安装](../../Installation.md)

内容交付建立在官方 Addressables 的 Catalog、内容状态、Bundle 缓存和 Provider 上。框架包安装、内容构建、上传、Player 构建与运行分别验证；安装包不会自动部署内容或初始化服务。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework` 依赖 `com.unity.addressables`。普通和签名交付均可选装 `com.kano.ylframework.resource-encryption` 保护 Windows x64 Bundle。 |
| 程序集 | 运行示例引用 `YLFramework.Runtime`。直接使用官方 `Addressables` 时加 `Unity.Addressables`。构建脚本引用见[作者构建](Authoring.md)。 |
| 命名空间 | 运行时用 `YLFramework.Resource`，发布端用 `YLFramework.Editor.Resource`。 |
| 初始化 | 由应用在 Unity 主线程先启动 `ResourceStartup`。普通受控更新在首次业务加载前完成，签名更新在初始化 Addressables 前选版。 |
| 生命周期与释放 | 消费者先关闭 Scope 并归还 Lease 和自己取得的官方句柄。应用在启动失败或退出时等待原 `startup.StopAsync()`，关闭失败时保留它以便处理。 |

## 内置与远端内容

1. **配路径。** 随 Player 分发的组优先用默认 Local BuildPath / LoadPath，由官方构建集成放入 `StreamingAssets/aa`。远端组在官方 Groups / Profiles 中指定构建输出目录和 Player 可访问的 URL。如果需要在不重建 Player 的情况下更新目录，还须启用 **Build Remote Catalog**，配置其 BuildPath / LoadPath。
2. **构建配套内容。** 选择实际 Player 平台和 Profile，按[正式内容构建](Authoring.md#正式内容构建)归档本次官方状态。若显式构建内容后再构建 Player，选择 **Do not Build Addressables content on Player Build**，避免重建成不配套的版本。如果允许 Player 自动重建，则以 Player 实际使用的构建与其内容状态为准。
3. **部署并运行。** 上传远端组生成的 Bundle；启用远端 Catalog 时再部署对应 Catalog 和 hash。不要上传私有状态归档，也不把开发机输出绝对路径写进 Player。安装、Editor 的 **Use Asset Database** 和内容构建都不能证明 Player 能访问所配置的 URL。

普通交付直接使用官方 Addressables 制品。需要加密时，按[可选的 Bundle 加密](#可选的-bundle-加密)安装扩展。默认 SceneProvider 路径不支持自定义场景 Provider；其他 SDK 或 Provider 要分别核对平台、AOT、内容格式与释放。

## API 边界

下表中的 `resources` 指已启动的 `startup.Resources`。启用[签名内容更新](#签名内容更新与重启回滚)后，使用 `updates = startup.ContentUpdates` 管理制品和版本。

| 目标 | 普通交付 | 签名会话 |
| --- | --- | --- |
| 查询当前版本下载量 | `resources.GetDownloadSizeAsync(keys)` 按当前 Catalog 估算 | 同一入口按签名依赖与已验证文件估算 |
| 按地址或 Label 准备当前依赖 | `resources.PrepareDependenciesAsync(keys)` 检查每个键后下载依赖并集 | 同一入口将业务键映射到当前签名清单，下载、验证并登记对应制品及依赖 |
| 显式使用底层入口 | `resources.DownloadDependenciesAsync(keys)` 沿用官方 Union 语义 | `updates.PrepareActiveAsync(routes)` 接受制品路由 |
| 检查更新 | `resources.CheckForCatalogUpdatesAsync()` 交付只读 Catalog ID 快照，读取远端 hash 失败时报告错误 | `updates.CheckAsync()` 返回版本检查结果。调用普通 Catalog 检查会以 `ResourceError.Unsupported` 失败 |
| 使用新版本 | 在[启动更新窗口](#启动更新窗口)调用 `resources.ApplyCatalogUpdatesAsync(catalogIds)` | 将 `Available` 的检查结果交给 `updates.PrepareAsync(candidate)`，下次冷启动选版。当前会话继续使用原 Catalog |

签名会话中的 `DownloadDependenciesAsync(keys)` 会先检查对应制品是否已经验证并落盘。缺少已验证文件时会以 `ResourceError.SourceUnavailable` 失败。可先按业务键调用 `PrepareDependenciesAsync(keys)`，或将清单中的制品路由交给 `PrepareActiveAsync(routes)`。两种输入不能混用。

普通交付中，下载量不代表内存峰值或未来版本的下载量。检查更新不会激活新目录、清缓存或回滚。Apply 在已登记版本变化时返回 `true`，无变化时返回 `false`，对自定义 Locator 只判断是否替换。它不校验内容字节，也不保证应用版本整体切换成功。

`ResourceSystem` 在调用时固定传入的键或 Catalog ID，空输入不能表示“全部”。取消时，已经开始的官方工作继续排空。Catalog 控制操作串行，待操作完成、独立引用归还及完成回调栈退出后才启动下一轮。

## 按业务键准备当前内容

给第二章资源发布标签 `Chapter_02`，其中一份 TextAsset 的唯一地址为 `story/02/intro`。在应用已启动的资源服务上，先按标签准备，再按地址加载。传入多个键时每个都要能定位，缺失键报告 `AddressNotFound`，不会把部分命中交付为整批成功。预下载与读取分别取得结果，准备本身不持有业务资产。

**方法片段** 在主线程的 `async` 方法中使用。已导入 `YLFramework.Resource` 和 `UnityEngine`，`resources` 来自启动成功的 `ResourceStartup`，`cancellation` 为调用方持有的 `CancellationToken`。

```csharp
var keys = new[] { "Chapter_02" };
long estimate = await resources.GetDownloadSizeAsync(keys, cancellation);
Debug.Log($"预计下载 {estimate} B");
await resources.PrepareDependenciesAsync(keys, cancellation);
using var intro = await resources.AcquireAssetAsync<TextAsset>("story/02/intro", cancellation);
Debug.Log(intro.Asset.text);
```

估算以调用时的目录和已验证内容为准，签名估算不扣已有断点。即使估算为零也要执行准备，同一物理文件可能由多个逻辑路由共享。准备成功不会关闭普通交付的启动更新窗口。应用应先选定 Catalog，再准备并使用相同版本。

### 观察进度与取消

保留 [ResourcePreparationRequest](../../../Runtime/Systems/Resource/Updates/ResourcePreparationRequest.cs)，从主线程读取 `DownloadProgress`。这是服务最近采集的[只读快照](../../../Runtime/Systems/Resource/Updates/ResourceDownloadProgress.cs)。读取快照不会再次查询 Provider。原有 `Progress` 表示操作进度，显示网络传输比例时使用 `DownloadProgress.Percent`。

- `TotalBytes` 和 `DownloadedBytes` 用字节表示，未知为 `null`。普通交付取自官方 Provider。官方统计是各个 Provider 报告的合计，零总量可能表示命中缓存或尚未提供统计。总量不足以覆盖已收量时仅显示已收量，负数视为未知。缺报数据的子项如果未造成可识别的矛盾，合计也可能低估。并发请求可能观察同一传输，不能相加当成总流量。
- 普通交付在官方操作开始时采样，自动快照在途约每 0.1 秒更新一次，操作成功后在归还句柄前再采样。直接读取操作进度 `Progress` 可能额外查询 Provider。自动采样发生异常时仅记录一次警告，该请求停止采样，字节数和比例恢复为未知，`Progress` 保留最后读数，成功时仍为 1。下载继续，真实的下载或归还错误仍会报告。
- 签名准备按缺失文件去重，计入本次接收的正文，排除已有断点和磁盘预留。服务端要求重新完整下载时会修正总量。全部命中且验证成功时，两项字节数均为零。
- `Percent` 为 0～1 或 `null`。阶段依次可能出现 `Preparing`、`Downloading` 和 `Verifying`。短操作可以跳过中间显示。字节达到 100% 仍可能校验失败，只有准备成功才是 `Completed`。依赖就绪后仍需处理解密、类型和业务加载错误。
- `Cancel()`、等待期间 `Dispose()` 或外部取消会结束本请求。官方传输仍可服务其他调用方，签名准备会请求中止本轮工作，已验证文件继续保留。停止时统一等待真实工作收尾。失败、取消或会话失效时进度冻结。签名写入者忙时可能收到 `Busy`，待上次工作收尾后再手动重试。
- `await` 自动领取并关闭请求，取消时抛出 `OperationCanceledException`。协程用 `using` 持有请求，等待 `IsDone` 后先检查 `Status`。成功时调用一次 `TakeResult()`。取消但尚未释放的请求调用 `TakeResult()` 会抛出 `ResourceException`，其 `Kind` 为 `Canceled`。已释放的请求不能再领取。完整的进度、速度和重试接入见[资源准备样例](Authoring.md#可选的资源准备示例)。

## 启动更新窗口

工作台 **构建与交付** 报告所选 Settings 的两个只读状态。`DisableCatalogUpdateOnStartup` 反映启动时是否允许 Addressables 自动检查 Catalog，`BuildRemoteCatalog` 表示是否生成远端 Catalog。开启远端 Catalog 是[签名版本发布](Authoring.md#签名版本发布)的配置前置。签名与验签由发布流程、制品和应用的信任配置共同决定。

YL 仅在应用启动时允许切换 Catalog：先更新，再开放业务资源、Core/Audio 与 Localization 绑定。官方 Apply 尚在途时，业务入口拒绝加载，即使调用者已取消等待。第一次业务加载会封闭窗口；同进程重启 YL 服务不能重新获得更新权限。运行中可检查版本并下载当前 Catalog 已知内容，新目录安排到下次应用启动。

**方法片段** 在应用组合根的主线程 `async` 方法里开启受控更新。文件导入 `YLFramework.Resource`，类中声明 `private ResourceStartup startup;`。若启动或更新抛错，先按[停止与诊断](../Resource.md#停止与诊断)收尾，再决定退出或离线策略。

```csharp
var configuration = new ResourceConfiguration(enableStartupCatalogUpdates: true);
startup = new ResourceStartup(configuration, bindCoreResourceProvider: false);
await startup.StartAsync();
var resources = startup.Resources;
var ids = await resources.CheckForCatalogUpdatesAsync();
if (ids.Count != 0)
{
    await resources.ApplyCatalogUpdatesAsync(ids);
}
// 在这之后开启业务 Scope、Core/Audio 与 Localization 等消费者。
```

组合根须保证本方最先组织初始化，并协调外部 Init/Check/Update。启用时，在官方 Initialize 前通过官方 JsonAssetProvider/ResourceManager 读取同一路径的真实 `settings.json`，确认 `DisableCatalogUpdateOnStartup=true`。已有 locators、自定义 Internal ID 变换、Web 请求覆盖或替代 runtime JSON Provider 时，无法证明官方初始化会读到同一来源，因此拒绝受控更新；默认仅加载模式不接管这些配置。

公开 API 不能可靠检测另一个入口尚在途的初始化，应用须自行协调全进程的初始化顺序。外部已经初始化时仍支持加载共存，但不能接管该次启动更新。普通交付未启用启动更新时仍可检查 Catalog 和下载依赖，不能执行 Apply。签名会话须保持 `enableStartupCatalogUpdates` 关闭。

Addressables 可能回退到缓存或内置目录。远端 hash 缺失、读取失败或与官方登记版本不一致时，YL 不把这次回退算作更新成功，也不撤销 Unity 已完成的 Locator 变更。应用决定重试、退出或明确的离线策略。YL 和 Localization 各归还自己的操作；YL 停止不清全局 locators、providers、缓存或外部 Handle。

## 归档与内容更新

首次发布保留该 Player 的官方 `addressables_content_state.bin`。后续按[内容更新构建](Authoring.md#内容更新构建)使用配套归档，部署所需新增或更改的 Bundle、Catalog 和 hash。旧客户端可能仍需要原 Bundle，不要先清空服务器内容。已装载的 HybridCLR 代码不能因资源 Lease 归还而卸载或回滚；基座与补丁使用所属包的交付流程。

官方 Catalog hash 只用于官方缓存与版本检查。

## 签名内容更新与重启回滚

主包的签名更新支持 Win64 Player。安装内容和持久记录都需要位于本地 Windows 卷，普通签名制品与加密签名制品适用同一限制。其他目标可按本文开头的官方 Addressables 流程交付内容。

会话由 `ResourceStartup` 在首次初始化 Addressables 前选定一份业务 Catalog。组合根先启动资源服务，再启用直接使用 Addressables 的功能和 Core、Audio、Localization 等消费者。每个进程只选一次，已有业务租约继续读取它所属的目录。普通内容只安装主包。加密内容在构建 A 时装入扩展，并在组合根向同一事务提供 `EncryptedResourceContentExtension`。

发布首个支持该协议的 A 时，在 Player 中预置受信 RSA-3072 公钥、应用、渠道、平台、兼容标识、启动配置摘要和发布来源。发布端签名覆盖清单的原始 UTF-8 字节，私钥留在发布端。安装目录的 `StreamingAssets/aa` 包含固定的 `settings.json`、A 的 Catalog 和本地制品，以及 `yl-content-manifest.json` 和分离签名 `yl-content-manifest.sig`。先按[签名版本发布](Authoring.md#签名版本发布)构建和核对这些文件，再构建 A。

Player 的 `ResourceContentManifestTrust` 接收内置公钥的 `RSAParameters`（模数、指数）和允许下载的 HTTPS 目录。公告 URL 也须位于受信目录。

**方法片段** 签名交付时用以下主线程 `async` 方法体替换[普通启动更新](#启动更新窗口)，沿用其导入、`startup` 字段和失败收尾。应用传入 `ResourceContentManifestTrust trust` 与 `System.Uri announcementUri`。

```csharp
const uint playerBaselineGeneration = 0;
string storageRoot = System.IO.Path.Combine(UnityEngine.Application.persistentDataPath, "resource-content");
string storageDirectory = System.IO.Path.Combine(storageRoot,
    "player-" + playerBaselineGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture));
var updates = new ResourceContentUpdates(trust, announcementUri, storageDirectory);
startup = new ResourceStartup(configuration: null, bindCoreResourceProvider: true,
    contentUpdates: updates);
await startup.StartAsync();
var boot = updates.LastStartup;
var content = updates.ReadState();
// 此时可以开放业务，并按 boot.Status 和 boot.Rejection 展示启动结果。
```

**更换 Player 基线。** 用同一绝对 `storageRoot` 存放各代基线，首代使用 `player-0`。携带同一份封存安装清单的 Player 共用目录代次、兼容标识和版本记录。重新封存随包基线时，在新 Player 中固定下一代目录及其兼容标识，例如第二代使用 `player-1`。各代目录分别保存对应基线的活动版、回滚点和最高成功序号。新目录首次启动读取随包的签名基线，远端可选内容按需下载。

导入 [Resource Startup 样例](../../../Samples~/ResourceStartup/Runtime/ResourceStartupExample.cs)后，可调用 `ResourceStartupExample.CreateSignedUpdates(trust, announcementUri, storageRoot, playerBaselineGeneration)`。应用可指定自己的绝对存储根路径。不同基线的更新公告须匹配各自的信任配置，回滚在对应基线的目录内完成。

| 阶段 | 入口与结果 |
| --- | --- |
| 检查并准备 | `CheckAsync()` 返回 `Available`、`NoUpdate` 或 `Rejected`。将 `Available` 结果交给 `PrepareAsync(candidate)`。准备验证必需制品并排定下次启动，本会话继续使用原资源。 |
| 冷启动选版 | `StartAsync()` 验证选中版本的本地制品、Catalog 和 Provider，完成原子提交后开放业务。应用用 `LastStartup` 区分激活、回退与正常启动。 |
| 处理未完成的尝试 | 提交前强退后，下一次启动服务原版。需要再试时调用 `RetryPreparedAsync()`，再重启。缺少或错误的内容钥会保住原版，补对新钥后可在下一次启动重验。 |
| 补齐可选章节 | 用 `GetDownloadSizeAsync(keys)` 查询指定业务键所需的远端字节。用 `resources.PrepareDependenciesAsync(keys)` 准备依赖，已知制品路由时也可用 `updates.PrepareActiveAsync(routes)`。进程继续使用启动时选定的清单，可选文件缺失时仍可使用已就绪的章节。 |
| 显式回滚 | `RequestRollbackAsync()` 返回是否已排定上一版；在下次冷启动读取 `LastStartup`。成功会消耗上一版指针，最高成功序号和摘要继续保留。回滚被拒绝后需重新显式请求。 |
| 清理 | `CleanupAsync()` 清理本方可核对的无引用制品，保留当前版、上一版和仍待验证的候选。 |

更换 Editor、Addressables 或 Catalog 格式时全量构建内容和 Player，使用新的基线代际、公告和发布目录。保留旧归档便于核对，更新和回滚只能在对应基线内进行。

公网发布时，为每个版本分配独立的 HTTPS 路径，例如 `https://cdn.example.com/game/win64/A/`。不可变对象可以长期缓存。公告需要及时重新验证，切换前从实际 CDN 地址核对新对象和复用的旧对象均可访问，字节数与摘要符合清单。避免覆盖旧版本对象或在 CDN 上改写正文。私钥、内容钥、官方构建状态和内部构建报告留在发布端。

发布端先上传签名指向的不可变制品，再将公告切换为 `{"payload":"…","signature":"…"}`。两个值分别是原始清单和分离签名的 Base64。新公告必须在有效期内。已准备的本地候选、当前版和上一版按原签名复核，可离线启动。低序号及同序号异清单会被拒绝；重发已成功提交的同一清单不产生新提交。发布更高序号可以继续更新。

准备时按目标卷的可用空间估算缺失制品及提交所需的额外字节。空间已知不足或写入时用尽，应用可处理 `ResourceError.InsufficientStorage`。应用可在腾出空间后重试，已提交版本和回退记录继续可用。

普通签名补丁在有正文进展时可持续接收。服务器返回强 `ETag` 时可以保存已刷盘的前缀，下次携带 `Range` 与 `If-Range` 请求剩余字节。客户端收到完整 `200` 时从头接收，制品通过整文件长度与 SHA-256 验证后才发布。

部署后通过实际下载核对 CDN 是否返回强 `ETag`，并在中断再启动后验证带 `If-Range` 的请求得到与本地偏移匹配的 `206` 和 `Content-Range`。仅看到 `Accept-Ranges` 无法证明续传成功。没有可用的强标记时可重新完整下载。加密远端 Bundle 按选装包的完整密文响应合同验收。

强退后读取双槽中最近一份校验通过的断点记录，并核对暂存文件身份。归属已确认且已收全的暂存可直接在本地校验全长和摘要，通过后无需请求该制品。摘要不符时先记录断点失效，再尝试回收。坏暂存仍被占用或记录无法确认归属时，新的下载从零写入独立暂存。重试会在写者锁内先回收归属可查的失效断点，再检查目标卷余量。

应用须保留自有数据目录，包括按应用和渠道隔离的持久记录。记录损坏、当前版本不可读或官方初始化后的提交失败会关闭本次资源启动。保留现场并让用户退出重启，按具体启动错误诊断。普通资源交付使用官方 Addressables 的[内置与远端内容流程](#内置与远端内容)。签名模式的版本检查和激活统一走 `ResourceContentUpdates`。

### 查询本应用的补丁缓存

用当前安装的信任配置和存储目录构造 `ResourceContentUpdates` 后，可以在启动内容会话前查询。
每个文件按逻辑长度计数，已下载的可选章节及依赖和启动内容使用相同的保留规则。签名引用的磁盘制品须核对长度与 SHA-256，身份无法确认时将该制品标为归属未确认。

**方法片段** 在主线程 `async` 方法中传入上文的 `ResourceContentUpdates updates` 和 `System.Threading.CancellationToken cancellationToken`，文件导入 `UnityEngine` 和 `YLFramework.Resource`。查询取消或失败时由调用方处理异常。

~~~csharp
var report = await updates.InspectCacheAsync(cancellationToken);
Debug.Log($"Owned {report.Owned.Bytes} ({report.Owned.Certainty})");
Debug.Log($"Retained {report.Retained.Bytes} ({report.Retained.Certainty})");
Debug.Log($"Candidates {report.CleanupCandidates.Bytes} ({report.CleanupCandidates.Certainty})");
Debug.Log($"Undetermined {report.Undetermined.Bytes} ({report.Undetermined.Certainty})");
foreach (var file in report.Files)
{
    Debug.Log($"{file.RelativePath} {file.Kind} {file.Bytes} {file.Disposition} {file.Retention}");
}
foreach (var issue in report.Issues)
{
    Debug.Log(issue);
}
~~~

`Exact` 表示确数，`ObservedLowerBound` 表示仅观测下界，`Unknown` 时 `Bytes` 为空。
`report.Files` 中仅当 `file.IsOwnershipConfirmed` 为 `true` 且 `file.Bytes` 有值时，该文件才计入字节汇总。
保留原因区分活动版、回退版、已就绪候选、冻结会话、正在打开的文件、本会话在途准备与可续传暂存。
另一进程正在准备时，尚未登记的文件可能已经发布，查询会保守判断去留。查询已有的写者锁只使用只读句柄，扫描稳定快照时其他写入可能报告忙碌。
缺少归属凭据的 `.stage-*` 暂存计为去留未明，显式清理会保留原文件。暂存控制记录需核对类型、应用、渠道及校验和。
报告范围是本应用和渠道的补丁仓库，包括其中的事务密文。逻辑字节、卷可用空间、物理分配和剩余下载量各有独立口径。
需要清理时显式调用 `CleanupAsync`，由它持写者锁使用最新记录和文件句柄核对。候选字节只描述报告所示的观察时点。

## 可选的 Bundle 加密

`com.kano.ylframework.resource-encryption` 是 Windows x64 Release Player 的选装扩展，不是主包依赖，也不自动启用。一个 Catalog 可以同时包含 `Embedded`、`RemoteHttps` 和普通组。用扩展的构建入口交付完整目录；只分发 `Player/`，按清单上传 `Upload/` 中的文件，并保存初始版本 A 的官方内容状态和加密描述。不要把构建成功当成上传成功。

安装选装包后，可在工作台 **构建与交付 → 加密交付概览** 检查保护组及 Provider 配对。保护组存在或 Provider 错配时，普通构建操作旁和确认页会提醒使用正式导出器。固定加密交付关闭远端 Catalog，版本化签名加密交付开启远端 Catalog。两者都要求手动检查 Catalog。正式入口及约束以选装包手册为准。

启动加密会话后再开放 Addressables 与 YL 消费者。纯随包或混合布局可用本地密钥离线读取随包章节；混合布局用 `PrepareRemoteAsync` 显式准备远端，之前保护远端项只报告保守下载量。退出前先归还业务及官方句柄。已按签名协议发行的 Player 可以通过主包事务更新和回滚加密内容。固定交付的应用仍按扩展原入口启动。v1 加密包不能直接读取；停用时恢复官方 Provider 和路径，重新构建，勿在旧密文 URL 发布明文。

先按[安装指南](../../Installation.md#选装远端资源加密)安装，需要组配置、密钥、示例和支持范围时打开扩展自带的 `Documentation~/README.md`，或阅读[远端资源加密手册](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.resource-encryption/Documentation~/README.md)。

## 验收

普通交付验证首启、缓存重启、下载/断网/失败、Locale 共存、资产/实例/场景归还及普通退出；使用远端 Catalog 更新时再验证检查与显式应用。记录实际 Unity/Addressables、平台、后端、裁剪和内容身份。Editor Play Mode、内容构建、Player 构建与 Player 运行是不同证据。

签名内容交付另行验证同一 Release Player 的准备、强退恢复、实际素材、重放和离线回滚。加密配置同时验证缺钥、错钥与恢复后的版本选择。
