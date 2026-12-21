using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using UnityEngine;
using UnityEngine.SceneManagement;
using YLFramework.Pooling;
using YLFramework.Singletons;
using YLFramework.Events;
using CoroutineStarter = YLFramework.Async.CoroutineStarter;
using UpdateManager = YLFramework.Update.UpdateManager;

namespace YLFramework.Core
{

    internal partial class ViewManager
    {
        #region 加载

        /// <summary>同步取得并初始化实例层级；参数接管后由本调用归还，实例失败时丢弃而非归还缓存。</summary>
        private static T LoadViewSync<T>(Module module, string assetName, GameObject prefab, Transform parent,
            LoadViewArgs args, bool named) where T : View
        {
            // 接管失败不进入finally，不能归还另一笔操作正在使用的参数。
            if (args != null)
            {
                args.Claim();
            }

            CorePrefabLookup source = null;
            bool transactionStarted = false;
            module?.BeginPresentationInput();
            try
            {
                EnsureOwner(module);
                if (!ReferenceEquals(parent, null) && !parent)
                {
                    throw new ArgumentException("View parent has been destroyed.", nameof(parent));
                }

                FindBackendRoot(module, parent);
                // 项目 getter 和 Provider 都能调用业务代码，必须在进入这些入口前保护本次登记。
                module.ViewTransactions++;
                transactionStarted = true;
                if (named)
                {
                    if (string.IsNullOrWhiteSpace(assetName))
                    {
                        throw new ArgumentException("View asset name is required.", nameof(assetName));
                    }

                    source = new CorePrefabLookup(module, assetName);
                    source.Resolve();
                    prefab = source.Lease.Prefab;
                    if (!prefab)
                    {
                        throw new InvalidOperationException($"View prefab is no longer valid: {assetName}.");
                    }
                }
                else
                {
                    if (!prefab)
                    {
                        throw new ArgumentNullException(nameof(prefab));
                    }

                    assetName = prefab.name;
                }
                var scene = parent ? parent.gameObject.scene : SceneManager.GetActiveScene();
                return CompleteCheckout<T>(module, prefab, assetName, parent, scene, args, null, source, null);
            }
            catch (Exception error)
            {
                try
                {
                    source?.Dispose();
                }
                catch (Exception cleanup)
                {
                    RequestErrors.AttachCleanupError(error, cleanup);
                }
                throw;
            }
            finally
            {
                try
                {
                    args?.Release();
                }
                finally
                {
                    if (transactionStarted)
                    {
                        module.EndViewTransaction();
                    }
                    module?.EndPresentationInput();
                }
            }
        }

        /// <summary>要求对象根节点具有 View 且可赋给请求类型，不以子节点组件代替根 View。</summary>
        private static T ValidateView<T>(GameObject obj) where T : View
        {
            var view = obj.GetComponent<View>();
            if (!view)
            {
                throw new InvalidOperationException($"Object {obj.name} has no root View component.");
            }

            if (view is T typed)
            {
                return typed;
            }

            throw new InvalidCastException($"View {view.GetType().FullName} cannot be loaded as {typeof(T).FullName}.");
        }

        /// <summary>先尝试停用损坏实例，并在停用抛错时仍请求销毁，不把它放回缓存。</summary>
        private static void DiscardInstance(GameObject instance)
        {
            try
            {
                instance.SetActive(false);
            }
            finally
            {
                UnityEngine.Object.Destroy(instance);
            }
        }

        /// <summary>按直接 Prefab 身份复用或创建实例，设置场景并激活，失败时由本次租约丢弃。</summary>
        private static CoreInstanceLease AcquireDirectInstance(GameObject prefab, Transform parent, Scene scene, bool panelCheckout = false)
        {
            var pool = GameObjectPool.Instance;
            string key = "YL.Core.Direct/" + prefab.GetInstanceID();
            var instance = pool.Allocate(key, parent);
            if (panelCheckout && instance)
            {
                var previous = instance.GetComponent<View>();
                if (!previous || !previous.DirectSource || !ReferenceEquals(previous.DirectSource, prefab))
                {
                    DiscardInstance(instance);
                    instance = null;
                }
            }
            bool created = !instance;
            if (created)
            {
                instance = pool.InstantiateInactive(prefab);
            }

            if (!instance)
            {
                throw new InvalidOperationException("Direct Prefab checkout failed.");
            }

            var lease = new DirectInstanceLease(pool, key, instance);
            try
            {
                if (created)
                {
                    CorePrefabLease.RecordTemplate(instance);
                    instance.transform.SetParent(parent, false);
                }

                if (!parent && instance.scene != scene)
                {
                    SceneManager.MoveGameObjectToScene(instance, scene);
                }

                if (panelCheckout)
                {
                    instance.GetComponent<View>().DirectSource = prefab;
                }

                instance.SetActive(true);
                return lease;
            }
            catch
            {
                lease.Discard();
                throw;
            }
        }

        internal static bool IsDirectLease(CoreInstanceLease lease) => lease is DirectInstanceLease;

        /// <summary>仅负责本次直接 Prefab 实例的归还或丢弃，不拥有源 Prefab，也不操作其他租约。</summary>
        private sealed class DirectInstanceLease : CoreInstanceLease
        {
            private readonly GameObjectPool _pool;
            private readonly string _key;
            private GameObject _instance;
            /// <summary>保存本次取得的实例及其缓存归还位置，不在构造时改变实例状态。</summary>
            internal DirectInstanceLease(GameObjectPool pool, string key, GameObject instance)
            {
                this._pool = pool;
                this._key = key;
                this._instance = instance;
            }
            /// <summary>尚未交还的实例；归还或丢弃后为 null。</summary>
            public override GameObject Instance => _instance;
            /// <summary>本租约是否仍持有 Unity 中存活的实例。</summary>
            public override bool IsValid => _instance;
            /// <summary>消费本次租约并归还缓存；池已销毁时改为丢弃实例。</summary>
            public override void Return()
            {
                var owned = _instance;
                _instance = null;
                if (!owned)
                {
                    return;
                }

                if (_pool)
                {
                    _pool.Recycle(_key, owned);
                }
                else
                {
                    DiscardInstance(owned);
                }
            }
            /// <summary>消费本次租约并销毁仍存活的实例；重复调用不再处理。</summary>
            public override void Discard()
            {
                var owned = _instance;
                _instance = null;
                if (owned)
                {
                    DiscardInstance(owned);
                }
            }
        }

        /// <summary>接管参数并建立独立异步请求，入口拒绝时只归还本次成功接管的参数。</summary>
        internal static LoadViewRequest<T> StartAsync<T>(Module module, string assetName, Transform parent, LoadViewArgs args,
            GameObject directPrefab = null) where T : View
        {
            if (args != null)
            {
                args.Claim();
            }

            LoadViewRequest<T> request;
            module?.BeginPresentationInput();
            try
            {
                try
                {
                    EnsureOwner(module);
                    if (string.IsNullOrWhiteSpace(assetName))
                    {
                        throw new ArgumentException("View asset name is required.", nameof(assetName));
                    }

                    if (!ReferenceEquals(parent, null) && !parent)
                    {
                        throw new ArgumentException("View parent has been destroyed.", nameof(parent));
                    }

                    FindBackendRoot(module, parent);
                    request = new LoadViewRequest<T>(module, assetName, parent, args, directPrefab);
                }
                catch (Exception error)
                {
                    if (args != null)
                    {
                        try
                        {
                            args.Release();
                        }
                        catch (Exception cleanupError)
                        {
                            RequestErrors.AttachCleanupError(error, cleanupError);
                        }
                    }
                    throw;
                }
                try
                {
                    if (CoroutineStarter.Start(request.Run()) == null && !request.IsDone)
                    {
                        request.FailToStart(new InvalidOperationException("View loading requires an active coroutine host."));
                    }
                }
                catch (Exception error)
                {
                    request.FailToStart(error);
                }
                return request;
            }
            finally
            {
                module?.EndPresentationInput();
            }
        }

        /// <summary>在异步等待结束后同步取得及初始化实例，跨业务回调复检请求有效性，失败丢弃本次实例。</summary>
        internal static T CompleteAsync<T>(Module module, GameObject prefab, string assetName, Transform parent, Scene scene,
            LoadViewArgs args, Action validate, CorePrefabLookup source, PanelManager.PanelOperation panelOperation = null) where T : View
        {
            module.ViewTransactions++;
            try
            {
                return CompleteCheckout<T>(module, prefab, assetName, parent, scene, args, validate, source, panelOperation);
            }
            finally
            {
                module.EndViewTransaction();
            }
        }

        // 直接和命名来源共用实例交割。窗口可继续持有来源，普通 View 登记前就交还临时租约。
        private static T CompleteCheckout<T>(Module module, GameObject prefab, string assetName, Transform parent, Scene scene,
            LoadViewArgs args, Action validate, CorePrefabLookup source, PanelManager.PanelOperation panelOperation) where T : View
        {
            var sourceView = ValidateView<T>(prefab);
            if (sourceView is PanelBase && panelOperation == null)
            {
                throw new InvalidOperationException("根 View 是 Panel，请使用 Module.OpenPanel/OpenPanelAsync。");
            }

            CoreInstanceLease instanceLease = null;
            try
            {
                validate?.Invoke();
                if (!ReferenceEquals(parent, null) && !parent)
                {
                    throw new ArgumentException("View parent was destroyed during acquisition.", nameof(parent));
                }
                FindBackendRoot(module, parent);
                instanceLease = source != null
                    ? source.Lease.Rent(parent, scene)
                    : AcquireDirectInstance(prefab, parent, scene, panelOperation != null);
                if (panelOperation == null)
                {
                    source?.TakeLease().Dispose();
                }
                var instance = instanceLease.Instance;
                if (!instance)
                {
                    throw new InvalidOperationException($"View instance load failed: {assetName}.");
                }

                if (!instanceLease.IsValid)
                {
                    throw new InvalidOperationException("View 实例租约已失效。");
                }

                validate?.Invoke();
                if (!ReferenceEquals(parent, null) && !parent)
                {
                    throw new ArgumentException("View parent was destroyed during acquisition.", nameof(parent));
                }
                var view = ValidateView<T>(instance);
                if (view is PanelBase && panelOperation == null)
                {
                    throw new InvalidOperationException("根 View 是 Panel，请使用 Module.OpenPanel/OpenPanelAsync。");
                }

                panelOperation?.ValidateAcquired(view);
                if (!parent && instance.scene != scene)
                {
                    SceneManager.MoveGameObjectToScene(instance, scene);
                }

                instance.transform.localPosition = Vector3.zero;
                InitializeHierarchy(module, new List<View>(instance.GetComponentsInChildren<View>(true)), view, assetName,
                    args, ref instanceLease, validate, panelOperation);
                return view;
            }
            catch (Exception error)
            {
                panelOperation?.MarkFailing(error);
                if (instanceLease != null)
                {
                    try
                    {
                        // 会话未接管租约时也可能已触发 OnEnable。只归还借入的场景子树，不干预已有登记。
                        if (instanceLease.IsValid)
                        {
                            DetachBeforeDiscard(instanceLease.Instance);
                        }
                    }
                    catch (Exception cleanupError)
                    {
                        RequestErrors.AttachCleanupError(error, cleanupError);
                    }
                    try
                    {
                        instanceLease.Discard();
                    }
                    catch (Exception cleanupError)
                    {
                        RequestErrors.AttachCleanupError(error, cleanupError);
                    }
                }
                throw;
            }
        }

        private static void DetachBeforeDiscard(GameObject instance)
        {
            if (!instance || !instance.TryGetComponent<View>(out var root) || root.BackendTemplateViews == null)
            {
                return;
            }

            var parent = instance.transform;
            foreach (var child in instance.GetComponentsInChildren<View>(true))
            {
                if (child && IsBorrowedRoot(child, root, parent))
                {
                    child.transform.SetParent(null, true);
                }
            }
        }

        internal static void InitView(Module module, View view, string prefabName, LoadViewArgs loadViewArgs)
        {
            if (loadViewArgs != null)
            {
                loadViewArgs.Claim();
            }

            module?.BeginPresentationInput();
            try
            {
                if (!view)
                {
                    throw new ArgumentNullException(nameof(view));
                }

                if (view.Module != null || view.Session != null || view.IsRemoving || view.IsAttaching)
                {
                    throw new InvalidOperationException("Cannot initialize an existing View session.");
                }

                CoreInstanceLease instanceLease = null;
                var lastSession = view.LastSession;
                try
                {
                    InitializeHierarchy(module, new List<View>(view.GetComponentsInChildren<View>(true)), view, prefabName,
                        loadViewArgs, ref instanceLease);
                }
                catch (Exception error)
                {
                    // InitView 的取得根没有租约；一旦建过会话，实例已由该会话结算。
                    if (view && view.Session == null && ReferenceEquals(view.LastSession, lastSession))
                    {
                        view.IsRemoving = true;
                        try
                        {
                            DiscardInstance(view.gameObject);
                        }
                        catch (Exception cleanupError)
                        {
                            RequestErrors.AttachCleanupError(error, cleanupError);
                        }
                        finally
                        {
                            view.IsRemoving = false;
                        }
                    }
                    throw;
                }
            }
            finally
            {
                try
                {
                    loadViewArgs?.Release();
                }
                finally
                {
                    module?.EndPresentationInput();
                }
            }
        }

        /// <summary>为单个组件建立会话并执行加载钩子；失败只回滚本次会话，参数读取权限限于回调窗口。</summary>
        private static long InitializeView(Module module, View view, string prefabName, LoadViewArgs args,
            View backendRoot, bool isAcquiredRoot, Action validate, ref CoreInstanceLease instanceLease,
            PanelManager.PanelOperation hierarchyOperation, PanelOpenData openData)
        {
            if (!view)
            {
                throw new ArgumentNullException(nameof(view));
            }

            if (view.Module != null || view.Session != null || view.IsRemoving)
            {
                throw new InvalidOperationException("Cannot initialize an existing View session.");
            }

            object session = null;
            GameObject instance = view.gameObject;
            bool transactionStarted = false;
            long openGeneration = 0;
            var panelOperation = isAcquiredRoot ? hierarchyOperation : null;
            try
            {
                EnsureOwner(module);
                view.AssetName = prefabName;
                AddView(module, view);
                session = view.Session;
                view.UsesBackend = isAcquiredRoot;
                view.BackendInstance = isAcquiredRoot ? instance : null;
                if (isAcquiredRoot)
                {
                    // 这之后由已登记的精确会话结算租约，即使初始化后续步骤失败。
                    view.BackendLease = instanceLease;
                    instanceLease = null;
                }

                view.BackendRoot = backendRoot;
                view.BackendRootSession = backendRoot != null ? backendRoot.Session : null;
                view.IsInitializing = true;
                module.ViewTransactions++;
                transactionStarted = true;

                var panel = view as PanelBase;
                if (panel)
                {
                    panel.DefersEvents = true;
                    panel.InitialOpen = panelOperation;
                    if (panelOperation != null)
                    {
                        panel.Configure(panelOperation.Root, panelOperation.Settings);
                    }
                    else
                    {
                        panel.Configure(PanelManager.RequireAttachedRoot(panel), panel.Defaults);
                    }
                }

                view.BeforeOnLoaded();
                validate?.Invoke();
                ValidateInitialization(module, view, session);

                // 从首个业务加载回调起，打开窗口的副作用已对外可见。先封住主动取消，再交给业务代码。
                panelOperation?.BeginCommit();
                view.InvokeLoaded(panel ? null : args);
                validate?.Invoke();
                ValidateInitialization(module, view, session);
                view.IsSessionLoaded = true;

                if (panel)
                {
                    panel.Open(openData, panel.EffectiveSettings, out openGeneration);
                    validate?.Invoke();
                    ValidateInitialization(module, view, session);
                    panel.DefersEvents = false;
                }

                view.ResumeEvents();
                validate?.Invoke();
                ValidateInitialization(module, view, session);
            }
            catch (Exception initializationError)
            {
                hierarchyOperation?.MarkFailing(initializationError);
                view.IsInitializing = false;
                if (view is PanelBase ended)
                {
                    ended.DefersEvents = false;
                    ended.InitialOpen = null;
                }
                view.IsSessionLoaded = false;
                view.DiscardOnExit = true;
                try
                {
                    if (session != null)
                    {
                        RemoveViewCore(module, view, session, destroyed: !view,
                            preserveInstance: !isAcquiredRoot, rollback: true);
                    }
                    else
                    {
                        view.AssetName = null;
                    }
                }
                catch (Exception cleanupError)
                {
                    RequestErrors.AttachCleanupError(initializationError, cleanupError);
                }
                throw;
            }
            finally
            {
                view.IsInitializing = false;
                if (view is PanelBase completedPanel)
                {
                    completedPanel.DefersEvents = false;
                    completedPanel.InitialOpen = null;
                }
                if (transactionStarted)
                {
                    module.EndViewTransaction();
                }
            }
            return openGeneration;
        }

        /// <summary>业务回调返回后复检实例、会话、数据绑定及 Panel 准备结果，拒绝提交已失效的初始化。</summary>
        private static void ValidateInitialization(Module module, View view, object session)
        {
            if (!view || !HasRegistration(module, view, session) || !view.HasValidModelBinding ||
                (view is PanelBase panel && (!panel.Canvas || !PanelManager.IsPreparedValid(panel))))
            {
                throw new InvalidOperationException("View initialization invalidated its instance, registration, Model binding or Panel Canvas.");
            }
        }

        internal static void AttachView(Module module, View view, LoadViewArgs args)
        {
            if (args != null)
            {
                args.Claim();
            }

            module?.BeginPresentationInput();
            try
            {
                if (view is PanelBase)
                {
                    throw new InvalidOperationException("场景 Panel 请使用 Module.AttachPanel。");
                }

                InitializeHierarchy(module, new List<View> { view }, null, args);
            }
            finally
            {
                try
                {
                    args?.Release();
                }
                finally
                {
                    module?.EndPresentationInput();
                }
            }
        }

        internal static void AttachPanel(Module module, PanelBase panel, PanelOpenData openData)
        {
            if (!panel)
            {
                throw new ArgumentNullException(nameof(panel));
            }

            module?.BeginPresentationInput();
            try
            {
                InitializeHierarchy(module, new List<View> { panel }, null, null, attachedOpenData: openData);
            }
            finally
            {
                module?.EndPresentationInput();
            }
        }

        /// <summary>正在打开的同模块 Panel 不能在数据钩子中重入其他 Panel 的打开。</summary>
        internal static void EnsurePanelOpenAllowed(Module module)
        {
            foreach (var view in module.OwnedViews.Values)
            {
                if (view is PanelBase panel && panel.OpeningSession != null && ReferenceEquals(panel.OpeningSession, panel.Session))
                {
                    throw new InvalidOperationException("OnOpen 期间不能重入本 Module 的 Panel 打开。");
                }
            }
        }

        internal static List<View> AttachViews(Module module, GameObject root)
        {
            EnsureOwner(module);
            if (!root)
            {
                throw new ArgumentNullException(nameof(root));
            }

            var views = new List<View>(root.GetComponentsInChildren<View>(true));
            InitializeHierarchy(module, views, null, null, filterImplicitPanels: true);
            return views;
        }

        internal static List<View> AttachViews(Module module, Scene scene)
        {
            EnsureOwner(module);
            if (!scene.IsValid() || !scene.isLoaded)
            {
                throw new ArgumentException("View scene must be loaded.", nameof(scene));
            }

            var views = new List<View>();
            foreach (var root in scene.GetRootGameObjects())
            {
                views.AddRange(root.GetComponentsInChildren<View>(true));
            }

            InitializeHierarchy(module, views, null, null, filterImplicitPanels: true);
            return views;
        }

        /// <summary>沿父链寻找同模块的取得实例根；拒绝跨模块归属或嵌入尚未结束的生命周期事务。</summary>
        private static View FindBackendRoot(Module module, Transform target)
        {
            View root = null;
            for (var parent = target; parent; parent = parent.parent)
            {
                if (GameObjectPoolData.IsCacheRoot(parent))
                {
                    throw new InvalidOperationException("Cannot attach a View under an inactive instance cache.");
                }

                // 只认最近的实例所有者，但仍须排除更外层的缓存根。
                if (root)
                {
                    continue;
                }

                var ancestor = parent.GetComponent<View>();
                if (!ancestor)
                {
                    continue;
                }

                if (ancestor.IsRemoving || ancestor.IsAttaching || ancestor.IsInitializing)
                {
                    throw new InvalidOperationException("Cannot attach under a View lifecycle transaction.");
                }

                if (!ancestor.UsesBackend)
                {
                    continue;
                }

                if (!ReferenceEquals(ancestor.Module, module))
                {
                    throw new InvalidOperationException("Acquired hierarchy belongs to another Module.");
                }

                root = ancestor;
            }
            return root;
        }

        /// <summary>尚无会话的有参 Panel 必须显式传参，批量纳管也跳过该 Panel 的子树。</summary>
        private static bool RequiresExplicitPanelAttach(View view, View acquiredRoot)
        {
            for (var parent = view.transform; parent && (!acquiredRoot || parent != acquiredRoot.transform); parent = parent.parent)
            {
                if (parent.TryGetComponent<PanelBase>(out var panel) && panel.OpenArgsType != null && panel.Session == null)
                {
                    return true;
                }
            }
            return false;
        }

        private static void ValidatePanelAttachment(PanelBase panel, PanelManager.PanelOperation opening,
            PanelOpenData attachedOpenData)
        {
            if (panel.Session == null)
            {
                var openData = opening != null ? opening.OpenData : attachedOpenData ?? PanelOpenData.None;
                panel.ValidateOpenData(openData);
            }

            var root = PanelManager.RequireAttachedRoot(panel);
            int layer;
            if (opening != null)
            {
                layer = opening.Settings.layer;
            }
            else if (panel.Session != null)
            {
                layer = panel.EffectiveSettings.layer;
            }
            else
            {
                layer = panel.Defaults.layer;
            }

            root.GetLayer(layer);
        }

        /// <summary>挂载已有对象，使用相同的批次事务但不接管实例租约。</summary>
        private static void InitializeHierarchy(Module module, List<View> views, string assetName, LoadViewArgs args,
            PanelOpenData attachedOpenData = null, bool filterImplicitPanels = false)
        {
            CoreInstanceLease instanceLease = null;
            InitializeHierarchy(module, views, null, assetName, args, ref instanceLease,
                attachedOpenData: attachedOpenData, filterImplicitPanels: filterImplicitPanels);
        }

        /// <summary>预检整批层级后只初始化未注册会话；失败逆序撤销本批新增会话，不撤销已有会话。</summary>
        private static void InitializeHierarchy(Module module, List<View> views, View acquiredRoot, string assetName,
            LoadViewArgs args, ref CoreInstanceLease instanceLease, Action validate = null,
            PanelManager.PanelOperation panelOperation = null, PanelOpenData attachedOpenData = null,
            bool filterImplicitPanels = false)
        {
            var addedSessions = new List<(View View, object Session)>();
            var backendRoots = new Dictionary<View, View>();
            List<(PanelBase Panel, long Generation)> pendingOpens = null;
            View outerBackendRoot = null;
            bool transactionStarted = false;
            try
            {
                EnsureOwner(module);
                if (acquiredRoot != null)
                {
                    outerBackendRoot = FindBackendRoot(module, acquiredRoot.transform);
                    if (acquiredRoot.Session != null)
                    {
                        // Instantiate / Rent 激活期间可能已经发生 Attach。外层租约尚未交付，
                        // 同一实例不能跳过参数和资源接管，按本次操作回滚临时挂接并丢弃该租约。
                        if (!acquiredRoot.UsesBackend && ReferenceEquals(acquiredRoot.Module, module))
                        {
                            addedSessions.Add((acquiredRoot, acquiredRoot.Session));
                        }
                        throw new InvalidOperationException("The acquired root was attached during activation.");
                    }
                    // 自定义后端也可直接交付尚未激活的原始模板。
                    acquiredRoot.RecordTemplateMembers(views);
                }

                if (acquiredRoot != null || filterImplicitPanels)
                {
                    views.RemoveAll(view => view && RequiresExplicitPanelAttach(view, acquiredRoot));
                }

                if (panelOperation == null && views.Exists(view => view is PanelBase panel && panel && panel.Session == null))
                {
                    EnsurePanelOpenAllowed(module);
                }

                foreach (var view in views)
                {
                    if (!view)
                    {
                        throw new ArgumentNullException(nameof(views));
                    }

                    if (!view.gameObject.scene.IsValid() || !view.gameObject.scene.isLoaded)
                    {
                        throw new ArgumentException("Only live scene instances can be attached.", nameof(views));
                    }

                    if (view.IsAttaching || view.IsInitializing || view.IsRemoving || view.IsUnbinding)
                    {
                        throw new InvalidOperationException("Cannot attach during a View lifecycle transaction.");
                    }

                    backendRoots.Add(view, acquiredRoot != null ? acquiredRoot : FindBackendRoot(module, view.transform));
                    if (view is PanelBase panel)
                    {
                        var opening = ReferenceEquals(view, acquiredRoot) ? panelOperation : null;
                        ValidatePanelAttachment(panel, opening, attachedOpenData);
                    }

                    if (view.Session != null || view.Module != null)
                    {
                        if (!view.IsLoaded || !CanReuseRegistration(module, view))
                        {
                            throw new InvalidOperationException("View already has a conflicting or incomplete registration.");
                        }
                    }
                }

                foreach (var view in views)
                {
                    view.IsAttaching = true;
                }

                module.ViewTransactions++;
                transactionStarted = true;
                foreach (var view in views)
                {
                    if (view.Session != null)
                    {
                        continue;
                    }

                    // 只有取得的根登记资源名并接管租约。显式挂接单个 View 时也可传入加载参数。
                    bool isAcquiredRoot = ReferenceEquals(view, acquiredRoot);
                    var viewAssetName = isAcquiredRoot ? assetName : null;
                    var viewArgs = isAcquiredRoot || views.Count == 1 ? args : null;
                    var backendRoot = isAcquiredRoot ? outerBackendRoot : backendRoots[view];
                    var openData = (isAcquiredRoot ? panelOperation?.OpenData : attachedOpenData) ?? PanelOpenData.None;

                    long generation = InitializeView(module, view, viewAssetName, viewArgs, backendRoot,
                        isAcquiredRoot, validate, ref instanceLease, panelOperation, openData);
                    addedSessions.Add((view, view.Session));
                    if (view is PanelBase panel)
                    {
                        pendingOpens ??= new List<(PanelBase, long)>();
                        pendingOpens.Add((panel, generation));
                    }
                }

                foreach (var entry in addedSessions)
                {
                    ValidateInitialization(module, entry.View, entry.Session);
                }

                validate?.Invoke();
                if (pendingOpens != null)
                {
                    foreach (var entry in pendingOpens)
                    {
                        entry.Panel.CommitOpen(entry.Generation);
                    }
                }
            }
            catch (Exception error)
            {
                panelOperation?.MarkFailing(error);
                // 未提交的会话不派发成功退出通知，已有绑定与 activeSelf 保持不变。
                foreach (var entry in addedSessions)
                {
                    if (!ReferenceEquals(entry.View.Session, entry.Session))
                    {
                        continue;
                    }

                    entry.View.IsSessionLoaded = false;
                    if (ReferenceEquals(entry.View, acquiredRoot))
                    {
                        entry.View.DiscardOnExit = true;
                    }
                }

                for (int i = addedSessions.Count - 1; i >= 0; i--)
                {
                    var entry = addedSessions[i];
                    try
                    {
                        RemoveViewCore(module, entry.View, entry.Session, destroyed: !entry.View,
                            preserveInstance: !entry.View.UsesBackend, rollback: true);
                    }
                    catch (Exception cleanupError)
                    {
                        RequestErrors.AttachCleanupError(error, cleanupError);
                    }
                }
                throw;
            }
            finally
            {
                if (transactionStarted)
                {
                    foreach (var view in views)
                    {
                        view.IsAttaching = false;
                    }

                    module.EndViewTransaction();
                }
            }
        }

        #endregion

        #region 加载(With LoadViewArgs)

        internal static T LoadView<T>(Module module, string assetName, Transform parent = null, LoadViewArgs loadViewArgs = null) where T : View
        {
            return LoadViewSync<T>(module, assetName, null, parent, loadViewArgs, named: true);
        }

        internal static T LoadView<T>(Module module, GameObject prefab, Transform parent = null, LoadViewArgs loadViewArgs = null) where T : View
        {
            return LoadViewSync<T>(module, null, prefab, parent, loadViewArgs, named: false);
        }

        internal static LoadViewRequest<T> LoadViewAsync<T>(Module module, string assetName,
            Transform parent = null, LoadViewArgs loadViewArgs = null) where T : View
        {
            return StartAsync<T>(module, assetName, parent, loadViewArgs);
        }

        #endregion



    }
}
