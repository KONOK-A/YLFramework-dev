using System;
using UnityEngine;

namespace YLFramework.Audio
{
    /// <summary>命名请求阶段；Accepted 不保证启播，Started 表示 Source.Play 已提交而非可听见。</summary>
    public enum AudioPlayState
    {
        /// <summary>等待 Provider 交付资产，播放句柄尚不可用。</summary>
        Loading,
        /// <summary>已取得资产，可能仍在等待音频数据或播放提交。</summary>
        Ready,
        /// <summary>已绑定原 Voice 并交付句柄，但不保证已经调用 Source.Play。</summary>
        Accepted,
        /// <summary>至少提交过一次 Source.Play，不代表当前可听见。</summary>
        Started,
        /// <summary>请求已经终结，后续加载结果不再用于播放。</summary>
        Ended
    }
    /// <summary>命名请求的稳定终态；只有 Completed 表示自然完成。</summary>
    public enum AudioPlayEnd
    {
        /// <summary>尚未确定终态。</summary>
        None,
        /// <summary>音频系统判定本次非循环播放已自然结束。</summary>
        Completed,
        /// <summary>由句柄、通道或分类停止操作结束。</summary>
        Stopped,
        /// <summary>被较新的独占请求、音乐过渡或容量抢占替换。</summary>
        Replaced,
        /// <summary>原宿主、通道、Clip、Source 或跟随目标已不可用。</summary>
        Unavailable,
        /// <summary>加载、数据准备或播放提交失败；可结合 Error 查看捕获的异常。</summary>
        Failed,
        /// <summary>原 Audio 宿主或会话关闭时结束。</summary>
        Shutdown,
        /// <summary>调用 Cancel 或 Dispose 逻辑取消本请求。</summary>
        Canceled,
        /// <summary>未获播放接纳，例如分类关闭、去重或容量规则拒绝。</summary>
        Rejected
    }

    /// <summary>跟踪一次按地址发起的播放请求。加载期间 Handle 无效，取消或释放本请求不会中断其他请求共享的加载。</summary>
    /// <remarks>在 Unity 主线程通过命名异步入口提交和控制。加载和启动通知均可能同步发生。
    /// 自然完成时先记录 Completed，再调用完成回调并释放原资源。回调内原句柄仍可能有效，结束后用 EndReason 判断结果。</remarks>
    public sealed class AudioPlayRequest : IDisposable
    {
        private readonly AudioManager _owner;
        internal readonly AudioCategory Category;
        internal readonly AudioChannel Channel;
        private readonly AudioPlaybackOptions _options;
        private readonly Action<AudioClip, AudioHandle> _started;
        private readonly Action<AudioClip, AudioHandle> _finished;
        private readonly MusicTransition? _transition;
        private readonly bool _waitForData;
        private readonly AudioSource _borrowedSource;
        private readonly bool _isBorrowed;
        private readonly ulong _session;
        private IDisposable _waiting;
        private AudioClipLease _clip;
        private AudioResourceLease _resource;
        private bool _hasRequestedData;
        private bool _isSubmitting;
        /// <summary>完整资源定位。</summary>
        public AudioClipAddress Address
        {
            get;
        }
        /// <summary>当前阶段；终结后不会恢复。</summary>
        public AudioPlayState State { get; private set; } = AudioPlayState.Loading;
        /// <summary>请求是否已经结束。此时共享加载或资源释放仍可能在进行。</summary>
        public bool IsDone => State == AudioPlayState.Ended;
        /// <summary>本次请求的结束原因。请求结束前为 None，结束后不再改变。</summary>
        public AudioPlayEnd EndReason
        {
            get; private set;
        }
        /// <summary>本次请求捕获的首个错误，未捕获错误时为 null。请用 EndReason 区分取消、拒播等结束原因。</summary>
        public Exception Error
        {
            get; private set;
        }
        /// <summary>资产加载进度，成功取得时为 1。解码及播放进度不包含在内，提前结束时可能小于 1。</summary>
        public float Progress
        {
            get; private set;
        }
        /// <summary>资产曾由后端取得。</summary>
        public bool IsAssetReady
        {
            get; private set;
        }
        /// <summary>提交播放前是否观察到音频数据为 Loaded，不保证流式素材全程驻留内存。</summary>
        public bool IsDataReady
        {
            get; private set;
        }
        /// <summary>是否曾提交 Source.Play。</summary>
        public bool HasStarted
        {
            get; private set;
        }
        /// <summary>本次播放的控制句柄。加载时无效，结束后保留原句柄，但不能用它控制后续复用该音源的播放。</summary>
        public AudioHandle Handle
        {
            get; private set;
        }
        internal bool IsPending => State == AudioPlayState.Loading || State == AudioPlayState.Ready;

        /// <summary>记录本次命名播放的配置快照、原会话及可选借源，不在构造时加载或播放。</summary>
        internal AudioPlayRequest(AudioManager owner, AudioClipAddress address, AudioCategory category, AudioChannel channel,
            AudioPlaybackOptions options, Action<AudioClip, AudioHandle> started, Action<AudioClip, AudioHandle> finished,
            bool waitForData, MusicTransition? transition, AudioSource source = null, bool borrowed = false)
        {
            _owner = owner;
            Address = address;
            Category = category;
            Channel = channel;
            _options = options;
            _started = started;
            _finished = finished;
            _waitForData = waitForData;
            _transition = transition;
            _borrowedSource = source;
            _isBorrowed = borrowed;
            _session = AudioKit.SoundSession;
        }
        /// <summary>取得缓存租约；异步完成允许同步重入，只有仍在等待时才保留等待者责任。</summary>
        internal void Load(bool asynchronous)
        {
            if (IsDone)
            {
                return;
            }

            if (!asynchronous)
            {
                try
                {
                    Receive(_owner.ClipCache.Load(Address), null);
                }
                catch (Exception exception)
                {
                    Fail(exception);
                    throw;
                }
                return;
            }
            var waiting = _owner.ClipCache.LoadAsync(Address, Receive, value =>
            {
                if (!IsDone)
                {
                    Progress = value;
                }
            });
            if (IsPending && !IsAssetReady)
            {
                _waiting = waiting;
            }
            else
            {
                waiting.Dispose();
            }
        }
        private bool Available => _owner && _owner.IsAvailable && _session == AudioKit.SoundSession && (Channel == null || Channel.IsValid);
        /// <summary>接收后端交付并尝试推进请求；已结束或失去原会话时只归还迟到租约。</summary>
        private void Receive(AudioClipLease lease, Exception error)
        {
            if (IsDone || !Available)
            {
                lease?.ReleaseSafely();
                return;
            }
            _waiting = null;
            if (error != null)
            {
                lease?.ReleaseSafely();
                Fail(error);
                return;
            }
            _clip = lease;
            IsAssetReady = true;
            Progress = 1;
            State = AudioPlayState.Ready;
            try
            {
                Tick();
            }
            catch (Exception exception)
            {
                Fail(exception);
                if (!_waitForData)
                {
                    throw;
                }
            }
        }
        /// <summary>检查宿主与数据就绪条件，将 Clip 责任移交给原播放内核后撤销等待登记。</summary>
        internal void Tick()
        {
            if (IsDone || !IsPending || _isSubmitting)
            {
                return;
            }

            if (!Available)
            {
                End(AudioPlayEnd.Unavailable);
                return;
            }
            // 等待期间仅观察存活，不占用 Source；真正借用仍由提交时的原 Voice 完成。
            if (_isBorrowed && (!_borrowedSource || !_borrowedSource.isActiveAndEnabled))
            {
                End(AudioPlayEnd.Unavailable);
                return;
            }
            if (!IsAssetReady)
            {
                return;
            }

            var clip = _clip.Clip;
            if (!clip)
            {
                End(AudioPlayEnd.Unavailable);
                return;
            }
            if (clip.loadState == AudioDataLoadState.Failed)
            {
                Fail(new InvalidOperationException("Audio data failed to load: " + Address.Key));
                return;
            }
            if (_waitForData && clip.loadState != AudioDataLoadState.Loaded)
            {
                if (!_hasRequestedData && clip.loadState == AudioDataLoadState.Unloaded)
                {
                    _hasRequestedData = true;
                    if (!clip.LoadAudioData())
                    {
                        Fail(new InvalidOperationException("Audio data load was rejected: " + Address.Key));
                        return;
                    }
                }
                if (clip.loadState != AudioDataLoadState.Loaded)
                {
                    return;
                }
            }
            IsDataReady = clip.loadState == AudioDataLoadState.Loaded;
            _options.ValidateClip(clip);
            var acquired = _clip;
            _clip = null;
            _resource = new AudioResourceLease(acquired, reason => End((AudioPlayEnd)reason, stopPlayback: false), handle =>
            {
                Handle = handle;
                State = AudioPlayState.Accepted;
                _owner.RemovePending(this);
            });
            // 替换旧轨/抢占释放仍可重入取消；直到原 Voice 已绑定并交付句柄才撤销 pending。
            _isSubmitting = true;
            Action<AudioClip, AudioHandle> started = (actual, handle) =>
            {
                Handle = handle;
                HasStarted = true;
                if (!IsDone)
                {
                    State = AudioPlayState.Started;
                }

                try
                {
                    _started?.Invoke(actual, handle);
                }
                catch (Exception error)
                {
                    // 通道恢复或分类重开时不再经过加载栈，先记录首错，再让原 Voice 处理代次与归还。
                    Error ??= error;
                    throw;
                }
            };
            AudioHandle result;
            if (Channel != null)
            {
                result = Channel.PlayWithSnapshot(clip, _options, started, _finished, _resource,
                    source: _borrowedSource, borrowed: _isBorrowed, namedCommit: true);
            }
            else if (Category == AudioCategory.Sound)
            {
                result = AudioKit.PlaySoundWithSnapshot(clip, _options, onStarted: started, onFinished: _finished, resource: _resource);
            }
            else if (_transition.HasValue)
            {
                result = AudioKit.CrossFadeMusicWithSnapshot(clip, _transition.Value, _options,
                    onStarted: started, onFinished: _finished, resource: _resource, namedCommit: true);
            }
            else
            {
                result = AudioKit.PlaySlotWithSnapshot(clip, Category == AudioCategory.Music, _options, started, _finished, _resource, namedCommit: true);
            }

            if (!HasStarted)
            {
                Handle = result;
            }

            if (!_resource.IsBound && !IsDone)
            {
                End(AudioPlayEnd.Rejected);
            }
        }
        /// <summary>保留捕获的错误并尝试以失败原因终结本请求。</summary>
        internal void Fail(Exception exception)
        {
            Error ??= exception;
            End(AudioPlayEnd.Failed);
        }
        /// <summary>先确定一次性终态，再撤销等待、归还未绑定资源并按需停止原播放。</summary>
        internal void End(AudioPlayEnd reason, bool stopPlayback = true)
        {
            if (IsDone)
            {
                return;
            }

            State = AudioPlayState.Ended;
            EndReason = reason;
            _owner.RemovePending(this);
            var waiting = _waiting;
            _waiting = null;
            var clip = _clip;
            _clip = null;
            try
            {
                waiting?.Dispose();
            }
            finally
            {
                clip?.ReleaseSafely();
                if (_resource != null && !_resource.IsBound)
                {
                    _resource.Dispose();
                }

                if (stopPlayback)
                {
                    Handle.Stop();
                }
            }
        }
        /// <summary>取消本次等待或停止自己的播放。已结束时无操作，共享加载仍可继续，迟到结果由原缓存处理。</summary>
        public void Cancel()
        {
            if (IsDone)
            {
                return;
            }

            End(AudioPlayEnd.Canceled);
        }
        /// <summary>等价于 Cancel，不影响其他等待者。</summary>
        public void Dispose() => Cancel();
    }
}
