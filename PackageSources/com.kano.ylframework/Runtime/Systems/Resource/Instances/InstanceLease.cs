using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Resource
{
    /// <summary>标识一次实例借用。在主线程归还后不能再操作同一对象的下一轮借用。</summary>
    /// <remarks>独立实例由领取者归还。Return、Discard 和 Dispose 只接受首次操作，后续调用不会改变既定的归还方式。</remarks>
    public sealed class InstanceLease : IDisposable, IBudgetedResourceLease
    {
        private readonly InstanceCache _cache;
        private List<ResourceRequest<bool>> _closing;
        private InstanceCache.Entry _entry;
        private bool _isSettled;

        internal InstanceLease(InstanceCache cache, InstanceCache.Entry entry)
        {
            _cache = cache;
            _entry = entry;
            entry.Checkout = this;
            try
            {
                cache.Owner.RegisterLease(this, cache.Key);
            }
            catch
            {
                entry.Checkout = null;
                _entry = null;
                throw;
            }
        }

        internal ResourceSystem System => _cache.Owner;
        internal ResourceScope Scope
        {
            get; set;
        }
        ResourceSystem IResourceLease.System => System;
        ResourceScope IResourceLease.Scope
        {
            get => Scope; set => Scope = value;
        }
        bool IResourceLease.IsSettled => _isSettled;

        /// <summary>已结束本轮借用；为 true 不表示 Unity 已执行延迟销毁。</summary>
        public bool IsDisposed
        {
            get; private set;
        }
        /// <summary>本轮仍在借出，且对象和执行会话存活。服务开始停止时仍可使用未归还的实例。</summary>
        public bool IsValid => !IsDisposed && _entry != null && ReferenceEquals(_entry.Checkout, this) &&
            _entry.Object && !_entry.IsDestroying && System.IsSessionActive;

        /// <summary>借读本次对象；不得在归还后继续使用或送入其他池。</summary>
        /// <exception cref="ObjectDisposedException">本轮借用已结束。</exception>
        /// <exception cref="ResourceException">实例或会话已失效。</exception>
        public GameObject GameObject
        {
            get
            {
                System.CheckThread();
                if (IsDisposed)
                {
                    throw new ObjectDisposedException(nameof(InstanceLease));
                }
                if (!IsValid)
                {
                    throw new ResourceException(ResourceError.SessionUnavailable,
                        "The instance checkout is no longer valid.");
                }
                return _entry.Object;
            }
        }

        /// <summary>Rent 的实例优先归池，无法缓存时销毁。Instantiate 的实例、缓存已退休或服务停止时归还的实例都会销毁。</summary>
        public void Return() => Release(discard: false);
        /// <summary>丢弃损坏或初始化失败的对象，绝不入池。</summary>
        public void Discard() => Release(discard: true);
        /// <summary>发起 Return，不阻塞等待 Unity 销毁。</summary>
        public void Dispose() => Return();

        /// <summary>发起同一归还，每个调用者独立观察；销毁路径只在实际死亡后成功。</summary>
        /// <returns>归池成功或确认实例已销毁时交付 true，归还发生异常时请求失败。取消等待不会撤回归还。</returns>
        public ResourceRequest<bool> CloseAsync()
        {
            System.CheckThread();
            try
            {
                Return();
            }
            catch (Exception error)
            {
                return ResourceSystem.Failure<bool>(error);
            }
            if (_isSettled)
            {
                return ResourceSystem.Success(true);
            }
            var request = new ResourceRequest<bool>();
            _closing ??= new List<ResourceRequest<bool>>();
            _closing.Add(request);
            request.Attach(() => _closing.Remove(request), null);
            return request;
        }

        private void Release(bool discard)
        {
            System.CheckThread();
            if (IsDisposed)
            {
                return;
            }
            IsDisposed = true;
            System.MakeInternal(this);
            var entry = _entry;
            if (entry == null || !ReferenceEquals(entry.Checkout, this))
            {
                Settle();
                return;
            }
            entry.Checkout = null;
            _cache.Return(entry, this, discard);
        }

        internal void Settle()
        {
            if (_isSettled)
            {
                return;
            }
            _isSettled = true;
            IsDisposed = true;
            _entry = null;
            System.UnregisterLease(this);
            if (_closing == null)
            {
                return;
            }
            var closing = _closing.ToArray();
            _closing = null;
            foreach (var request in closing)
            {
                request.SetSuccess(true);
            }
            foreach (var request in closing)
            {
                request.NotifyCompletion();
            }
        }
    }
}
