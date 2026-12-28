# 命名音频与素材库

> [音频播放](../Audio.md) · [高级播放与诊断](Advanced.md) · [资源管理](../Resource.md) · [文档首页](../../README.md)

用 Provider 按地址取得音频，借助 `AudioClipLibrary` 从素材组中选曲，再由播放请求和显式租约分别保活 Clip。

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework` 已依赖 `com.unity.modules.audio` 和 `com.unity.addressables`，内建资源桥无需选装包。也可提供自定义 `IAudioClipProvider`。 |
| 程序集 | 业务 asmdef 引用 `YLFramework.Runtime`。直接使用官方 `AssetReference` 等类型时另引用 `Unity.Addressables`。 |
| 命名空间 | `YLFramework.Audio`、`UnityEngine`。内建资源服务使用 `YLFramework.Resource`。 |
| 初始化 | 在 Unity 主线程使用。内建 Provider 须等应用的 `ResourceStartup.StartAsync()` 成功后再取得。直接 Clip 不需要 Provider。 |
| 生命周期与释放 | 调用方取消自有请求、释放通道和显式租约。应用退出时先 `AudioKit.Shutdown()`，归还剩余租约，再等待原 `ResourceStartup.StopAsync()`。 |

## 命名播放

按资源的[最小接入](../Resource.md#最小接入)启动服务，在 Addressables 内容中配置 `game-audio/ui/click` 和 `game-audio/music/theme`。项目名 `game-audio` 只是地址前缀。

**完整示例** 将 `MenuAudio.cs` 挂到菜单对象。应用打开菜单时调用一次 `Play(startup.Resources)`，音乐起播后音量缩放为 0.8。关闭菜单时停用该对象。

```csharp refs=YLFramework.Runtime
using System.Collections;
using UnityEngine;
using YLFramework.Audio;
using YLFramework.Resource;

public sealed class MenuAudio : MonoBehaviour
{
    private AudioPlayRequest _click;
    private AudioPlayRequest _music;

    public void Play(ResourceSystem resources)
    {
        if (!isActiveAndEnabled)
        {
            return;
        }

        var provider = resources.GetAudioClipProvider("game-audio");
        _click?.Cancel();
        _music?.Cancel();
        _click = AudioKit.PlaySoundAsync(new AudioClipAddress(provider, "ui/click"));
        StartCoroutine(Observe(_click));
        _music = AudioKit.PlayMusicAsync(new AudioClipAddress(provider, "music/theme"),
            onStarted: (clip, handle) => handle.SetVolumeScale(0.8f));
        StartCoroutine(Observe(_music));
    }

    private static IEnumerator Observe(AudioPlayRequest request)
    {
        yield return new WaitUntil(() => request.IsDone);
        if (request.Error != null)
        {
            Debug.LogException(request.Error);
        }
        else if (request.EndReason == AudioPlayEnd.Rejected)
        {
            Debug.LogWarning($"音频请求未获接纳：{request.Address.Key}");
        }
    }

    private void OnDisable()
    {
        _click?.Cancel();
        _music?.Cancel();
        _click = null;
        _music = null;
    }
}
```

菜单只取消自己的请求。应用关闭整个 Audio 会话的顺序见[生命周期与关闭](../Audio.md#生命周期与关闭)。

| 用途 | 同步资产取得 | 异步资产取得 |
|---|---|---|
| 缺省分类 | PlayMusicNamed / PlayVoiceNamed / PlaySoundNamed | PlayMusicAsync / PlayVoiceAsync / PlaySoundAsync |
| 音乐过渡 | CrossFadeMusicNamed | CrossFadeMusicAsync |
| 命名控制通道 | channel.PlayNamed | channel.PlayAsync |
| 通道借源，仅 Exclusive | channel.PlayBorrowedNamed | channel.PlayBorrowedAsync |

同步入口返回 `AudioHandle`，异步入口返回 `AudioPlayRequest`。使用内建 Resource Provider 时，同步列仅是热路径，不会替冷资产阻塞加载。缺省 Music 的 null Options 循环，Voice/Sound 非循环；通道的 null Options 始终非循环，循环要显式传 `MusicDefaults` 或 Loop=true。所有命名入口和直接播放都先传 `onStarted`，再传 `onFinished`。两个回调的类型相同，建议用 `onStarted:` 和 `onFinished:` 标明用途。

命名和直接交叉淡变都将过渡配置作为第二个参数。默认使用非缩放时间和等功率曲线。零时长立即替换。加载期间保留正在播放的曲目，提交时使用入口捕获的过渡和播放配置，尾轨各自持有原资源租约。

**方法片段** 传入有效的 `AudioClipAddress address`，以下过渡按游戏时间推进，暂停时冻结增益。

```csharp
var transition = new MusicTransition(1.5f, ignoreTimeScale: false, curve: AudioCrossfadeCurve.Linear);
AudioPlayRequest target = AudioKit.CrossFadeMusicAsync(address, transition);
```

内建 `ResourceAudioClipProvider.Load(key)` 只调用 `TryAcquireLoaded<AudioClip>` 增持就绪引用；没有可用租约时抛 `ResourceException`，`Kind == ResourceError.InProgress`，包括尚未发起加载的冷地址。只由外部 Addressables 持有并不保证命中 YL 热集合；默认使用异步播放或先显式预载，不用同步等待补救。

同一 Audio 缓存身份仍在异步取得时，同步读取先抛 `InvalidOperationException`，应改异步入口共享结果；未命中 Audio 缓存而内建 Resource 后端也未就绪时才按上述 `InProgress` 失败。热命中也不保证后台解码或 Streaming 已同步就绪。自定义 Provider 的同步策略由其合同决定，不能据此承诺所有后端都支持冷同步加载。

### Provider 身份与实现责任

`AudioClipAddress` 的完整身份是**同一个 Provider 实例 + 完整且精确的 key**。项目命名空间或后端上下文应固定在 Provider 或包含在 key 中；不同 Provider、不同 key 不因 clip.name 或 Clip 对象相等合并资源所有权。`GetAudioClipProvider("game-audio")` 在同一 ResourceSystem 中复用该命名空间的 Provider；传入 key 为 `ui/click`，不要再重复加项目前缀。复用配置好的 Provider，不要每次 Play 创建后端。

自定义 `IAudioClipProvider` 需要实现：

- `bool CanCache`：仅确有可用于闲置缓存的保活责任才返回 true；共享 borrowed 来源应返回 false。
- `AudioClipLease Load(string key)`：成功必须返回独立租约，失败抛异常，不返回未保活 Clip。
- `LoadAsync(string key, Action<AudioClipLease, Exception> completed, Action<float> progress)`：主线程投递一次成功租约或错误，允许在方法返回前同步完成；每次成功责任独立。所有等待者逻辑取消后，producer 仍须完成自身收尾。

`AudioClipLease(clip, owner)` 包装有效 Clip 与非空 `IDisposable` owner，Dispose 恰一次归还并清引用，不自行卸载或 Destroy Clip。owner 释放异常会传播，重复 Dispose 不重试；不要用空 owner 假装持有真实资源。Provider 的调用、进度、完成及归还均须在 Unity 主线程。Audio 不查 Module，也不建立全局资源注册表。

## 请求状态与取消

`AudioPlayRequest` 是一次播放的稳定身份，不是 Task 或通用协程调度器：

| 状态或属性 | 可观察结果 |
|---|---|
| Loading | 等 Provider，Handle 无效，不创建播放 Source，也不占 Sound 预算 |
| Ready / IsAssetReady | 资产已取得并保活，可能仍等 LoadAudioData；Progress=1 仅表示资产取得 |
| IsDataReady | 数据曾达到 Loaded；这是属性而不是独立 State，Streaming 不保证全文件驻留 |
| Accepted | 已绑定原 Voice/句柄，分类 off、通道 Pause 等仍可能阻止首次启播 |
| Started / HasStarted | 曾提交原 Source.Play，不是首采样、DSP 或实际可听见保证 |
| Ended / IsDone | 恰一次终结；EndReason、Error、原 Handle 和开始证据保留，不复活为新请求 |

它不是 `CustomYieldInstruction`，不能直接 `yield return request` 等待，也没有 `Wait()`。

**方法片段** 用以下代码替换上例 `Observe` 中的第一条等待语句。协程先检查是否启播，再等终态，后续错误处理保持不变。

```csharp
yield return new WaitUntil(() => request.HasStarted || request.IsDone);
if (request.HasStarted)
{
    Debug.Log($"已提交播放：{request.Address.Key}");
    yield return new WaitUntil(() => request.IsDone);
}
if (request.EndReason == AudioPlayEnd.Completed)
{
    Debug.Log("自然播放结束");
}
```

循环请求不会自然完成，owner 退出时必须取消。[YL0010](../Attributes.md#yl0010) 会对非泛型 IEnumerator 协程直接 yield 静态类型为 AudioPlayRequest 的表达式给出 Warning；不追踪 object 擦除，不为业务选择等待开始还是结束。特殊调度器如确有其他协议，可局部抑制。配置入口为 `Project Settings > YLFramework > 分析器规则`。

`Cancel()` 与 Dispose 等价，可在加载、数据等待、提交重入或接纳后调用，只结束/停止本次原请求，不停止另一等待者或物理取消共享加载。后端不支持物理取消时，逻辑终态不证明 IO 已停；producer 永不完成时，也只能保留其真实清理责任，不能提前归还仍在使用的资源。

EndReason 只有 Completed 表示自然完成，其他为 Canceled、Stopped、Replaced、Unavailable、Failed、Shutdown、Rejected。异步取得或开始失败时，`Error` 保留首个原始异常，包括分类重开或通道恢复后才触发的开始回调异常。同步取得或提交异常向调用方抛出。onFinished 仅通知自然完成，不是全终态事件；进入自然回调前命名请求已记 Completed，但原 Handle 可仍有效，Clip 保活到回调返回。

Exclusive 的最新有效命名请求撤销同拓扑旧 pending，旧播放保留到新资源/数据可提交，加载失败不先截断旧曲。直接 Clip 播放、Stop、通道 Dispose、Sound off 和 Shutdown 同样约束 pending；Overlap 等待者独立。旧会话迟到结果只归还原责任，不创建新 Source/宿主，也不投递新会话的开始/失败通知。

## 租约与缓存

`ResourceAudioClipProvider` 固定借用所属全局 ResourceSystem/ProjectId，不拥有服务停止权，也不另建资产缓存。每次后端成功取得独立 `AssetLease<AudioClip>`，再包装为 `AudioClipLease`；同 System/Project 复用 Provider 引用，会话关闭后旧 Provider 失效，不重新绑定新会话。`ProjectId/key` 对应 AudioClip 主资产的官方地址。

| 持有者 | 何时保活或归还 |
|---|---|
| 直接 Clip 调用方 | 播放、暂停、分类 off 等待重播期间一直保活；Audio 不接管 |
| Audio 缓存中的同 Provider/key | 持有一个真实后端租约，向播放、等待者与显式预加载交付各自的 `AudioClipLease`；idle 期间仍保活 |
| 播放请求与尾轨 | 各自持有播放责任；数据等待、循环/暂停、Music/Voice off、Crossfade 尾轨、未取消 one-shot 均不提前归还 |
| Source 闲置池 | 不持有 Clip；与资产缓存是两套预算 |
| Resource 后端 | 只归还自己持有的官方句柄引用；其他 YL / 外部 Addressables owner 的责任不受 Audio 关闭影响，也不保证立刻卸载原生内容 |

**方法片段** 在应用组合根的主线程 `async Task<AudioHandle>` 方法中传入已启动的 `ResourceSystem resources`，导入 `System.Threading.Tasks` 和页首命名空间。调用方等待返回值，处理加载异常并在退出时停止有效句柄。

```csharp
AudioKit.ClipCacheCapacity = 4;
AudioKit.ClipCacheIdleSeconds = 15;
var music = new AudioClipAddress(resources.GetAudioClipProvider("game-audio"), "music/theme");
AudioHandle handle;
using (var warm = await resources.AcquireAssetAsync<AudioClip>("game-audio/music/theme"))
{
    using (var preload = AudioKit.AcquireClip(music)) // 已热，只增加显式 Audio 保活责任。
    {
        handle = AudioKit.PlayMusicNamed(music); // 播放取得自己的责任，不借用 preload 的生命周期。
    }
}
AudioKit.ClearClipCache(); // 不影响活跃 Music。
return handle;
```

`AcquireClip` 是同步增持显式保活租约，不是内建 Resource 冷加载入口，由调用方 Dispose；没有 `AcquireClipAsync`。无需显式保活时直接用 `PlayMusicAsync` 等异步播放即可。上例 `warm` 归还后，播放或缓存仍以自己的后端租约保活。ClipCacheCapacity 只限**闲置条目数**，ClipCacheIdleSeconds 使用 unscaled 时钟，两项都大于 0 才缓存。缩容、到期和 ClearClipCache 只释放当下闲置，不卸载活跃责任；淘汰释放重入后重新检查是否已被取得。Shutdown 释放 idle。

显式租约可以跨 Audio Shutdown 继续保活，关闭缓存不再收回它作 idle，最终 Dispose 才归还 owner。单个业务 owner 退出只取消自己的请求、Stop 自己的句柄或 Dispose 自己的通道，不随意全局 Shutdown。

应用级关闭先调用 `AudioKit.Shutdown()`，使播放、尾轨、pending 与 idle 缓存收尾，再释放应用仍持有的显式 Clip 租约，最后执行 `await startup.StopAsync()`。关闭 Audio 不会停止 Resource 或清除其他业务的登记，关闭 Resource Scope 也不能代替释放独立租约。

若仍有独立租约，等待停止会抛出 `Kind == ResourceError.Busy` 的 `ResourceException`。由实际持有人归还后用原 `ResourceStartup` [重试停止](../Resource.md#停止与诊断)，不要强制销毁 Clip。Audio Shutdown 后的迟到 Resource 结果只归还原责任，原生工作继续按 Resource 协议排空，不投递到新 Audio 会话。

## 素材库

通过 `Assets/Create/YLFramework/音频/音频库` 创建 `AudioClipLibrary`，点击「添加素材组」，填写区分大小写的组名称，选择抽选方式，再点击「添加条目」。组标题显示名称与条目数。选择 `Resource` 时，先在「Project ID」用下箭头选项目，再点「Key」右侧的圆点选该项目的 AudioClip 地址。也可直接输入两项。多选时只提供手输。其他来源仍使用直接引用或外部 Key。选择加权抽选时可编辑权重。同组可混用直接 Clip 与命名定位。每次提交只抽选一次，并保存定位快照，不在异步完成后重抽。

`AudioClipEntry` 当前字段只有 `source/clip/key/projectId/weight`：

| source | 配置与责任 |
|---|---|
| Clip=0 | 绑定 clip，由外部 owner 保活 |
| ExternalProvider=3 | 填后端完整 key；向 GroupPlayer.SetProvider 或 Library.TrySelect 显式传同一个 Provider |
| Resource=4 | 填 projectId 与项目内 key，投影为官方 `projectId/key` 地址；只借用已显式启动的全局 ResourceSystem，不要求另行挂载项目 Catalog |

编号不连续，不能重新压缩。任何未定义 source（包括 1/2）使整个组拒选，即使该项权重为零、旁边有合法 Clip；不跳过、不随机也不替换当前播放。不存在隐藏 BundleName 字段或根据 Bundle 名猜 ProjectId 的逻辑。

Uniform 在有效条目中均匀选择，忽略存储 weight；Weighted 仅正权重参与，0 排除，任一负数/NaN/Infinity 权重使整组失败。空 Clip、空 key、不能定位的候选不参与；缺组、重名组、空/全坏组或非法 selection 返回 false。播放 Options 非法仍由正式 API 抛错，不由 Library 修复。

**方法片段** 在上例 `MenuAudio` 的新方法 `void PlayAmbience(AudioClipLibrary library, AudioChannel channel)` 中复用 `Observe`。传入含 Clip 或 Resource 条目的素材库和已登记的独占通道。通道所有者退出时调用 `channel.Dispose()`，同时结束循环与待处理请求。

```csharp
if (!library.TrySelect("ambience", out var selected))
{
    Debug.LogWarning("ambience 组没有可用素材");
    return;
}

var options = AudioSoundOptions.MusicDefaults;
if (selected.IsNamed)
{
    StartCoroutine(Observe(channel.PlayAsync(selected.Address, options)));
}
else if (!channel.Play(selected.Clip, options).IsValid)
{
    Debug.LogWarning("环境音播放请求无效");
}
```

### 配置素材组组件

1. 添加 `YLFramework/音频/Group Player`，绑定音频库，填写素材组名称和本所有者唯一且稳定的通道名称，如 `menu/clicks`。组名选素材，通道名控请求，相同登记名冲突拒绝。
2. 点击音选择 Sound + Overlap、Loop=false；独立环境循环可选 Music + Exclusive，并显式 Loop=true。仅切 Music 不会自动改写 Loop，也不占缺省 Music 双声部。
3. 「自动播放」默认为「手动」，可在 UnityEvent 中绑定无参 Play、Stop 或接收字符串的 PlayGroup。「首次启动」仅在第一次 Start 时播放。「每次启用」也会在之后每次重新启用时播放。
4. 「异步加载」默认开启。「借用与持久化」中的「持久化 ID」默认留空。「播放策略」中的「零 timeScale 暂停」默认关闭。路由默认 `Inherit`。Inspector 中的 Sound 请求继承全局去重，因为 Unity 不序列化 Nullable 枚举。
5. 需要保留外部 Source 的空间曲线或滤镜时，在「借用与持久化」填写「借用 AudioSource」，并将通道模式设为「独占」。调用前 Stop 并让渡控制，规则见[受控借源](Advanced.md#受控借源)。

停用取消自己的 pending 并停止通道，销毁撤销登记，不调用全局 StopMusic/StopAllSound。Started UnityEvent 在原句柄归入通道后通知，事件内 Stop、失活、销毁或抛错仍收尾原身份。Channel 只返回已登记身份，读取不创建；LastHandle 为最近开始身份，LastRequest 仅记录最近异步命名提交，可查 Error/EndReason，不是额外请求管理表。登记后的 category/mode/name/persistence 身份固定，运行中改 Inspector 不重登；重新创建 owner 才应用新身份。SetProvider 会先 Stop 本 owner 旧请求，再设置显式 Provider。

## 实现入口

- [`AudioClipAddress.cs`](../../../Runtime/Systems/Audio/AudioClipAddress.cs)：Provider、地址和 ClipLease 合同。
- [`AudioKit.Named.cs`](../../../Runtime/Systems/Audio/AudioKit.Named.cs) / [`AudioPlayRequest.cs`](../../../Runtime/Systems/Audio/AudioPlayRequest.cs)：命名入口、状态和取消。
- [`AudioClipCache.cs`](../../../Runtime/Systems/Audio/Internal/AudioClipCache.cs)：共享取得、等待者、idle 与关闭收尾。
- [`AudioClipLibrary.cs`](../../../Runtime/Systems/Audio/Config/AudioClipLibrary.cs) / [`AudioGroupPlayer.cs`](../../../Runtime/Systems/Audio/Components/AudioGroupPlayer.cs)：素材定义、一次抽选与组件 owner。
- [`Resource/Integration/Audio/`](../../../Runtime/Systems/Resource/Integration/Audio/)：主包内建 Resource/Audio 桥接，不是额外安装包或第二缓存。
