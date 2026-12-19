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

    /// <summary>维护模块唯一注册、启动请求及统一关闭管线，协调业务对象的生命周期顺序。</summary>
    /// <remarks>注册在启动完成前即可查询。业务对象的所有权由调用方显式指定的模块决定。</remarks>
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

        /// <summary>
        /// 所有已注册模块的只读实时视图；Starting可见不代表已经Running。
        /// </summary>
        public static IReadOnlyDictionary<string, Module> AllModules => Instance._allModules;

        /// <summary>
        /// 已注册基础模块的只读实时视图，不允许外部修改权威索引。
        /// </summary>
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

        /// <summary>
        /// 按完整类型名查询已注册模块，包含 Starting 状态；不创建或启动实例。
        /// </summary>
        /// <param name="moduleTypeFullName">模块类型名称(含命名空间)</param>
        /// <returns>匹配的注册实例；不存在时为 null。</returns>
        public static Module GetModule(string moduleTypeFullName) =>
            AllModules.TryGetValue(moduleTypeFullName, out var module) ? module : null;

        /// <summary>
        /// 按具体类型查询已注册模块，不创建或启动实例。
        /// </summary>
        /// <typeparam name="T">模块的具体类型。</typeparam>
        /// <returns>匹配的注册实例；不存在时为 null。</returns>
        public static T GetModule<T>() where T : Module
        {
            return GetModule(typeof(T)) as T;
        }

        /// <summary>
        /// 按具体类型查询已注册实例；Starting可见，启动失败回滚后不可见。
        /// </summary>
        /// <param name="moduleType">要精确匹配的模块类型。</param>
        /// <returns>类型一致的注册实例；不存在时为 null。</returns>
        public static Module GetModule(Type moduleType)
        {
            if (moduleType == null)
            {
                throw new ArgumentNullException(nameof(moduleType));
            }

            var module = GetModule(moduleType.FullName);
            return module != null && module.GetType() == moduleType ? module : null;
        }

        /// <summary>
        /// 唯一关闭管线；基础模块及Starting拒绝，清理错误在Closed与注销后汇总报告。
        /// </summary>
        /// <param name="moduleTypeFullName">模块类型名称(含命名空间)</param> 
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
            Instance.CloseModule(module, false);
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

        /// <summary>
        /// 显式结束全部已注册模块，普通组先于基础组，各组逆注册顺序。
        /// Starting或对象生命周期事务中拒绝执行，不提供启动取消；清理继续并在结束后汇总错误。
        /// </summary>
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

            var order = new List<Module>();
            for (int group = 0; group < 2; group++)
            {
                for (int i = Instance._registrationOrder.Count - 1; i >= 0; i--)
                {
                    var module = Instance._registrationOrder[i];
                    if (!ReferenceEquals(GetModule(module.ModuleName), module))
                    {
                        continue;
                    }

                    if (Instance._baseModules.ContainsKey(module.ModuleName) != (group == 1))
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

            var errors = new List<Exception>();
            Instance._isShuttingDown = true;
            try
            {
                foreach (var module in order)
                {
                    try
                    {
                        Instance.CloseModule(module, true);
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

        /// <summary>检查已关闭模块是否仍残留对象索引，防止带着旧归属重新启动。</summary>
        private static bool HasRegisteredObjects(Module module) =>
            module.OwnedViews.Count != 0 || module.Views.Count != 0 ||
            module.Controllers.Count != 0 || module.Models.Count != 0;

        /// <summary>
        /// 关闭模块(泛型方式)
        /// </summary>
        /// <typeparam name="T">模块类型</typeparam>
        public static void CloseModule<T>() where T : Module
        {
            var module = GetModule<T>();
            if (module != null)
            {
                CloseModule(module);
            }
        }

        /// <summary>
        /// 启动唯一实例；Starting返回同一请求，Running返回新的已完成成功结果。
        /// 请求不池化；启动失败先回滚逻辑所有权再通知，正确清理后可显式重启。
        /// 基础模块同样回滚；身份冲突在建立本次请求前抛出异常，不清理实际拥有者。
        /// </summary>
        /// <param name="module">模块对象</param>
        /// <returns>本次启动请求、正在执行的同一请求，或 Running 实例的已完成成功请求。</returns>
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
            // 发布记录后才执行注册、协程和任何业务回调，支持无yield的同步完成与重入。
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
                        CloseModule(module, true, deferredNotifications);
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

        /// <summary>
        /// 复用指定具体类型的注册实例启动；尚未注册时先反射构造，不允许同类型构造重入。
        /// </summary>
        /// <param name="moduleType">模块类型</param>
        /// <returns>该实例对应的启动请求。</returns>
        public static StartUpModuleRequest StartUpModule(Type moduleType) => StartByType(moduleType, false);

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

        /// <summary>
        /// 复用或构造指定具体类型的模块，并交由统一启动管线处理。
        /// </summary>
        /// <typeparam name="T">模块类型</typeparam>
        /// <returns>该实例对应的启动请求。</returns>
        public static StartUpModuleRequest StartUpModule<T>() where T : Module, new()
        {
            return StartUpModule(typeof(T));
        }

        /// <summary>立即启动无需预载和切换场景的模块。正在启动或需要异步输入时明确拒绝。</summary>
        public static T Start<T>() where T : Module, new() =>
            RequireRunning<T>(StartByType(typeof(T), true));

        /// <summary>等待本轮启动完成，只返回仍处于 Running 的登记。失败时抛出原异常。</summary>
        public static async Task<T> StartAsync<T>() where T : Module, new() =>
            RequireRunning<T>(await StartUpModule<T>().AsTask());

        private static T RequireRunning<T>(StartUpModuleRequest request) where T : Module
        {
            if (request.Exception != null)
            {
                ExceptionDispatchInfo.Capture(request.Exception).Throw();
            }
            if (!request.IsDone || !request.IsCurrent || request.Module.State != ModuleState.Running)
            {
                throw new InvalidOperationException($"Module registration ended before delivery: {request.Module.ModuleName}");
            }
            return (T)request.Module;
        }

        #endregion
    }
}
