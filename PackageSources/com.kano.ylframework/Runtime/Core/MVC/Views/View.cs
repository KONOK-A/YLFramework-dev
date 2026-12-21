using System;
using System.Collections.Generic;
using UnityEngine;
using YLFramework.Core.RoslynAnalyzers;
using YLFramework.Events;
using ApplicationTool = YLFramework.Foundation.ApplicationTool;

namespace YLFramework.Core
{
    /// <summary>由 Module 显式纳管的表现组件，以会话区分同一 Unity 实例的多次加载与退出。</summary>
    /// <remarks>
    /// Model 绑定仅借用已完成的注册，不取得数据所有权。
    /// 在 Awake 中通过 RegisterEvent 声明监听；仅加载完成且启用时订阅，停用或退出时退订，重新启用会建立新一轮订阅。
    /// </remarks>
    [DisallowMultipleComponent]
    public abstract class View : MonoBehaviour
    {

        #region 字段

        internal bool IsSessionLoaded = false;

        private Module _module;
        internal object Session;
        internal object LastSession;
        internal int RegisteredId;
        internal bool IsInitializing;
        internal bool IsRemoving;
        internal bool UsesBackend;
        internal GameObject BackendInstance;
        internal CoreInstanceLease BackendLease;
        internal GameObject DirectSource;
        internal View BackendRoot;
        internal object BackendRootSession;
        // 仅首次取得实例时记录模板成员，避免把后来挂入的场景 View 一起归池。
        internal HashSet<View> BackendTemplateViews;
        internal int SceneHandle;
        internal bool IsAttaching;
        internal bool DiscardOnExit;
        private Model _boundModel;
        private Module _modelOwner;
        private object _modelRegistration;
        internal bool IsUnbinding;
        private bool _hasRegisteredEvents;
        private long _eventEpoch;
        private SubscriptionScope _eventSubscriptions;

        #endregion

        #region 属性

        /// <summary>
        /// 当前注册使用的 Unity 实例 ID；无会话时直接读取组件实例 ID，不作为跨实例的业务 ID。
        /// </summary>
        public int Id => Session != null ? RegisteredId : GetInstanceID();

        /// <summary>
        /// 当前表现会话的所属模块；场景层级或父对象不会自动决定归属，解除注册后为 null。
        /// </summary>
        public Module Module
        {
            get
            {
                return _module;
            }
            internal set
            {
                _module = value;
            }
        }


        // 只有按名取得或直接从模板取得的根组件才有名称索引。
        internal string AssetName
        {
            get; set;
        }

        /// <summary>借用的主要 Model。解绑、原登记失效或对象开始退出后为 null，同一对象重新登记也不会恢复绑定。</summary>
        public Model Model => _boundModel != null &&
            ReferenceEquals(_boundModel.Module, _modelOwner) &&
            ReferenceEquals(_boundModel.Registration, _modelRegistration) &&
            !_boundModel.IsInitializing && !_boundModel.IsExiting &&
            ReferenceEquals(ModelManager.GetModel(_modelOwner, _boundModel.GetType(), _boundModel.Id), _boundModel)
            ? _boundModel : null;

        internal bool HasValidModelBinding => _boundModel == null || Model != null;

        /// <summary>当前会话已完成 OnLoaded。停用时仍可为 true，开始退出时为 false。</summary>
        public bool IsLoaded => IsSessionLoaded;

        /// <summary>为当前会话借用一个已完成登记的 Model，允许显式借用其他模块的数据。</summary>
        /// <param name="model">已完成初始化且尚未退出的实例。重复绑定同一次登记时无操作。</param>
        /// <exception cref="ArgumentNullException">实例为 null。</exception>
        /// <exception cref="InvalidOperationException">会话或登记无效、正在解绑，或尚未解除旧绑定。</exception>
        protected void BindModel(Model model)
        {
            if (model == null)
            {
                throw new ArgumentNullException(nameof(model));
            }

            if (Session == null || (!IsSessionLoaded && !IsInitializing) || IsRemoving || IsUnbinding)
            {
                throw new InvalidOperationException("Cannot bind a Model outside an active View session.");
            }

            if (model.Module == null || model.Registration == null || model.IsInitializing || model.IsExiting ||
                !ReferenceEquals(ModelManager.GetModel(model.Module, model.GetType(), model.Id), model))
            {
                throw new InvalidOperationException("Model must have a completed registration.");
            }

            if (_boundModel != null)
            {
                if (ReferenceEquals(Model, model))
                {
                    return;
                }

                throw new InvalidOperationException("Unbind the previous Model before binding another registration.");
            }
            _boundModel = model;
            _modelOwner = model.Module;
            _modelRegistration = model.Registration;
        }

        /// <summary>先清空绑定再通知 OnModelUnbound，不移除 Model。未绑定或正在解绑时直接返回。</summary>
        /// <remarks>业务解绑抛错时绑定仍已清空，本实例会标记为退出时丢弃。</remarks>
        protected void UnbindModel()
        {
            if (IsUnbinding || _boundModel == null)
            {
                return;
            }

            var previous = _boundModel;
            var owner = Module;
            _boundModel = null;
            _modelOwner = null;
            _modelRegistration = null;
            IsUnbinding = true;
            if (owner != null)
            {
                owner.ViewTransactions++;
            }

            try
            {
                OnModelUnbound(previous);
            }
            catch
            {
                DiscardOnExit = true;
                throw;
            }
            finally
            {
                IsUnbinding = false;
                if (owner != null)
                {
                    owner.EndViewTransaction();
                }
            }
        }

        /// <summary>在解除绑定后清理业务监听。基类实现为空。</summary>
        /// <param name="previousModel">之前绑定的实例，其原登记可能已结束。</param>
        protected virtual void OnModelUnbound(Model previousModel)
        {
        }

        #endregion

        #region 事件

        /// <summary>已加载会话停止表现事件后，在 OnRemove 和解绑前按订阅顺序同步通知。</summary>
        /// <remarks>可用 -= 提前退订。派发按快照进行，递归关闭本会话无效。观察者异常并入清理错误，退出时清空订阅。</remarks>
        public event Action ViewRemoved;

        /// <summary>按移除时的订阅快照逐项通知，观察者异常并入本次会话的清理错误。</summary>
        internal void NotifyRemoved(List<Exception> errors)
        {
            var observers = ViewRemoved;
            if (observers == null)
            {
                return;
            }

            foreach (Action observer in observers.GetInvocationList())
            {
                try
                {
                    observer();
                }
                catch (Exception error)
                {
                    errors.Add(error);
                }
            }
        }

        internal void ClearViewRemovedHandlers() => ViewRemoved = null;

        #endregion

        #region 生命周期

        /// <summary>保留 Unity 启动扩展点，重写时调用 base.Start()。会话初始化请使用 OnLoaded。</summary>
        [MustCallBase("在重写Start方法时,请通过 base.Start() 调用父类中的Start方法!")]
        protected virtual void Start()
        {
        }

        /// <summary>运行期销毁时结束仍有效的表现会话；初始化中的销毁交由持有事务的加载入口回滚。</summary>
        private void OnDestroy()
        {
            if (!ApplicationTool.IsPlaying)
            {
                return;
            }
            // 同步初始化事务持有取得实例，并在每个提交边界检查存活及完成回滚。
            if (IsInitializing || IsAttaching)
            {
                return;
            }

            if (Module != null && Session != null)
            {
                ViewManager.RemoveView(Module, this, Session, destroyed: true);
            }
        }


        /// <summary>启用时尝试恢复已加载会话的事件；早于加载发生时暂不订阅。</summary>
        private void OnEnable()
        {
            RegisterEvents();
        }

        /// <summary>停用时结束当前订阅轮次，不移除表现会话或 Model 绑定。</summary>
        private void OnDisable()
        {
            UnregisterEvents();
        }

        #endregion

        #region 方法

        /// <summary>会话已加载且组件启用时，在订阅表现事件后调用。重新启用时可再次调用，基类实现为空。</summary>
        protected virtual void OnViewEnabled()
        {
        }

        /// <summary>本轮表现事件退订后暂停业务监听。单纯停用不解除 Model 绑定，基类实现为空。</summary>
        protected virtual void OnViewDisabled()
        {
        }

        /// <summary>结束当前表现会话，不移除借用的 Model。无会话时直接返回。</summary>
        /// <remarks>场景实例通常停用，框架借出的实例按租约归还或丢弃。对可能重开的窗口延迟关闭时请保存 PanelHandle。</remarks>
        /// <exception cref="InvalidOperationException">初始化、挂载、解绑中，或会导致正在 OnOpen 的窗口退出。</exception>
        /// <exception cref="AggregateException">多个步骤清理失败。单项失败时重抛原异常。</exception>
        public void Close()
        {
            if (this is PanelBase panel && panel.OpeningSession != null && ReferenceEquals(panel.OpeningSession, Session))
            {
                throw new InvalidOperationException("OnOpen 期间不能关闭当前 Panel。");
            }

            if (Session == null || Module == null)
            {
                return;
            }

            ViewManager.RemoveView(Module, this, Session);
        }

        /// <summary>
        /// 全局移除通知后调用，允许开启新会话。若广播中已复用该组件，则跳过旧会话的钩子。基类实现为空。
        /// </summary>
        protected virtual void OnClosed()
        {
        }
        internal void NotifyClosed() => OnClosed();
        internal void DetachModel() => UnbindModel();
        internal void StopEvents() => UnregisterEvents();
        internal void ResumeEvents() => RegisterEvents();


        /// <summary>只在 OnLoaded 内借读本次显式传入的参数，未传参和回调结束后为 null。</summary>
        protected LoadViewArgs LoadArgs
        {
            get; private set;
        }

        /// <summary>每个会话初始化一次，此时 Module 已可用。窗口随后通过 OnOpen 接收展示数据。基类实现为空。</summary>
        protected virtual void OnLoaded()
        {
        }

        internal void InvokeLoaded(LoadViewArgs args)
        {
            args?.BeginRead();
            LoadArgs = args;
            try
            {
                OnLoaded();
            }
            finally
            {
                LoadArgs = null;
                args?.EndRead();
            }
        }

        /// <summary>
        /// 正常退出或初始化失败回滚时执行。此时已停止表现事件，但尚未自动解绑和撤销归属。基类实现为空。
        /// </summary>
        protected virtual void OnRemove()
        {
        }

        internal void InvokeRemove() => OnRemove();


        internal void RecordTemplateMembers(IReadOnlyList<View> members)
        {
            if (BackendTemplateViews != null)
            {
                return;
            }

            BackendTemplateViews = new HashSet<View>();
            for (int index = 0; index < members.Count; index++)
            {
                var member = members[index];
                if (member && member != this && member.Session == null)
                {
                    BackendTemplateViews.Add(member);
                }
            }
        }

        internal virtual void BeforeOnLoaded()
        {
        }

        #endregion


        #region 事件注册

        private List<(EventKey Key, Type Signature, Func<Func<bool>, IUnregister> Subscribe)> _eventDeclarations;

        /// <summary>
        /// 使用字符串、整数、枚举或类型键声明无参监听。仅在表现会话启用时订阅。
        /// </summary>
        /// <param name="key">共享总线的事件键。同一键的所有声明须使用一致签名。</param>
        /// <param name="callback">每次启用都重新订阅的回调。传入 null 只校验键，不保存声明。</param>
        /// <remarks>在 Awake 中声明一次。停用或退出即退订，已进入分发快照的旧回调也会检查订阅轮次。</remarks>
        /// <exception cref="ArgumentException">事件键未初始化。</exception>
        /// <exception cref="InvalidOperationException">此组件已为同一键声明不同签名的监听。</exception>
        [RestrictedCall("Awake")]
        protected void RegisterEvent(EventKey key, Action callback)
        {
            DeclareEvent(key, callback, (target, current) => EventBus.Default.Register(key, () =>
            {
                if (current())
                {
                    target();
                }
            }));
        }

        /// <summary>
        /// 声明单参监听，参数类型须与该键的通道签名一致。
        /// </summary>
        /// <typeparam name="T1">发送方声明的第一个参数类型。</typeparam>
        /// <inheritdoc cref="RegisterEvent(EventKey, Action)"/>
        [RestrictedCall("Awake")]
        protected void RegisterEvent<T1>(EventKey key, Action<T1> callback)
        {
            DeclareEvent(key, callback, (target, current) => EventBus.Default.Register<T1>(key, p1 =>
            {
                if (current())
                {
                    target(p1);
                }
            }));
        }

        /// <summary>
        /// 声明双参监听，参数类型及顺序共同确定签名。
        /// </summary>
        /// <typeparam name="T1">发送方声明的第一个参数类型。</typeparam>
        /// <typeparam name="T2">发送方声明的第二个参数类型。</typeparam>
        /// <inheritdoc cref="RegisterEvent(EventKey, Action)"/>
        [RestrictedCall("Awake")]
        protected void RegisterEvent<T1, T2>(EventKey key, Action<T1, T2> callback)
        {
            DeclareEvent(key, callback, (target, current) => EventBus.Default.Register<T1, T2>(key, (p1, p2) =>
            {
                if (current())
                {
                    target(p1, p2);
                }
            }));
        }

        /// <summary>
        /// 声明三参监听，参数类型及顺序共同确定签名。
        /// </summary>
        /// <typeparam name="T1">发送方声明的第一个参数类型。</typeparam>
        /// <typeparam name="T2">发送方声明的第二个参数类型。</typeparam>
        /// <typeparam name="T3">发送方声明的第三个参数类型。</typeparam>
        /// <inheritdoc cref="RegisterEvent(EventKey, Action)"/>
        [RestrictedCall("Awake")]
        protected void RegisterEvent<T1, T2, T3>(EventKey key, Action<T1, T2, T3> callback)
        {
            DeclareEvent(key, callback, (target, current) => EventBus.Default.Register<T1, T2, T3>(key, (p1, p2, p3) =>
            {
                if (current())
                {
                    target(p1, p2, p3);
                }
            }));
        }

        /// <summary>
        /// 声明四参监听，参数类型及顺序共同确定签名。
        /// </summary>
        /// <typeparam name="T1">发送方声明的第一个参数类型。</typeparam>
        /// <typeparam name="T2">发送方声明的第二个参数类型。</typeparam>
        /// <typeparam name="T3">发送方声明的第三个参数类型。</typeparam>
        /// <typeparam name="T4">发送方声明的第四个参数类型。</typeparam>
        /// <inheritdoc cref="RegisterEvent(EventKey, Action)"/>
        [RestrictedCall("Awake")]
        protected void RegisterEvent<T1, T2, T3, T4>(EventKey key, Action<T1, T2, T3, T4> callback)
        {
            DeclareEvent(key, callback, (target, current) => EventBus.Default.Register<T1, T2, T3, T4>(key, (p1, p2, p3, p4) =>
            {
                if (current())
                {
                    target(p1, p2, p3, p4);
                }
            }));
        }

        /// <summary>
        /// 声明五参监听，参数类型及顺序共同确定签名。
        /// </summary>
        /// <typeparam name="T1">发送方声明的第一个参数类型。</typeparam>
        /// <typeparam name="T2">发送方声明的第二个参数类型。</typeparam>
        /// <typeparam name="T3">发送方声明的第三个参数类型。</typeparam>
        /// <typeparam name="T4">发送方声明的第四个参数类型。</typeparam>
        /// <typeparam name="T5">发送方声明的第五个参数类型。</typeparam>
        /// <inheritdoc cref="RegisterEvent(EventKey, Action)"/>
        [RestrictedCall("Awake")]
        protected void RegisterEvent<T1, T2, T3, T4, T5>(EventKey key, Action<T1, T2, T3, T4, T5> callback)
        {
            DeclareEvent(key, callback, (target, current) => EventBus.Default.Register<T1, T2, T3, T4, T5>(key, (p1, p2, p3, p4, p5) =>
            {
                if (current())
                {
                    target(p1, p2, p3, p4, p5);
                }
            }));
        }

        /// <summary>
        /// 声明六参监听，参数类型及顺序共同确定签名。
        /// </summary>
        /// <typeparam name="T1">发送方声明的第一个参数类型。</typeparam>
        /// <typeparam name="T2">发送方声明的第二个参数类型。</typeparam>
        /// <typeparam name="T3">发送方声明的第三个参数类型。</typeparam>
        /// <typeparam name="T4">发送方声明的第四个参数类型。</typeparam>
        /// <typeparam name="T5">发送方声明的第五个参数类型。</typeparam>
        /// <typeparam name="T6">发送方声明的第六个参数类型。</typeparam>
        /// <inheritdoc cref="RegisterEvent(EventKey, Action)"/>
        [RestrictedCall("Awake")]
        protected void RegisterEvent<T1, T2, T3, T4, T5, T6>(EventKey key, Action<T1, T2, T3, T4, T5, T6> callback)
        {
            DeclareEvent(key, callback, (target, current) => EventBus.Default.Register<T1, T2, T3, T4, T5, T6>(key, (p1, p2, p3, p4, p5, p6) =>
            {
                if (current())
                {
                    target(p1, p2, p3, p4, p5, p6);
                }
            }));
        }

        /// <summary>
        /// 声明七参监听，参数类型及顺序共同确定签名。
        /// </summary>
        /// <typeparam name="T1">发送方声明的第一个参数类型。</typeparam>
        /// <typeparam name="T2">发送方声明的第二个参数类型。</typeparam>
        /// <typeparam name="T3">发送方声明的第三个参数类型。</typeparam>
        /// <typeparam name="T4">发送方声明的第四个参数类型。</typeparam>
        /// <typeparam name="T5">发送方声明的第五个参数类型。</typeparam>
        /// <typeparam name="T6">发送方声明的第六个参数类型。</typeparam>
        /// <typeparam name="T7">发送方声明的第七个参数类型。</typeparam>
        /// <inheritdoc cref="RegisterEvent(EventKey, Action)"/>
        [RestrictedCall("Awake")]
        protected void RegisterEvent<T1, T2, T3, T4, T5, T6, T7>(EventKey key, Action<T1, T2, T3, T4, T5, T6, T7> callback)
        {
            DeclareEvent(key, callback, (target, current) => EventBus.Default.Register<T1, T2, T3, T4, T5, T6, T7>(key, (p1, p2, p3, p4, p5, p6, p7) =>
            {
                if (current())
                {
                    target(p1, p2, p3, p4, p5, p6, p7);
                }
            }));
        }

        /// <summary>校验声明签名并保存逐目标的订阅工厂，不在声明时注册全局监听。</summary>
        private void DeclareEvent<TCallback>(EventKey key, TCallback callback, Func<TCallback, Func<bool>, IUnregister> subscribe)
            where TCallback : Delegate
        {
            key.Validate();
            if (callback == null)
            {
                return;
            }

            _eventDeclarations ??= new();
            foreach (var declaration in _eventDeclarations)
            {
                if (declaration.Key == key && declaration.Signature != typeof(TCallback))
                {
                    throw new InvalidOperationException($"View event key {key} is declared as {declaration.Signature}, not {typeof(TCallback)}.");
                }
            }

            // 在声明时展开多播，确保每个业务回调都检查会话；不在发布路径反射分发。
            foreach (TCallback target in callback.GetInvocationList())
            {
                _eventDeclarations.Add((key, typeof(TCallback), current => subscribe(target, current)));
            }
        }


        /// <summary>为可用表现会话建立一轮精确订阅，并在本轮激活失败时撤销对应监听。</summary>
        private void RegisterEvents()
        {
            if (!IsSessionLoaded || IsRemoving || !isActiveAndEnabled || _hasRegisteredEvents || (this is PanelBase panel && panel.DefersEvents))
            {
                return;
            }

            var session = Session;
            long epoch = ++_eventEpoch;
            _hasRegisteredEvents = true;
            var subscriptions = _eventDeclarations == null ? null : new SubscriptionScope();
            _eventSubscriptions = subscriptions;
            // 退订不能撤回 EventBus 的在途快照，业务回调还须核对会话与订阅轮次，避免旧快照进入重开的 View。
            bool IsCurrent() => this && _hasRegisteredEvents && ReferenceEquals(Session, session) && _eventEpoch == epoch &&
                IsSessionLoaded && !IsRemoving && isActiveAndEnabled;
            try
            {
                if (subscriptions != null)
                {
                    foreach (var declaration in _eventDeclarations)
                    {
                        subscriptions.Add(declaration.Subscribe(IsCurrent));
                    }
                }

                PanelManager.ActivateView(this);
                if (!IsCurrent())
                {
                    return;
                }

                OnViewEnabled();
            }
            catch (Exception error)
            {
                // 钩子可结束旧会话或重开订阅轮次，旧异常不能退订或污染新的监听。
                if (ReferenceEquals(Session, session) && _eventEpoch == epoch)
                {
                    DiscardOnExit = true;
                    try
                    {
                        UnregisterEvents();
                    }
                    catch (Exception cleanupError)
                    {
                        RequestErrors.AttachCleanupError(error, cleanupError);
                    }
                }
                else
                {
                    // 激活钩子可能已重开；失败只取消旧轮取得的精确身份。
                    try
                    {
                        subscriptions?.Dispose();
                    }
                    catch (Exception cleanupError)
                    {
                        RequestErrors.AttachCleanupError(error, cleanupError);
                    }
                }
                throw;
            }
        }


        /// <summary>先使旧轮次失效，再逐项退订及通知停用；重入建立的新轮次不接收旧停用钩子。</summary>
        private void UnregisterEvents()
        {
            if (!_hasRegisteredEvents)
            {
                return;
            }

            var session = Session;
            long epoch = ++_eventEpoch;
            _hasRegisteredEvents = false;
            var subscriptions = _eventSubscriptions;
            _eventSubscriptions = null;
            var errors = new List<Exception>();
            try
            {
                subscriptions?.Dispose();
            }
            catch (Exception error)
            {
                errors.Add(error);
            }
            try
            {
                PanelManager.DeactivateView(this);
            }
            catch (Exception error)
            {
                errors.Add(error);
            }
            try
            {
                if (ReferenceEquals(Session, session) && _eventEpoch == epoch)
                {
                    OnViewDisabled();
                }
            }
            catch (Exception error)
            {
                errors.Add(error);
            }
            if (errors.Count != 0 && ReferenceEquals(Session, session) && _eventEpoch == epoch)
            {
                DiscardOnExit = true;
            }

            ViewManager.ThrowCleanupErrors(errors);
        }

        #endregion


    }
}
