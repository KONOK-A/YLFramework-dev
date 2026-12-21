using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
#if UNITY_EDITOR
using UnityEditor;
#endif
using UnityEngine;
using YLFramework.Singletons;
using CoroutineStarter = YLFramework.Async.CoroutineStarter;

namespace YLFramework.Core
{

    /// <summary>在 Unity 主线程按模块类型统一管理启动、查询和关闭。</summary>
    /// <remarks>
    /// 用 <see cref="Start{T}"/> 立即取得无需加载的模块，用 <see cref="StartAsync{T}"/> 等待配置表或默认场景。
    /// 需要自行构造实例、观察进度或在协程中等待时，使用 StartUpModule 系列方法。
    /// <para>模块以类型全名登记。登记早于启动完成，关闭钩子执行时也仍可查询。
    /// 启动失败会先清理本轮登记及所属业务对象，再通知请求完成。框架不会恢复已切换的场景或撤销外部副作用。</para>
    /// </remarks>
    public class ModuleManager
    {

        #region 单例

        private static ModuleManager _instance;

        /// <summary>统一登记会话收束，不让监听安装依赖某次 Instance 的惰性创建。</summary>
        static ModuleManager()
        {
            SingletonSessionState.RegisterSessionReset(ResetSession);
            Application.quitting += OnExecutionEnded;
            CoroutineStarter.HostUnavailable += OnStartupHostUnavailable;
#if UNITY_EDITOR
            EditorApplication.playModeStateChanged -= EditorApplicationPlayModeStateChanged;
            EditorApplication.playModeStateChanged += EditorApplicationPlayModeStateChanged;
#endif
        }

        internal static ModuleManager Instance
        {
            get
            {
#pragma warning disable IDE0074 // 使用复合分配
                if (_instance == null)
                {
                    _instance = new ModuleManager();
                }
#pragma warning restore IDE0074 // 使用复合分配

                return _instance;
            }
        }


#if UNITY_EDITOR

        /// <summary>先结算旧启动，再丢弃管理器；退出 Play 时不依赖协程 finally。</summary>
        private static void EditorApplicationPlayModeStateChanged(PlayModeStateChange obj)
        {
            switch (obj)
            {
                case PlayModeStateChange.ExitingEditMode:
                    ResetSession();
                    break;
                case PlayModeStateChange.ExitingPlayMode:
                    OnExecutionEnded();
                    break;
                case PlayModeStateChange.EnteredEditMode:
                    ResetSession();
                    break;
            }
        }
#endif

        private static void OnExecutionEnded() => _instance?.EndExecution();

        private static void OnStartupHostUnavailable(CoroutineStarter host)
        {
            var owner = _instance;
            if (owner == null)
            {
                return;
            }
            if (!SingletonSessionState.CanRunExecution ||
                !ReferenceEquals(owner._executionSession, SingletonSessionState.ExecutionSession))
            {
                owner.EndExecution();
                return;
            }
            foreach (var request in new List<StartUpModuleRequest>(owner._startingModules.Values))
            {
                if (ReferenceEquals(request.Host, host))
                {
                    request.Invalidate(new InvalidOperationException("Module startup coroutine host is unavailable."));
                }
            }
        }

        /// <summary>直接使用旧引用收束，清理过程不为自身创建新的 manager。</summary>
        private static void ResetSession()
        {
            var previous = _instance;
            previous?.EndExecution();
            if (ReferenceEquals(_instance, previous))
            {
                _instance = null;
            }
        }

        /// <summary>关闭新启动入口并失败收束在途请求，不扩大为关闭全部 Running 模块。</summary>
        private void EndExecution()
        {
            if (_isSessionEnded)
            {
                return;
            }
            _isSessionEnded = true;
            var pending = new List<StartUpModuleRequest>(_startingModules.Values);
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                pending[i].Invalidate(new InvalidOperationException("Module startup execution session has ended."));
            }
        }

        /// <summary>为内部注册表建立只读实时视图，不复制模块或转移其生命周期责任。</summary>
        private ModuleManager()
        {
            _allModules = new ReadOnlyDictionary<string, Module>(_modules);
            _allBaseModules = new ReadOnlyDictionary<string, Module>(_baseModules);
        }

        #endregion

        #region 字段

        private readonly Dictionary<string, Module> _modules = new Dictionary<string, Module>();

        private readonly Dictionary<string, Module> _baseModules = new Dictionary<string, Module>();
        private readonly IReadOnlyDictionary<string, Module> _allModules;
        private readonly IReadOnlyDictionary<string, Module> _allBaseModules;
        private readonly Dictionary<Type, StartUpModuleRequest> _startingModules = new Dictionary<Type, StartUpModuleRequest>();
        private readonly HashSet<string> _creatingModules = new(StringComparer.Ordinal);
        private readonly List<Module> _registrationOrder = new List<Module>();
        private bool _isShuttingDown;
        private bool _isSessionEnded;
        private readonly object _executionSession = SingletonSessionState.ExecutionSession;

        #endregion

        #region 属性

        /// <summary>按类型全名索引的只读实时视图，包含已登记但尚未启动完成或正在关闭的模块。</summary>
        public static IReadOnlyDictionary<string, Module> AllModules => Instance._allModules;

        /// <summary>登记时标记为基础模块的只读实时视图。基础模块随 <see cref="Shutdown"/> 一起关闭。</summary>
        public static IReadOnlyDictionary<string, Module> AllBaseModules => Instance._allBaseModules;

        #endregion

        #region 方法

        // 启动已预留请求。在调用可能重入的分类属性之前，发布完整的模块身份。
        private void Register(Module module, StartUpModuleRequest request)
        {
            _modules.Add(module.ModuleName, module);
            module.Registration = request.Registration;
            _registrationOrder.Add(module);
            if (module.IsBaseModule)
            {
                _baseModules.Add(module.ModuleName, module);
            }
        }

        internal static bool IsRegistered(Module module, object registration)
        {
            var owner = _instance;
            return owner != null && !owner._isSessionEnded && registration != null &&
                ReferenceEquals(module.Registration, registration) &&
                owner._modules.TryGetValue(module.ModuleName, out var current) && ReferenceEquals(current, module);
        }

        /// <summary>按类型全名查询当前登记，不创建或启动模块。</summary>
        /// <param name="moduleTypeFullName">包含命名空间的类型全名，与 <see cref="Module.ModuleName"/> 一致。</param>
        /// <returns>已登记的实例，未找到时为 null。查到实例不保证它已进入运行状态。</returns>
        /// <exception cref="ArgumentNullException">类型全名为 null。</exception>
        public static Module GetModule(string moduleTypeFullName) =>
            AllModules.TryGetValue(moduleTypeFullName, out var module) ? module : null;

        /// <summary>只查询指定类型的模块，包括启动中和关闭中尚未注销的实例。</summary>
        /// <typeparam name="T">具体模块类型，不按基类查找派生实例。</typeparam>
        /// <returns>已登记的匹配实例，未登记或已回滚时为 null。</returns>
        public static T GetModule<T>() where T : Module
        {
            return GetModule(typeof(T)) as T;
        }

        /// <summary>按类型精确查询模块，同时核对类型全名和类型本身。</summary>
        /// <param name="moduleType">要查找的具体模块类型。</param>
        /// <returns>已登记的匹配实例，未找到或仅同名时为 null。启动中也可能查到。</returns>
        /// <exception cref="ArgumentNullException">类型或其全名为 null。</exception>
        public static Module GetModule(Type moduleType)
        {
            if (moduleType == null)
            {
                throw new ArgumentNullException(nameof(moduleType));
            }

            var module = GetModule(moduleType.FullName);
            return module != null && module.GetType() == moduleType ? module : null;
        }

        /// <summary>按类型全名关闭普通模块。查无登记时记录警告，递归关闭同一模块时直接返回。</summary>
        /// <param name="moduleTypeFullName">目标模块的 <see cref="Module.ModuleName"/>。</param>
        /// <remarks>先使进行中的表现请求失效，再调用模块的 OnClose，依次退出 Controller、View（含 Panel）和 Model，注销后才通知请求方。</remarks>
        /// <exception cref="ArgumentNullException">类型全名为 null。</exception>
        /// <exception cref="InvalidOperationException">目标是基础模块、正在启动或执行 MVC 生命周期回调，或已在全局关闭其他模块。</exception>
        /// <exception cref="AggregateException">清理出错。模块已注销，异常中包含各项清理错误。</exception>
        public static void CloseModule(string moduleTypeFullName)
        {
            Module module = GetModule(moduleTypeFullName);
            if (module == null)
            {
                Debug.LogWarningFormat("未查询到模块:{0}", moduleTypeFullName);
                return;
            }
            CloseModule(module);
        }

        internal static void CloseModule(Module module)
        {
            Instance.CloseModule(module, allowBaseModule: false);
        }

        /// <summary>在关闭发生任何状态变更前，拒绝启动中模块及未结束的对象事务。</summary>
        private static void ValidateClose(Module module)
        {
            if (module.State == ModuleState.Starting)
            {
                throw new InvalidOperationException($"Cannot close a starting Module: {module.ModuleName}");
            }

            ValidateObjectTransactions(module);
        }

        /// <summary>确认对象构造、初始化和退出已离开调用栈，避免模块级收尾与对象事务交叉。</summary>
        private static void ValidateObjectTransactions(Module module)
        {
            if (module.HasObjectTransactions)
            {
                throw new InvalidOperationException("Cannot start or close a Module during an MVC lifecycle callback.");
            }
        }

        /// <summary>先使在途请求失效，再退出业务对象并注销模块；完成逻辑收尾后统一报告清理错误。</summary>
        private void CloseModule(Module module, bool allowBaseModule, List<IPendingViewRequest> deferredNotifications = null)
        {
            if (!_modules.TryGetValue(module.ModuleName, out var registered) || !ReferenceEquals(registered, module))
            {
                return;
            }

            if (module.State == ModuleState.Closing)
            {
                return;
            }

            if (!allowBaseModule && _isShuttingDown)
            {
                throw new InvalidOperationException("Cannot close another Module during Shutdown.");
            }

            if (!allowBaseModule && _baseModules.ContainsKey(module.ModuleName))
            {
                throw new InvalidOperationException("基础模块不能关闭! 请使用ModuleManager.Shutdown。");
            }

            ValidateClose(module);
            module.State = ModuleState.Closing;
            var errors = new List<Exception>();
            var pendingViews = new List<IPendingViewRequest>(module.PendingViews);
            // 必须先冻结全部终态。任一 Provider 的 Dispose 都可能同步取消同批的另一消费者。
            foreach (var pending in pendingViews)
            {
                pending.MarkOwnerClosed();
            }
            foreach (var pending in pendingViews)
            {
                try
                {
                    pending.ReleaseInvalidatedInputs();
                }
                catch (Exception error)
                {
                    errors.Add(error);
                }
            }
            // 保存会话身份，钩子内关闭并复用的实例不能被旧快照再次退出。
            var views = ViewManager.Snapshot(module);
            try
            {
                module.Exit();
            }
            catch (Exception error)
            {
                errors.Add(error);
            }

            ControllerManager.ExitAll(module, errors);

            ViewManager.ExitSessions(module, views, errors);
            ModelManager.ExitAll(module, errors);

            // 直到所属对象收尾，加载器仍需为本轮登记保留资源。表现请求在进入 Closing 时已冻结。
            module.Registration = null;
            _modules.Remove(module.ModuleName);
            _baseModules.Remove(module.ModuleName);
            _registrationOrder.RemoveAll(item => ReferenceEquals(item, module));

            module.State = ModuleState.Closed;
            if (deferredNotifications != null)
            {
                deferredNotifications.AddRange(pendingViews);
            }
            else
            {
                foreach (var pending in pendingViews)
                {
                    try
                    {
                        pending.PublishInvalidation();
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }
                }
            }

            if (errors.Count != 0)
            {
                throw new AggregateException($"Module close cleanup failed: {module.ModuleName}", errors).Flatten();
            }
        }

        /// <summary>先关闭普通模块，再关闭基础模块，每组按登记的逆序退出。</summary>
        /// <remarks>在关闭第一个模块前检查整批状态，不用此方法取消启动。关闭过程中重复调用会直接返回。
        /// 某个模块清理出错时仍尝试关闭其余模块。</remarks>
        /// <exception cref="InvalidOperationException">有模块正在构造、启动、单独关闭或执行 MVC 生命周期操作。</exception>
        /// <exception cref="AggregateException">所有模块均已尝试关闭，至少一项清理失败。</exception>
        public static void Shutdown()
        {
            if (Instance._isShuttingDown)
            {
                return;
            }

            if (Instance._creatingModules.Count != 0 || Instance._startingModules.Count != 0)
            {
                throw new InvalidOperationException("Cannot begin Shutdown during Module construction or startup.");
            }

            // 先核对全部模块，避免关到一半才发现某个模块仍在执行不能打断的生命周期回调。
            var order = new List<Module>();
            CollectShutdownGroup(order, baseModules: false);
            CollectShutdownGroup(order, baseModules: true);

            var errors = new List<Exception>();
            Instance._isShuttingDown = true;
            try
            {
                foreach (var module in order)
                {
                    try
                    {
                        Instance.CloseModule(module, allowBaseModule: true);
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }
                }
            }
            finally
            {
                Instance._isShuttingDown = false;
            }
            if (errors.Count != 0)
            {
                throw new AggregateException("Module Shutdown cleanup failed.", errors).Flatten();
            }
        }

        private static void CollectShutdownGroup(List<Module> order, bool baseModules)
        {
            for (int i = Instance._registrationOrder.Count - 1; i >= 0; i--)
            {
                var module = Instance._registrationOrder[i];
                if (!ReferenceEquals(GetModule(module.ModuleName), module))
                {
                    continue;
                }

                if (Instance._baseModules.ContainsKey(module.ModuleName) != baseModules)
                {
                    continue;
                }

                if (module.State == ModuleState.Closing)
                {
                    throw new InvalidOperationException("Cannot begin Shutdown during Module close.");
                }

                ValidateClose(module);
                order.Add(module);
            }
        }

        /// <summary>检查已关闭模块是否仍残留对象索引，防止带着旧归属重新启动。</summary>
        private static bool HasRegisteredObjects(Module module) =>
            module.OwnedViews.Count != 0 || module.Views.Count != 0 ||
            module.Controllers.Count != 0 || module.Models.Count != 0;

        /// <summary>关闭指定类型的普通模块并清理其所属对象。未登记或已在关闭时直接返回。</summary>
        /// <typeparam name="T">要精确匹配的模块类型。</typeparam>
        /// <remarks>清理顺序与 <see cref="CloseModule(string)"/> 相同。基础模块请用 <see cref="Shutdown"/> 关闭。</remarks>
        /// <exception cref="InvalidOperationException">目标是基础模块、正在启动或执行 MVC 生命周期回调，或已在全局关闭其他模块。</exception>
        /// <exception cref="AggregateException">清理出错。模块已注销，异常中包含各项清理错误。</exception>
        public static void CloseModule<T>() where T : Module
        {
            var module = GetModule<T>();
            if (module != null)
            {
                CloseModule(module);
            }
        }

        /// <summary>启动调用方构造的实例。适合在启动前注入依赖，或显式重启已经清理完毕的实例。</summary>
        /// <param name="module">待启动的实例。同一类型全名已有登记时，只接受原实例。</param>
        /// <returns>启动中返回同一请求，已运行时返回新的成功请求，否则返回本轮请求。没有资源输入时可同步完成。</returns>
        /// <remarks>登记后的启动失败通过 <see cref="StartUpModuleRequest.Exception"/> 报告。等待请求后还应核对
        /// <see cref="StartUpModuleRequest.IsCurrent"/>，完成回调可能已经关闭或重启了模块。</remarks>
        /// <exception cref="ArgumentNullException">实例为 null。</exception>
        /// <exception cref="InvalidOperationException">登记冲突、模块仍在构造或尚未清理完毕，或当前会话不允许启动。</exception>
        public static StartUpModuleRequest StartUpModule(Module module)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            return Instance.StartModule(module);
        }

        private StartUpModuleRequest StartModule(Module module, bool synchronous = false)
        {
            if (_isShuttingDown)
            {
                throw new InvalidOperationException("Cannot start a Module during Shutdown.");
            }
            if (_isSessionEnded || !ReferenceEquals(_executionSession, SingletonSessionState.ExecutionSession))
            {
                throw new InvalidOperationException("Cannot start a Module after its execution session ended.");
            }

            var type = module.GetType();
            if (_creatingModules.Contains(module.ModuleName))
            {
                throw new InvalidOperationException($"Module construction is in progress: {module.ModuleName}");
            }

            _modules.TryGetValue(module.ModuleName, out var registered);
            if (registered != null && !ReferenceEquals(registered, module))
            {
                throw new InvalidOperationException($"Module already registered: {module.ModuleName}");
            }

            if ((module.State == ModuleState.Starting || module.State == ModuleState.Running) && !ReferenceEquals(registered, module))
            {
                throw new InvalidOperationException($"Module lifecycle has no matching registration: {module.ModuleName}");
            }

            if (module.State == ModuleState.Starting)
            {
                if (synchronous)
                {
                    throw new InvalidOperationException($"Module is starting. Use StartAsync: {module.ModuleName}");
                }
                return _startingModules[type];
            }

            if (module.State == ModuleState.Running)
            {
                var completed = new StartUpModuleRequest(this, module);
                completed.Finish();
                return completed;
            }
            if (module.State != ModuleState.Created && module.State != ModuleState.Closed)
            {
                throw new InvalidOperationException($"Module must be cleaned before restarting: {module.ModuleName} ({module.State})");
            }

            if (module.State == ModuleState.Closed && HasRegisteredObjects(module))
            {
                throw new InvalidOperationException($"Closed Module still owns registered objects: {module.ModuleName}");
            }
            // 启动失败可能立即回滚，须在建立请求前排除尚未结束的对象事务。
            ValidateObjectTransactions(module);
            var request = new StartUpModuleRequest(this, module);
            // 业务钩子可能在本次调用返回前重新请求启动。先登记请求，重入时才会拿到同一份结果。
            module.State = ModuleState.Starting;
            _startingModules.Add(type, request);
            module.PendingStartup = request;
            try
            {
                Register(module, request);
                request.Begin(synchronous);
            }
            catch (Exception error)
            {
                if (!request.IsDone)
                {
                    request.Finish(error);
                }
                else
                {
                    Debug.LogException(error);
                }
            }
            return request;
        }

        /// <summary>提交启动状态或复用关闭管线回滚，并在释放旧启动记录后派发延迟的 View 失效通知。</summary>
        internal void CompleteStartup(StartUpModuleRequest request, Exception error)
        {
            var module = request.Module;
            if (!_startingModules.TryGetValue(module.GetType(), out var pending) || !ReferenceEquals(pending, request))
            {
                return;
            }

            var deferredNotifications = new List<IPendingViewRequest>();
            try
            {
                if (error == null)
                {
                    module.State = ModuleState.Running;
                }
                else if (_modules.TryGetValue(module.ModuleName, out var registered) && ReferenceEquals(registered, module))
                {
                    // 启动调用栈已展开；只绕过 Starting 和基础模块禁令，仍使用统一关闭管线。
                    module.State = ModuleState.StartFailed;
                    try
                    {
                        CloseModule(module, allowBaseModule: true, deferredNotifications);
                    }
                    catch (Exception cleanupError)
                    {
                        RequestErrors.AttachCleanupError(error, cleanupError);
                    }
                }
                else
                {
                    module.State = request.InitialState;
                }
            }
            finally
            {
                _startingModules.Remove(module.GetType());
                if (ReferenceEquals(module.PendingStartup, request))
                {
                    module.PendingStartup = null;
                }
                // View 通知可能重启同一实例，必须先释放旧请求。
                foreach (var pendingView in deferredNotifications)
                {
                    try
                    {
                        pendingView.PublishInvalidation();
                    }
                    catch (Exception notificationError)
                    {
                        Debug.LogException(notificationError);
                    }
                }
            }
        }

        /// <summary>每次推进前验证请求仍属于接受它的执行会话。</summary>
        internal bool MoveStartup(System.Collections.IEnumerator routine)
        {
            if (_isSessionEnded || !ReferenceEquals(_instance, this) ||
                !ReferenceEquals(_executionSession, SingletonSessionState.ExecutionSession) || !SingletonSessionState.CanRunExecution)
            {
                throw new InvalidOperationException("Module startup execution session has ended.");
            }
            return routine.MoveNext();
        }

        /// <summary>按运行时类型启动模块。优先复用已登记实例，缺失时反射调用公开无参构造函数。</summary>
        /// <param name="moduleType">非抽象且不含未绑定泛型参数的 Module 派生类型。</param>
        /// <returns>启动中返回同一请求，已运行时返回新的成功请求。启动阶段的失败记录在请求中。</returns>
        /// <exception cref="ArgumentNullException">类型为 null。</exception>
        /// <exception cref="ArgumentException">类型不满足模块要求。</exception>
        /// <exception cref="MissingMethodException">需要新建实例，但没有公开无参构造函数。</exception>
        /// <exception cref="System.Reflection.TargetInvocationException">模块构造函数抛出异常。</exception>
        /// <exception cref="InvalidOperationException">同名登记冲突、在构造中重入，或模块及当前会话的状态不允许启动。</exception>
        public static StartUpModuleRequest StartUpModule(Type moduleType) => StartByType(moduleType, synchronous: false);

        private static StartUpModuleRequest StartByType(Type moduleType, bool synchronous)
        {
            var owner = Instance;
            if (owner._isShuttingDown)
            {
                throw new InvalidOperationException("Cannot start a Module during Shutdown.");
            }
            if (owner._isSessionEnded)
            {
                throw new InvalidOperationException("Cannot start a Module after its execution session ended.");
            }

            if (moduleType == null)
            {
                throw new ArgumentNullException(nameof(moduleType));
            }

            if (!typeof(Module).IsAssignableFrom(moduleType) || moduleType.IsAbstract || moduleType.ContainsGenericParameters)
            {
                throw new ArgumentException("A concrete Module type is required.", nameof(moduleType));
            }

            var registered = GetModule(moduleType.FullName);
            if (registered != null)
            {
                if (registered.GetType() != moduleType)
                {
                    throw new InvalidOperationException($"Module name already registered: {moduleType.FullName}");
                }

                return owner.StartModule(registered, synchronous);
            }
            if (!owner._creatingModules.Add(moduleType.FullName))
            {
                throw new InvalidOperationException($"Module construction is in progress: {moduleType.FullName}");
            }

            Module module;
            try
            {
                module = (Module)Activator.CreateInstance(moduleType);
            }
            finally
            {
                owner._creatingModules.Remove(moduleType.FullName);
            }
            return owner.StartModule(module, synchronous);
        }

        /// <summary>启动或复用指定类型的模块，返回可用于协程等待、进度查询和错误检查的请求。</summary>
        /// <typeparam name="T">有公开无参构造函数的具体模块类型。</typeparam>
        /// <returns>启动中共享同一请求，已运行时返回新的成功请求。检查请求异常和本轮登记是否仍有效后再使用实例。</returns>
        /// <exception cref="InvalidOperationException">登记冲突、在构造中重入，或模块及当前会话的状态不允许启动。</exception>
        /// <exception cref="System.Reflection.TargetInvocationException">新建模块时构造函数抛出异常。</exception>
        public static StartUpModuleRequest StartUpModule<T>() where T : Module, new()
        {
            return StartUpModule(typeof(T));
        }

        /// <summary>同步取得运行中的模块。需要加载配置表或默认场景时请使用 <see cref="StartAsync{T}"/>。</summary>
        /// <typeparam name="T">有公开无参构造函数的具体模块类型。</typeparam>
        /// <returns>本轮仍有效的运行实例。已运行时直接复用，不再次执行启动钩子。</returns>
        /// <remarks>新启动需要资源时，在发起加载前拒绝并回滚登记。启动钩子失败时清理后重抛原异常。</remarks>
        /// <exception cref="InvalidOperationException">模块正在启动、新启动需要资源、状态不允许启动或交付前本轮登记已经结束。</exception>
        /// <exception cref="System.Reflection.TargetInvocationException">新建模块时构造函数抛出异常。</exception>
        public static T Start<T>() where T : Module, new() =>
            RequireRunning<T>(StartByType(typeof(T), synchronous: true));

        /// <summary>发起或加入本轮启动，等待配置、注册、默认场景和启动钩子完成后交付运行实例。</summary>
        /// <typeparam name="T">有公开无参构造函数的具体模块类型。</typeparam>
        /// <returns>成功时得到本轮仍有效的运行实例。已运行时复用实例，无需等待资源时可同步完成。</returns>
        /// <remarks>等待任务时会抛出启动失败的原异常。需要检查失败阶段时可通过 <see cref="StartUpModule{T}"/> 取得启动请求。</remarks>
        /// <exception cref="InvalidOperationException">状态不允许启动，或完成回调中关闭、重启等操作使本轮登记在交付前失效。</exception>
        /// <exception cref="System.Reflection.TargetInvocationException">新建模块时构造函数抛出异常。</exception>
        public static async Task<T> StartAsync<T>() where T : Module, new() =>
            RequireRunning<T>(await StartUpModule<T>().AsTask());

        private static T RequireRunning<T>(StartUpModuleRequest request) where T : Module
        {
            if (request.Exception != null)
            {
                ExceptionDispatchInfo.Capture(request.Exception).Throw();
            }
            // 完成回调可以关闭模块，甚至用同一个对象重新启动。只看 Running 会把新一轮实例交给旧等待者。
            if (!request.IsDone || !request.IsCurrent || request.Module.State != ModuleState.Running)
            {
                throw new InvalidOperationException($"Module registration ended before delivery: {request.Module.ModuleName}");
            }
            return (T)request.Module;
        }

        #endregion
    }
}
