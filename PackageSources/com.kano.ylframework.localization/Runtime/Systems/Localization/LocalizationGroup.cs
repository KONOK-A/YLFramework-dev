using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;

namespace YLFramework.Localization
{
    /// <summary>只协调本地内容的就绪和布局，不接管 Panel 可见意图、根 CanvasGroup 或全局语言。</summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-900)]
    [AddComponentMenu("YLFramework/本地化/Localization Group")]
    public sealed class LocalizationGroup : MonoBehaviour, ILocalizationGroupOwner
    {
        [Tooltip("请选择专属的子 CanvasGroup。")]
        [SerializeField] private CanvasGroup _content;
        [Tooltip("可选，须位于业务内容之外。")]
        [SerializeField] private GameObject _loadingRoot;
        [Tooltip("可选，须位于业务内容之外。")]
        [SerializeField] private GameObject _failureRoot;
        [Tooltip("普通 GameObject 可自动启动。Panel 通常在 OnOpen 调用 BeginSession。")]
        [SerializeField] private bool _autoStart = true;
        private readonly List<LocalizationBehaviour> _members = new List<LocalizationBehaviour>();
        private HashSet<LocalizationBehaviour> _configurationChanges;
        private LocalizationSession _session;
        private View _owner;
        private Action _ownerRemoved;
        private Action<LocalizationSession> _configure;
        private long _epoch;
        private bool _wantsSession;
        private bool _rebindRequested;
        private bool _isDirty;
        private bool _captured;
        private float _alpha;
        private bool _interactable;
        private bool _blocksRaycasts;

        /// <summary>专属内容子节点，不能使用 Panel 根 CanvasGroup。</summary>
        public CanvasGroup Content
        {
            get => _content;
            set
            {
                if (_content == value)
                    return;
                if (_session != null)
                    throw new InvalidOperationException("End the current localization session before replacing its content gate.");
                RestoreGate();
                _content = value;
                _captured = false;
            }
        }
        /// <summary>内容门控之外的可选局部加载节点。</summary>
        public GameObject LoadingRoot
        {
            get => _loadingRoot; set => _loadingRoot = value;
        }
        /// <summary>内容门控之外的可选局部错误节点。</summary>
        public GameObject FailureRoot
        {
            get => _failureRoot; set => _failureRoot = value;
        }
        /// <summary>普通 GameObject 可自动开始；Panel 通常设为 false 并在 OnOpen 显式调用 BeginSession。</summary>
        public bool AutoStart
        {
            get => _autoStart; set => _autoStart = value;
        }
        /// <summary>当前内容状态，与 Panel 是否被业务隐藏无关。</summary>
        public LocalizationGroupState State
        {
            get; private set;
        }
        /// <summary>当前轮次错误。</summary>
        public Exception Error
        {
            get; private set;
        }
        /// <summary>状态变化通知；监听器异常会明确记录，不打断其他监听器或官方语言事件。</summary>
        public event Action<LocalizationGroupState> StateChanged;

        private void Awake()
        {
            if (_content)
                CaptureGate();
        }

        private void OnEnable()
        {
            if (_wantsSession)
                _rebindRequested = true;
        }

        private void Start()
        {
            if (_autoStart && !_wantsSession)
                TryBegin(null, null);
        }

        /// <summary>每次打开创建新的绑定轮次；同步配置变量后才激活加载，不保存 LoadViewArgs。</summary>
        /// <returns>本次调用创建的会话。同步回调已关闭或替换本轮时，返回的会话已释放。</returns>
        public LocalizationSession BeginSession(View owner = null, Action<LocalizationSession> configure = null)
        {
            if (!ReferenceEquals(owner, null) && !owner)
                throw new ArgumentException("The View owner was destroyed.", nameof(owner));
            var epoch = ++_epoch;
            SetOwner(owner);
            _configure = configure;
            _wantsSession = true;
            _rebindRequested = false;
            Error = null;
            try
            {
                CaptureGate();
                ValidateStatusRoot(_loadingRoot);
                ValidateStatusRoot(_failureRoot);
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
                        continue;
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
                    catch (Exception cleanup) { error = new AggregateException(error, cleanup); }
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

        /// <summary>显式重试本轮定义；不重置官方全局设置或其他面板。</summary>
        public void Retry()
        {
            if (!_wantsSession)
                throw new InvalidOperationException("There is no localization round to retry.");
            BeginSession(_owner, _configure);
        }

        /// <summary>结束本轮并忘记业务配置，不改变业务 GameObject 的活动状态。</summary>
        public void EndSession()
        {
            _wantsSession = false;
            _rebindRequested = false;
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
                return;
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
            _rebindRequested = true;
            _isDirty = true;
        }

        bool ILocalizationGroupOwner.Owns(LocalizationBehaviour member) => HasOwnedGate && member && member.transform.IsChildOf(_content.transform);

        private void HandleChanged() => _isDirty = true;

        private void LateUpdate()
        {
            if (_session != null && _session.IsDisposed)
            {
                EndSession();
                return;
            }
            if (_rebindRequested)
            {
                _rebindRequested = false;
                TryBegin(_owner, _configure);
            }
            if (!_isDirty || _session == null)
                return;
            _isDirty = false;
            var session = _session;
            var epoch = _epoch;
            if (!CanDeliver(session, epoch))
            {
                return;
            }
            session.Commit();
            if (!CanDeliver(session, epoch))
            {
                return;
            }

            if (_content.transform is RectTransform layout)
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
            if (epoch != _epoch || session.IsDisposed || _rebindRequested)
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
            catch (Exception error) { Debug.LogException(error, this); }
        }

        private void CaptureGate()
        {
            if (!HasOwnedGate)
                throw new InvalidOperationException("Assign a dedicated child CanvasGroup as localization content.");
            if (_captured)
                return;
            _alpha = _content.alpha;
            _interactable = _content.interactable;
            _blocksRaycasts = _content.blocksRaycasts;
            _captured = true;
            _content.alpha = 0;
            _content.interactable = false;
        }

        private void ValidateStatusRoot(GameObject root)
        {
            if (root && !IsOwnedStatusRoot(root))
                throw new InvalidOperationException("Loading/error roots must be dedicated descendants outside the content gate.");
        }

        private bool HasOwnedGate => _content && _content.transform != transform && _content.transform.IsChildOf(transform);

        private bool IsOwnedStatusRoot(GameObject root) => root && root != gameObject &&
            root.transform.IsChildOf(transform) && HasOwnedGate && !root.transform.IsChildOf(_content.transform) && !_content.transform.IsChildOf(root.transform);

        private void RestoreGate()
        {
            if (!_captured || !HasOwnedGate)
                return;
            _content.alpha = _alpha;
            _content.interactable = _interactable;
            _content.blocksRaycasts = _blocksRaycasts;
        }

        private void SetState(LocalizationGroupState state, Exception error = null)
        {
            var epoch = _epoch;
            var changed = State != state;
            State = state;
            Error = error;
            if (state == LocalizationGroupState.Ready || state == LocalizationGroupState.Inactive)
                RestoreGate();
            else if (_captured && HasOwnedGate)
            {
                _content.alpha = 0;
                _content.interactable = false;
            }
            if (IsOwnedStatusRoot(_loadingRoot))
                _loadingRoot.SetActive(state == LocalizationGroupState.Loading);
            if (epoch == _epoch && IsOwnedStatusRoot(_failureRoot))
            {
                _failureRoot.SetActive(state == LocalizationGroupState.Failed);
            }
            if (!changed || StateChanged == null)
                return;
            foreach (Action<LocalizationGroupState> callback in StateChanged.GetInvocationList())
            {
                if (_epoch != epoch || State != state)
                    break;
                try
                {
                    callback(state);
                }
                catch (Exception notificationError) { Debug.LogException(notificationError, this); }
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
                catch (Exception error) { (errors ??= new List<Exception>()).Add(error); }
            }
            try
            {
                session?.Dispose();
            }
            catch (Exception error) { (errors ??= new List<Exception>()).Add(error); }
            if (errors != null)
                throw new AggregateException(errors);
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
            catch (Exception error) { Debug.LogException(error, this); }
        }

        private void OnDisable() => Deactivate();

        private void OnDestroy() => HandleOwnerRemoved();
    }
}
