using System;
using System.Collections.Generic;
using System.IO;

namespace YLFramework.Resource.Encryption
{
    /// <summary>由应用按精确标识提供本地已准备好的密钥租约，供内容构建、启动验证或打开受保护资源使用。</summary>
    public interface IEncryptedBundleKeySource
    {
        /// <summary>按标识取得独立租约。运行时可能在工作线程调用，不应在此发起网络取钥。</summary>
        /// <param name="keyId">交付配置或描述文件指定的精确标识。</param>
        /// <returns>调用方负责释放的新租约。标识不可用时返回 null，不得借用仍在其他读取者手中的租约。</returns>
        EncryptedBundleKeyLease OpenReadKey(string keyId);
    }

    /// <summary>持有一份独立密钥副本，使用方结束读取后负责释放。用于原生 Bundle 的流须等 Unity 停止读取后才可关闭。</summary>
    public sealed class EncryptedBundleKeyLease : IDisposable
    {
        private readonly object _sync = new object();
        private byte[] _material;
        private Action _onReturn;

        /// <summary>复制应用提供的密钥，不接管输入数组。</summary>
        /// <param name="key">长度恰为 32 字节的输入，原数组仍由应用管理。</param>
        /// <param name="onReturn">清除副本后至多调用一次的可选回调，可能在工作线程或 Unity 主线程执行。</param>
        /// <exception cref="ArgumentException">输入为 null 或长度不符。</exception>
        public EncryptedBundleKeyLease(byte[] key, Action onReturn = null)
        {
            if (key == null || key.Length != 32)
            {
                throw new ArgumentException("The streaming AEAD format requires a 32-byte key.", nameof(key));
            }
            _material = (byte[])key.Clone();
            _onReturn = onReturn;
        }

        internal T Use<T>(Func<byte[], T> copyToNative)
        {
            lock (_sync)
            {
                if (_material == null)
                {
                    throw new ObjectDisposedException(nameof(EncryptedBundleKeyLease));
                }
                return copyToNative(_material);
            }
        }

        internal static EncryptedBundleKeyLease Rent(IEncryptedBundleKeySource source, string keyId)
        {
            try
            {
                return source.OpenReadKey(keyId);
            }
            catch (Exception)
            {
                throw new EncryptedBundleKeySourceException("Encrypted Bundle key source could not open key " + keyId + ".");
            }
        }

        /// <summary>先清除内部副本，再调用归还回调。重复释放无效，即使回调抛错也不再调用。</summary>
        /// <exception cref="IOException">应用的归还回调执行失败。</exception>
        public void Dispose()
        {
            Action onReturn;
            lock (_sync)
            {
                if (_material == null)
                {
                    return;
                }
                Array.Clear(_material, 0, _material.Length);
                _material = null;
                onReturn = _onReturn;
                _onReturn = null;
            }
            try
            {
                onReturn?.Invoke();
            }
            catch (Exception)
            {
                throw new EncryptedBundleKeySourceException("Encrypted Bundle key return callback failed after clearing the lease.");
            }
        }
    }

    // 启动时保存本轮密钥快照并归还应用租约。每个认证流再从快照取独立副本。
    internal sealed class EncryptedBundleKeySnapshot : IEncryptedBundleKeySource, IDisposable
    {
        private readonly object _gate = new object();
        private Dictionary<string, EncryptedBundleKeyLease> _keys = new Dictionary<string, EncryptedBundleKeyLease>(StringComparer.Ordinal);

        internal bool Capture(IEncryptedBundleKeySource source, string keyId, Action onRent = null, Action onReturn = null)
        {
            lock (_gate)
            {
                CheckOpen();
                if (_keys.ContainsKey(keyId))
                {
                    return true;
                }
                var lease = EncryptedBundleKeyLease.Rent(source, keyId);
                if (lease == null)
                {
                    return false;
                }
                try
                {
                    onRent?.Invoke();
                    _keys.Add(keyId, Copy(lease));
                    return true;
                }
                finally
                {
                    try
                    {
                        lease.Dispose();
                    }
                    finally
                    {
                        onReturn?.Invoke();
                    }
                }
            }
        }

        public EncryptedBundleKeyLease OpenReadKey(string keyId)
        {
            lock (_gate)
            {
                CheckOpen();
                return _keys.TryGetValue(keyId, out var lease) ? Copy(lease) : null;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_keys == null)
                {
                    return;
                }
                foreach (var lease in _keys.Values)
                {
                    lease.Dispose();
                }
                _keys = null;
            }
        }

        private void CheckOpen()
        {
            if (_keys == null)
            {
                throw new ObjectDisposedException(nameof(EncryptedBundleKeySnapshot));
            }
        }

        private static EncryptedBundleKeyLease Copy(EncryptedBundleKeyLease lease) => lease.Use(key => new EncryptedBundleKeyLease(key));
    }

    internal sealed class EncryptedBundleKeySourceException : IOException
    {
        internal EncryptedBundleKeySourceException(string message) : base(message) { }
    }

    /// <summary>应用没有为指定标识提供可用的密钥租约。</summary>
    public sealed class EncryptedBundleKeyUnavailableException : IOException
    {
        internal EncryptedBundleKeyUnavailableException(string keyId) : base("No encrypted Bundle key is available for: " + keyId) { }
    }

    /// <summary>所选密钥或绑定内容未通过认证，不能交付该 Bundle。</summary>
    public sealed class EncryptedBundleAuthenticationException : IOException
    {
        internal EncryptedBundleAuthenticationException() : base("Encrypted Bundle authentication failed.") { }
    }

    /// <summary>本地或收到的密文缺失、不可读或与固定交付记录不符。</summary>
    public sealed class EncryptedBundleIntegrityException : IOException
    {
        internal EncryptedBundleIntegrityException(string message, Exception inner = null) : base(message, inner) { }
    }
}
