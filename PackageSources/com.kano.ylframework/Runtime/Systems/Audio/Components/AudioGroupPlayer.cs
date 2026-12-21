using System;
using UnityEngine;
using UnityEngine.Events;

namespace YLFramework.Audio
{
    /// <summary>显式的组自动播放时机；不改变已有 Emitter/MusicPlayer 的首次 Start 行为。</summary>
    public enum AudioGroupAutoPlay
    {
        /// <summary>仅由显式 Play 或 PlayGroup 入口触发播放。</summary>
        [InspectorName("手动")]
        Manual,
        /// <summary>只在组件首次 Start 时自动播放一次。</summary>
        [InspectorName("首次启动")]
        FirstStart,
        /// <summary>首次 Start 及之后每次重新启用时自动播放。</summary>
        [InspectorName("每次启用")]
        EveryEnable
    }

    /// <summary>从素材库抽选一次并通过独立的命名通道播放，借用外部音源时保留其空间配置。</summary>
    /// <remarks>组名决定候选素材，通道名决定播放控制范围。未选到素材或加载失败不会提前停止已有播放。
    /// 停用会取消等待并停止自己的播放，销毁时注销通道。自定义音乐通道不占用默认音乐的两个声部。</remarks>
    [AddComponentMenu("YLFramework/音频/Group Player")]
    public sealed class AudioGroupPlayer : MonoBehaviour
    {
        [SerializeField] private AudioClipLibrary library;
        [SerializeField] private string groupName;
        [Tooltip("必须显式配置唯一通道名；不以对象名或实例哈希作为登记/存储身份。")]
        [SerializeField] private string channelName;
        [SerializeField] private AudioCategory category = AudioCategory.Sound;
        [SerializeField] private AudioChannelMode channelMode = AudioChannelMode.Exclusive;
        [Tooltip("可选：明确让渡控制的有效、已停止 Source，仅 Exclusive 支持。空值使用框架音源；不移动或销毁借入对象。")]
        [SerializeField] private AudioSource borrowedSource;
        [Tooltip("空值不持久化；仅显式稳定 ID 才读写独立通道偏好。")]
        [SerializeField] private string persistenceId;
        [SerializeField] private AudioGroupAutoPlay autoPlay = AudioGroupAutoPlay.Manual;
        [SerializeField] private bool loadAsync = true;
        [SerializeField] private AudioSoundOptions options = new AudioSoundOptions();
        [SerializeField] private UnityEvent onStarted = new UnityEvent();
        private AudioChannel _channel;
        private IAudioClipProvider _provider;
        private ulong _version;
        private ulong _submission;
        private bool _hasStarted;
        private bool _isDestroyed;

        /// <summary>本组件登记的播放通道。尚未登记时为 null，使用前可通过 IsValid 检查通道是否仍有效。</summary>
        public AudioChannel Channel => _channel;
        /// <summary>最近提交的异步命名请求，结束后仍可检查错误。</summary>
        /// <remarks>后续直接播放或同步命名播放正常返回时，即使被拒播也会清空此值。未选中条目时保留原值。
        /// 若播放回调再次发起播放，只有最新的提交会更新此属性。</remarks>
        public AudioPlayRequest LastRequest
        {
            get; private set;
        }
        /// <summary>最近一次开始播放时取得的句柄。音源被复用后，该句柄不会控制新的播放。</summary>
        public AudioHandle LastHandle
        {
            get; private set;
        }
        /// <summary>原句柄已归入本通道后触发；允许同步 Stop/失活/销毁。</summary>
        /// <remarks>动态监听者退出时通过 RemoveListener 退订。回调抛错时原播放按启动失败处理。</remarks>
        public UnityEvent Started => onStarted;

        /// <summary>设置 ExternalProvider 条目的显式后端；先停止本所有者的旧请求，不注册全局后端。</summary>
        /// <param name="provider">之后选曲使用的后端；null 表示不提供 ExternalProvider 候选来源。</param>
        public void SetProvider(IAudioClipProvider provider)
        {
            Stop();
            _provider = provider;
        }
        /// <summary>记录首次启动完成，并按自动播放模式决定是否提交首个请求。</summary>
        private void Start()
        {
            _hasStarted = true;
            if (autoPlay != AudioGroupAutoPlay.Manual)
            {
                Play();
            }
        }
        /// <summary>首次 Start 之后，仅 EveryEnable 模式在重启用时自动播放。</summary>
        private void OnEnable()
        {
            if (_hasStarted && autoPlay == AudioGroupAutoPlay.EveryEnable)
            {
                Play();
            }
        }
        /// <summary>按 Inspector 的组名抽选播放；无参入口可绑定 UnityEvent。</summary>
        public void Play() => PlayGroup(groupName);

        /// <summary>按音频组名抽选并播放，传入的名称用于查找音频组。组件未激活时不提交播放请求。</summary>
        /// <param name="name">素材库内区分大小写的组名。</param>
        /// <remarks>未选中有效条目时直接返回。异步加载失败可通过 LastRequest 检查。</remarks>
        /// <exception cref="ArgumentException">通道标识、音源状态或播放配置无效。</exception>
        /// <exception cref="InvalidOperationException">通道登记冲突、借用音源不满足独占要求，或同步取得的资源仍在加载。</exception>
        public void PlayGroup(string name)
        {
            if (_isDestroyed || !isActiveAndEnabled || !library || !library.TrySelect(name, out var selection, _provider))
            {
                return;
            }

            var snapshot = AudioPlaybackOptions.Capture(options);
            if (category != AudioCategory.Sound)
            {
                snapshot.Priority = 0;
                snapshot.PlaySoundMode = null;
            }
            snapshot.Validate(false);
            if (!selection.IsNamed)
            {
                snapshot.ValidateClip(selection.Clip);
            }

            if ((uint)autoPlay > (uint)AudioGroupAutoPlay.EveryEnable)
            {
                throw new ArgumentOutOfRangeException(nameof(autoPlay));
            }

            var borrowed = AudioOutputRoute.HasReference(borrowedSource);
            if (borrowed)
            {
                if (channelMode != AudioChannelMode.Exclusive)
                {
                    throw new InvalidOperationException("Borrowing requires an exclusive channel.");
                }

                if (!borrowedSource || !borrowedSource.isActiveAndEnabled)
                {
                    throw new ArgumentException("Borrowed Source must be live and enabled.", nameof(borrowedSource));
                }
            }
            if (_channel == null || !_channel.IsValid)
            {
                _channel = AudioKit.RegisterChannel(channelName, category, channelMode, string.IsNullOrEmpty(persistenceId) ? null : persistenceId);
            }

            var version = _version;
            var submission = ++_submission;
            Action<AudioClip, AudioHandle> started = (clip, handle) =>
            {
                if (_isDestroyed || version != _version || !isActiveAndEnabled)
                {
                    handle.Stop();
                    return;
                }
                LastHandle = handle;
                try
                {
                    onStarted.Invoke();
                }
                finally
                {
                    if (_isDestroyed || version != _version || !isActiveAndEnabled)
                    {
                        handle.Stop();
                    }
                }
            };
            // 新资源就绪后再由通道替换旧播放。加载回调也可能重入 PlayGroup，只有最新一次提交可以更新 LastRequest。
            if (selection.IsNamed)
            {
                AudioPlayRequest request = null;
                if (loadAsync)
                {
                    request = borrowed
                        ? _channel.PlayBorrowedAsync(borrowedSource, selection.Address, options, started)
                        : _channel.PlayAsync(selection.Address, options, started);
                }

                // 异步入口也可能同步触发回调，保留提交后对当前加载选项的复核。
                if (!loadAsync)
                {
                    var handle = borrowed
                        ? _channel.PlayBorrowedNamed(borrowedSource, selection.Address, options, started)
                        : _channel.PlayNamed(selection.Address, options, started);
                    if (version != _version || _isDestroyed)
                    {
                        handle.Stop();
                    }

                    if (submission == _submission)
                    {
                        LastRequest = null;
                    }
                }
                else
                {
                    if (version != _version || _isDestroyed)
                    {
                        request.Cancel();
                    }

                    if (submission == _submission)
                    {
                        LastRequest = request;
                    }
                }
            }
            else
            {
                var handle = _channel.PlayWithSnapshot(selection.Clip, snapshot, started,
                    source: borrowed ? borrowedSource : null, borrowed: borrowed);
                if (version != _version || _isDestroyed)
                {
                    handle.Stop();
                }

                if (submission == _submission)
                {
                    LastRequest = null;
                }
            }
        }

        /// <summary>停止调用时本通道的播放和等待，不停止清理回调中新建的请求。</summary>
        public void Stop()
        {
            _version++;
            _channel?.Stop();
        }
        /// <summary>停用时结束本组件原播放与等待，但保留通道登记供重新启用。</summary>
        private void OnDisable() => Stop();
        /// <summary>先撤销本组件提交版本，再归还原通道登记，防止迟到回调接管新身份。</summary>
        private void OnDestroy()
        {
            _isDestroyed = true;
            _version++;
            var channel = _channel;
            _channel = null;
            channel?.Dispose();
        }
    }
}
