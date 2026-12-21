using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.ResourceManagement.AsyncOperations;
using YLFramework.Singletons;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace YLFramework.Localization
{
    /// <summary>在 Unity 主线程集中管理一组本地化订阅，不接管官方语言设置、表或业务数据。</summary>
    /// <remarks>创建者须将会话保留到异步内容使用完毕，再在创建线程释放。手动会话可分别交付已就绪的绑定，
    /// 需要文字和资产全部就绪后再显示时使用 <see cref="LocalizationGroup"/> 或独立的类型化组件。</remarks>
    public sealed class LocalizationSession : IDisposable
    {
        private static readonly HashSet<LocalizationSession> _sessions = new HashSet<LocalizationSession>();
        private static bool _isClosing;
        private readonly SynchronizationContext _context;
        private readonly int _threadId;
        private readonly List<ILocalizationBinding> _bindings = new List<ILocalizationBinding>();
        private readonly List<LocalizedString> _retiredReferences = new List<LocalizedString>();
        private AsyncOperationHandle<LocalizationSettings> _initialization;
        private bool _isInitialized;
        private int _configurationDepth;
        private bool _isLocaleRefreshPending;
        private bool _isChangeNotificationPosted;
        private bool _isReferenceCleanupPosted;
        private Locale _locale;
        private Exception _error;

        internal bool DeferDelivery
        {
            get; set;
        }
        internal bool IsConfiguring => _configurationDepth != 0;
        private bool CanRefreshNewBinding => _isInitialized && !_isLocaleRefreshPending && !IsConfiguring;
        internal event Action Changed;

        /// <summary>是否已开始释放。为 true 时拒绝新绑定，旧引用的延迟清理可能尚未结束。</summary>
        public bool IsDisposed
        {
            get; private set;
        }

        /// <summary>初始化或当前绑定的第一个失败；失败不会被伪装成就绪。</summary>
        public Exception Error
        {
            get
            {
                if (_error != null)
                {
                    return _error;
                }
                foreach (var binding in _bindings)
                {
                    if (!binding.IsDisposed && binding.Error != null)
                    {
                        return binding.Error;
                    }
                }
                return null;
            }
        }

        /// <summary>官方初始化和所有有效绑定均已就绪，且没有待处理的语言刷新或错误。显示回调可能尚未执行。</summary>
        public bool IsReady
        {
            get
            {
                if (IsDisposed || _isLocaleRefreshPending || !_isInitialized || Error != null)
                {
                    return false;
                }
                foreach (var binding in _bindings)
                {
                    if (!binding.IsDisposed && !binding.IsReady)
                    {
                        return false;
                    }
                }
                return true;
            }
        }

        static LocalizationSession()
        {
            SingletonSessionState.RegisterSessionReset(CloseSessions);
            Application.quitting += CloseSessions;
#if UNITY_EDITOR
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingPlayMode || state == PlayModeStateChange.ExitingEditMode)
                {
                    CloseSessions();
                }
            };
#endif
        }

        /// <summary>在 Unity 主线程创建；项目必须已显式配置官方 Localization Settings。</summary>
        /// <remarks>初始化未结束时可以先登记绑定。初始化失败通过 <see cref="Error"/> 报告。</remarks>
        /// <exception cref="InvalidOperationException">正在关闭会话、应用退出中、当前没有同步上下文或尚未配置官方设置。</exception>
        public LocalizationSession()
        {
            if (_isClosing || SingletonSessionState.IsApplicationQuitting)
            {
                throw new InvalidOperationException("Localization sessions are closing.");
            }
            _context = SynchronizationContext.Current
                ?? throw new InvalidOperationException("Create localization sessions on the Unity main thread.");
            _threadId = Thread.CurrentThread.ManagedThreadId;
            if (!LocalizationSettings.HasSettings)
            {
                throw new InvalidOperationException("Configure Unity Localization Settings before creating a session.");
            }
            _sessions.Add(this);
            LocalizationSettings.SelectedLocaleChanged += HandleLocaleChanged;
            try
            {
                _initialization = LocalizationSettings.InitializationOperation;
                if (_initialization.IsDone)
                {
                    HandleInitialized(_initialization);
                }
                else
                {
                    _initialization.Completed += HandleInitialized;
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>复制引用模板，先配置局部变量，再激活官方字符串订阅。</summary>
        /// <param name="reference">已选择字符串表项的官方模板，保留语言覆盖、回退设置、参数及已有变量。</param>
        /// <param name="apply">在主线程接收格式化结果，缺译遵循官方策略，可能收到空文本。</param>
        /// <param name="configure">可选的同步配置回调。此处可先绑定变量，配置抛错会尝试释放本次绑定并传播异常。</param>
        /// <returns>本次独立绑定，可单独释放，也会随会话清理。加载、格式化或交付失败可查看绑定的 Error。</returns>
        /// <exception cref="ArgumentNullException">模板或交付回调为 null。</exception>
        /// <exception cref="ArgumentException">模板未选择表项。</exception>
        /// <exception cref="ObjectDisposedException">会话已释放。</exception>
        /// <exception cref="InvalidOperationException">未在会话创建线程调用。</exception>
        public LocalizedStringBinding BindString(LocalizedString reference, Action<string> apply,
            Action<LocalizedStringBinding> configure = null)
        {
            CheckActive();
            var binding = new LocalizedStringBinding(this, reference, apply);
            _bindings.Add(binding);
            try
            {
                configure?.Invoke(binding);
                CheckActive();
                if (CanRefreshNewBinding)
                {
                    binding.Refresh(_locale);
                }
                return binding;
            }
            catch
            {
                binding.Dispose();
                throw;
            }
        }

        /// <summary>绑定类型化官方资产引用；本会话只归还自己持有的句柄引用。</summary>
        /// <typeparam name="T">资产表项应提供的 Unity 资产类型。</typeparam>
        /// <param name="reference">已选择资产表项的模板。优先使用模板指定的语言，回退按模板设置处理。</param>
        /// <param name="apply">在主线程接收借用资产的回调。绑定在回调结束后归还旧显示引用，即使回调抛错也会归还。
        /// 解除绑定时归还当前显示引用。</param>
        /// <returns>可提前解除本次绑定的句柄。加载或交付失败通过 <see cref="Error"/> 报告。</returns>
        /// <exception cref="ArgumentNullException">模板或交付回调为 null。</exception>
        /// <exception cref="ArgumentException">模板未选择资产表项。</exception>
        /// <exception cref="ObjectDisposedException">会话已释放。</exception>
        /// <exception cref="InvalidOperationException">未在会话创建线程调用。</exception>
        public IDisposable BindAsset<T>(LocalizedAsset<T> reference, Action<T> apply) where T : UnityEngine.Object
        {
            CheckActive();
            var binding = new LocalizedAssetBinding<T>(this, reference, apply);
            _bindings.Add(binding);
            if (CanRefreshNewBinding)
            {
                binding.Refresh(_locale);
            }
            return binding;
        }

        /// <summary>按当前语言重新请求所有有效绑定。初始化未成功或仍在配置时直接返回，不重启官方初始化。</summary>
        /// <exception cref="ObjectDisposedException">会话已释放。</exception>
        /// <exception cref="InvalidOperationException">未在会话创建线程调用。</exception>
        public void Refresh()
        {
            CheckActive();
            if (!_isInitialized || IsConfiguring)
            {
                return;
            }
            _error = null;
            foreach (var binding in _bindings.ToArray())
            {
                if (!binding.IsDisposed)
                {
                    binding.Refresh(_locale);
                }
            }
            NotifyChanged();
        }

        internal void BeginConfiguration()
        {
            CheckActive();
            _configurationDepth++;
        }

        internal void EndConfiguration()
        {
            CheckActive();
            if (_configurationDepth == 0)
            {
                throw new InvalidOperationException("No localization configuration is active.");
            }
            _configurationDepth--;
            if (_configurationDepth == 0)
            {
                Refresh();
            }
        }

        internal void NotifyChanged()
        {
            if (IsDisposed || _isChangeNotificationPosted)
            {
                return;
            }
            _isChangeNotificationPosted = true;
            // 官方 CallbackArray 正在派发时退订存在延迟；退出该栈后才向消费者交付。
            _context.Post(_ =>
            {
                _isChangeNotificationPosted = false;
                if (IsDisposed)
                {
                    return;
                }
                Changed?.Invoke();
                if (!DeferDelivery)
                {
                    Commit();
                }
            }, null);
        }

        internal void Commit()
        {
            if (IsDisposed || _isLocaleRefreshPending)
            {
                return;
            }
            // 先提交字体和图片，再提交文本。快照隔离回调中的增删，已释放的绑定即使还在快照里也要跳过。
            var bindings = _bindings.ToArray();
            Array.Sort(bindings, (first, second) => first.CommitOrder.CompareTo(second.CommitOrder));
            foreach (var binding in bindings)
            {
                if (IsDisposed)
                {
                    break;
                }
                if (!binding.IsDisposed && binding.IsReady)
                {
                    binding.Commit();
                }
            }
        }

        internal void Remove(ILocalizationBinding binding)
        {
            _bindings.Remove(binding);
            UnregisterIfCleanupComplete();
            NotifyChanged();
        }

        internal void RetireReference(LocalizedString reference)
        {
            _retiredReferences.Add(reference);
            PostReferenceCleanup();
        }

        private void PostReferenceCleanup()
        {
            if (_isReferenceCleanupPosted || _retiredReferences.Count == 0)
            {
                return;
            }
            _isReferenceCleanupPosted = true;
            // 官方 locale CallbackArray 的退订延后生效；在派发退出后做最终 Dispose，仍保留失败项的所有权。
            _context.Post(_ =>
            {
                try
                {
                    DrainRetiredReferences();
                }
                catch (Exception error)
                {
                    _error = error;
                    Debug.LogException(_error);
                    NotifyChanged();
                }
            }, null);
        }

        private void DrainRetiredReferences()
        {
            _isReferenceCleanupPosted = false;
            List<Exception> errors = null;
            foreach (var reference in _retiredReferences.ToArray())
            {
                try
                {
                    ((IDisposable)reference).Dispose();
                    _retiredReferences.Remove(reference);
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
            }
            UnregisterIfCleanupComplete();
            if (errors != null)
            {
                throw new AggregateException(errors);
            }
        }

        private void UnregisterIfCleanupComplete()
        {
            if (IsDisposed && _bindings.Count == 0 && _retiredReferences.Count == 0)
            {
                _sessions.Remove(this);
            }
        }

        internal void CheckActive()
        {
            CheckThread();
            if (IsDisposed)
            {
                throw new ObjectDisposedException(nameof(LocalizationSession));
            }
        }

        internal void CheckThread()
        {
            if (Thread.CurrentThread.ManagedThreadId != _threadId)
            {
                throw new InvalidOperationException("Localization bindings must be used on the Unity main thread.");
            }
        }

        private void HandleInitialized(AsyncOperationHandle<LocalizationSettings> operation)
        {
            if (IsDisposed)
            {
                return;
            }
            if (operation.Status != AsyncOperationStatus.Succeeded)
            {
                _error = operation.OperationException ?? new InvalidOperationException("Localization initialization failed.");
                NotifyChanged();
                return;
            }
            _isInitialized = true;
            var selected = LocalizationSettings.SelectedLocaleAsync;
            if (!selected.IsDone)
            {
                _error = new InvalidOperationException("Localization initialization completed without a selected Locale.");
                NotifyChanged();
                return;
            }
            HandleLocaleChanged(selected.Result);
        }

        private void HandleLocaleChanged(Locale locale)
        {
            if (IsDisposed)
            {
                return;
            }
            // 连续切换语言共用一次延迟刷新，但每次先更新目标语言，避免任务执行时仍读取首次切换的值。
            _locale = locale;
            if (!_locale)
            {
                _error = new InvalidOperationException("Unity Localization has no selected Locale.");
                NotifyChanged();
                return;
            }
            if (!_isInitialized || _isLocaleRefreshPending)
            {
                return;
            }

            _isLocaleRefreshPending = true;
            NotifyChanged();
            _context.Post(_ =>
            {
                _isLocaleRefreshPending = false;
                if (!IsDisposed)
                {
                    Refresh();
                }
            }, null);
        }

        /// <summary>结束本会话，解除语言监听并逐个释放绑定。失败的清理可再次调用此方法重试。</summary>
        /// <remarks>字符串引用的最终释放可能延后到官方事件分发结束。不会关闭官方全局系统或其他会话。</remarks>
        /// <exception cref="InvalidOperationException">需要清理时未在创建线程调用。</exception>
        /// <exception cref="AggregateException">至少一项绑定清理失败，已尝试清理其余绑定。</exception>
        public void Dispose()
        {
            if (IsDisposed && _bindings.Count == 0 && _retiredReferences.Count == 0)
            {
                return;
            }
            CheckThread();
            IsDisposed = true;
            LocalizationSettings.SelectedLocaleChanged -= HandleLocaleChanged;
            if (_initialization.IsValid())
            {
                _initialization.Completed -= HandleInitialized;
            }
            Changed = null;
            List<Exception> errors = null;
            foreach (var binding in _bindings.ToArray())
            {
                try
                {
                    binding.Dispose();
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
            }
            PostReferenceCleanup();
            UnregisterIfCleanupComplete();
            if (errors != null)
            {
                throw new AggregateException(errors);
            }
        }

        private static void CloseSessions()
        {
            if (_isClosing)
            {
                return;
            }
            _isClosing = true;
            List<Exception> errors = null;
            try
            {
                foreach (var session in new List<LocalizationSession>(_sessions))
                {
                    try
                    {
                        session.Dispose();
                    }
                    catch (Exception error)
                    {
                        (errors ??= new List<Exception>()).Add(error);
                    }
                    // 重置会话时已退出语言事件派发。即使上一步失败，也要在旧上下文消失前同步释放待清理的引用。
                    try
                    {
                        session.DrainRetiredReferences();
                    }
                    catch (Exception error)
                    {
                        (errors ??= new List<Exception>()).Add(error);
                    }
                }
            }
            finally
            {
                _isClosing = false;
            }
            if (errors != null)
            {
                throw new AggregateException(errors);
            }
        }
    }
}
