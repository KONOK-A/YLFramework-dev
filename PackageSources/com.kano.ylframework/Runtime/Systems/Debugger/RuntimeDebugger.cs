#if UNITY_EDITOR || DEVELOPMENT_BUILD
using UnityEngine;
using YLFramework.Singletons;
#endif

namespace YLFramework.Diagnostics
{
    /// <summary>在播放时显式启用的运行时诊断窗口。通过 <see cref="TryEnable"/> 获取本次启用的控制权。</summary>
    /// <remarks>
    /// 从 Unity 主线程使用。窗口跨场景，借用现有日志和资源服务。手动采集 UI 时只读已有场景根与窗口，
    /// 不保留业务对象，也不将 UI 快照写入报告。启用者在不再需要时调用
    /// <see cref="Disable"/>。宿主停用、销毁或退出后旧实例失效，不会控制下次启用的窗口。
    /// 仅 Editor 播放模式与 Development Build 提供诊断功能。
    /// </remarks>
    public sealed class RuntimeDebugger
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private static RuntimeDebugger _active;

        internal DebuggerWindow Window { get; private set; }

        static RuntimeDebugger() => SingletonSessionState.RegisterSessionReset(ResetSession);

        private static void ResetSession() => _active?.Disable();
#endif

        private RuntimeDebugger()
        {
        }

        /// <summary>当前是否已启用调试器。读取不创建窗口或启用日志。</summary>
        public static bool IsEnabled
        {
            get
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                return _active != null;
#else
                return false;
#endif
            }
        }

        /// <summary>当前诊断面板是否已显示。隐藏时的快捷恢复按钮不计入面板。</summary>
        public static bool IsVisible
        {
            get
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                return _active != null && _active.Window.IsVisible;
#else
                return false;
#endif
            }
        }

        /// <summary>在当前播放会话创建隐藏的诊断窗口，并开始观察已启用的日志会话。</summary>
        /// <param name="debugger">成功时为新窗口的控制实例，拒绝启用时为 null。</param>
        /// <returns>创建成功返回 true。已启用、未进入播放、正在退出或非开发版 Player 返回 false。</returns>
        /// <remarks>不补录订阅前的日志。创建过程中发生异常时先释放自有状态，再向调用者传播异常。</remarks>
        public static bool TryEnable(out RuntimeDebugger debugger)
        {
            debugger = null;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (_active != null || !SingletonSessionState.CanRunExecution)
            {
                return false;
            }

            var host = new GameObject("YLFramework.Diagnostics.RuntimeDebugger");
            try
            {
                Object.DontDestroyOnLoad(host);
                var window = host.AddComponent<DebuggerWindow>();
                var owner = new RuntimeDebugger { Window = window };
                window.Initialize(owner);
                _active = owner;
                debugger = owner;
                return true;
            }
            catch
            {
                Object.Destroy(host);
                throw;
            }
#else
            return false;
#endif
        }

        /// <summary>显示本次启用的窗口。重复调用或实例失效时无操作。</summary>
        public void Show()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (_active == this)
            {
                Window.SetVisible(true);
            }
#endif
        }

        /// <summary>隐藏窗口并取消未确认的分享。继续观察日志，保留已有资源和 UI 快照，不重新采集。</summary>
        public void Hide()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (_active == this)
            {
                Window.SetVisible(false);
            }
#endif
        }

        /// <summary>显示或隐藏本次启用的窗口，旧实例无操作。</summary>
        public void Toggle()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (_active == this)
            {
                Window.SetVisible(!Window.IsVisible);
            }
#endif
        }

        /// <summary>释放本次订阅、历史和窗口，保留应用的日志与资源服务。可重复调用。</summary>
        public void Disable()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (_active != this)
            {
                return;
            }

            _active = null;
            var window = Window;
            Window = null;
            window.Release();
            if (window)
            {
                Object.Destroy(window.gameObject);
            }
#endif
        }
    }
}
