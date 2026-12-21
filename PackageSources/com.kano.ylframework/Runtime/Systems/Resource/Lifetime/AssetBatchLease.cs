using System;
using System.Collections.Generic;
using Object = UnityEngine.Object;

namespace YLFramework.Resource
{
    /// <summary>一份官方批量引用；整批资源只在租约有效期间借读。</summary>
    /// <typeparam name="T">整批资产共用的 Unity 类型。</typeparam>
    /// <remarks>由 ResourceSystem 的批量请求交付，在主线程整体归还或转交作用域，不能按项拆分租约。</remarks>
    public sealed class AssetBatchLease<T> : IDisposable, IBudgetedResourceLease where T : Object
    {
        private readonly ResourceSystem _system;
        private IReadOnlyList<T> _assets;
        private AddressablesHandleOwner<IList<T>> _owner;

        ResourceSystem IResourceLease.System => _system;
        ResourceScope IResourceLease.Scope
        {
            get; set;
        }
        bool IResourceLease.IsSettled => IsDisposed;

        /// <summary>本份引用是否已归还。</summary>
        public bool IsDisposed => _owner == null;

        /// <summary>会话、官方引用和所有已加载对象仍有效。</summary>
        public bool IsValid
        {
            get
            {
                _system.CheckThread();
                if (_owner == null || !_system.IsSessionActive || !_owner.BorrowedHandle.IsValid())
                {
                    return false;
                }
                foreach (var asset in _assets)
                {
                    if (!asset)
                    {
                        return false;
                    }
                }
                return true;
            }
        }

        /// <summary>按资源位置去重后借用整批资产，不承诺标签内部的排序。</summary>
        /// <exception cref="ObjectDisposedException">租约已归还。</exception>
        /// <exception cref="ResourceException">会话、官方引用或其中任一资产已失效。</exception>
        public IReadOnlyList<T> Assets
        {
            get
            {
                _system.CheckThread();
                if (IsDisposed)
                {
                    throw new ObjectDisposedException(nameof(AssetBatchLease<T>));
                }
                if (!IsValid)
                {
                    throw new ResourceException(ResourceError.SessionUnavailable, "The required asset batch is no longer available.");
                }
                return _assets;
            }
        }

        internal AssetBatchLease(ResourceSystem system, string[] keys, AddressablesHandleOwner<IList<T>> owner, T[] assets)
        {
            _system = system;
            _assets = Array.AsReadOnly(assets);
            _owner = owner;
            _system.RegisterLease(this, string.Join(", ", keys));
        }

        /// <summary>归还本批次持有的全部引用，不影响其他调用方持有的引用。重复调用无影响。</summary>
        public void Dispose()
        {
            _system.CheckThread();
            var owner = _owner;
            if (owner == null)
            {
                return;
            }
            _owner = null;
            _assets = null;
            try
            {
                owner.Dispose();
            }
            finally
            {
                _system.UnregisterLease(this);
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
