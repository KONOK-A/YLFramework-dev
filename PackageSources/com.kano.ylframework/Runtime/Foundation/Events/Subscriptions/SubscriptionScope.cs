using System;
using System.Collections.Generic;

namespace YLFramework.Events
{
    /// <summary>
    /// 统一注销显式加入的订阅。Dispose 后永久关闭，可再次调用 Dispose 重试先前注销失败的句柄。
    /// 关闭后新增的句柄立即注销，失败时仍由本作用域持有。
    /// </summary>
    public sealed class SubscriptionScope : IDisposable
    {
        private readonly List<IUnregister> _subscriptions = new();
        private bool _isCleaning;

        /// <summary>是否已永久关闭。</summary>
        public bool IsDisposed
        {
            get; private set;
        }

        /// <summary>当前保留的句柄数，不含已取出、正在清理的句柄。</summary>
        public int Count => _subscriptions.Count;

        /// <summary>加入句柄；关闭后立即取消，不复活作用域。</summary>
        /// <remarks>重复加入的句柄会分别执行注销，传入 null 时忽略。</remarks>
        /// <param name="subscription">交给作用域注销的句柄。关闭后立即注销若失败，会保留该句柄并抛出原异常。</param>
        public void Add(IUnregister subscription)
        {
            if (subscription == null)
            {
                return;
            }

            if (!IsDisposed)
            {
                _subscriptions.Add(subscription);
                return;
            }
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

        /// <summary>先永久关闭再尝试注销全部句柄。重入调用被忽略，再次调用可重试仍保留的句柄。</summary>
        /// <exception cref="AggregateException">多次注销失败。仅一项失败时抛出原异常。</exception>
        public void Dispose()
        {
            IsDisposed = true;
            if (_isCleaning)
            {
                return;
            }

            _isCleaning = true;
            try
            {
                SubscriptionCleanup.ReleaseAll(_subscriptions, token => token.Unregister());
            }
            finally
            {
                _isCleaning = false;
            }
        }
    }
}
