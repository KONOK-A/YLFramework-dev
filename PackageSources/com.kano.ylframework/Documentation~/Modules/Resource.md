# 资源管理

> [文档首页](../README.md) · [安装](../Installation.md) · [资源制作](Resource/Authoring.md) · [内容交付](Resource/Delivery.md) · [音频](Audio/Resources.md)

YL Resource 以官方 Addressables 为资源内核。官方负责定位、依赖、加载、Bundle、Catalog、缓存和内容构建。YL 负责业务 Scope、独立 Lease、实例复用、框架接入与责任诊断。显式启用 Win64 签名更新时，YL 另行保存本应用和渠道的版本记录及已验证制品，每次进程启动选用一份官方 Catalog。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework` 依赖 `com.unity.addressables`。Windows x64 加密交付另装 `com.kano.ylframework.resource-encryption`。 |
| 程序集 | 业务引用 `YLFramework.Runtime`。直接使用 `AssetReferenceT<T>` 时加 `Unity.Addressables`，调用工作台 API 的 Editor 程序集引用 `YLFramework.Editor`。 |
| 命名空间 | 运行时用 `YLFramework.Resource`，编辑器用 `YLFramework.Editor.Resource`。 |
| 初始化 | 配置官方 Settings 与 Entries 后，由应用在主线程等待 `ResourceStartup.StartAsync()` 成功，再开放资源服务。 |
| 生命周期与释放 | 业务关闭自己的 Scope 并归还独立 Lease。应用最后等待原 `ResourceStartup.StopAsync()` 完成。 |

构建前按[安装说明](../Installation.md)核对 Addressables 版本和 Player 构建器。Unity 6 使用 Schema Driven，Unity 2022.3 使用 Packed。两版均可在编辑器选择直接读取资产或使用已构建内容。

安装包、构造配置、读取 `ResourceSystem.Current` 或打开工作台都不会初始化资源。操作及 Unity 对象访问在主线程，不把 `Task.Run` 当加载入口。

先按[作者指南](Resource/Authoring.md#第一次配置)配置官方 Settings 与 Entries。在[资源工作台](Resource/Authoring.md#打开资源工作台)中可以[按目录层级添加条目](Resource/Authoring.md#从目录批量登记)，按目标组的现有策略[查看预计分包](Resource/Authoring.md#应用前查看预计分包)。构建后，从成功回执[查看资源包和依赖](Resource/Authoring.md#打开本次构建报告)。两个独立打包的 Prefab 各自带入同一张图时，可根据报告[将共享资源登记到公共组](Resource/Authoring.md#把共享资源登记到公共组)并重新构建。需要 Windows x64 加密 Bundle 时，[另选加密交付](Resource/Delivery.md#可选的-bundle-加密)，不改变普通资源的安装要求。

## 最小接入

同一执行会话同时只允许一个启动所有者。其他模块借用服务并创建自己的 Scope。启动失败和应用退出时都按[停止与诊断](#停止与诊断)收尾，关闭失败时保留原对象以便重试。

**方法片段** 在应用组合根的主线程 `async` 方法中执行。文件导入 `YLFramework.Resource`，类中声明 `private ResourceStartup startup;`，仅在首次启动时赋值。

```csharp
startup = new ResourceStartup();
await startup.StartAsync();
var resources = startup.Resources;
```

Core 默认绑定。可传 `bindCoreResourceProvider: false` 只使用资源能力。已有外部 Core Provider 冲突会明确失败。首次需要音频时调用 `resources.GetAudioClipProvider("game-audio")`，同一会话按项目复用适配器。获取适配器不预热 Clip，也不启动 Audio。仅检查项目名时可显式构造 `new ResourceAddress(projectId, "cue")`。

自动准备指定目录时使用 `new ResourceStartup(startupCatalogId: id)`。传入自定义配置时须启用 `enableStartupCatalogUpdates: true`。启动先完成目录检查，只应用指定 ID，再绑定 Core、交付服务。目录缺失会报告 `AddressNotFound`。指定目录缺少本地哈希或更新依赖时，启动以 `InvalidConfiguration` 失败。检查期间同名目录被替换或哈希配置变更，或应用更新时原登记被移除、替换，启动以 `ConfigurationConflict` 失败。同一登记由 Provider 更新为新的 Locator ID 是有效更新。成功后读取 `startup.StartupCatalogUpdated`，已更新为 `true`，已是最新为 `false`，未指定为 `null`。只启用受控更新且未指定 ID 时，由应用在首次业务加载前手动应用。签名选版使用独立构造入口。

完整组件、取消、失败、`OnDestroy` 收尾及重试见随包的 [Resource Startup](../../Samples~/ResourceStartup/Runtime/ResourceStartupExample.cs)；按[样例步骤](Resource/Authoring.md#运行资源样例)导入、建场景并显式运行。样例展示 Scope 重用与销毁绑定、预热与归还前复位、Core 文本和音频 Clip 租约。配置预览后，独立的预览 Scope 持有图片，`RawImage` 显示占位图或已加载的纹理。指定 `startupCatalogId` 时，样例在受控首次启动中检查并按需应用指定 Catalog，再开放业务。留空时跳过样例的主动检查和应用，Addressables 初始化仍受启动设置和已有缓存影响。

## 默认用 Scope 借读

Scope 是业务生命周期，不是地址分组或新的全局缓存。普通调用直接取得借用对象，不需要为每次读取手动编写 Request/TakeResult/Lease 三层管理。

**完整示例** 将类保存为 `ScreenResources.cs`，把一个 `TextAsset` 登记为官方地址 `game/text/welcome` 且在 Catalog 发布地址键。在资源启动成功后，从主线程向下面的 `ReadAsync` 传入 `startup.Resources` 和调用方的取消令牌；成功应打印文本，并在方法退出时关闭 Scope。

```csharp refs=YLFramework.Runtime
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using YLFramework.Resource;

public static class ScreenResources
{
    public static async Task ReadAsync(ResourceSystem resources, CancellationToken cancellation)
    {
        var scope = resources.CreateScope("inventory-screen");
        try
        {
            var address = new ResourceAddress("game", "text/welcome");
            var text = await scope.LoadAssetAsync<TextAsset>(address, cancellation);
            Debug.Log(text.text);
            // 同 Scope、同精确 key 和类型复用一份持有，不因刷新次数累积引用。
            var same = await scope.LoadAssetAsync<TextAsset>("game/text/welcome", cancellation);
            Debug.Assert(ReferenceEquals(text, same));
        }
        finally
        {
            await scope.CloseAsync();
        }
    }
}
```

- `scope.LoadAssetAsync<T>` 和 `resources.AcquireAssetAsync<T>` 都接受 `ResourceAddress` 或字符串键，可传入 `CancellationToken`。这两个入口的业务 asmdef 只需引用 `YLFramework.Runtime`，主包仍依赖官方 Addressables。
- 传入官方 `AssetReferenceT<T>` 时使用 `scope.LoadAssetByReferenceAsync(reference, cancellation)` 或 `resources.AcquireAssetByReferenceAsync(reference, cancellation)`，业务 asmdef 需引用 `Unity.Addressables`。两者均冻结 RuntimeKey，不占用引用实例的操作槽。前者与同一 Scope 内相同键和类型的借读共享租约，后者返回须独立释放的租约。
- 不同 Scope 各持自己的引用，底层共享工作交给 Addressables。同 Scope 的等待者独立取消；`CloseAsync` 等待本 Scope 迟到的官方引用归还，不等待无关所有者的请求或独立 Lease。
- `address` 是作者在 Addressables Entry 中配置的地址；`key` 是运行时解析输入，可来自地址或 `AssetReference.RuntimeKey`。单资产或场景 key 必须解析到恰好一个符合类型的 location；缺失和歧义不取第一项。Labels 用于多资产组织或预下载，不把官方 Group 当 Runtime 集合。
- 失败项允许重试。关闭后拒绝新投递；成功完成到领取之间 Scope 已关闭，也不能交付失效对象。
- `TryGetLoaded<T>` 接受 `ResourceAddress` 或字符串键，只借读当前 Scope 的就绪内容，不加载或增持。借用不能越过 Scope 生命周期。

可选 `scope.BindToDestroy(gameObject)` 会在真实场景对象销毁后关闭 Scope，覆盖从未激活的对象；不随 `OnDisable`、隐藏或暂停自动关闭。View/Panel 关闭和池归还要在业务接点显式关闭本轮 Scope，下一轮重新创建，不能复用已关闭 Scope。

## 显式独立 Lease

**方法片段** 跨 Scope 保活时可在上例 `ReadAsync` 中用以下代码替换整个方法体，沿用其导入和参数。退出方法时分别归还两个租约。

```csharp
using var asset = await resources.AcquireAssetAsync<TextAsset>(new ResourceAddress("game", "text/welcome"), cancellation);
using var anotherOwner = asset.Retain("background-reader");
Debug.Log(anotherOwner.Asset.text);
```

`AcquireAssetAsync` 每次取得独立责任；`Retain` 明确增持。复制裸对象或官方 Handle struct 不是增持。`Scope.Own(lease)` 转交现有责任，不增加引用；重复或跨 Scope 归属拒绝。资产、实例、场景是各自明确的 Lease，不接管任意外部 `IDisposable`。

`AssetLease.Asset` 只借读；归还后不得继续使用。`TryAcquireLoaded<T>` 接受 `ResourceAddress` 或字符串键，仅从 YL 已有的就绪责任增持，不反射官方缓存，也不阻塞加载。冷资源全部走异步，不调用 `WaitForCompletion`。

若同一 PNG 的地址在打包目录中同时匹配 `Sprite` 和 `Texture2D`，`AcquireAssetAsync<UnityEngine.Object>` 会返回 `InvalidAddress` 并列出候选类型。按用途改用 `AcquireAssetAsync<Sprite>` 或 `AcquireAssetAsync<Texture2D>`；若同一类型仍有多个位置，改用唯一地址、修正 Label，或在确实需要多项时使用 `AcquireBatchAsync<T>`。

`ResourceAddress(projectId, path).ToKey()` 生成官方地址 `projectId/path`，`ToString()` 仅用于诊断，格式为 `projectId:path`。默认值 `default(ResourceAddress)` 无效，转换或传给上述强类型入口时同步抛出 `ResourceException`，`Kind` 为 `InvalidAddress`。通过官方 `AssetReference` 选择具体子对象。

## 必需资源批量

**方法片段** 沿用 `ReadAsync` 的导入和参数，替换整个方法体。先给至少一个 `TextAsset` 发布 `ui/common-texts` 标签，加载失败或取消时由调用方处理异常。

```csharp
using var batch = await resources.AcquireBatchAsync<TextAsset>(
    new[] { "ui/common-texts", "game/text/welcome" }, cancellation);
foreach (var text in batch.Assets)
{
    Debug.Log(text.text);
}
```

显式地址和官方 Labels 按结果并集加载，同一个官方 location 不重复交付，不承诺 Label 内部顺序。Editor Fast Mode 为同一条目创建的等价 location 也会合并；无法证明等价的共享身份视为歧义，不用依赖哈希判断相等。每个 key 必须有符合类型的结果；任一加载失败就不交付部分结果。`AssetBatchLease<T>` 归还一个官方批量引用，也可用 `Scope.Own(batch)` 转交已有责任。取消是本方退出等待；在途官方工作继续排空，不影响其他调用者。

## 准备依赖与查看进度

已启动的 `resources` 可以用 `await resources.PrepareDependenciesAsync(new[] { label }, cancellation)` 显式准备当前版本。普通与签名交付均接受已发布的地址或标签。每个键必须有结果。准备成功后再通过 Scope 或独立 Lease 加载业务资产。

要显示下载进度，保留返回的 `ResourcePreparationRequest`，读取 `DownloadProgress` 的字节数、比例和阶段。准备完成以等待成功为准。详见[按业务键准备当前内容](Resource/Delivery.md#按业务键准备当前内容)和[可选的资源准备示例](Resource/Authoring.md#可选的资源准备示例)。

## Audio 与 Core 预热

| 目标 | 调用 | 成功后持有什么 |
|---|---|---|
| 普通交付预下载依赖 | `await resources.DownloadDependenciesAsync(new[] { label }, cancellation)` | 官方依赖字节，不持有业务资产，也不承诺离线激活新版 |
| 签名会话补齐当前版本制品 | `await startup.ContentUpdates.PrepareActiveAsync(routes, cancellation)` | 已下载并验证的制品。`routes` 取自当前签名清单，不能直接传业务 Label。见[交付 API 边界](Resource/Delivery.md#api-边界) |
| 按 Label 取得一批资产 | `using var batch = await resources.AcquireBatchAsync<AudioClip>(new[] { label }, cancellation)` | 整批资产，使用 `batch.Assets`；不会自动登记每个地址的单键就绪状态 |
| 让 Audio/Core 按键同步读取 | `await scope.LoadAssetAsync<AudioClip>(new ResourceAddress(projectId, "cue"), cancellation)` | Scope 持有指定键和类型；Audio 的 `Load("cue")` 随后取得独立租约 |

按键预热后，关闭预热 Scope 不会归还 Audio 或 Core 已取得的独立租约；最后一个同键租约归还后，再同步获取会得到 `InProgress`，即使 Bundle 已下载或某个批量租约仍持有该对象。命名加载先查当前模块的 `ProjectName`。用 `BindViewFallbackProjects` 显式指定有序备用项目。冷资源请使用 `LoadViewAsync`，同步返回 `InProgress` 时不会跳到下一项。

[Resource Startup 样例](../../Samples~/ResourceStartup/Runtime/ResourceStartupExample.cs) 串联上述三种用法。音频引用用来选定 `AudioClip`；运行时按 `项目名/cue` 加载，cue 组不必发布 GUID。使用预热 Label 时必须登记、分配给 cue 并发布；仅 cue 自身的 Label 与其地址同名是合法的。message 始终按 GUID 加载，只有启用 Core 命名读取时还需发布 `项目名/message`。

必需的 message、data、音频或预热批次失败时，样例结算本轮责任，并将原因交给 `StartExampleAsync()` 的调用者。未配置预览时结果为 `image=off`。配置预览后，活跃的 `RawImage` 先显示借用的 `Texture2D.whiteTexture`。样例用独立的预览 Scope 加载一次，取得 `Texture` 后才替换占位图。缺失、内容类型不符或官方 Provider 的普通内容失败时，会等预览 Scope 关闭成功，复核原会话、业务 Scope 和占位图仍有效，再以 `image=skipped` 继续。返回文本保留该预览的原因。

缺少匹配的 Provider、提交阶段抛错、Provider 或其依赖取消、调用者取消、主动停止、owner 销毁、会话失效、显示或恢复出错、归还失败均终止本轮启动。业务和清理同时失败时，调用者可以检查两次异常。成功的预览由预览 Scope 持有到停止，只在目标仍显示本轮设置的图时恢复。全部局部租约结算完毕后才发布 `Running`。若 `StopExampleAsync()` 的清理异常包含 `ResourceError.Busy`，先由外部持有人归还独立 Lease，再通过原样例组件重试。见[停止与诊断](#停止与诊断)。

## await 与协程

`ResourceRequest<T>` 同时支持 await 和 yield，共用终态与清理逻辑，不依赖部分平台不提供的 `AsyncOperationHandle.Task`。

- await 为唯一领取者预约结果，`GetResult` 领取并结束请求跟踪；不能重复 await，也不能再手动争抢同一结果。
- `yield return request` 只等待；协程随后检查状态或 `TakeResult()`，并用 `using`/`Dispose` 结束请求。已领取的独立 Lease 不由请求再次释放。
- 未领取的拥有型结果由请求关闭归还。取消等待不是杀死官方共享加载；晚到结果有本方排空责任。
- `Completed` 只表示请求进入终态，不代表结果已领取，也不代表底层操作已排空。
- await 取消抛 `OperationCanceledException`，保留调用 token；失败保留原始资源异常。进度不是完成或交割凭证。
- 已经在等待的业务 `await` 遇到会话失效时收到 `ResourceException(SessionUnavailable)`。如果更早的 `Completed` 回调在续体领取前停止服务，请求可保留 `Succeeded`，但未领取的结果会归还，新发起的 `await` 仍抛出 `ObjectDisposedException`。

**方法片段** 在主线程协程 `System.Collections.IEnumerator Read(ResourceSystem resources)` 中使用，导入 `UnityEngine` 和 `YLFramework.Resource`。传入已启动的 `startup.Resources`。等待结束后，先检查终态，再确认请求仍能领取。服务可能在请求成功后、协程恢复前停止并释放未领取的结果。

```csharp
using var request = resources.AcquireAssetAsync<TextAsset>("game/text/welcome");
yield return request;
if (request.Status != ResourceRequestStatus.Succeeded)
{
    Debug.LogError(request.Error);
    yield break;
}

if (request.IsDisposed)
{
    yield break;
}

using var lease = request.TakeResult();
Debug.Log(lease.Asset.text);
```

## 新建与实例复用

| 入口 | 语义 | 归还 |
|---|---|---|
| `Scope.InstantiateAsync` | 每次新建，Scope 持有 | 关闭时销毁，不入池 |
| `Scope.RentAsync` | 明确借池，缺少才新建 | 关闭时归还本次 checkout |
| `ResourceSystem.InstantiateAsync` | 返回独立 `InstanceLease` | Dispose/Return 销毁 |
| `ResourceSystem.RentAsync` | 返回独立池 checkout | Return 回池，Discard 销毁 |

两条路径都通过 Addressables 取得 Prefab 并保活依赖。只有池借出才复用状态，框架不自动重置任意脚本、事件、动画或物理状态。实例在创建前预约，登记后才激活；`Awake`/`OnEnable`/归还重入关闭时拒绝交付，真正死亡后才释放 pin。

池复用 Foundation 机制，默认 SceneScoped、空闲上限 32。`GetOrCreateInstanceCache(prefabLease)` 取得或创建共享池，新建时独立增持 Prefab，空池也保留。`RetireInstanceCaches()` 清除当前池的空闲实例，不强制销毁借出中的实例；后者在归还时销毁。已有 Prefab 租约的同步 `Instantiate` / `Rent` 不执行 IO。

## 场景与关闭

Scope 的 `LoadSceneAsync` 默认以 Additive 模式加载并自动激活场景。创建 Scope 后把加载和业务使用都放进 `try`，这样即使加载失败也会执行关闭。

**方法片段** 先把目标场景登记为 Addressables 条目并在 Catalog 中发布地址 `game/scenes/room`，或将示例中的地址换成已发布的场景地址。在主线程 `async` 方法中使用，沿用 `ReadAsync` 的导入和 `ResourceSystem resources` 参数。另引入 `System` 与 `UnityEngine.SceneManagement`，传入本关业务结束时完成的 `Func<Scene, Task> playRoomAsync`。

```csharp
var world = resources.CreateScope("level-one");
try
{
    var scene = await world.LoadSceneAsync("game/scenes/room");
    await playRoomAsync(scene);
}
finally
{
    await world.CloseAsync();
}
```

关闭会等待实例、场景和资产收尾。若业务和关闭都可能失败，应用需要分别记录两次异常，避免 `finally` 中的异常遮蔽最初的失败。

分阶段加载使用独立 `SceneLease` 的 `ActivateAsync/UnloadAsync`，也可显式交给 Scope。`SceneLease.Dispose` 发起收尾但不代表已卸载；完成依真实 Scene identity、原生操作和卸载事件确认，不按名称猜测。

两版都通过官方 `ResourceManager.ProvideScene` 提交加载。Unity 6 使用当前 Addressables 会话中已核对的官方 SceneProvider，Unity 2022.3 使用官方默认实现。YL 独立持有每次加载的句柄，原生场景结束后由 `SceneLease` 归还一次。运行期间需要收到对应场景的卸载事件。关闭 Domain Reload 后退出 Play 时，Unity 可能直接销毁场景并省略该事件。此时仅对已结束的会话，在返回编辑模式、原场景失效且相关原生操作结束后归还句柄。应用直接通过 Addressables 加载的场景仍由应用负责。当前仅支持官方场景和场景资产数据 Provider。

延迟激活保护默认 30 秒，范围 `(0,300]`。取消也须放行并排空原生队列。Single 已发生的切换不承诺回滚；最后场景无法卸载时保留 owner 和可重试错误。保留明确的 Bootstrap 中立场景，不运行时制造空场景让停止假成功。

Core 的默认 Module 场景与 SceneController 默认仍为 Single，不等于 Scope 默认 Additive。Module 关闭只结束自己的等待；已成功场景归应用场景 Scope，Core 的观察结果没有卸载权。需要保留 Bootstrap 时不要设置默认 Single 启动场景，由应用 Scope 明确加载业务场景。

## 图片与系统接入

`AcquireImageAsync` 通过受限官方 Provider 加载完整 HTTP(S) URL 或绝对本地 PNG/JPEG，仍使用同一 Handle/Lease。默认编码上限 32 MiB、16M 像素、并发 4；空闲缓存为 128 项、32 MiB RGBA 估计、30 秒 TTL。`ClearIdleImageCache()` 只归还空闲缓存引用，保留活跃租约。加载不改全局下载并发/证书策略；换代用版本 URL，不保证同 URL 强制刷新。

`ResourceImage` 的 Catalog 地址按目标控件解析。`Image` 优先读取 `Sprite`，若目录中没有匹配的 Sprite，则尝试用 `Texture2D` 创建 Sprite。`RawImage` 读取 `Texture`。同类型有多个候选时报告地址歧义。

`ResourceImage` 在替换、停用和销毁时归还旧请求和租约。组件借用占位图和共享 Texture，负责销毁自己创建的 Sprite。直接指定图集及 Sprite 名时，先销毁组件自建的克隆，再归还 Atlas Lease。`AssetReferenceAtlasedSprite` 按 `Sprite` 查询，图集子对象由官方 Provider 持有和释放。

Core 通过 `ICoreResourceProvider` 消费资源；应用用 `ResourceStartup` 的 `bindCoreResourceProvider: true` 装配主包适配，之后再按 [UI 文档](UI.md)启动业务。`CorePrefabLease.Rent` 允许后端复用实例，不消费 Prefab 租约。Audio 播放、缓存和交叉淡化尾轨各持独立 Clip 责任，见[命名音频接入](Audio/Resources.md)。DataAssets/Gameplay 的配置根由领域 owner 持有，条目只借读；Scope 不能替代业务登记注销。Localization 走官方包，与 YL 共享官方设施而不共享释放权。详见[选装手册](../README.md#选装能力)。

可选预览可以根据本次请求的 `IsAssetContentFailure` 识别定位缺失和可恢复的内容加载失败。预览得到非纹理资产时也可以保留占位图。取消、会话失效、提交错误、缺少 Provider 和清理失败仍需交给上层处理。请求保留实际异常和依赖原因，无需按 `InnerException` 层级猜测。

## 停止与诊断

`scope.CloseAsync()` 先归还实例，再卸载场景，最后释放资产。立即回池的实例和同步资产归还共享本轮最多 32 项、约 1 毫秒的预算，达到任一限制后下一轮继续。单次归还可能跨过时间预算。需要延迟销毁的实例仍等到真实销毁。

先结束业务模块、Audio 尾轨与缓存、界面，归还独立 Lease，再调用 `startup.StopAsync()`。首次停止时服务先冻结请求，归还成功但尚未交付的结果并通知观察者，再检查外部持有的独立租约。有阻塞时，服务不会先卸载场景或销毁父对象。错误消息列出阻塞租约的 ID、键和持有者。

`OwnsResourceSystem` 表示原启动者仍有收尾责任，涵盖初始化中、启动失败、运行中和会话退出后的排空阶段。取消最后一个启动等待者也要保留原入口。只有初始化和所选装配全部成功后，`Resources` 才可供业务借读。启动失败时用原入口调用 `StopAsync()`。如已安装的 Core 绑定被替换，重复启动或领取未取走的启动结果会报告 `ConfigurationConflict`，不会抢回绑定。

`StopAsync()` 返回 `ResourceRequest<bool>`。若仍有独立租约，`await` 会抛出 `ResourceException`，其 `Kind` 为 `ResourceError.Busy`。使用协程时，`yield return request` 后检查 `request.Status` 和 `request.Error?.Kind`。归还阻塞租约后，用原 `ResourceStartup` 重试，服务才会关闭自有 Scope、清理缓存并等待排空。

**方法片段** 在组合根的主线程 `async` 方法中使用[最小接入](#最小接入)的 `startup` 字段，导入 `System`、`System.Threading.Tasks` 和 `YLFramework.Resource`。应用传入 `Func<ResourceException, Task> releaseBlockersAsync`，通知实际持有人并等待租约归还。只重试一次，其他错误和再次停止失败都会向调用方传播。

```csharp
try
{
    await startup.StopAsync();
}
catch (ResourceException error) when (error.Kind == ResourceError.Busy)
{
    await releaseBlockersAsync(error);
    await startup.StopAsync();
}
```

`Scope.Dispose`、`Startup.Dispose` 是无法等待接点的发起操作，不是关闭成功证明。异步失败要保留原 owner、原因和可重试责任。Unity 退出可能不再有下一帧，不能将尚未完成的清理写成通过。

本方归还引用失败，不会阻断其他请求的清理与终态通知。`StopAsync()` 会保留本方归还时抛出的原异常并报告失败，不重试该引用，也不接管 Unity 或其他所有者的最终释放。Scope 共享限额归还普通资产和批量租约，实例和场景仍等待实际销毁或卸载。

编辑器禁用 Domain Reload 时，仅在本方退役启动仍待结算期间推进原 Addressables Manager，每次编辑器更新至多推进同一 Manager 一次，即使已经进入下一轮 Play。独立且已经完成的句柄只触发一次更新，不同步等待初始化、IO 或业务加载；这也可能推进原 Manager 上其他所有者的回调，但不会回滚 Unity 状态、重置全局 Addressables 或接管其他 Provider 的所有权。

在资源工作台的 **运行诊断 → 请求事件** 查看录制状态以及命中、保留、淘汰条数。编辑态可点 **下次运行时录制** 或 **取消下次录制**。录制预约仅在下次进入 Play Mode 时生效，即使本轮没有启动资源服务。Play 期间可开始或停止录制，默认关闭，关窗后录制继续。停止后保留最近 256 条事件及淘汰数。在更多操作中选择清空时，显示的数量包括被筛选隐藏的事件。清空后，已有操作继续归还资源，旧回调不会写回。服务停止后仍可开窗查看，同一轮 Play 启动下一服务或退出 Play 会清空旧记录。

请求事件包含资产、Scope 等待者、动态图片、批次、实例、场景、依赖下载和官方 Catalog 请求的终态、耗时及错误类别。共享等待者可按加载 ID 找到同一次定位和提供工作。下载与 Catalog 的工作耗时从调用官方入口前开始，包含同步提交时间。取消、实际工作完成、本方句柄归还分别记录，已预约的 await 在成功后发生领取前失效也单列。已登记的请求还可按 `Snapshot DiagnosticId` 对照同一服务的手动快照。工作台显示资产定位与提供、官方交付和场景句柄的实际结果。批次子项、实例创建与租还、图片排队与缓存只提供请求终态。用 **仅失败**、状态文字、可见标记（如“迟到”）或编号筛选。选择一条事件查看摘要，点 **原文** 查看该条的完整脱敏记录。**复制筛选结果** 复制当前全部命中事件。事件显示、搜索和复制使用同一份脱敏数据，资源键与自定义 owner 仅显示会话指纹，URL 与原始错误原因不会出现在事件中。Editor 录制不进入 Player，外部直接调用 Addressables 的引用与实际网络完成时刻也不在其观测范围内。

在 **运行诊断 → 资源持有快照** 中点 **采集快照** 查看活动服务持有的资源和待归还句柄，或调用 `GetDiagnostics()`。采集只读取当前记录，包含原始 owner、key、排空信息和错误详情，分享前请自行脱敏。搜索持有者、编号、作用域、资源键或错误时，工作台分帧检查全部七个分区。搜索忽略大小写和两端空格。泛型租约显示短名，也支持用原始 `Kind` 查找。折叠标题显示命中数，点 **定位首个匹配** 可直接查看。每区最多展示前 100 条，计数覆盖全部命中。**复制当前快照摘要** 仅包含采集时间、服务状态和计数。

首次有记录时只展开一个分区，优先清理错误，其次是租约，再看待归还句柄和其他非空分区。只显示有记录的分区，展开一行可查看完整原文。手动全部收起后，换历史或筛选仍尊重这个选择。顶部显示所选快照的 **采集时状态**、租约总数和停止阻塞。展开 **快照详情** 可查看请求、作用域、待归还句柄、预制体池、场景操作与待完成工作。

请求、作用域、租约和待归还句柄有数据时，可以点击数字，或按 `Tab` 聚焦后按 `Enter`，查看对应分区的首条匹配记录。分区仍在筛选且尚未命中时，对应数字暂时不可用。找到首条匹配记录即可跳转，无需等待其他记录筛完。若该区筛完仍无匹配，点击数字或按 `Enter` 会将焦点移到分区标题，保留当前筛选和折叠状态。

从[快照](../../Runtime/Systems/Resource/Diagnostics/ResourceDiagnosticsReport.cs)排查关闭进度时，按采集时的状态判断。

- `Scopes` 中的 `IsClosing` 表示作用域已拒绝新请求。`ResourceLeaseDiagnostics.HasScope` 表示采集时该租约仍属于作用域，`IsInternal` 表示服务内部持有。持有者同名并不代表归属相同。成功但尚未领取且仍由请求负责归还的租约显示为“请求暂存”。
- `ResourceLeaseDiagnostics.BlocksShutdown` 仅在 `ShuttingDown` 且停止冻结完成后，对尚未结算、没有 Scope 且非内部持有的租约为 `true`。在 `Ready` 或冻结回调中，该字段为 `false`，界面显示“尚未判定”。`IsDisposed` 表示已发起归还，`IsSettled` 才表示清理结束。
- `Pools` 中的 `IsRetired` 表示缓存已停止借出，仍可能有实例在使用。`Scenes` 中的 `IsLoaded` 只反映 Unity 场景的加载状态，不能据此判断租约能否交付。

收到 `ResourceError.Busy` 后重新采集，在工作台或[运行时调试器](Debugger.md#定位资源停止阻塞)打开 **仅看停止阻塞**，按同一服务内的租约 ID 找到持有者。清空关键词可核对全部阻塞项的总数。工作台每个分区最多显示前 100 条，超出时按租约编号、资源键或持有者缩小范围。顶部计数与复制摘要仍取所选快照的总量。若已切换服务，请先重新采集，旧服务中的相同编号可能属于另一份租约。持有者归还后，由原启动者重试停止。即使阻塞数归零，也要核对待完成工作、待归还句柄、清理错误和停止请求的最终结果。

当前窗口切页、停服或回到编辑态后仍可浏览已采集的快照。配置非零 `DiagnosticHistoryCapacity` 后，显式采集才加入服务的内存历史，可在工作台选择记录，或用 `GetDiagnosticsHistory()` 和 `ClearDiagnosticsHistory()` 读取和清除。容量为零时仍可显示刚采集的快照。打开、切页、重绘、切换历史或复制摘要均不会采集。

缺失 key 检查官方 Entry/类型；歧义明确修配置；`ConfigurationConflict` 检查唯一 Startup 与外部绑定；`Busy` 找真实持有者；`SessionUnavailable` 结算旧会话而不是把旧请求挂新会话。性能以相同内容、分包、平台与正确生命周期测量，不能由包装层代码量推断优于裸 Addressables。

`ResourceException.SourceId` 表示资源来源 ID；不是 .NET 异常基类的 `Source`。生成常量因目录或同名程序集冲突而失败时，按[生成输出与归属](Resource/Authoring.md#常量与图集)处理，不创建第二份同名 asmdef。
