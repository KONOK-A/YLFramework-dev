using System;
using UnityEngine;

namespace YLFramework.Audio
{
    /// <summary>为音频系统按键加载 AudioClip。请在 Unity 主线程调用并报告进度和完成结果，取消等待不要求中断加载。</summary>
    public interface IAudioClipProvider
    {
        /// <summary>提供方交出的租约能否在闲置缓存期间保持 Clip 有效。只提供临时借用的实现应返回 false。</summary>
        bool CanCache
        {
            get;
        }
        /// <summary>同步加载并返回独立租约。无法取得有效资产时抛出异常。</summary>
        /// <param name="key">此 Provider 内的完整资源键。</param>
        /// <returns>由调用方持有的独立租约。用毕调用 Dispose 交还这一次取得的资源。</returns>
        AudioClipLease Load(string key);
        /// <summary>加载音频并用回调返回租约或错误。即使所有等待者都已取消，仍需完成回调和清理。</summary>
        /// <remarks>只投递一次完成通知。成功时交付独立租约。Audio 取消等待不会停止后端的共享加载。</remarks>
        /// <param name="key">此 Provider 内的完整资源键。</param>
        /// <param name="completed">在主线程交付租约或错误的完成回调，可在方法返回前调用。</param>
        /// <param name="progress">可选的主线程资产加载进度回调，不代表全部音频数据已解码。</param>
        void LoadAsync(string key, Action<AudioClipLease, Exception> completed, Action<float> progress);
    }

    /// <summary>由资源提供方实例和完整资源键共同确定的地址。即使返回同一个 Clip，不同地址的租约仍需分别归还。</summary>
    public readonly struct AudioClipAddress
    {
        /// <summary>明确指定的资源后端，不隐式查 Module 或全局注册。</summary>
        public IAudioClipProvider Provider
        {
            get;
        }
        /// <summary>后端内的完整资源定位；Bundle/Project 等上下文应包含于 key 或固定 Provider 配置。</summary>
        public string Key
        {
            get;
        }
        /// <summary>组合显式后端与完整键并立即校验，不加载资源。</summary>
        /// <param name="provider">负责取得和归还此资源的非空后端实例。</param>
        /// <param name="key">后端内非空白的完整定位键。</param>
        /// <exception cref="ArgumentNullException">后端为 null。</exception>
        /// <exception cref="ArgumentException">资源键为 null、空字符串或纯空白。</exception>
        public AudioClipAddress(IAudioClipProvider provider, string key)
        {
            Provider = provider ?? throw new ArgumentNullException(nameof(provider));
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("A complete resource key is required.", nameof(key));
            }

            Key = key;
        }
        /// <summary>在加载前拒绝默认结构体等缺少后端或完整键的地址。</summary>
        internal void Validate()
        {
            if (Provider == null || string.IsNullOrWhiteSpace(Key))
            {
                throw new ArgumentException("Invalid AudioClip address.");
            }
        }
    }

    /// <summary>在使用期间保持 AudioClip 有效的租约。用毕调用 Dispose 归还，租约本身不销毁或卸载资产。</summary>
    public sealed class AudioClipLease : IDisposable
    {
        private IDisposable _owner;
        private Action _validateAcquisition;
        /// <summary>由租约保活的资产；归还后不得再使用。</summary>
        public AudioClip Clip
        {
            get; private set;
        }
        /// <summary>是否已进入归还流程。即使持有者的释放操作抛错，此值也保持为 true。</summary>
        public bool IsReleased
        {
            get; private set;
        }
        /// <summary>用有效的音频和负责维持它的持有者创建一份租约，不复制音频数据。</summary>
        /// <param name="clip">租约期间由 owner 保活的有效 Clip。</param>
        /// <param name="owner">负责维持 Clip 有效的对象，不能为空。归还时调用它的 Dispose。</param>
        /// <exception cref="ArgumentNullException">Clip 为空或已销毁，或没有提供归还对象。</exception>
        public AudioClipLease(AudioClip clip, IDisposable owner)
            : this(clip, owner, null) { }

        /// <summary>封装资源责任及可选的交付有效性检查，供缓存和资源适配器使用。</summary>
        internal AudioClipLease(AudioClip clip, IDisposable owner, Action validateAcquisition)
        {
            if (!clip)
            {
                throw new ArgumentNullException(nameof(clip));
            }

            Clip = clip;
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            _validateAcquisition = validateAcquisition;
        }
        /// <summary>交付前确认租约和 Clip 尚有效，并执行后端提供的接纳检查。</summary>
        internal void ValidateAcquisition()
        {
            if (IsReleased || !Clip)
            {
                throw new InvalidOperationException("The acquired AudioClip is no longer available.");
            }

            _validateAcquisition?.Invoke();
        }
        /// <summary>清空 Clip 引用并调用持有者的 Dispose。重复调用不会再次释放。</summary>
        /// <remarks>先标记已归还再调用 owner；owner 抛错时异常向外传播，重复调用不会重试释放。</remarks>
        public void Dispose()
        {
            if (IsReleased)
            {
                return;
            }

            IsReleased = true;
            Clip = null;
            _validateAcquisition = null;
            var owner = _owner;
            _owner = null;
            owner.Dispose();
        }
        /// <summary>用于内部收尾的归还入口，将 owner 的释放异常记录到 Unity 日志。</summary>
        internal void ReleaseSafely()
        {
            try
            {
                Dispose();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
        }
    }
}
