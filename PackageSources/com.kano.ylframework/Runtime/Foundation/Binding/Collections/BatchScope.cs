using System;

namespace YLFramework.Binding
{
    /// <summary>集合只共享通知的延迟状态，具体事件与顺序由各集合决定。</summary>
    internal struct BatchState
    {
        private int _depth;
        private int _startCount;
        private bool _hasDeferredChanges;

        internal bool IsActive => _depth > 0;

        internal void Begin(int count)
        {
            if (_depth == 0)
            {
                _startCount = count;
            }
            _depth++;
        }

        internal bool TryDefer()
        {
            if (!IsActive)
            {
                return false;
            }
            _hasDeferredChanges = true;
            return true;
        }

        /// <summary>只在最外层有修改时通知。先结束本轮，允许通知回调独立开始新一轮。</summary>
        internal bool End(out int startCount)
        {
            if (!IsActive)
            {
                throw new InvalidOperationException("EndBatch 调用次数多于 BeginBatch。");
            }

            startCount = _startCount;
            _depth--;
            if (IsActive || !_hasDeferredChanges)
            {
                return false;
            }
            _hasDeferredChanges = false;
            return true;
        }
    }

    /// <summary>
    /// 一次性批量作用域：Dispose 时结束批量，重复 Dispose 安全
    /// </summary>
    internal sealed class BatchScope : IDisposable
    {
        private Action _end;

        /// <summary>保存结束批量通知的回调；null 表示释放时无需执行动作。</summary>
        public BatchScope(Action end)
        {
            _end = end;
        }

        /// <summary>先消费结束回调再执行，使重入或重复释放不重复结束批量；回调异常直接向上传播。</summary>
        public void Dispose()
        {
            var end = _end;
            _end = null;
            end?.Invoke();
        }
    }
}
