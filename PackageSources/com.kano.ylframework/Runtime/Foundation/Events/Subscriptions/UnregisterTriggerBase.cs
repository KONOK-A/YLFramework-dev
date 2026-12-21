using System;
using UnityEngine;
using YLFramework.DependencyInjection;

namespace YLFramework.Events
{
    /// <summary>收集注销句柄，供派生组件在停用、销毁或卸载场景时统一清理。</summary>
    /// <remarks>派生类在对应生命周期调用 <see cref="TriggerUnregisters"/>。逐项尝试后，失败项和回调中新加入的句柄留待后续清理。
    /// 一旦进入销毁流程，新加入的句柄会立即尝试注销。</remarks>
    public abstract class UnregisterTriggerBase : MonoBehaviour
    {
        private readonly SubscriptionSet<IUnregister> _subscriptions = new(ObjectReferenceComparer.Instance);
        private bool _isCleaning;
        private bool _isClosed;

        /// <summary>宿主已结束；不能再托管新的存活订阅。</summary>
        protected bool IsClosed => _isClosed || !this;

        /// <summary>
        /// 加入一个注销句柄，生命周期触发时统一注销。同一引用只保留一份，不调用句柄自定义的相等比较。
        /// </summary>
        /// <param name="subscription">要托管的句柄。忽略 null，宿主已关闭时立即注销，失败则保留句柄并抛错。</param>
        /// <returns>传入的句柄，便于链式使用。</returns>
        public IUnregister AddUnregister(IUnregister subscription)
        {
            if (subscription == null)
            {
                return null;
            }

            if (IsClosed)
            {
                try
                {
                    subscription.Unregister();
                }
                catch
                {
                    _subscriptions.Add(subscription);
                    throw;
                }
            }
            else
            {
                _subscriptions.Add(subscription);
            }

            return subscription;
        }

        /// <summary>
        /// 从容器中移除一个注销句柄（仅解除托管，不会触发注销）。
        /// </summary>
        /// <param name="subscription">要移除的注销句柄。</param>
        /// <remarks>若派生类也持有独立的托管列表，重写时调用基类实现并一并移除相应引用。</remarks>
        public virtual void RemoveUnregister(IUnregister subscription)
        {
            _subscriptions.Remove(subscription);
        }

        /// <summary>
        /// 逐一注销所有托管句柄并保留失败项供重试。全部尝试后抛出原异常或聚合异常。
        /// </summary>
        /// <exception cref="System.AggregateException">多项注销失败。</exception>
        public void Unregister()
        {
            TriggerUnregisters();
        }

        /// <summary>
        /// 注销当前托管的句柄。重写时应调用基类实现，即使基类抛错也要继续清理派生类持有的订阅。
        /// </summary>
        protected virtual void TriggerUnregisters()
        {
            if (_isCleaning)
            {
                return;
            }

            _isCleaning = true;
            try
            {
                _subscriptions.ReleaseAll(token => token.Unregister());
            }
            finally
            {
                _isCleaning = false;
            }
        }

        /// <summary>供 Unity 生命周期回调使用。逐项尝试注销后记录清理异常，失败项仍可再次清理。</summary>
        protected void TriggerUnregistersAndLog()
        {
            try
            {
                TriggerUnregisters();
            }
            catch (Exception error)
            {
                Debug.LogException(error, this);
            }
        }

        /// <summary>关闭托管并尝试注销剩余句柄。重写时须调用基类实现，从未激活的对象应提前显式清理。</summary>
        protected virtual void OnDestroy()
        {
            _isClosed = true;
            TriggerUnregistersAndLog();
        }
    }
}
