using System;
using System.Collections.Generic;
using YLFramework.Pooling;

namespace YLFramework.Tables
{
    /// <summary>为同一个键按添加顺序保留多条数据，允许重复项。</summary>
    /// <typeparam name="TKey">非空的索引键类型，允许空字符串。</typeparam>
    /// <typeparam name="TDataItem">由业务持有的数据项类型。</typeparam>
    /// <remarks>
    /// <para>Add 和 Remove 都会重新计算键。更换键前应按原键移除全部相关项，改值后再添加，否则旧索引仍保留这些项。</para>
    /// <para>选择器中的嵌套操作会先完成。若选择器释放了索引，外层操作在选择器返回后会抛出 <see cref="ObjectDisposedException"/>。</para>
    /// <para>请串行使用。创建者负责调用 Dispose 归还内部容器，数据项本身不会随容器释放。</para>
    /// </remarks>
    public class TableIndex<TKey, TDataItem> : IDisposable
    {
        private Dictionary<TKey, List<TDataItem>> _index;

        private readonly Func<TDataItem, TKey> _getKeyByDataItem;

        private bool _isDisposed;

        /// <summary>借用字典并创建空索引。</summary>
        /// <param name="keyGetterByDataItem">每次增删时从数据项计算非空键的函数。</param>
        /// <exception cref="ArgumentNullException">键选择器为 null。</exception>
        public TableIndex(Func<TDataItem, TKey> keyGetterByDataItem)
        {
            _getKeyByDataItem = keyGetterByDataItem ??
                                throw new ArgumentNullException(nameof(keyGetterByDataItem));
            _index = DictionaryPool<TKey, List<TDataItem>>.Allocate();
        }

        /// <summary>当前拥有数据项的不同键数，重复项不增加该值。</summary>
        /// <exception cref="ObjectDisposedException">索引已释放。</exception>
        public int KeyCount
        {
            get
            {
                ThrowIfDisposed();
                return _index.Count;
            }
        }

        /// <summary>检查键是否仍有关联的数据项。</summary>
        /// <param name="key">要查询的非空键。</param>
        /// <returns>索引中存在该键时为 true。</returns>
        /// <exception cref="ArgumentNullException">查询键为 null。</exception>
        /// <exception cref="ObjectDisposedException">索引已释放。</exception>
        public bool ContainsKey(TKey key)
        {
            ThrowIfDisposed();
            ThrowIfKeyNull(key);
            return _index.ContainsKey(key);
        }

        /// <summary>取得当前所有键的浅拷贝，不保证顺序。</summary>
        /// <returns>键数组，无数据时为空数组。索引清空或释放后仍可使用。</returns>
        /// <exception cref="ObjectDisposedException">索引已释放。</exception>
        public TKey[] GetKeys()
        {
            ThrowIfDisposed();
            if (_index.Count == 0)
            {
                return Array.Empty<TKey>();
            }

            var keys = new TKey[_index.Count];
            _index.Keys.CopyTo(keys, 0);
            return keys;
        }

        /// <summary>
        /// 添加数据项：按键追加到对应列表；键不存在时从 <see cref="ListPool{T}"/> 租用新列表。
        /// 允许同一个键下存在重复数据项。
        /// </summary>
        /// <param name="dataItem">要添加的数据项。</param>
        /// <exception cref="ObjectDisposedException">索引已释放（含键选择器内释放的情况）。</exception>
        /// <exception cref="ArgumentNullException">键选择器返回了 null 键。</exception>
        public void Add(TDataItem dataItem)
        {
            ThrowIfDisposed();

            var key = _getKeyByDataItem(dataItem);

            // keySelector 是用户委托，可能在执行期间 Dispose 索引；返回后必须重新校验，避免继续访问已归还的字典。
            ThrowIfDisposed();
            ThrowIfKeyNull(key);

            if (_index.TryGetValue(key, out var list))
            {
                list.Add(dataItem);
                return;
            }

            // 字典接收键之前，新列表仍由本次调用负责。即使后续计算键哈希时抛错也要归还。
            list = ListPool<TDataItem>.Allocate();
            try
            {
                list.Add(dataItem);
                _index.Add(key, list);
            }
            catch
            {
                list.RecycleToPool();
                throw;
            }
        }

        /// <summary>
        /// 移除数据项：只移除该键下第一个匹配项（与 List.Remove 一致）。
        /// 键或数据项不存在时静默返回 false、不抛异常；
        /// 移除后列表为空会立即删除该键并把列表归还 <see cref="ListPool{T}"/>。
        /// </summary>
        /// <param name="dataItem">要移除的数据项。</param>
        /// <returns>实际移除成功返回 true；键或项不存在返回 false。</returns>
        /// <exception cref="ObjectDisposedException">索引已释放（含键选择器内释放的情况）。</exception>
        /// <exception cref="ArgumentNullException">键选择器返回了 null 键。</exception>
        public bool Remove(TDataItem dataItem)
        {
            ThrowIfDisposed();

            var key = _getKeyByDataItem(dataItem);

            // 键选择器执行期间索引可能已被 Dispose，返回后重新校验。
            ThrowIfDisposed();
            ThrowIfKeyNull(key);

            if (!_index.TryGetValue(key, out var list))
            {
                return false;
            }

            if (!list.Remove(dataItem))
            {
                return false;
            }

            if (list.Count == 0)
            {
                // 空列表不再保留：及时移除空 key，并把列表归还 ListPool，避免空 key 残留与池泄漏。
                _index.Remove(key);
                list.RecycleToPool();
            }

            return true;
        }

        /// <summary>按添加顺序复制指定键的全部数据，保留重复项。</summary>
        /// <param name="key">要查询的非空键。</param>
        /// <returns>立即生成的浅拷贝，未命中时为空数组。清空或释放索引不影响结果，引用类型元素仍由业务持有。</returns>
        /// <exception cref="ArgumentNullException">查询键为 null。</exception>
        /// <exception cref="ObjectDisposedException">索引已释放。</exception>
        public IEnumerable<TDataItem> Get(TKey key)
        {
            ThrowIfDisposed();
            ThrowIfKeyNull(key);
            return _index.TryGetValue(key, out var items) ? items.ToArray() : Array.Empty<TDataItem>();
        }

        /// <summary>用查询结果覆盖调用方的列表，未命中也会清空列表。</summary>
        /// <param name="key">要查询的非空键。</param>
        /// <param name="destination">调用方提供的可复用列表，复制后保留添加顺序和重复项。</param>
        /// <returns>写入的项数，未命中时为 0。</returns>
        /// <remarks>参数校验或查找抛错时，原列表内容保持不变。</remarks>
        /// <exception cref="ArgumentNullException">查询键或目标列表为 null。</exception>
        /// <exception cref="ObjectDisposedException">索引已释放。</exception>
        public int CopyTo(TKey key, List<TDataItem> destination)
        {
            ThrowIfDisposed();
            ThrowIfKeyNull(key);
            if (destination == null)
            {
                throw new ArgumentNullException(nameof(destination));
            }

            _index.TryGetValue(key, out var items);
            destination.Clear();
            if (items != null)
            {
                destination.AddRange(items);
            }
            return destination.Count;
        }

        /// <summary>
        /// 清空所有索引数据：先把全部内部列表归还 <see cref="ListPool{T}"/>，再清空字典。
        /// 清空后索引可以继续使用；可重复调用，不会重复回收。
        /// </summary>
        /// <exception cref="ObjectDisposedException">索引已释放。</exception>
        public void Clear()
        {
            ThrowIfDisposed();

            foreach (var value in _index.Values)
            {
                value.RecycleToPool();
            }

            _index.Clear();
        }

        /// <summary>
        /// 释放索引：归还全部内部列表与字典，并置为不可用状态。
        /// 幂等，可重复调用；释放后所有查询和修改操作都会抛 <see cref="ObjectDisposedException"/>。
        /// </summary>
        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;

            foreach (var value in _index.Values)
            {
                value.RecycleToPool();
            }

            // DictionaryPool.Recycle 会先清空字典再入池。
            _index.RecycleToPool();
            _index = null;
        }

        /// <summary>拒绝访问已归还内部字典的索引，防止继续使用池中可能被他人借走的容器。</summary>
        private void ThrowIfDisposed()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(TableIndex<TKey, TDataItem>));
            }
        }

        /// <summary>在访问字典前拒绝 null 键，为键选择器或查询参数提供统一错误上下文。</summary>
        private static void ThrowIfKeyNull(TKey key)
        {
            if (key == null)
            {
                throw new ArgumentNullException(nameof(key), "TableIndex 不支持 null 键，请保证键选择器返回非空键。");
            }
        }
    }
}
