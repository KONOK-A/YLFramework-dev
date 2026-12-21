using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Audio
{
    /// <summary>选择分类开关和音量，决定是否计入 Sound 并发上限。独占或重叠播放由通道模式决定。</summary>
    public enum AudioCategory
    {
        /// <summary>沿用 Music 分类设置，自定义通道不占默认音乐的两个过渡声部。</summary>
        [InspectorName("音乐")]
        Music,
        /// <summary>沿用 Voice 分类设置，自定义通道不占默认语音的独占槽。</summary>
        [InspectorName("语音")]
        Voice,
        /// <summary>Sound 分类设置、帧去重及全局/Clip 并发预算。</summary>
        [InspectorName("音效")]
        Sound
    }
    /// <summary>Exclusive 替换本通道请求；Overlap 为每次播放分配独立 Source。</summary>
    public enum AudioChannelMode
    {
        /// <summary>新请求替换本通道原请求，支持受控 Source 借用。</summary>
        [InspectorName("独占")]
        Exclusive,
        /// <summary>每次播放使用独立的框架音源，不支持借用外部音源。</summary>
        [InspectorName("重叠")]
        Overlap
    }

    /// <summary>在当前音频会话内独立控制一组播放请求。释放通道会结束本组请求，旧引用无法控制后来注册的同名通道。</summary>
    /// <remarks>在 Unity 主线程通过 AudioKit.RegisterChannel 取得，由登记者释放。分类音量与通道音量相乘，任一静音即静音。
    /// 局部设置变化后按订阅顺序同步通知，不回放初始值。重入改变同一设置或释放通道后停止旧通知。
    /// 监听异常会汇总抛出。可用 -= 提前退订，Dispose 清空订阅。</remarks>
    public sealed partial class AudioChannel : IDisposable
    {
        internal readonly AudioManager Owner;
        private readonly HashSet<AudioVoice> _requests = new HashSet<AudioVoice>();
        private bool _isDisposed;
        private bool _isPaused;
        private bool _isMuted;
        private float _volume = 1f;
        private ulong _pauseVersion;
        private ulong _volumeVersion;
        private ulong _muteVersion;
        internal ulong Epoch
        {
            get; private set;
        }
        internal ulong PendingVersion;
        /// <summary>区分大小写的通道名。仅指定名称不会持久化通道设置。</summary>
        public string Name
        {
            get;
        }
        /// <summary>保存音量与静音偏好时使用的稳定标识。为 null 时不读写这些偏好。</summary>
        public string PersistenceId
        {
            get;
        }
        /// <summary>通道使用的既有分类设置。</summary>
        public AudioCategory Category
        {
            get;
        }
        /// <summary>登记时确定的播放模式，决定新请求是否替换通道内的旧请求。</summary>
        public AudioChannelMode Mode
        {
            get;
        }
        /// <summary>登记是否仍属于可用的原 Audio 会话。</summary>
        public bool IsValid => !_isDisposed && Owner && Owner.IsAvailable;
        /// <summary>本通道是否显式暂停，不代表每个请求的其他暂停原因。</summary>
        public bool IsPaused => IsValid && _isPaused;
        /// <summary>当前通道已接纳的请求数，含暂停和等待分类启用的播放。未接纳的加载不计入，通道失效后为零。</summary>
        public int RequestCount => IsValid ? _requests.Count : 0;
        /// <summary>已更新现有请求后通知新的局部音量倍率。同值赋值不通知。</summary>
        public event Action<float> VolumeChanged;
        /// <summary>已更新现有请求后通知新的局部静音状态。分类静音变化不触发。</summary>
        public event Action<bool> MutedChanged;
        /// <summary>局部 [0,1] 音量，不回写缺省分类设置。</summary>
        /// <exception cref="ArgumentOutOfRangeException">新值非有限或超出 0 到 1。</exception>
        /// <exception cref="InvalidOperationException">向过期通道写入。</exception>
        /// <exception cref="AggregateException">音量已更新，但监听者抛出异常。</exception>
        public float Volume
        {
            get => _volume;
            set
            {
                RequireValid();
                if (!AudioSoundOptions.IsFinite(value) || value < 0f || value > 1f)
                {
                    throw new ArgumentOutOfRangeException(nameof(value));
                }

                if (PersistenceId != null)
                {
                    PlayerPrefs.SetFloat(StorageKey("Volume"), value);
                }

                if (_volume == value)
                {
                    return;
                }

                _volume = value;
                var version = ++_volumeVersion;
                foreach (var request in _requests)
                {
                    request.SetVolume(Owner.GetSharedVolume(request));
                }

                if (VolumeChanged != null)
                {
                    Notify(VolumeChanged, value, () => IsValid && _volumeVersion == version);
                }
            }
        }
        /// <summary>局部静音，不停止、重播或暂停请求；仅显式 PersistenceId 才持久化。</summary>
        /// <exception cref="InvalidOperationException">向过期通道写入。</exception>
        /// <exception cref="AggregateException">静音状态已更新，但监听者抛出异常。</exception>
        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                RequireValid();
                if (PersistenceId != null)
                {
                    PlayerPrefs.SetInt(StorageKey("Mute"), value ? 1 : 0);
                }

                if (_isMuted == value)
                {
                    return;
                }

                _isMuted = value;
                var version = ++_muteVersion;
                foreach (var request in _requests)
                {
                    request.SetMute(Owner.GetMuted(request));
                }

                if (MutedChanged != null)
                {
                    Notify(MutedChanged, value, () => IsValid && _muteVersion == version);
                }
            }
        }
        /// <summary>绑定原宿主与固定拓扑，仅有显式持久化身份时读取独立音量和静音偏好。</summary>
        internal AudioChannel(AudioManager owner, string name, AudioCategory category, AudioChannelMode mode, string persistenceId)
        {
            Owner = owner;
            Name = name;
            Category = category;
            Mode = mode;
            PersistenceId = persistenceId;
            if (persistenceId == null)
            {
                return;
            }

            var volume = PlayerPrefs.GetFloat(StorageKey("Volume"), 1f);
            _volume = AudioSoundOptions.IsFinite(volume) && volume >= 0f && volume <= 1f ? volume : 1f;
            _isMuted = PlayerPrefs.GetInt(StorageKey("Mute"), 0) != 0;
        }
        /// <summary>以显式持久化身份生成设置键，不将通道显示名隐式用于存储。</summary>
        private string StorageKey(string setting) => "YLFramework.Audio.Channel:" + PersistenceId + ":" + setting;
        /// <summary>逐个通知并汇总订阅者异常；重入改变身份或版本后停止投递旧通知。</summary>
        private static void Notify<T>(Action<T> listeners, T value, Func<bool> current)
        {
            if (listeners == null)
            {
                return;
            }

            List<Exception> failures = null;
            foreach (Action<T> listener in listeners.GetInvocationList())
            {
                if (!current())
                {
                    break;
                }

                try
                {
                    listener(value);
                }
                catch (Exception exception)
                {
                    (failures ?? (failures = new List<Exception>())).Add(exception);
                }
            }
            if (failures != null)
            {
                throw new AggregateException("Audio channel setting notification failed.", failures);
            }
        }
        /// <summary>要求登记仍属于原可用宿主，过期身份明确拒绝提交和设置写入。</summary>
        internal void RequireValid()
        {
            if (!IsValid)
            {
                throw new InvalidOperationException("Audio channel has expired.");
            }
        }
        /// <summary>校验登记或持久化身份为无首尾空白的稳定 ASCII 名称。</summary>
        internal static void ValidateIdentity(string identity, string parameter)
        {
            if (string.IsNullOrWhiteSpace(identity) || identity != identity.Trim())
            {
                throw new ArgumentException("标识不能为空，也不能有首尾空白。", parameter);
            }

            foreach (var c in identity)
            {
                if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '.' || c == '_' || c == '-' || c == '/'))
                {
                    throw new ArgumentException("标识仅接受 ASCII 字母、数字和 . _ - /。", parameter);
                }
            }
        }
        /// <summary>播放调用方保活的 Clip。null 选项为普通非循环 Defaults；非法配置不会替换旧请求。</summary>
        /// <param name="clip">由调用方保活至请求结束的 Clip。</param>
        /// <param name="options">本次捕获的配置，后续修改不影响已提交请求。</param>
        /// <param name="onStarted">首次提交 Source.Play 后的实际 Clip 和原句柄，可在入口返回前同步通知。</param>
        /// <param name="onFinished">自然结束且清理前的实际 Clip 和原句柄；停止或替换不通知。</param>
        /// <returns>控制本次播放的句柄。Clip 缺失、拒播或回调中已被停止时无效。</returns>
        /// <exception cref="InvalidOperationException">通道已失效。</exception>
        /// <exception cref="ArgumentException">播放选项或自动淡变所需的采样信息无效。</exception>
        public AudioHandle Play(AudioClip clip, AudioSoundOptions options = null,
            Action<AudioClip, AudioHandle> onStarted = null, Action<AudioClip, AudioHandle> onFinished = null) =>
            PlayWithSnapshot(clip, AudioPlaybackOptions.Capture(options), onStarted, onFinished);
        /// <summary>受控借用有效、已停止且调用方让渡独占控制的 Source；重复借用和框架自有 Source 明确拒绝。</summary>
        /// <remarks>仅 Exclusive 支持。不调用 PlayOneShot，不移动/停用/销毁对象，不改空间配置或曲线。
        /// 只配置 clip/loop/pitch/volume/mute/输出路由；Inherit 使用分类路由。释放比较最后写入值再恢复，不重建先前播放历史。
        /// 调用方在租约期间不得直接 Play/Pause/Stop（同 Clip 的外部重播无法可靠识别）；外部换 Clip 会放弃归属及恢复。</remarks>
        /// <param name="source">调用方显式让渡独占控制的有效、启用且已停止音源。</param>
        /// <param name="clip">由调用方保活的 Clip，不随借源结束自动销毁。</param>
        /// <param name="options">本次捕获的配置；null 使用非循环 Defaults，空间字段不改写借入音源。</param>
        /// <param name="onStarted">首次提交 Source.Play 后的实际 Clip 和原句柄，可同步重入控制。</param>
        /// <param name="onFinished">自然结束且恢复前的实际 Clip 和原句柄。</param>
        /// <returns>控制本次借源播放的句柄。未接纳或返回前已结束时无效。</returns>
        /// <exception cref="ArgumentNullException">音源为空或已销毁。</exception>
        /// <exception cref="ArgumentException">音源未启用、播放配置或自动淡变所需的采样信息无效。</exception>
        /// <exception cref="InvalidOperationException">通道已失效、非独占，或音源仍在播放、由框架持有或已借出。</exception>
        public AudioHandle PlayBorrowed(AudioSource source, AudioClip clip, AudioSoundOptions options = null,
            Action<AudioClip, AudioHandle> onStarted = null, Action<AudioClip, AudioHandle> onFinished = null) =>
            PlayWithSnapshot(clip, AudioPlaybackOptions.Capture(options), onStarted, onFinished, source: source, borrowed: true);
        /// <summary>校验并协调独占替换、Sound 去重和借源资格，再将快照交宿主接纳。</summary>
        internal AudioHandle PlayWithSnapshot(AudioClip clip, AudioPlaybackOptions options,
            Action<AudioClip, AudioHandle> started = null, Action<AudioClip, AudioHandle> finished = null,
            AudioResourceLease resource = null, AudioSource source = null, bool borrowed = false, bool namedCommit = false)
        {
            try
            {
                RequireValid();
                resource?.Validate();
                if (borrowed)
                {
                    if (Mode != AudioChannelMode.Exclusive)
                    {
                        throw new InvalidOperationException("Borrowing requires an exclusive channel.");
                    }

                    Owner.ValidateBorrowedSource(source);
                }
                if (!clip)
                {
                    return default;
                }

                if (Category != AudioCategory.Sound)
                {
                    options.Priority = 0;
                    options.PlaySoundMode = null;
                }
                options.Validate(false);
                options.ValidateClip(clip);
                if (Category == AudioCategory.Sound && !AudioKit.Settings.IsSoundOn.Value)
                {
                    return default;
                }

                var mode = options.PlaySoundMode ?? AudioKit.PlaySoundMode;
                if (Category == AudioCategory.Sound && !AudioKit.Channels.CanPlay(clip.GetInstanceID(), mode, Time.frameCount))
                {
                    AudioKit.SoundCounters.DedupRejectedCount++;
                    return default;
                }
                var epoch = ++Epoch;
                if (!namedCommit && Mode == AudioChannelMode.Exclusive)
                {
                    Owner.CancelPending(Category, this, AudioPlayEnd.Replaced);
                }

                if (!IsValid || Epoch != epoch || resource != null && !resource.CanBind)
                {
                    return default;
                }

                if (Mode == AudioChannelMode.Exclusive)
                {
                    StopRequests(AudioRequestEnd.Replaced);
                }

                // 旧请求归还资源时可重新播放或借走音源。重新检查通道代次、去重和借用资格，不能覆盖新请求。
                if (!IsValid || Epoch != epoch)
                {
                    return default;
                }

                if (Category == AudioCategory.Sound)
                {
                    if (!AudioKit.CurrentSettings.IsSoundOn.Value)
                    {
                        return default;
                    }

                    if (!AudioKit.Channels.CanPlay(clip.GetInstanceID(), mode, Time.frameCount))
                    {
                        AudioKit.SoundCounters.DedupRejectedCount++;
                        return default;
                    }
                }
                if (borrowed)
                {
                    Owner.ValidateBorrowedSource(source);
                }

                return Owner.PlayChannel(this, clip, in options, mode, started, finished, resource, source);
            }
            finally
            {
                if (resource != null && !resource.IsBound)
                {
                    resource.Dispose();
                }
            }
        }
        /// <summary>登记已进入本通道播放路径的原声部。</summary>
        internal void Add(AudioVoice voice) => _requests.Add(voice);
        /// <summary>原声部终结时撤销本通道追踪。</summary>
        internal void Remove(AudioVoice voice) => _requests.Remove(voice);
        /// <summary>追加本通道活跃句柄，用代次快照隔开后续清理与重入播放。</summary>
        internal void CopyTo(List<AudioHandle> destination)
        {
            foreach (var voice in _requests)
            {
                if (voice.IsActive)
                {
                    destination.Add(voice.Handle);
                }
            }
        }
        /// <summary>按原句柄快照逐项停止请求，尝试全部清理后汇总异常，不误停新代次。</summary>
        private void StopRequests(AudioRequestEnd reason)
        {
            var snapshot = new List<AudioHandle>(_requests.Count);
            CopyTo(snapshot);
            List<Exception> failures = null;
            foreach (var handle in snapshot)
            {
                try
                {
                    if (handle.Voice.IsActive && handle.Voice.Generation == handle.Generation)
                    {
                        handle.Voice.Stop(reason);
                    }
                }
                catch (Exception exception)
                {
                    (failures ?? (failures = new List<Exception>())).Add(exception);
                }
            }

            if (failures != null)
            {
                throw new AggregateException("Audio channel cleanup failed.", failures);
            }
        }
        /// <summary>停止本通道在调用时已有的请求，不影响其他通道，也不停止清理回调中新建的播放。</summary>
        /// <exception cref="AggregateException">停止已接纳请求或结束等待时发生清理错误。</exception>
        public void Stop()
        {
            if (!IsValid)
            {
                return;
            }

            Epoch++;
            PendingVersion++;
            var pending = Owner.PendingSnapshot(Category, this);
            try
            {
                StopRequests(AudioRequestEnd.Stopped);
            }
            finally
            {
                AudioManager.EndPending(pending, AudioPlayEnd.Stopped);
            }
        }
        /// <summary>局部暂停也应用于后续本通道请求；不会覆盖逐请求手动暂停。</summary>
        public void Pause()
        {
            if (!IsValid)
            {
                return;
            }

            _pauseVersion++;
            _isPaused = true;
            foreach (var voice in _requests)
            {
                voice.SetChannelPaused(true);
            }
        }
        /// <summary>只解除本通道暂停，不解除请求的手动或自动暂停。</summary>
        /// <exception cref="AggregateException">恢复通道时有请求启动失败。</exception>
        public void Resume()
        {
            if (!IsValid)
            {
                return;
            }

            var pauseVersion = ++_pauseVersion;
            _isPaused = false;
            var snapshot = new List<AudioHandle>(_requests.Count);
            CopyTo(snapshot);
            List<Exception> failures = null;
            foreach (var handle in snapshot)
            {
                if (!IsValid || _pauseVersion != pauseVersion || _isPaused)
                {
                    break;
                }

                try
                {
                    if (handle.IsValid)
                    {
                        handle.Voice.SetChannelPaused(false);
                    }
                }
                catch (Exception exception)
                {
                    (failures ?? (failures = new List<Exception>())).Add(exception);
                }
            }
            if (failures != null)
            {
                throw new AggregateException("Audio channel resume failed.", failures);
            }
        }
        /// <summary>撤销登记后再结束原请求；不删除持久化值。重复调用安全。</summary>
        /// <exception cref="AggregateException">通道已注销，但结束等待或停止播放时发生清理错误。</exception>
        public void Dispose() => Release(AudioRequestEnd.Stopped);
        /// <summary>先使通道和通知失效并撤销登记，再按指定原因终结原等待及播放。</summary>
        internal void Release(AudioRequestEnd reason)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            Epoch++;
            VolumeChanged = null;
            MutedChanged = null;
            Owner.UnregisterChannel(this);
            Owner.CancelPending(Category, this, (AudioPlayEnd)reason);
            StopRequests(reason);
        }
    }
}
