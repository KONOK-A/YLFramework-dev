using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using YLFramework.Binding;
using YLFramework.Events;

namespace YLFramework.UI
{
    /// <summary>在 Canvas 上挂载的列表控件。在主线程设置数据并绘制，退出业务会话时调用 Clear。</summary>
    /// <remarks>
    /// 数据由调用方持有。实例由控件复用，重绘前执行本轮解绑动作。停用时保留展示关系，启用时重读。
    /// 绘制或清理中的换源、刷新在当前回调返回后合并处理。失败会撤销本轮绑定，多个错误合并抛出。
    /// </remarks>
    [DisallowMultipleComponent]
    [AddComponentMenu("YLFramework/UI/UI List")]
    public sealed partial class UIList : MonoBehaviour
    {
        [SerializeField] internal RectTransform content;
        [SerializeField] internal RectTransform itemPrefab;
        [SerializeField] internal ScrollRect scrollRect;
        [SerializeField] internal UIListMode mode;
        [SerializeField] internal UIListLayout layout;
        [SerializeField] internal UIListSelection selection;
        [SerializeField] internal Vector2 cellSize = new(100, 40);
        [SerializeField] internal Vector2 spacing;
        [SerializeField] internal RectOffset padding = new();
        [SerializeField] internal int columns = 1;
        [SerializeField] internal bool dynamicSize;
        [SerializeField] internal int buffer = 1;

        private Source _source;
        private IUnregister _subscription;
        private bool _isDestroyed;

        internal uint SourceVersion
        {
            get; private set;
        }

        /// <summary>当前源中的数据量，无绑定时为零。停用期间展示可能尚未更新。</summary>
        public int Count => _source?.Count ?? 0;

        /// <summary>当前借出的实例数，包括缓冲范围和临时隐藏的实例。</summary>
        public int ActiveCount => _rows.Count;

        /// <summary>当前池中等待复用的实例数。</summary>
        public int IdleCount => _pool?.CurStoreCount ?? 0;

        /// <summary>本控件累计创建的实例数，包括已淘汰的实例。</summary>
        public int CreatedCount
        {
            get; private set;
        }

        /// <summary>切换到手动数据并解除旧订阅。空集合回收全部条目。</summary>
        /// <typeparam name="T">单项数据类型。</typeparam>
        /// <param name="source">非空的借用列表。修改后由调用方显式刷新。</param>
        /// <param name="draw">非空同步绘制方法，参数为本轮绑定和对应数据。</param>
        /// <param name="getKey">默认按位置选择。可传只读函数返回非空且唯一的稳定标识，保留选择和滚动锚点。</param>
        /// <exception cref="ArgumentNullException">数据或绘制方法为 null。</exception>
        /// <exception cref="InvalidOperationException">配置有误、标识为空或重复。</exception>
        /// <exception cref="ObjectDisposedException">列表已销毁。</exception>
        public void Refresh<T>(IReadOnlyList<T> source, Action<UIListItem, T> draw, Func<T, string> getKey = null)
        {
            SetSource(new Source<T>(source, draw, getKey, observe: false));
        }

        /// <summary>切换数据并监听集合变化。重复绑定只保留本次订阅，空集合仍可继续添加。</summary>
        /// <typeparam name="T">单项数据类型。</typeparam>
        /// <param name="source">非空集合，主线程修改。批量操作结束后整体更新。</param>
        /// <param name="draw">非空同步绘制方法，参数为本轮绑定和对应数据。</param>
        /// <param name="getKey">默认按位置选择。可传只读函数返回非空且唯一的稳定标识，保留选择和滚动锚点。</param>
        /// <exception cref="ArgumentNullException">数据或绘制方法为 null。</exception>
        /// <exception cref="InvalidOperationException">配置有误、标识为空或重复。</exception>
        /// <exception cref="ObjectDisposedException">列表已销毁。</exception>
        public void Bind<T>(BindableList<T> source, Action<UIListItem, T> draw, Func<T, string> getKey = null)
        {
            SetSource(new Source<T>(source, draw, getKey, observe: true));
        }

        /// <summary>重读当前源并重绘展示范围。保留已有订阅，没有绑定时忽略。</summary>
        /// <exception cref="InvalidOperationException">标识为空或重复。</exception>
        public void Refresh()
        {
            if (_source != null)
            {
                RequestUpdate(0, int.MaxValue);
            }
        }

        /// <summary>重读指定数据，展示中的条目会重绘。改变集合结构后改用整体刷新。</summary>
        /// <param name="index">从零开始的下标。</param>
        /// <returns>有效下标返回 true。越界时不操作，返回 false。</returns>
        /// <exception cref="InvalidOperationException">标识为空或重复。</exception>
        public bool RefreshItem(int index)
        {
            if (index < 0 || index >= Count)
            {
                return false;
            }

            RequestUpdate(index, index);
            return true;
        }

        /// <summary>解除订阅、放开数据、取消定位和选择并回收全部条目。不修改外部集合，可重复调用。</summary>
        /// <remarks>解绑出错时继续清理其余实例，然后抛出原错误或汇总错误。</remarks>
        public void Clear()
        {
            Detach();
            _source = null;
            SourceVersion++;
            _targetIndex = -1;
            ClearSelectionState();
            _keys.Clear();
            _indices.Clear();
            RequestUpdate(0, int.MaxValue);
        }

        private void SetSource(Source source)
        {
            if (_isDestroyed)
            {
                throw new ObjectDisposedException(nameof(UIList));
            }
            var error = GetConfigurationError();
            if (error != null)
            {
                throw new InvalidOperationException(error);
            }

            // 停用时可以按标识预选，尚未生成展示快照也要保留选择。
            bool keepSelectedKeys = source.HasKeys && _source?.HasKeys == true;
            Detach();
            SourceVersion++;
            _source = source;
            _targetIndex = -1;
            if (!keepSelectedKeys)
            {
                ClearSelectionState();
            }
            if (isActiveAndEnabled)
            {
                _subscription = source.Subscribe(this);
            }
            Refresh();
        }

        private void Detach()
        {
            DetachScroll();
            var prior = _subscription;
            _subscription = null;
            prior?.Unregister();
        }

        private void OnEnable()
        {
            if (_source != null)
            {
                _subscription ??= _source.Subscribe(this);
                Refresh();
            }
        }

        private void OnDisable()
        {
            Detach();
            _targetIndex = -1;
            if (_isUpdating && _source != null)
            {
                // 回调返回前可能继续修改集合。已暂停订阅，不能再用原来的绘制范围。
                RequestUpdate(0, int.MaxValue);
            }
        }

        private void OnDestroy()
        {
            _isDestroyed = true;
            Clear();
        }

        private abstract class Source
        {
            internal abstract int Count
            {
                get;
            }
            internal abstract bool HasKeys
            {
                get;
            }
            internal abstract string Key(int index);
            internal abstract void Draw(UIListItem item);
            internal abstract IUnregister Subscribe(UIList owner);
        }

        private sealed class Source<T> : Source
        {
            private readonly IReadOnlyList<T> _items;
            private readonly Action<UIListItem, T> _draw;
            private readonly Func<T, string> _getKey;
            private readonly BindableList<T> _observed;

            internal Source(IReadOnlyList<T> source, Action<UIListItem, T> draw, Func<T, string> getKey, bool observe)
            {
                _items = source ?? throw new ArgumentNullException(nameof(source));
                _draw = draw ?? throw new ArgumentNullException(nameof(draw));
                _getKey = getKey;
                _observed = observe ? (BindableList<T>)source : null;
            }

            internal override int Count => _items.Count;
            internal override bool HasKeys => _getKey != null;
            internal override string Key(int index) => _getKey(_items[index]);
            internal override void Draw(UIListItem item) => _draw(item, _items[item.Index]);

            internal override IUnregister Subscribe(UIList owner)
            {
                if (_observed == null)
                {
                    return null;
                }

                // 已开始的派发快照不会因注销而撤回。再次启用或 A → B → A 时也须匹配本次订阅。
                IUnregister subscription = null;
                subscription = _observed.OnChanged.Register(change =>
                {
                    if (owner && owner._subscription == subscription)
                    {
                        owner.HandleChange(change.ChangeType, change.Index, change.NewIndex);
                    }
                });
                return subscription;
            }
        }

        private void HandleChange(BindableCollectionChangeType change, int index, int newIndex)
        {
            int delta = Count - _metrics.Count;
            switch (change)
            {
                case BindableCollectionChangeType.Add when delta == 1:
                case BindableCollectionChangeType.Remove when delta == -1:
                    RequestUpdate(index, int.MaxValue);
                    break;
                case BindableCollectionChangeType.Replace when delta == 0:
                    RequestUpdate(index, index);
                    break;
                case BindableCollectionChangeType.Move when delta == 0:
                    RequestUpdate(Math.Min(index, newIndex), Math.Max(index, newIndex));
                    break;
                default:
                    Refresh();
                    break;
            }
        }
    }
}
