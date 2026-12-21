using System;
using UnityEngine;

namespace YLFramework.Audio
{
    public static partial class AudioKit
    {
        private static int _clipCacheCapacity;
        private static double _clipCacheIdleSeconds;
        /// <summary>最大闲置 Clip 条目数，默认 0 禁缓存；不包含等待者、播放或 Source 池。</summary>
        /// <remarks>仅在容量和闲置时长均为正，且后端允许缓存时保留闲置租约。降低容量会立即检查淘汰。</remarks>
        /// <exception cref="ArgumentOutOfRangeException">容量为负数。</exception>
        /// <exception cref="InvalidOperationException">在会话关闭时写入。</exception>
        public static int ClipCacheCapacity
        {
            get => _clipCacheCapacity;
            set
            {
                if (value < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }

                if (IsClosing)
                {
                    throw new InvalidOperationException("AudioKit is shutting down.");
                }

                _clipCacheCapacity = value;
                if (AudioManager.TryGetInstance(out var host))
                {
                    host.ClipCache.Tick(Time.realtimeSinceStartupAsDouble);
                }
            }
        }
        /// <summary>资源闲置后按实际时间保留的秒数。默认 0 禁用闲置缓存，重新取得时不再计为闲置。</summary>
        /// <exception cref="ArgumentOutOfRangeException">时长为负数或非有限值。</exception>
        /// <exception cref="InvalidOperationException">在会话关闭时写入。</exception>
        public static double ClipCacheIdleSeconds
        {
            get => _clipCacheIdleSeconds;
            set
            {
                if (double.IsNaN(value) || double.IsInfinity(value) || value < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }

                if (IsClosing)
                {
                    throw new InvalidOperationException("AudioKit is shutting down.");
                }

                _clipCacheIdleSeconds = value;
                if (AudioManager.TryGetInstance(out var host))
                {
                    host.ClipCache.Tick(Time.realtimeSinceStartupAsDouble);
                }
            }
        }
        /// <summary>只释放本 Audio 会话的闲置 Clip 缓存，不释放仍有等待者/播放/显式租约的资源。</summary>
        public static void ClearClipCache()
        {
            if (AudioManager.TryGetInstance(out var host))
            {
                host.ClipCache.ClearIdle();
            }
        }
        /// <summary>显式同步预加载/保活；调用方必须 Dispose 返回租约。不同后端不合并所有权。</summary>
        /// <param name="address">Provider 实例与该实例内的完整资源键。</param>
        /// <returns>调用方独立持有的 Clip 租约；归还不保证底层资源立即卸载。</returns>
        /// <remarks>未命中缓存时直接调用同步加载，后端错误向外传播。播放同一地址仍会取得独立租约。</remarks>
        /// <exception cref="ArgumentException">地址未指定后端或完整键。</exception>
        /// <exception cref="InvalidOperationException">同一资源仍在加载、已有租约失效或音频会话不可用。</exception>
        public static AudioClipLease AcquireClip(AudioClipAddress address)
        {
            address.Validate();
            return AudioManager.Instance.ClipCache.Load(address);
        }
        /// <summary>直接播放接管缺省分类前终结旧命名等待者，并确认释放重入未改变提交版本。</summary>
        internal static bool InvalidateNamed(AudioCategory category, AudioPlayEnd reason = AudioPlayEnd.Replaced)
        {
            if (!AudioManager.TryGetInstance(out var host))
            {
                return true;
            }

            var version = host.PendingVersion(category, null);
            host.CancelPending(category, null, reason);
            return host && host.IsAvailable && host.PendingVersion(category, null) == version + 1;
        }
        /// <summary>校验命名地址和请求快照，登记独立等待身份后按同步或异步路径取得资源。</summary>
        private static AudioPlayRequest PlayNamed(AudioClipAddress address, AudioCategory category, AudioChannel channel,
            AudioSoundOptions options, Action<AudioClip, AudioHandle> started, Action<AudioClip, AudioHandle> finished,
            bool asynchronous, MusicTransition? transition = null, AudioSource source = null, bool borrowed = false)
        {
            address.Validate();
            channel?.RequireValid();
            var snapshot = AudioPlaybackOptions.Capture(options,
                music: channel == null && category == AudioCategory.Music);
            if (category != AudioCategory.Sound)
            {
                snapshot.Priority = 0;
                snapshot.PlaySoundMode = null;
            }
            snapshot.Validate(spatial: false);
            var host = channel?.Owner ?? AudioManager.Instance;
            if (borrowed)
            {
                if (channel == null || channel.Mode != AudioChannelMode.Exclusive)
                {
                    throw new InvalidOperationException("Borrowing requires an exclusive channel.");
                }

                host.ValidateBorrowedSource(source);
            }
            var request = new AudioPlayRequest(host, address, category, channel, snapshot, started, finished,
                waitForData: asynchronous, transition, source, borrowed);
            host.AddPending(request);
            request.Load(asynchronous);
            return request;
        }
        /// <summary>同步取得指定地址的音乐并交给默认音乐通道播放。默认循环，不等待后台解码完成。</summary>
        /// <param name="address">显式 Provider 与完整资源键。</param>
        /// <param name="options">捕获的 2D 配置，null 使用 MusicDefaults。</param>
        /// <param name="onStarted">首次提交 Play 后的实际 Clip 和原句柄，可在入口返回前同步通知。</param>
        /// <param name="onFinished">自然完成且原资源责任归还前的实际 Clip 和原句柄。</param>
        /// <returns>本次默认音乐的句柄。分类关闭时可处于等待状态，未接纳或返回前已结束时无效。</returns>
        /// <exception cref="ArgumentException">地址或播放配置无效。</exception>
        /// <exception cref="InvalidOperationException">会话不可用或同一资源尚在加载，无法同步取得。</exception>
        public static AudioHandle PlayMusicNamed(AudioClipAddress address, AudioSoundOptions options = null,
            Action<AudioClip, AudioHandle> onStarted = null, Action<AudioClip, AudioHandle> onFinished = null) =>
            PlayNamed(address, AudioCategory.Music, null, options, onStarted, onFinished, asynchronous: false).Handle;
        /// <summary>异步等待音乐数据就绪再替换原曲。新请求取代旧等待，加载失败不会提前停止原曲。</summary>
        /// <param name="address">显式 Provider 与完整资源键。</param>
        /// <param name="options">入口捕获的 2D 配置，null 使用 MusicDefaults。</param>
        /// <param name="onStarted">首次提交 Play 后的实际 Clip 和原句柄，Provider 可同步完成并触发通知。</param>
        /// <param name="onFinished">自然完成且原资源责任归还前的实际 Clip 和原句柄。</param>
        /// <returns>可独立取消的音乐请求，加载时句柄无效。仅在新曲可以提交时替换原曲，加载失败可检查 Error。</returns>
        /// <exception cref="ArgumentException">地址或播放配置无效，在创建等待请求前抛出。</exception>
        /// <exception cref="InvalidOperationException">当前音频会话不可用。</exception>
        public static AudioPlayRequest PlayMusicAsync(AudioClipAddress address, AudioSoundOptions options = null,
            Action<AudioClip, AudioHandle> onStarted = null, Action<AudioClip, AudioHandle> onFinished = null) =>
            PlayNamed(address, AudioCategory.Music, null, options, onStarted, onFinished, asynchronous: true);
        /// <summary>同步取得默认语音，省略播放选项时不循环。请求结束时归还资源，包括停止和替换。</summary>
        /// <param name="address">显式 Provider 与完整资源键。</param>
        /// <param name="options">捕获的 2D 配置，null 使用 Defaults。</param>
        /// <param name="onStarted">首次提交 Play 后的实际 Clip 和原句柄，可在入口返回前同步通知。</param>
        /// <param name="onFinished">自然完成且原资源责任归还前的实际 Clip 和原句柄。</param>
        /// <returns>本次默认语音句柄。分类关闭时保留请求，未接纳或已结束时句柄无效。</returns>
        /// <exception cref="ArgumentException">地址或播放配置无效。</exception>
        /// <exception cref="InvalidOperationException">会话不可用或同一资源尚在加载，无法同步取得。</exception>
        public static AudioHandle PlayVoiceNamed(AudioClipAddress address, AudioSoundOptions options = null,
            Action<AudioClip, AudioHandle> onStarted = null, Action<AudioClip, AudioHandle> onFinished = null) =>
            PlayNamed(address, AudioCategory.Voice, null, options, onStarted, onFinished, asynchronous: false).Handle;
        /// <summary>等命名语音的数据就绪后替换默认语音，取消等待不会停止共享加载。</summary>
        /// <param name="address">显式 Provider 与完整资源键。</param>
        /// <param name="options">入口捕获的 2D 配置，null 使用 Defaults。</param>
        /// <param name="onStarted">首次提交 Play 后的实际 Clip 和原句柄，Provider 可同步完成并触发通知。</param>
        /// <param name="onFinished">自然完成且原资源责任归还前的实际 Clip 和原句柄。</param>
        /// <returns>独立语音请求。等待期间句柄无效，可用 Cancel 取消。加载失败通过 EndReason 和 Error 报告。</returns>
        /// <exception cref="ArgumentException">地址或播放配置无效，在创建等待请求前抛出。</exception>
        /// <exception cref="InvalidOperationException">当前音频会话不可用。</exception>
        public static AudioPlayRequest PlayVoiceAsync(AudioClipAddress address, AudioSoundOptions options = null,
            Action<AudioClip, AudioHandle> onStarted = null, Action<AudioClip, AudioHandle> onFinished = null) =>
            PlayNamed(address, AudioCategory.Voice, null, options, onStarted, onFinished, asynchronous: true);
        /// <summary>同步取得 Sound，沿用 Sound 去重/容量/优先级接纳，不将 Clip 缓存混作 Source 预算。</summary>
        /// <param name="address">显式 Provider 与完整资源键。</param>
        /// <param name="options">捕获的 2D Sound 配置，null 使用 Defaults。</param>
        /// <param name="onStarted">接纳并启动后的实际 Clip 和原句柄，可在入口返回前同步通知。</param>
        /// <param name="onFinished">仅自然完成时通知实际 Clip 和原句柄，随后归还原资源责任。</param>
        /// <returns>本次音效句柄。分类关闭、去重、并发限制等拒播或提前结束时无效。</returns>
        /// <exception cref="ArgumentException">地址或播放配置无效。</exception>
        /// <exception cref="InvalidOperationException">会话不可用或同一资源尚在加载，无法同步取得。</exception>
        public static AudioHandle PlaySoundNamed(AudioClipAddress address, AudioSoundOptions options = null,
            Action<AudioClip, AudioHandle> onStarted = null, Action<AudioClip, AudioHandle> onFinished = null) =>
            PlayNamed(address, AudioCategory.Sound, null, options, onStarted, onFinished, asynchronous: false).Handle;
        /// <summary>异步加载同一后端同一键的音效时共享在途加载。各请求独立播放和取消。</summary>
        /// <param name="address">显式 Provider 与完整资源键。</param>
        /// <param name="options">入口捕获的 2D Sound 配置，null 使用 Defaults。</param>
        /// <param name="onStarted">接纳并启动后的实际 Clip 和原句柄，Provider 可同步完成并触发通知。</param>
        /// <param name="onFinished">仅自然完成时通知实际 Clip 和原句柄，随后归还原资源责任。</param>
        /// <returns>只控制本次等待和播放的请求。通过 EndReason 区分加载失败、拒播和自然完成。</returns>
        /// <exception cref="ArgumentException">地址或播放配置无效，在创建等待请求前抛出。</exception>
        /// <exception cref="InvalidOperationException">当前音频会话不可用。</exception>
        public static AudioPlayRequest PlaySoundAsync(AudioClipAddress address, AudioSoundOptions options = null,
            Action<AudioClip, AudioHandle> onStarted = null, Action<AudioClip, AudioHandle> onFinished = null) =>
            PlayNamed(address, AudioCategory.Sound, null, options, onStarted, onFinished, asynchronous: true);
        /// <summary>同步取得目标音乐并开始交叉淡变。尾轨保留自己的租约直到退出。</summary>
        /// <param name="address">目标曲目的显式 Provider 与完整资源键。</param>
        /// <param name="transition">随本次请求保存的时长、时钟和增益曲线。</param>
        /// <param name="options">目标 2D 配置，null 使用 MusicDefaults。</param>
        /// <param name="onStarted">目标首次提交 Play 后的实际 Clip 和原句柄，通知前已设置过渡增益。</param>
        /// <param name="onFinished">仅目标自然完成时通知，不把尾轨替换视为自然完成。</param>
        /// <returns>新曲的句柄，不控制原尾轨。未接纳或返回前已结束时无效。</returns>
        /// <exception cref="ArgumentException">地址或播放配置无效。</exception>
        /// <exception cref="InvalidOperationException">会话不可用或同一资源尚在加载，无法同步取得。</exception>
        public static AudioHandle CrossFadeMusicNamed(AudioClipAddress address, MusicTransition transition, AudioSoundOptions options = null,
            Action<AudioClip, AudioHandle> onStarted = null, Action<AudioClip, AudioHandle> onFinished = null)
        {
            return PlayNamed(address, AudioCategory.Music, null, options, onStarted, onFinished,
                asynchronous: false, transition).Handle;
        }
        /// <summary>目标曲目就绪后才开始交叉淡变，加载期间保留原曲和尾轨。</summary>
        /// <param name="address">目标曲目的显式 Provider 与完整资源键。</param>
        /// <param name="transition">随本次请求保存的时长、时钟和增益曲线。</param>
        /// <param name="options">入口捕获的目标 2D 配置，null 使用 MusicDefaults。</param>
        /// <param name="onStarted">目标首次提交 Play 后的实际 Clip 和原句柄，可在异步入口返回前同步通知。</param>
        /// <param name="onFinished">仅目标自然完成时通知，不把尾轨替换视为自然完成。</param>
        /// <returns>目标曲目的独立请求。取消只结束这次等待或播放，不会恢复已被替换的曲目。</returns>
        /// <exception cref="ArgumentException">地址或播放配置无效，在创建等待请求前抛出。</exception>
        /// <exception cref="InvalidOperationException">当前音频会话不可用。</exception>
        public static AudioPlayRequest CrossFadeMusicAsync(AudioClipAddress address, MusicTransition transition, AudioSoundOptions options = null,
            Action<AudioClip, AudioHandle> onStarted = null, Action<AudioClip, AudioHandle> onFinished = null)
        {
            return PlayNamed(address, AudioCategory.Music, null, options, onStarted, onFinished,
                asynchronous: true, transition);
        }
        /// <summary>将通道分类、借源选项和回调汇入统一命名加载路径。</summary>
        internal static AudioPlayRequest PlayChannelNamed(AudioChannel channel, AudioClipAddress address, AudioSoundOptions options,
            Action<AudioClip, AudioHandle> started, Action<AudioClip, AudioHandle> finished, bool asynchronous,
            AudioSource source = null, bool borrowed = false) =>
            PlayNamed(address, channel.Category, channel, options, started, finished, asynchronous,
                source: source, borrowed: borrowed);
    }

    public sealed partial class AudioChannel
    {
        /// <summary>同步取得指定地址的音频并在本通道播放。默认不循环，播放结束时由通道释放取得的租约。</summary>
        /// <param name="address">显式 Provider 与完整资源键。</param>
        /// <param name="options">本次捕获的配置，null 使用非循环 Defaults。</param>
        /// <param name="onStarted">首次提交 Play 后的实际 Clip 和原句柄，可在入口返回前同步通知。</param>
        /// <param name="onFinished">自然结束且清理前的实际 Clip 和原句柄。</param>
        /// <returns>已接纳的通道播放句柄。拒播或回调中已停止时无效。</returns>
        /// <exception cref="ArgumentException">地址或播放配置无效。</exception>
        /// <exception cref="InvalidOperationException">会话不可用或同一资源尚在加载，无法同步取得。</exception>
        public AudioHandle PlayNamed(AudioClipAddress address, AudioSoundOptions options = null,
            Action<AudioClip, AudioHandle> onStarted = null, Action<AudioClip, AudioHandle> onFinished = null) =>
            AudioKit.PlayChannelNamed(this, address, options, onStarted, onFinished, asynchronous: false).Handle;
        /// <summary>异步命名播放；Exclusive 以最新有效请求提交，Overlap 保留各自等待者。</summary>
        /// <param name="address">显式 Provider 与完整资源键。</param>
        /// <param name="options">入口捕获的配置，null 使用非循环 Defaults。</param>
        /// <param name="onStarted">首次提交 Play 后的实际 Clip 和原句柄，Provider 可同步完成并触发通知。</param>
        /// <param name="onFinished">自然结束且清理前的实际 Clip 和原句柄。</param>
        /// <returns>仅控制此次等待和播放的请求。通过 EndReason 检查是否被替换或拒播。</returns>
        /// <exception cref="ArgumentException">地址或播放配置无效，在创建等待请求前抛出。</exception>
        /// <exception cref="InvalidOperationException">当前音频会话不可用。</exception>
        public AudioPlayRequest PlayAsync(AudioClipAddress address, AudioSoundOptions options = null,
            Action<AudioClip, AudioHandle> onStarted = null, Action<AudioClip, AudioHandle> onFinished = null) =>
            AudioKit.PlayChannelNamed(this, address, options, onStarted, onFinished, asynchronous: true);
        /// <summary>同步取得命名 Clip 后借用 Source；仅 Exclusive，省略 options 为非循环 Defaults。加载或替换前校验失败不停止旧请求。</summary>
        /// <remarks>主线程调用。入口要求 Source 有效、启用、已停止且未被借用；提交前再次校验，不抢占旧播放。
        /// 原请求结束时归还资源。字段恢复和控制限制与 PlayBorrowed 相同，不恢复先前播放历史。
        /// 释放旧资源的回调若借走了音源，将拒绝本次提交，不抢回音源或恢复已结束的请求。</remarks>
        /// <param name="source">调用方显式让渡控制的有效、启用且已停止音源。</param>
        /// <param name="address">要取得的 Clip 的显式 Provider 与完整资源键。</param>
        /// <param name="options">本次捕获的配置，null 使用非循环 Defaults。</param>
        /// <param name="onStarted">首次提交 Play 后的实际 Clip 和原句柄，可在入口返回前同步通知。</param>
        /// <param name="onFinished">自然结束且资源归还、借源恢复前的实际 Clip 和原句柄。</param>
        /// <returns>本次借源播放的句柄。未接纳或返回前已结束时无效。</returns>
        /// <exception cref="ArgumentNullException">音源为空或已销毁。</exception>
        /// <exception cref="ArgumentException">地址、配置无效或音源未启用。</exception>
        /// <exception cref="InvalidOperationException">通道过期或非独占、音源已被占用或同一资源仍在加载。</exception>
        public AudioHandle PlayBorrowedNamed(AudioSource source, AudioClipAddress address, AudioSoundOptions options = null,
            Action<AudioClip, AudioHandle> onStarted = null, Action<AudioClip, AudioHandle> onFinished = null) =>
            AudioKit.PlayChannelNamed(this, address, options, onStarted, onFinished,
                asynchronous: false, source: source, borrowed: true).Handle;
        /// <summary>异步取得命名 Clip 后借用 Source；仅 Exclusive。加载期间不占用、停止或修改 Source。</summary>
        /// <remarks>入口须满足 PlayBorrowed 的源校验；加载就绪时再次校验，占用冲突以 Failed/Error 结束而不抢占。
        /// 等待中的源失活或销毁由原请求 Tick 结束为 Unavailable；取消只撤销自身等待者/播放，迟到结果成对归还。</remarks>
        /// <param name="source">调用方显式让渡控制的音源，入口及实际提交时均须满足借用条件。</param>
        /// <param name="address">要取得的 Clip 的显式 Provider 与完整资源键。</param>
        /// <param name="options">入口捕获的配置，null 使用非循环 Defaults。</param>
        /// <param name="onStarted">首次提交 Play 后的实际 Clip 和原句柄，Provider 可同步完成并触发通知。</param>
        /// <param name="onFinished">自然结束且资源归还、借源恢复前的实际 Clip 和原句柄。</param>
        /// <returns>可取消本次等待或播放的请求。交付前音源失效会结束请求，提交冲突可通过 Error 查询。</returns>
        /// <exception cref="ArgumentNullException">音源为空或已销毁。</exception>
        /// <exception cref="ArgumentException">地址、配置无效或音源未启用。</exception>
        /// <exception cref="InvalidOperationException">通道过期或非独占，或入口检查时音源已被占用。</exception>
        public AudioPlayRequest PlayBorrowedAsync(AudioSource source, AudioClipAddress address, AudioSoundOptions options = null,
            Action<AudioClip, AudioHandle> onStarted = null, Action<AudioClip, AudioHandle> onFinished = null) =>
            AudioKit.PlayChannelNamed(this, address, options, onStarted, onFinished,
                asynchronous: true, source: source, borrowed: true);
    }
}
