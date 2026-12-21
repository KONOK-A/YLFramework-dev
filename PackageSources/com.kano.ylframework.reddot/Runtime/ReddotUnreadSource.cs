using System;

namespace YLFramework.RedDots
{
    /// <summary>在主线程跟踪单个内容版本的未读贡献，由 <see cref="ReddotReadState.BindUnreadSource"/> 创建。</summary>
    /// <remarks>重置或切换会话后须重新绑定，旧凭据不会自动登记新来源。</remarks>
    public sealed class ReddotUnreadSource : IDisposable
    {
        private ReddotReadState _state;
        internal readonly ReddotSource Source;
        internal readonly string Key;
        internal string Version;

        internal ReddotUnreadSource(ReddotReadState state, ReddotSource source, string key, string version)
        {
            _state = state;
            Source = source;
            Key = key;
            Version = version;
        }

        /// <summary>切换绑定正在观察的版本，按已有确认重新计算贡献，不会把新版本标记为已读。</summary>
        /// <param name="version">精确版本标识，区分大小写并保留首尾空白。</param>
        /// <remarks>版本与来源值提交后才通知观察者，通知抛错不回滚。</remarks>
        /// <exception cref="ArgumentException">版本为 null、空串或纯空白。</exception>
        /// <exception cref="ObjectDisposedException">绑定已释放，或已因重置或会话结束而失效。</exception>
        /// <exception cref="OverflowException">新贡献使聚合溢出，版本和数值保持原状。</exception>
        public void SetVersion(string version)
        {
            ReddotReadState.RequireText(version, nameof(version));
            if (_state == null || !Source.IsCurrent)
            {
                throw new ObjectDisposedException(nameof(ReddotUnreadSource));
            }
            using var batch = ReddotManager.BeginBatch();
            Source.SetValue(_state.IsRead(Key, version) ? 0 : 1);
            Version = version;
        }

        /// <summary>解除本次绑定并撤销其贡献。可重复调用，旧凭据不会移除同名的新来源。</summary>
        public void Dispose()
        {
            var state = _state;
            if (state == null)
            {
                return;
            }
            _state = null;
            state.Unbind(this);
            Source.Dispose();
        }
    }
}
