using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;

namespace YLFramework.Localization
{
    /// <summary>在主线程协调一组本地化内容，等待必要资产和文本就绪后更新布局并恢复显示。</summary>
    /// <remarks>管理专属子 CanvasGroup，不改变 Panel 的显示意图。按最近的组收集内容下的启用成员，嵌套组独立协调。
    /// 临时停用释放当前会话，重新启用时按保留的配置重建。需要结束这一轮请调用 <see cref="EndSession"/>。</remarks>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-900)]
    [AddComponentMenu("YLFramework/本地化/Localization Group")]
    public sealed class LocalizationGroup : MonoBehaviour, ILocalizationGroupOwner
    {
        [Tooltip("请选择专属的子 CanvasGroup。")]
        [SerializeField] private CanvasGroup content;
        [Tooltip("可选，须位于业务内容之外。")]
        [SerializeField] private GameObject loadingRoot;
        [Tooltip("可选，须位于业务内容之外。")]
        [SerializeField] private GameObject failureRoot;
        [Tooltip("普通 GameObject 可自动启动。Panel 通常在 OnOpen 调用 BeginSession。")]
        [SerializeField] private bool autoStart = true;
        private readonly List<LocalizationBehaviour> _members = new List<LocalizationBehaviour>();
        private HashSet<LocalizationBehaviour> _configurationChanges;
        private LocalizationSession _session;
        private View _owner;
        private Action _ownerRemoved;
        private Action<LocalizationSession> _configure;
        private long _epoch;
        private bool _wantsSession;
        private bool _isRebindRequested;
        private bool _isDirty;
        private bool _hasGateSnapshot;
        private float _originalAlpha;
        private bool _wasInteractable;
        private bool _wasBlockingRaycasts;

        /// <summary>用于控制内容显隐和交互的独立子 CanvasGroup，不可指向组自身或 Panel 根。</summary>
        /// <exception cref="InvalidOperationException">仍持有会话时更换内容节点。</exception>
        public CanvasGroup Content
        {
            get => content;
            set
            {
                if (content == value)
                {
                    return;
                }
                if (_session != null)
                {
                    throw new InvalidOperationException("End the current localization session before replacing its content gate.");
                }
                RestoreGate();
                content = value;
                _hasGateSnapshot = false;
            }
        }
        /// <summary>加载期间启用的可选子对象，应与业务内容和失败提示各自独立、互不包含。</summary>
        public GameObject LoadingRoot
        {
            get => loadingRoot;
            set => loadingRoot = value;
        }
        /// <summary>失败时启用的可选子对象，应与业务内容和加载提示各自独立、互不包含。</summary>
        public GameObject FailureRoot
        {
            get => failureRoot;
            set => failureRoot = value;
        }
        /// <summary>普通 GameObject 可自动开始；Panel 通常设为 false 并在 OnOpen 显式调用 BeginSession。</summary>
        public bool AutoStart
        {
            get => autoStart;
            set => autoStart = value;
        }
        /// <summary>当前内容状态，与 Panel 是否被业务隐藏无关。</summary>
        public LocalizationGroupState State
        {
            get; private set;
        }
        /// <summary>当前轮次的失败原因。开始新一轮或正常切换状态后为 null。</summary>
        public Exception Error
        {
            get; private set;
        }
        /// <summary>状态实际改变后同步通知新状态，监听器抛错会记录日志并尝试继续通知。</summary>
        /// <remarks>回调可结束或重开会话，旧轮次的剩余通知随即停止。订阅跨轮次保留，订阅方应主动退订。</remarks>
        public event Action<LocalizationGroupState> StateChanged;

        private void Awake()
        {
            if (content)
            {
                CaptureGate();
            }
        }

        private void OnEnable()
        {
            if (_wantsSession)
            {
                _isRebindRequested = true;
            }
        }

        private void Start()
        {
            if (autoStart && !_wantsSession)
            {
                TryBegin(null, null);
            }
        }

        /// <summary>每次调用建立新一轮会话，先绑定成员并同步配置变量，再激活加载。</summary>
        /// <param name="owner">可选的所属 View。收到该轮的 ViewRemoved 时结束会话，Hide 和 Show 不会结束它。</param>
        /// <param name="configure">可选的同步配置回调，成员绑定后执行。重试和重新启用可能再次调用，只捕获仍有效的业务数据。</param>
        /// <returns>本次调用创建的会话。同步回调已关闭或替换本轮时，返回的会话已释放。</returns>
        /// <remarks>会话由组持有。配置时多次替换同一成员的模板只处理最终值。同步配置失败会清理本轮并重抛，异步错误通过 State 和 Error 观察。</remarks>
        /// <exception cref="ArgumentException">传入已销毁的 View 或成员引用不符合绑定要求。</exception>
        /// <exception cref="InvalidOperationException">内容或状态节点不符合层级要求、无法创建会话，或配置重绑时再次变更模板。</exception>
        public LocalizationSession BeginSession(View owner = null, Action<LocalizationSession> configure = null)
        {
            if (!ReferenceEquals(owner, null) && !owner)
            {
                throw new ArgumentException("The View owner was destroyed.", nameof(owner));
            }
            var epoch = ++_epoch;
            SetOwner(owner);
            _configure = configure;
            _wantsSession = true;
            _isRebindRequested = false;
            Error = null;
            try
            {
                CaptureGate();
                ValidateStatusRoot(loadingRoot);
                ValidateStatusRoot(failureRoot);
                // 先登记本轮，再通知观察者。回调重开时仅归还本次调用自己的旧会话。
                var session = new LocalizationSession { DeferDelivery = true };
                if (epoch != _epoch)
                {
                    session.Dispose();
                    return session;
                }
                // 旧成员恢复显示或释放绑定时可以重开。新轮次先接管会话，重入方才可准确退出它。
                StopCurrent(session);
                if (epoch != _epoch || session.IsDisposed)
                {
                    return session;
                }
                session.Changed += HandleChanged;
                session.BeginConfiguration();
                SetState(LocalizationGroupState.Loading);
                if (epoch != _epoch || session.IsDisposed)
                {
                    return session;
                }
                foreach (var member in GetComponentsInChildren<LocalizationBehaviour>(false))
                {
                    if (!member.isActiveAndEnabled || member.FindGroup() != this)
                    {
                        continue;
                    }
                    _members.Add(member);
                    member.Bind(session);
                    if (epoch != _epoch || session.IsDisposed)
                    {
                        return session;
                    }
                }
                configure?.Invoke(session);
                if (epoch != _epoch || session.IsDisposed)
                {
                    return session;
                }
                if (!ApplyConfigurationChanges(session))
                {
                    return session;
                }
                session.EndConfiguration();
                if (epoch == _epoch && !session.IsDisposed)
                {
                    _isDirty = true;
                }
                return session;
            }
            catch (Exception error)
            {
                if (epoch == _epoch)
                {
                    try
                    {
                        StopCurrent();
                    }
                    catch (Exception cleanup)
                    {
                        error = new AggregateException(error, cleanup);
                    }
                    if (epoch == _epoch)
                    {
                        SetState(LocalizationGroupState.Failed, error);
                    }
                }
                throw;
            }
        }

        private bool ApplyConfigurationChanges(LocalizationSession session)
        {
            if (_configurationChanges == null)
            {
                return true;
            }

            // 只应用本轮仍持有的最终模板。成员重绑期间若再次改动，不能继续递归或逐帧重放业务回调。
            var changes = _configurationChanges;
            _configurationChanges = null;
            foreach (var member in changes)
            {
                if (!member || !member.isActiveAndEnabled || member.FindGroup() != this)
                {
                    continue;
                }
                if (!_members.Contains(member))
                {
                    _members.Add(member);
                    member.Bind(session);
                }
                else if (member.IsBoundTo(session))
                {
                    member.RebindConfigured(session);
                }
                if (session != _session || session.IsDisposed)
                {
                    return false;
                }
                if (_configurationChanges != null)
                {
                    throw new InvalidOperationException("Localization templates changed again during configuration rebind.");
                }
            }
            return true;
        }

        /// <summary>沿用当前所有者和配置回调启动新一轮。旧会话由组释放，不重置官方全局设置。</summary>
        /// <exception cref="InvalidOperationException">尚未请求会话或已显式结束。重试也会传播新一轮的配置异常。</exception>
        public void Retry()
        {
            if (!_wantsSession)
            {
                throw new InvalidOperationException("There is no localization round to retry.");
            }
            BeginSession(_owner, _configure);
        }

        /// <summary>结束当前轮次，解除 View 移除监听并忘记配置。恢复内容原有显示设置，不停用业务内容。</summary>
        /// <exception cref="AggregateException">已尝试释放成员和会话，但至少一项清理失败。</exception>
        public void EndSession()
        {
            _wantsSession = false;
            _isRebindRequested = false;
            SetOwner(null);
            _configure = null;
            Deactivate();
        }

        private void Deactivate()
        {
            var epoch = ++_epoch;
            try
            {
                StopCurrent();
            }
            finally
            {
                if (epoch == _epoch)
                {
                    SetState(LocalizationGroupState.Inactive);
                }
            }
        }

        void ILocalizationGroupOwner.RequestRebind(LocalizationBehaviour member)
        {
            if (!isActiveAndEnabled || !_wantsSession)
            {
                return;
            }
            if (!member || !member.isActiveAndEnabled || member.FindGroup() != this)
            {
                _members.Remove(member);
                _isDirty = true;
                return;
            }
            if (_session != null && _session.IsConfiguring)
            {
                (_configurationChanges ??= new HashSet<LocalizationBehaviour>()).Add(member);
                return;
            }
            _isRebindRequested = true;
            _isDirty = true;
        }

        bool ILocalizationGroupOwner.Owns(LocalizationBehaviour member) =>
            HasOwnedGate && member && member.transform.IsChildOf(content.transform);

        private void HandleChanged() => _isDirty = true;

        private void LateUpdate()
        {
            if (_session != null && _session.IsDisposed)
            {
                EndSession();
                return;
            }
            if (_isRebindRequested)
            {
                _isRebindRequested = false;
                TryBegin(_owner, _configure);
            }
            if (!_isDirty || _session == null)
            {
                return;
            }
            _isDirty = false;
            var session = _session;
            var epoch = _epoch;
            if (!CanDeliver(session, epoch))
            {
                return;
            }
            // 绑定回调可关闭或替换会话。提交前、刷新布局前和揭示内容前都必须核对仍是同一轮。
            session.Commit();
            if (!CanDeliver(session, epoch))
            {
                return;
            }

            if (content.transform is RectTransform layout)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(layout);
                // 布局期间会同步执行用户组件，可能已经关闭本轮或换成另一轮。
                if (!CanDeliver(session, epoch))
                {
                    return;
                }
            }
            SetState(LocalizationGroupState.Ready);
        }

        private bool CanDeliver(LocalizationSession session, long epoch)
        {
            if (epoch != _epoch || session.IsDisposed || _isRebindRequested)
            {
                return false;
            }
            if (session.Error != null)
            {
                SetState(LocalizationGroupState.Failed, session.Error);
                return false;
            }
            if (!session.IsReady)
            {
                SetState(LocalizationGroupState.Loading);
                return false;
            }
            if (!HasOwnedGate)
            {
                SetState(LocalizationGroupState.Failed,
                    new InvalidOperationException("The content gate was destroyed or moved outside this group."));
                return false;
            }
            return true;
        }

        private void TryBegin(View owner, Action<LocalizationSession> configure)
        {
            try
            {
                BeginSession(owner, configure);
            }
            catch (Exception error)
            {
                Debug.LogException(error, this);
            }
        }

        private void CaptureGate()
        {
            if (!HasOwnedGate)
            {
                throw new InvalidOperationException("Assign a dedicated child CanvasGroup as localization content.");
            }
            if (_hasGateSnapshot)
            {
                return;
            }
            _originalAlpha = content.alpha;
            _wasInteractable = content.interactable;
            _wasBlockingRaycasts = content.blocksRaycasts;
            _hasGateSnapshot = true;
            content.alpha = 0;
            content.interactable = false;
        }

        private void ValidateStatusRoot(GameObject root)
        {
            if (root && !IsOwnedStatusRoot(root))
            {
                throw new InvalidOperationException("Loading/error roots must be dedicated descendants outside the content gate.");
            }
        }

        private bool HasOwnedGate => content && content.transform != transform && content.transform.IsChildOf(transform);

        private bool IsOwnedStatusRoot(GameObject root) =>
            root && root != gameObject && root.transform.IsChildOf(transform) && HasOwnedGate &&
            !root.transform.IsChildOf(content.transform) && !content.transform.IsChildOf(root.transform);

        private void RestoreGate()
        {
            if (!_hasGateSnapshot || !HasOwnedGate)
            {
                return;
            }
            content.alpha = _originalAlpha;
            content.interactable = _wasInteractable;
            content.blocksRaycasts = _wasBlockingRaycasts;
        }

        private void SetState(LocalizationGroupState state, Exception error = null)
        {
            var epoch = _epoch;
            var changed = State != state;
            State = state;
            Error = error;
            if (state == LocalizationGroupState.Ready || state == LocalizationGroupState.Inactive)
            {
                RestoreGate();
            }
            else if (_hasGateSnapshot && HasOwnedGate)
            {
                content.alpha = 0;
                content.interactable = false;
            }
            if (IsOwnedStatusRoot(loadingRoot))
            {
                loadingRoot.SetActive(state == LocalizationGroupState.Loading);
            }
            if (epoch == _epoch && IsOwnedStatusRoot(failureRoot))
            {
                failureRoot.SetActive(state == LocalizationGroupState.Failed);
            }
            if (!changed || StateChanged == null)
            {
                return;
            }
            foreach (Action<LocalizationGroupState> callback in StateChanged.GetInvocationList())
            {
                if (_epoch != epoch || State != state)
                {
                    break;
                }
                try
                {
                    callback(state);
                }
                catch (Exception notificationError)
                {
                    Debug.LogException(notificationError, this);
                }
            }
        }

        private void StopCurrent(LocalizationSession replacement = null)
        {
            var session = _session;
            _session = replacement;
            _configurationChanges = null;
            _isDirty = false;
            if (session != null)
            {
                session.Changed -= HandleChanged;
            }
            // 先移交当前成员列表的清理责任，再恢复显示。恢复回调若开启新一轮，旧列表中的同一组件也可能已经换绑。
            var members = _members.ToArray();
            _members.Clear();
            List<Exception> errors = null;
            foreach (var member in members)
            {
                try
                {
                    if (member && member.IsBoundTo(session))
                    {
                        member.Unbind();
                    }
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
            }
            try
            {
                session?.Dispose();
            }
            catch (Exception error)
            {
                (errors ??= new List<Exception>()).Add(error);
            }
            if (errors != null)
            {
                throw new AggregateException(errors);
            }
        }

        private void SetOwner(View owner)
        {
            if (_owner)
            {
                _owner.ViewRemoved -= _ownerRemoved;
            }
            _owner = owner;
            _ownerRemoved = null;
            if (!owner)
            {
                return;
            }

            // ViewRemoved 按快照分发。同一 View 重开也要换订阅，停用组则保留当前订阅。
            Action removal = null;
            removal = () =>
            {
                if (ReferenceEquals(_ownerRemoved, removal))
                {
                    HandleOwnerRemoved();
                }
            };
            _ownerRemoved = removal;
            owner.ViewRemoved += removal;
        }

        private void HandleOwnerRemoved()
        {
            try
            {
                EndSession();
            }
            catch (Exception error)
            {
                Debug.LogException(error, this);
            }
        }

        private void OnDisable() => Deactivate();

        private void OnDestroy() => HandleOwnerRemoved();
    }
}
