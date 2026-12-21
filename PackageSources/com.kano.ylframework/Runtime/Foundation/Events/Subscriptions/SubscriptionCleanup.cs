using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;

namespace YLFramework.Events
{
    /// <summary>
    /// 订阅集合的所有权清理工具：释放动作与异常、生命周期策略由调用方决定。
    /// </summary>
    public static class SubscriptionCleanup
    {
        /// <summary>
        /// 直接遍历集合，全部释放成功后才清空。失败时立即停止，集合中仍含已成功处理的元素。
        /// </summary>
        /// <typeparam name="T">待释放的元素类型。</typeparam>
        /// <param name="items">要释放的集合。</param>
        /// <param name="release">逐项释放的操作。遍历期间不得修改集合，重试时须能处理已释放的元素。</param>
        public static void ReleaseAfterSuccess<T>(ICollection<T> items, Action<T> release)
        {
            foreach (var item in items)
            {
                release(item);
            }

            items.Clear();
        }

        /// <summary>
        /// 返回集合快照并立即清空原集合；之后在遍历快照时增删原集合不会破坏遍历。
        /// </summary>
        /// <typeparam name="T">要从原集合移交给调用方的元素类型。</typeparam>
        /// <param name="items">要分离的集合。</param>
        /// <returns>由调用方负责后续处理的独立数组，元素本身不做深拷贝。</returns>
        public static T[] DetachAll<T>(ICollection<T> items)
        {
            var snapshot = new T[items.Count];
            items.CopyTo(snapshot, 0);
            items.Clear();
            return snapshot;
        }

        /// <summary>取出本轮全部元素逐项释放，处理完再把失败项放回原集合并报告异常。</summary>
        /// <typeparam name="T">清理失败后仍需保留的元素类型。</typeparam>
        /// <param name="items">可清空并重新添加失败项的集合。</param>
        /// <param name="release">每项执行一次的释放操作。抛错时继续处理其余项。</param>
        /// <remarks>回调中新加入的元素不参与本轮释放。单项失败时抛出原异常，多项失败时汇总抛出。
        /// 保留失败项仅供调用方后续处理，已被消费的一次性句柄可能无法再次执行释放动作。</remarks>
        /// <exception cref="ArgumentNullException">集合或释放操作为 null。</exception>
        /// <exception cref="AggregateException">多项释放失败，按处理顺序汇总。</exception>
        public static void ReleaseAll<T>(ICollection<T> items, Action<T> release)
        {
            if (items == null)
            {
                throw new ArgumentNullException(nameof(items));
            }

            if (release == null)
            {
                throw new ArgumentNullException(nameof(release));
            }

            List<Exception> errors = null;
            List<T> failures = null;
            foreach (var item in DetachAll(items))
            {
                try
                {
                    release(item);
                }
                catch (Exception error)
                {
                    (failures ??= new List<T>()).Add(item);
                    (errors ??= new List<Exception>()).Add(error);
                }
            }
            // 失败责任到本轮结束才归还，避免后序释放回调重入清理时隐式重试本轮失败项。
            if (failures != null)
            {
                foreach (var item in failures)
                {
                    items.Add(item);
                }
            }

            ThrowErrors(errors);
        }

        internal static void ThrowErrors(List<Exception> errors)
        {
            if (errors == null || errors.Count == 0)
            {
                return;
            }

            if (errors.Count == 1)
            {
                ExceptionDispatchInfo.Capture(errors[0]).Throw();
            }

            throw new AggregateException(errors);
        }
    }

    /// <summary>
    /// 去重的订阅所有权集合（不依赖 Unity 组件）：同一元素只记录一次，用于托管需要批量注销的句柄。
    /// 只负责持有与释放，不解释元素语义。
    /// </summary>
    /// <typeparam name="T">需要统一管理的句柄或其他待释放元素的类型。</typeparam>
    public sealed class SubscriptionSet<T>
    {
        private readonly HashSet<T> _items;

        /// <summary>按元素类型的默认相等规则去重。</summary>
        public SubscriptionSet() : this(null)
        {
        }

        internal SubscriptionSet(IEqualityComparer<T> comparer)
        {
            _items = new HashSet<T>(comparer);
        }

        /// <summary>
        /// 当前托管的元素数量。
        /// </summary>
        public int Count => _items.Count;

        /// <summary>
        /// 加入元素；已存在时不重复添加。
        /// </summary>
        /// <param name="item">要托管的元素，按默认相等规则去重。</param>
        public void Add(T item) => _items.Add(item);

        /// <summary>
        /// 移除元素（仅解除托管，不执行释放）。
        /// </summary>
        /// <param name="item">要解除托管的元素。不在集合中时忽略。</param>
        public void Remove(T item) => _items.Remove(item);

        /// <summary>
        /// 逐个执行释放回调，全部成功后再清空；异常时保留集合内容。
        /// </summary>
        /// <param name="release">不可修改本集合的释放操作。失败后重试会再次处理此前成功的元素。</param>
        public void ReleaseAfterSuccess(Action<T> release) => SubscriptionCleanup.ReleaseAfterSuccess(_items, release);

        /// <summary>
        /// 返回快照并清空集合。
        /// </summary>
        /// <returns>本轮移交给调用方处理的元素数组，顺序未指定。</returns>
        public T[] DetachAll() => SubscriptionCleanup.DetachAll(_items);

        /// <summary>
        /// 尝试释放本轮全部元素，保留失败项和新加入项，最后统一报告异常。
        /// </summary>
        /// <param name="release">每个元素执行一次的释放操作。</param>
        /// <exception cref="ArgumentNullException">释放操作为 null。</exception>
        /// <exception cref="AggregateException">多项失败。仅一项失败时抛出原异常。</exception>
        public void ReleaseAll(Action<T> release) => SubscriptionCleanup.ReleaseAll(_items, release);
    }
}
