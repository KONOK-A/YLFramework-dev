using UnityEngine;
using UnityEngine.Events;

namespace YLFramework.Timing
{
    /// <summary>可在 Inspector 配置的计时组件，每次启用开始新一轮等待，停用组件或宿主时取消本轮。</summary>
    /// <remarks>到期调用 <see cref="onCompleted"/>，取消或调度器失效时调用 <see cref="onAborted"/>。
    /// 到期回调抛错不会再触发中断事件。</remarks>
    public class TimerObject : MonoBehaviour
    {
        /// <summary>每次启用时登记的等待秒数，须为有限非负值；修改不影响已经登记的本轮。</summary>
        [Tooltip("延迟时间")]
        public float delay = 2;

        /// <summary>是否使用 Unscaled 秒域；仅在启动本轮时读取。</summary>
        [Tooltip("忽略时间缩放")]
        public bool ignoreTimeScale = true;

        /// <summary>本轮正常到期时同步调用的事件，异常交由调度器报告。</summary>
        [Tooltip("事件回调")]
        public UnityEvent onCompleted;

        /// <summary>本轮被取消或所属调度器失效时同步调用的事件；正常完成和故障不触发。</summary>
        [Tooltip("中断回调")]
        public UnityEvent onAborted;

        private ReusableTimer _timer;
        private TimerHandle _current;
        private System.Action _onAction;
        private System.Action<TimerCancellationReason> _onCancelled;
        private bool _isDestroyed;

        /// <summary>复用本组件的存储启动新一轮等待，并绑定 GameObject 的停用取消边界。</summary>
        private void OnEnable()
        {
            if (_isDestroyed)
            {
                return;
            }

            _timer ??= new ReusableTimer();
            _onAction ??= OnAction;
            _onCancelled ??= OnCancelled;
            _current = _timer.Start(delay, _onAction,
                ignoreTimeScale ? TimerClock.Unscaled : TimerClock.Scaled, _onCancelled);
            _current.BindTo(gameObject);
        }

        private void OnAction()
        {
            onCompleted?.Invoke();
        }

        private void OnCancelled(TimerCancellationReason reason)
        {
            onAborted?.Invoke();
        }

        /// <summary>组件或 GameObject 停用时取消当前责任，不暂停或自动保留本轮。</summary>
        private void OnDisable() => _current.Cancel();

        /// <summary>先禁止再次启用启动，再关闭复用槽并清空本组件持有的句柄与回调引用。</summary>
        private void OnDestroy()
        {
            _isDestroyed = true;
            _timer?.Dispose();
            _timer = null;
            _current = default;
            _onAction = null;
            _onCancelled = null;
        }

    }
}
