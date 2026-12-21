using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace YLFramework.Binding
{
    /// <summary>可订阅增删、替换和移动的列表，也可通过 <see cref="OnChanged"/> 统一接收变化。</summary>
    /// <typeparam name="T">列表元素类型。</typeparam>
    /// <remarks>
    /// List 构造重载直接使用传入列表，绕过本类修改它不会发出通知。IEnumerable 重载会复制元素。
    /// 重写集合操作时应调用一次对应的基类实现。
    /// <para>先修改数据，再同步通知具体操作、必要的数量变化和统一事件。回调重入时，数量取通知时的实际值。
    /// 回调抛错会中断后续通知，已生效的修改不会回滚。</para>
    /// <para>请串行访问。<see cref="BeginBatchScope"/> 只合并通知，不隔离重入。最外层批量操作结束时最多补发一次数量变化和一次 Reset。</para>
    /// </remarks>
    public class BindableList<T> : Collection<T>
    {
        #region 构造函数

        /// <summary>
        /// 创建空列表。
        /// </summary>
        public BindableList()
        {
        }

        /// <summary>
        /// 用序列中的元素逐个添加创建一个列表。
        /// </summary>
        /// <param name="collection">初始元素序列。</param>
        /// <exception cref="ArgumentNullException">collection 为 null。</exception>
        public BindableList(IEnumerable<T> collection)
        {
            if (collection == null)
            {
                throw new ArgumentNullException(nameof(collection));
            }

            foreach (var item in collection)
            {
                Add(item);
            }
        }

        /// <summary>
        /// 直接包装一个已有 List（持有引用、不复制）；<paramref name="list"/> 为 null 时创建空列表。
        /// 之后绕过本类修改该 List 不会触发任何事件，也不会同步 OnCountChanged。
        /// </summary>
        /// <param name="list">要包装的列表。</param>
        public BindableList(List<T> list) : base(list ?? new List<T>())
        {

        }

        #endregion

        #region 监听事件

        [NonSerialized] private CollectionEvent<int>.Publisher _onCountChanged;
        /// <summary>
        /// 数量变化事件，参数为变化后的数量
        /// </summary>
        public CollectionEvent<int> OnCountChanged => (_onCountChanged ??= new()).View;
        [NonSerialized] private CollectionEvent.Publisher _onClear;
        /// <summary>
        /// 非批量模式下清空完成后的无参通知；空列表再次清空也会发送。
        /// </summary>
        public CollectionEvent OnClear => (_onClear ??= new()).View;
        [NonSerialized] private CollectionEvent<int, T>.Publisher _onAdd;
        /// <summary>
        /// 添加事件，参数依次为 Index、Value。
        /// </summary>
        public CollectionEvent<int, T> OnAdd => (_onAdd ??= new()).View;
        [NonSerialized] private CollectionEvent<int, T>.Publisher _onRemove;
        /// <summary>
        /// 移除事件，参数依次为 Index、被移除的 Value。
        /// </summary>
        public CollectionEvent<int, T> OnRemove => (_onRemove ??= new()).View;
        [NonSerialized] private CollectionEvent<int, int, T>.Publisher _onMove;
        /// <summary>
        /// 三个参数依次为 OldIndex、NewIndex、Value
        /// </summary>
        public CollectionEvent<int, int, T> OnMove => (_onMove ??= new()).View;

        [NonSerialized] private CollectionEvent<int, T, T>.Publisher _onReplace;
        /// <summary>
        /// 三个参数依次为 Index、OldValue、NewValue
        /// </summary>
        public CollectionEvent<int, T, T> OnReplace => (_onReplace ??= new()).View;

        [NonSerialized] private CollectionEvent<BindableListChange<T>>.Publisher _onChanged;
        /// <summary>
        /// 统一变化事件：Add/Remove/Replace/Move/Clear 都会触发；批量通知结束时以 Reset 触发一次
        /// </summary>
        public CollectionEvent<BindableListChange<T>> OnChanged => (_onChanged ??= new()).View;

        #endregion

        #region 批量通知

        [NonSerialized] private BatchState _batch;

        /// <summary>
        /// 是否处于批量通知状态，期间不会触发任何事件
        /// </summary>
        public bool IsNotificationSuspended => _batch.IsActive;

        /// <summary>
        /// 开始批量修改。期间所有事件被抑制，EndBatch 时最多触发一次 OnCountChanged 和一次 OnChanged(Reset)
        /// </summary>
        public void BeginBatch() => _batch.Begin(Count);

        /// <summary>
        /// 结束一层批量修改：仍在嵌套中时只减少层级；到达最外层且期间发生过变化时，
        /// 数量变化则补发一次 OnCountChanged，随后补发一次 OnChanged(Reset)。
        /// </summary>
        /// <exception cref="InvalidOperationException">调用次数多于 BeginBatch（当前不在批量状态）。</exception>
        /// <remarks>若数量监听抛错，不再发送本轮 Reset。此时已退出批量状态。</remarks>
        public void EndBatch()
        {
            if (!_batch.End(out int startCount))
            {
                return;
            }

            if (Count != startCount)
            {
                _onCountChanged?.Trigger(Count);
            }
            _onChanged?.Trigger(BindableListChange<T>.Reset());
        }

        /// <summary>
        /// 配合 using 使用的批量作用域：即使中途抛异常，退出作用域时也会结束批量并补发合并通知
        /// </summary>
        /// <returns>释放时结束本层批量通知的句柄；不撤销作用域内已完成的数据修改。</returns>
        public IDisposable BeginBatchScope()
        {
            BeginBatch();
            return new BatchScope(EndBatch);
        }

        #endregion

        #region 集合操作

        /// <summary>
        /// 逐个添加序列中的元素（每个元素触发各自的 Add 通知）；大量添加建议配合 <see cref="BeginBatchScope"/> 合并通知。
        /// </summary>
        /// <param name="items">要添加的元素序列。</param>
        /// <exception cref="ArgumentNullException">items 为 null。</exception>
        public void AddRange(IEnumerable<T> items)
        {
            if (items == null)
            {
                throw new ArgumentNullException(nameof(items));
            }

            foreach (var item in items)
            {
                Add(item);
            }
        }

        /// <summary>
        /// 从后向前移除所有满足条件的元素并返回移除数量；通知回调缩短列表时，下一轮会收缩游标边界。
        /// </summary>
        /// <param name="match">匹配条件，不应修改列表结构，否则匹配后待移除的下标可能失效。</param>
        /// <returns>被移除的元素数量。</returns>
        /// <exception cref="ArgumentNullException">match 为 null。</exception>
        public int RemoveAll(Predicate<T> match)
        {
            if (match == null)
            {
                throw new ArgumentNullException(nameof(match));
            }

            var removedCount = 0;
            for (var i = Count - 1; i >= 0; i--)
            {
                // 回调里可能增删集合，收缩后把游标钳回边界，避免索引越界
                if (i >= Count)
                {
                    i = Count - 1;
                }
                if (i < 0)
                {
                    break;
                }

                if (!match(this[i]))
                {
                    continue;
                }

                RemoveAt(i);
                removedCount++;
            }
            return removedCount;
        }

        /// <summary>
        /// 尝试按下标取值；下标越界时返回 false 且 value 为 default。
        /// </summary>
        /// <param name="index">元素下标。</param>
        /// <param name="value">取到的值；失败时为 default。</param>
        /// <returns>下标在当前范围内时返回 true，负数或超出末尾时返回 false。</returns>
        public bool TryGet(int index, out T value)
        {
            if (index < 0 || index >= Count)
            {
                value = default;
                return false;
            }

            value = this[index];
            return true;
        }

        /// <summary>
        /// 把元素从 <paramref name="oldIndex"/> 移动到 <paramref name="newIndex"/>（目标下标必须已存在，不支持移动到末尾之后），
        /// 非批量时即使新旧下标相同也通知 OnMove 和 OnChanged(Move)。
        /// </summary>
        /// <param name="oldIndex">移动前下标。</param>
        /// <param name="newIndex">目标下标。</param>
        /// <exception cref="ArgumentOutOfRangeException">oldIndex 或 newIndex 越界。</exception>
        public void Move(int oldIndex, int newIndex) => MoveItem(oldIndex, newIndex);

        /// <summary>
        /// 移动实现：默认先移除再插入，只触发一次 Move 通知；派生类可重写为更高效的实现。
        /// </summary>
        /// <param name="oldIndex">移动前下标，必须已存在。</param>
        /// <param name="newIndex">移动后下标，必须在当前列表范围内。</param>
        /// <exception cref="ArgumentOutOfRangeException">oldIndex 或 newIndex 越界。</exception>
        protected virtual void MoveItem(int oldIndex, int newIndex)
        {
            if (oldIndex < 0 || oldIndex >= Count)
            {
                throw new ArgumentOutOfRangeException(nameof(oldIndex));
            }
            if (newIndex < 0 || newIndex >= Count)
            {
                throw new ArgumentOutOfRangeException(nameof(newIndex));
            }

            var item = this[oldIndex];
            // 直接调用基类方法，避免触发 Remove/Add 通知；整次移动只发一次 Move 通知
            base.RemoveItem(oldIndex);
            base.InsertItem(newIndex, item);
            NotifyMove(oldIndex, newIndex, item);
        }

        #endregion

        #region 变化通知

        /// <summary>
        /// 清空数据后触发 Clear 通知；本来为空时不触发 OnCountChanged。
        /// </summary>
        protected override void ClearItems()
        {
            var beforeCount = Count;
            base.ClearItems();
            NotifyClear(beforeCount);
        }

        /// <summary>
        /// 在指定位置插入数据后触发 Add 通知。
        /// </summary>
        /// <param name="index">从零开始的插入位置。等于当前数量时追加到末尾。</param>
        /// <param name="item">要插入的元素，原位置及后续元素依次后移。</param>
        /// <exception cref="ArgumentOutOfRangeException">index 小于 0 或大于当前数量。</exception>
        protected override void InsertItem(int index, T item)
        {
            base.InsertItem(index, item);
            NotifyAdd(index, item);
        }

        /// <summary>
        /// 移除指定位置的数据后触发 Remove 通知。
        /// </summary>
        /// <param name="index">从零开始的原位置。通知中保留此位置和移除前的元素。</param>
        /// <exception cref="ArgumentOutOfRangeException">index 不是已有元素的下标。</exception>
        protected override void RemoveItem(int index)
        {
            var beforeItem = this[index];
            base.RemoveItem(index);
            NotifyRemove(index, beforeItem);
        }

        /// <summary>
        /// 替换指定位置的数据后触发 Replace 通知，即使新旧值相等也不抑制通知（数量不变）。
        /// </summary>
        /// <param name="index">要覆盖的已有位置，从零开始。</param>
        /// <param name="newItem">要写入的元素，通知中会同时提供旧值和新值。</param>
        /// <exception cref="ArgumentOutOfRangeException">index 不是已有元素的下标。</exception>
        protected override void SetItem(int index, T newItem)
        {
            var oldItem = this[index];
            base.SetItem(index, newItem);
            NotifyReplace(index, oldItem, newItem);
        }

        /// <summary>将已完成的插入广播给操作、数量和统一变化监听。</summary>
        private void NotifyAdd(int index, T item)
        {
            if (_batch.TryDefer())
            {
                return;
            }

            _onAdd?.Trigger(index, item);
            _onCountChanged?.Trigger(Count);
            _onChanged?.Trigger(BindableListChange<T>.Add(index, item));
        }

        /// <summary>携带移除前的元素值，广播删除、数量和统一变化通知。</summary>
        private void NotifyRemove(int index, T item)
        {
            if (_batch.TryDefer())
            {
                return;
            }

            _onRemove?.Trigger(index, item);
            _onCountChanged?.Trigger(Count);
            _onChanged?.Trigger(BindableListChange<T>.Remove(index, item));
        }

        /// <summary>广播原位置的新旧值，不发送数量变化通知。</summary>
        private void NotifyReplace(int index, T oldItem, T newItem)
        {
            if (_batch.TryDefer())
            {
                return;
            }

            _onReplace?.Trigger(index, oldItem, newItem);
            _onChanged?.Trigger(BindableListChange<T>.Replace(index, oldItem, newItem));
        }

        /// <summary>将内部移除与插入合并为移动通知，不暴露中间操作。</summary>
        private void NotifyMove(int oldIndex, int newIndex, T item)
        {
            if (_batch.TryDefer())
            {
                return;
            }

            _onMove?.Trigger(oldIndex, newIndex, item);
            _onChanged?.Trigger(BindableListChange<T>.Move(oldIndex, newIndex, item));
        }

        /// <summary>广播清空结果，并根据操作前数量决定是否发送数量变化通知。</summary>
        private void NotifyClear(int beforeCount)
        {
            if (_batch.TryDefer())
            {
                return;
            }

            _onClear?.Trigger();
            if (beforeCount > 0)
            {
                // 本来为空时清空不改变数量，不触发 OnCountChanged
                _onCountChanged?.Trigger(Count);
            }
            _onChanged?.Trigger(BindableListChange<T>.Clear());
        }

        #endregion
    }
    /// <summary>
    /// <see cref="BindableList{T}"/> 的创建扩展。
    /// </summary>
    public static class BindableListExtensions
    {
        /// <summary>
        /// 用序列元素创建 BindableList（逐个添加）。
        /// </summary>
        /// <typeparam name="T">新列表保存的元素类型。</typeparam>
        /// <param name="self">初始元素序列。</param>
        /// <exception cref="ArgumentNullException">self 为 null。</exception>
        /// <returns>独立的列表。即使源是 List，也只复制元素，不共享列表存储。</returns>
        public static BindableList<T> ToBindableList<T>(this IEnumerable<T> self) => new(self);
    }
}
