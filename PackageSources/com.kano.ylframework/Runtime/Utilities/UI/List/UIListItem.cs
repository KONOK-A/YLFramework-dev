using System;
using System.Collections.Generic;
using UnityEngine;
using YLFramework.Events;

namespace YLFramework.UI
{
    /// <summary>绘制回调收到的单次绑定。仅在主线程访问，重绑或回收后失效。</summary>
    public readonly struct UIListItem
    {
        private readonly UIListRow _row;
        private readonly ulong _version;

        internal UIListItem(UIListRow row, int index)
        {
            _row = row;
            _version = row.Version;
            Index = index;
        }

        /// <summary>绘制时从零开始的数据下标。失效后不得用它操作新数据。</summary>
        public int Index
        {
            get;
        }

        /// <summary>该实例仍属于本轮绑定时为 true。异步完成时在写入前检查。</summary>
        public bool IsCurrent => _row != null && _row.Version == _version && _row.IsCurrent;

        /// <summary>借用的实例根，失效时返回 null。解绑需要使用的组件应在绘制时保存。</summary>
        public RectTransform View => IsCurrent ? _row.View : null;

        /// <summary>当前数据是否选中，失效后返回 false。</summary>
        public bool IsSelected => IsCurrent && _row.Owner.IsSelected(Index);

        /// <summary>登记一次解绑动作。重新绘制、回收或销毁前先失效再依次清理，过期时立即执行。</summary>
        /// <param name="cleanup">非空同步动作，如移除按钮监听、取消加载或归还租约。</param>
        /// <remarks>按登记顺序逐个调用。某项失败仍执行其余动作，本次清理结束后传播错误，不自动重试。</remarks>
        /// <exception cref="ArgumentNullException">清理动作为 null。</exception>
        public void OnUnbind(Action cleanup)
        {
            if (cleanup == null)
            {
                throw new ArgumentNullException(nameof(cleanup));
            }

            if (IsCurrent)
            {
                _row.Register(cleanup);
            }
            else
            {
                cleanup();
            }
        }
    }

    internal sealed class UIListRow
    {
        internal readonly RectTransform View;
        internal readonly UIList Owner;
        private List<Action> _cleanup;
        private uint _sourceVersion;
        private bool _isBound;

        internal ulong Version
        {
            get; private set;
        }
        internal bool IsCurrent => _isBound && View && Owner && _sourceVersion == Owner.SourceVersion;
        internal int PressCount
        {
            get; set;
        }
        // 失焦回调与点击回调都可能在一次输入派发内改写数据。只记录帧号，不保留指针或事件系统引用。
        internal int HitFrame = -1;
        internal int InvalidHitFrame = -1;
        internal int ReleasedFrame = -1;

        internal bool WasSelected
        {
            get; private set;
        }

        internal UIListRow(UIList owner, RectTransform view)
        {
            Owner = owner;
            View = view;
        }

        internal UIListItem Begin(int index)
        {
            _sourceVersion = Owner.SourceVersion;
            _isBound = true;
            Version++;
            WasSelected = Owner.IsRowSelected(index);
            return new UIListItem(this, index);
        }

        internal void Register(Action cleanup)
        {
            (_cleanup ??= new List<Action>()).Add(cleanup);
        }

        internal void Unbind()
        {
            _isBound = false;
            if (_cleanup == null)
            {
                return;
            }

            // 旧轮次已失效，迟到的清理会直接执行。重新绘制由列表延后，可复用这份回调列表。
            List<Exception> errors = null;
            foreach (var release in _cleanup)
            {
                try
                {
                    release();
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
            }
            _cleanup.Clear();
            SubscriptionCleanup.ThrowErrors(errors);
        }
    }
}
