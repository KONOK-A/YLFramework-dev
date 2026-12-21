using System;
using UnityEngine;
using UnityEngine.ResourceManagement.ResourceLocations;

namespace YLFramework.Resource
{
    /// <summary>一份独立官方资产引用；Asset 仅借读，Retain 才产生新的所有权。</summary>
    /// <typeparam name="T">单项加载时指定的 Unity 对象类型。</typeparam>
    /// <remarks>在 Unity 主线程使用和归还。通过资源服务取得的租约可转交给作用域，转交后由作用域统一释放。</remarks>
    public sealed class AssetLease<T> : IDisposable, IResourceAssetLease where T : UnityEngine.Object
    {
        private AddressablesHandleOwner<T> _owner;
        private readonly IResourceLocation _location;
        internal ResourceSystem System
        {
            get;
        }
        ResourceSystem IResourceLease.System => System;
        ResourceScope IResourceLease.Scope
        {
            get; set;
        }
        internal ResourceScope Scope => ((IResourceLease)this).Scope;
        Type IResourceAssetLease.AssetType => typeof(T);

        /// <summary>取得租约时使用的键。动态图片使用不透明标识，不能从中还原原始地址。</summary>
        public string Key
        {
            get;
        }
        /// <summary>创建本份租约时指定的诊断标签，未指定时为 null。</summary>
        public string OwnerLabel
        {
            get;
        }
        /// <summary>本租约是否已经放弃引用。为 true 时不得再通过此租约读取资产。</summary>
        public bool IsDisposed => _owner == null;
        bool IResourceLease.IsSettled => IsDisposed;
        /// <summary>会话和官方引用仍有效，且 Unity 对象尚未被外部销毁。</summary>
        public bool IsValid => _owner != null && System.IsSessionActive && _owner.BorrowedHandle.IsValid() && _owner.BorrowedHandle.Result;

        /// <summary>在本租约有效期间借读，不创建副本。</summary>
        /// <exception cref="ObjectDisposedException">租约已归还。</exception>
        /// <exception cref="ResourceException">会话、底层引用或资产已失效。</exception>
        public T Asset
        {
            get
            {
                System.CheckThread();
                if (_owner == null)
                {
                    throw new ObjectDisposedException(nameof(AssetLease<T>));
                }
                if (!IsValid)
                {
                    throw new ResourceException(ResourceError.SessionUnavailable, "The leased asset is no longer available: " + Key);
                }
                return _owner.BorrowedHandle.Result;
            }
        }

        internal AssetLease(ResourceSystem system, string key, AddressablesHandleOwner<T> owner,
            IResourceLocation location, string ownerLabel = null)
        {
            System = system;
            Key = key;
            OwnerLabel = ownerLabel;
            _owner = owner;
            _location = location;
            try
            {
                system.RegisterLease(this, key, ownerLabel);
                system.OnImageLeaseAdded(location, owner.BorrowedHandle);
            }
            catch
            {
                _owner = null;
                system.UnregisterLease(this);
                // 创建失败时，调用方仍负责归还传入的独立引用。
                throw;
            }
        }

        /// <summary>为同一资产取得一份独立租约，新租约不会自动交给原作用域或缓存池管理。</summary>
        /// <param name="ownerLabel">供诊断定位新持有者的名称，默认不指定，不继承原名称。</param>
        /// <returns>调用方负责归还的独立租约。</returns>
        /// <exception cref="ObjectDisposedException">租约已归还。</exception>
        /// <exception cref="ResourceException">服务无法接受新请求，或原资产已失效。</exception>
        public AssetLease<T> Retain(string ownerLabel = null)
        {
            System.RequireAvailable();
            _ = Asset;
            var retained = _owner.Retain();
            try
            {
                return new AssetLease<T>(System, Key, retained, _location, ownerLabel);
            }
            catch
            {
                retained.Dispose();
                throw;
            }
        }

        /// <summary>归还本份引用，重复调用无效。最后一个引用释放后不能再使用借来的资产。</summary>
        public void Dispose()
        {
            System.CheckThread();
            var owner = _owner;
            if (owner == null)
            {
                return;
            }
            _owner = null;
            try
            {
                System.OnImageLeaseReleased(_location);
            }
            finally
            {
                try
                {
                    owner.Dispose();
                }
                finally
                {
                    System.UnregisterLease(this);
                }
            }
        }

        ResourceRequest<bool> IResourceLease.CloseAsync()
        {
            try
            {
                Dispose();
                return ResourceSystem.Success(true);
            }
            catch (Exception error)
            {
                return ResourceSystem.Failure<bool>(error);
            }
        }
    }
}
