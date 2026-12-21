using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using UnityEngine;
using UnityEngine.SceneManagement;
using YLFramework.Singletons;
using YLFramework.Events;
using CoroutineStarter = YLFramework.Async.CoroutineStarter;
using UpdateManager = YLFramework.Update.UpdateManager;

namespace YLFramework.Core
{

    internal partial class ViewManager
    {
        /// <summary>先使旧扫描轮次失效，再解除更新及场景卸载监听，避免在途回调继续使用旧跟踪状态。</summary>
        private static void EndPruneRound()
        {
            _pruneRound = null;
            var subscription = _pruneSubscription;
            _pruneSubscription = null;
            subscription?.Unregister();
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
        }

        /// <summary>按本轮模块快照清理死对象，跳过仍在 View 事务中的模块及已经结束的扫描轮次。</summary>
        private static void PruneDestroyedSessions(object round)
        {
            // 从未激活过的对象不会收到 OnDestroy。按受管索引补查，发现死对象才为它们建立快照。
            _pruneOwners.Clear();
            _pruneOwners.AddRange(_sceneOwners);
            foreach (var module in _pruneOwners)
            {
                if (!ReferenceEquals(_pruneRound, round))
                {
                    break;
                }

                if (module.ViewTransactions != 0)
                {
                    continue;
                }

                try
                {
                    PruneDestroyed(module);
                }
                catch (Exception error)
                {
                    Debug.LogException(error);
                }
            }
            _pruneOwners.Clear();
        }

        #region 添加
        internal static void AddView(Module module, View view)
        {
            EnsureOwner(module);
            if (!view)
            {
                throw new ArgumentNullException(nameof(view));
            }

            if (view.IsRemoving || view.IsUnbinding)
            {
                throw new InvalidOperationException("Cannot register a View during exit or unbinding.");
            }

            if (view.Module != null || view.Session != null)
            {
                if (!ReferenceEquals(view.Module, module))
                {
                    throw new InvalidOperationException("View is already owned by another Module.");
                }

                if (view.IsInitializing || view.IsRemoving)
                {
                    throw new InvalidOperationException("Cannot register a View during its lifecycle callback.");
                }

                if (CanReuseRegistration(module, view))
                {
                    return;
                }

                throw new InvalidOperationException("View owner and registration do not match.");
            }
            int id = view.GetInstanceID();
            if (module.OwnedViews.ContainsKey(id) ||
                (!string.IsNullOrEmpty(view.AssetName) && module.Views.TryGetValue(view.AssetName, out var existing) && existing.ContainsKey(id)))
            {
                throw new InvalidOperationException($"View ID {id} is already registered.");
            }

            view.RegisteredId = id;
            view.Session = new object();
            view.LastSession = view.Session;
            view.Module = module;
            module.OwnedViews.Add(id, view);
            if (!string.IsNullOrEmpty(view.AssetName))
            {
                if (!module.Views.TryGetValue(view.AssetName, out var named))
                {
                    module.Views.Add(view.AssetName, named = new Dictionary<int, View>());
                }

                named.Add(id, view);
            }
            TrackScene(module, view);
        }

        internal static void EnsureOwner(Module module)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            if (!SingletonSessionState.CanRunExecution)
            {
                throw new InvalidOperationException("Views cannot be acquired outside an active execution session.");
            }

            module.EnsureCanAddObjects();
        }

        // 只有重复登记和挂接需要复核名称索引，初始化回调后的热路径只查真实归属。
        private static bool CanReuseRegistration(Module module, View view) =>
            HasRegistration(module, view, view.Session) && (string.IsNullOrEmpty(view.AssetName) ||
                module.Views.TryGetValue(view.AssetName, out var named) &&
                named.TryGetValue(view.RegisteredId, out var registered) && ReferenceEquals(registered, view));

        /// <summary>对象与登记会话决定归属。名称索引只用于查询。</summary>
        private static bool HasRegistration(Module module, View view, object session) =>
            session != null && ReferenceEquals(view.Module, module) && ReferenceEquals(view.Session, session) &&
            module.OwnedViews.TryGetValue(view.RegisteredId, out var registered) && ReferenceEquals(registered, view);

        #endregion

        #region 移除

        internal static void RemoveView(Module module, View view)
        {
            if (ReferenceEquals(view, null))
            {
                return;
            }

            RemoveView(module, view, view.Session);
        }

        internal static void RemoveView(Module module, View view, object session, bool destroyed = false)
        {
            module?.BeginPresentationInput();
            try
            {
                RemoveViewCore(module, view, session, destroyed, preserveInstance: false, rollback: false);
            }
            finally
            {
                module?.EndPresentationInput();
            }
        }

        /// <summary>按精确会话清理视图；实例移除事件在解绑前通知，全局移除事件与关闭钩子在撤销索引后通知，清理错误逐项汇总。</summary>
        private static void RemoveViewCore(Module module, View view, object session,
            bool destroyed, bool preserveInstance, bool rollback)
        {
            // Unity 对象销毁后仍要按包装引用和原会话清理登记。
            if (module == null || ReferenceEquals(view, null) || !HasRegistration(module, view, session))
            {
                return;
            }

            if (view.IsRemoving)
            {
                return;
            }

            if (view.IsInitializing || view.IsUnbinding || (view.IsAttaching && !rollback))
            {
                throw new InvalidOperationException("Cannot close a View during initialization, attachment or unbinding.");
            }

            if (!rollback && !destroyed)
            {
                EnsureNoOpeningPanelRetired(module, view, session);
            }
            if (!rollback && view is PanelBase closingPanel)
            {
                PanelManager.MarkRequestsBeforeClose(closingPanel, session);
            }

            bool shouldNotify = view.IsSessionLoaded;
            view.IsRemoving = true;
            view.IsSessionLoaded = false;
            module.ViewTransactions++;
            var errors = new List<Exception>();
            bool shouldDiscard = view.DiscardOnExit ||
                (view is PanelBase policy && !policy.EffectiveSettings.cacheOnClose);
            bool usesBackend = view.UsesBackend;
            GameObject instance = null;
            if (usesBackend)
            {
                instance = view.BackendInstance;
            }
            else if (!destroyed && view)
            {
                instance = view.gameObject;
            }

            var instanceLease = view.BackendLease;
            if (usesBackend)
            {
                // 卸载中的场景实例可能尚未变为 fake-null，但已不能归还缓存。
                if (destroyed || (instance && (!instance.scene.IsValid() || !instance.scene.isLoaded)))
                {
                    shouldDiscard = true;
                }

                RetireBackendChildren(view, session, rollback, errors);
            }

            try
            {
                view.StopEvents();
            }
            catch (Exception error)
            {
                errors.Add(error);
                shouldDiscard = true;
            }
            if (shouldNotify)
            {
                view.NotifyRemoved(errors);
            }

            try
            {
                view.InvokeRemove();
            }
            catch (Exception error)
            {
                errors.Add(error);
                shouldDiscard = true;
            }
            try
            {
                view.DetachModel();
            }
            catch (Exception error)
            {
                errors.Add(error);
                shouldDiscard = true;
            }
            List<CorePrefabLease> panelSources = null;
            try
            {
                PanelManager.ReleaseView(view, out panelSources);
            }
            catch (Exception error)
            {
                errors.Add(error);
                shouldDiscard = true;
            }
            if (usesBackend && view)
            {
                // 用户钩子或原生回调可能把另一会话移入，归还前再按当前层级结算。
                RetireBackendChildren(view, session, rollback, errors);
                shouldDiscard |= MissingTemplateView(view);
            }

            shouldDiscard |= view.DiscardOnExit;
            var currentBackend = GetRetiringBackend(view);
            bool isNestedBackend = usesBackend && !ReferenceEquals(currentBackend, null);
            if (shouldDiscard && !usesBackend && !ReferenceEquals(currentBackend, null))
            {
                currentBackend.DiscardOnExit = true;
            }

            var borrowedPanel = !usesBackend && instance ? view as PanelBase : null;
            bool shouldDetachBorrowed = !usesBackend && instance && currentBackend &&
                IsBorrowedRoot(view, currentBackend, currentBackend.transform);
            bool shouldSuspendTypedChild = borrowedPanel && currentBackend &&
                borrowedPanel.OpenArgsType != null && !rollback;
            var panelRoot = borrowedPanel ? borrowedPanel.Root : null;
            int panelLayer = borrowedPanel ? borrowedPanel.EffectiveSettings.layer : 0;
            if (shouldDetachBorrowed && !rollback)
            {
                // 借用子树自己的退出钩子也可能移入其他仍登记的 View。
                RetireBackendChildren(currentBackend, currentBackend.Session, rollback: false, errors, subtree: view);
            }

            // 撤销当前会话后仍保持Removing，直到实例处理结束，禁止OnDisable重入复活。
            DetachIndexes(module, view, session);
            if (shouldDetachBorrowed && !rollback)
            {
                RetireBorrowedView(view, panelRoot, panelLayer, errors);
            }
            else if (!preserveInstance || shouldSuspendTypedChild)
            {
                ReleaseInstance(instance, instanceLease, usesBackend, isNestedBackend, shouldDiscard, errors);
            }
            try
            {
                PanelManager.ReleaseSources(panelSources);
            }
            catch (Exception error)
            {
                errors.Add(error);
            }
            view.IsRemoving = false;
            module.EndViewTransaction();
            if (shouldNotify)
            {
                try
                {
                    if (EventBus.TryGetDefault(out var bus))
                    {
                        bus.SendAll(CoreEvents.ViewRemoved, view);
                    }
                }
                catch (Exception error)
                {
                    errors.Add(error);
                }
                // 广播可以复用同一组件；不把旧完成钩子派发给已开启过的新会话。
                if (ReferenceEquals(view.LastSession, session))
                {
                    try
                    {
                        view.NotifyClosed();
                    }
                    catch (Exception error)
                    {
                        errors.Add(error);
                    }
                }
            }
            ThrowCleanupErrors(errors);
        }

        /// <summary>沿当前父链找最近的实例租约根。组件已销毁时，只有上次记住的根仍处于原会话才可使用。</summary>
        private static View GetRetiringBackend(View view)
        {
            if (view)
            {
                var parent = FindLiveBackendAncestor(view.transform.parent);
                view.BackendRoot = parent;
                view.BackendRootSession = parent ? parent.Session : null;
                return parent;
            }

            var previous = view.BackendRoot;
            return !ReferenceEquals(previous, null) && ReferenceEquals(previous.Session, view.BackendRootSession)
                ? previous : null;
        }

        private static View FindLiveBackendAncestor(Transform parent)
        {
            for (; parent; parent = parent.parent)
            {
                if (parent.TryGetComponent<View>(out var view) && view.UsesBackend && view.Session != null)
                {
                    return view;
                }
            }

            return null;
        }

        private static void RetireBackendChildren(View backend, object session, bool rollback, List<Exception> errors, View subtree = null)
        {
            var parent = subtree ? subtree.gameObject : backend.BackendInstance;
            if (parent)
            {
                var children = parent.GetComponentsInChildren<View>(true);
                // 后代先退出，借用父 Panel 脱离时不会带走仍登记的普通子 View。
                for (int i = children.Length - 1; i >= 0 && parent; i--)
                {
                    var child = children[i];
                    if (!child || child == backend || child == subtree || child.IsRemoving)
                    {
                        continue;
                    }
                    if (child.Session == null)
                    {
                        // 根绑定失败时，激活回调借来的场景子树可能还没轮到登记。
                        if (!subtree && IsBorrowedRoot(child, backend, parent.transform))
                        {
                            try
                            {
                                child.transform.SetParent(null, true);
                            }
                            catch (Exception error)
                            {
                                errors.Add(error);
                            }
                        }
                        continue;
                    }

                    var current = GetRetiringBackend(child);
                    if (ReferenceEquals(current, backend) || (!backend && !current && child.transform.IsChildOf(parent.transform)))
                    {
                        Retire(child, child.Session);
                    }
                }
            }

            if (!subtree)
            {
                List<(View View, object Session)> destroyed = null;
                foreach (var child in backend.Module.OwnedViews.Values)
                {
                    if (!child && ReferenceEquals(child.BackendRoot, backend) && ReferenceEquals(child.BackendRootSession, session))
                    {
                        (destroyed ??= new List<(View, object)>()).Add((child, child.Session));
                    }
                }

                if (destroyed != null)
                {
                    foreach (var child in destroyed)
                    {
                        Retire(child.View, child.Session);
                    }
                }
            }

            void Retire(View child, object childSession)
            {
                var owner = child.Module;
                try
                {
                    owner?.BeginPresentationInput();
                    try
                    {
                        RemoveViewCore(owner, child, childSession, destroyed: !child,
                            preserveInstance: !child.UsesBackend, rollback: rollback);
                    }
                    finally
                    {
                        owner?.EndPresentationInput();
                    }
                }
                catch (Exception error)
                {
                    errors.Add(error);
                }
            }
        }

        private static bool MissingTemplateView(View backend)
        {
            foreach (var member in backend.BackendTemplateViews)
            {
                if (!member || !member.transform.IsChildOf(backend.transform))
                {
                    return true;
                }
            }
            return false;
        }

        // 后代先退出，只有借用子树的最外层需要脱离，内部的父子关系保持不变。
        private static bool IsBorrowedRoot(View view, View backend, Transform root)
        {
            var members = backend.BackendTemplateViews;
            if (view == backend || members.Contains(view))
            {
                return false;
            }

            // 根组件可能已销毁，仍由租约持有的实例才是借用子树的边界。
            for (var node = view.transform.parent; node; node = node.parent)
            {
                if (node == root)
                {
                    return true;
                }
                if (node.TryGetComponent<View>(out var ancestor) && !members.Contains(ancestor))
                {
                    return false;
                }
            }
            return false;
        }

        private static void RetireBorrowedView(View view, UIRootContext root, int layer, List<Exception> errors)
        {
            if (!view)
            {
                return;
            }

            try
            {
                view.gameObject.SetActive(false);
                if (!view)
                {
                    return;
                }

                var backend = FindLiveBackendAncestor(view.transform.parent);
                if (!backend || backend.BackendTemplateViews.Contains(view) || !view.gameObject.scene.isLoaded)
                {
                    return;
                }
                if (view is not PanelBase panel)
                {
                    view.transform.SetParent(null, true);
                    return;
                }

                Transform parent = root && root.HasValidStructure ? root.GetLayer(layer) : null;
                if (!parent || FindLiveBackendAncestor(parent))
                {
                    parent = root && !FindLiveBackendAncestor(root.transform) ? root.transform : null;
                }
                PanelInputGate.Reparent(panel, parent);
            }
            catch (Exception error)
            {
                errors.Add(error);
            }
        }

        private static void ReleaseInstance(GameObject instance, CoreInstanceLease lease, bool usesBackend,
            bool isNestedBackend, bool shouldDiscard, List<Exception> errors)
        {
            // 独立取得的实例需要脱离外层缓存子树，即使脱离失败也要结算本次实例责任。
            if (isNestedBackend && instance)
            {
                try
                {
                    instance.transform.SetParent(null, true);
                }
                catch (Exception error)
                {
                    errors.Add(error);
                    shouldDiscard = true;
                }
            }

            if (lease != null && !shouldDiscard)
            {
                try
                {
                    lease.Return();
                    return;
                }
                catch (Exception error)
                {
                    errors.Add(error);
                }
            }

            try
            {
                if (lease != null)
                {
                    // 租约结算可以重入后端，抛错后也由后端负责物理实例。
                    lease.Discard();
                }
                else if (instance)
                {
                    if (usesBackend && shouldDiscard)
                    {
                        DiscardInstance(instance);
                    }
                    else
                    {
                        instance.SetActive(false);
                    }
                }
            }
            catch (Exception error)
            {
                errors.Add(error);
            }
        }

        /// <summary>只撤销仍匹配的旧会话索引与引用；保留 LastSession 以识别后续通知中的重新进入。</summary>
        private static void DetachIndexes(Module module, View view, object session)
        {
            if (!ReferenceEquals(view.Session, session) || !ReferenceEquals(view.Module, module))
            {
                return;
            }

            if (module.OwnedViews.TryGetValue(view.RegisteredId, out var owned) && ReferenceEquals(owned, view))
            {
                module.OwnedViews.Remove(view.RegisteredId);
            }

            if (!string.IsNullOrEmpty(view.AssetName) && module.Views.TryGetValue(view.AssetName, out var named))
            {
                if (named.TryGetValue(view.RegisteredId, out var registered) && ReferenceEquals(registered, view))
                {
                    named.Remove(view.RegisteredId);
                }

                if (named.Count == 0)
                {
                    module.Views.Remove(view.AssetName);
                }
            }
            view.ClearViewRemovedHandlers();
            view.AssetName = null;
            view.UsesBackend = false;
            view.BackendInstance = null;
            view.BackendLease = null;
            view.BackendRoot = null;
            view.BackendRootSession = null;
            view.SceneHandle = 0;
            view.DiscardOnExit = false;
            view.Module = null;
            view.Session = null;
            if (view is PanelBase panel)
            {
                panel.EndPanelSession();
            }

            if (module.OwnedViews.Count == 0)
            {
                _sceneOwners.Remove(module);
                if (_sceneOwners.Count == 0)
                {
                    EndPruneRound();
                }
            }
        }

        internal static void ThrowCleanupErrors(List<Exception> errors)
        {
            if (errors.Count == 1)
            {
                ExceptionDispatchInfo.Capture(errors[0]).Throw();
            }

            if (errors.Count > 1)
            {
                throw new AggregateException("View cleanup failed.", errors).Flatten();
            }
        }

        /// <summary>沿已记录的实例归属链检查 OnOpen 保护，拒绝退役正在打开的 Panel 或其取得根。</summary>
        private static void EnsureNoOpeningPanelRetired(Module module, View root, object session)
        {
            foreach (var candidate in module.OwnedViews.Values)
            {
                if (!(candidate is PanelBase panel) || panel.OpeningSession == null || !ReferenceEquals(panel.OpeningSession, panel.Session))
                {
                    continue;
                }

                var current = candidate;
                var currentSession = candidate.Session;
                while (!ReferenceEquals(current, null))
                {
                    if (ReferenceEquals(current, root) && ReferenceEquals(currentSession, session))
                    {
                        throw new InvalidOperationException("OnOpen 期间不能关闭当前 Panel 或退役其 backend 祖先。");
                    }

                    var parent = GetRetiringBackend(current);
                    if (ReferenceEquals(parent, null))
                    {
                        break;
                    }

                    currentSession = parent.Session;
                    current = parent;
                }
            }
        }

        #endregion

        #region 清空

        internal static void ClearView(Module module)
        {
            ClearSessions(module, Snapshot(module));
        }

        internal static void ClearView(Module module, string assetName)
        {
            if (assetName == null)
            {
                throw new ArgumentNullException(nameof(assetName));
            }

            var sessions = Snapshot(module);
            sessions.RemoveAll(item => item.Key.AssetName != assetName);
            ClearSessions(module, sessions);
        }

        internal static void ClearView<T>(Module module) where T : View
        {
            var sessions = Snapshot(module);
            sessions.RemoveAll(item => !(item.Key is T));
            ClearSessions(module, sessions);
        }

        internal static List<KeyValuePair<View, object>> Snapshot(Module module)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            var sessions = new List<KeyValuePair<View, object>>(module.OwnedViews.Count);
            foreach (var view in module.OwnedViews.Values)
            {
                sessions.Add(new KeyValuePair<View, object>(view, view.Session));
            }
            // 先从独立借出的实例根发起退出，由它清理内部会话，避免单独停用模板子节点影响下次复用。
            sessions.Sort((left, right) => right.Key.UsesBackend.CompareTo(left.Key.UsesBackend));
            return sessions;
        }

        /// <summary>先预检整批会话再逐项退出；快照携带会话身份，旧条目不能关闭后来复用的组件会话。</summary>
        private static void ClearSessions(Module module, List<KeyValuePair<View, object>> sessions)
        {
            foreach (var session in sessions)
            {
                if (session.Key)
                {
                    EnsureNoOpeningPanelRetired(module, session.Key, session.Value);
                }
            }

            var errors = new List<Exception>();
            ExitSessions(module, sessions, errors);
            ThrowCleanupErrors(errors);
        }

        internal static void ExitSessions(Module module, List<KeyValuePair<View, object>> sessions, List<Exception> errors)
        {
            foreach (var session in sessions)
            {
                try
                {
                    RemoveView(module, session.Key, session.Value, destroyed: !session.Key);
                }
                catch (Exception error)
                {
                    errors.Add(error);
                }
            }
        }

        /// <summary>只在发现 Unity 对象已销毁时建立死会话列表，并通过统一退出入口清除残留归属。</summary>
        private static void PruneDestroyed(Module module)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            List<KeyValuePair<View, object>> dead = null;
            foreach (var view in module.OwnedViews.Values)
            {
                if (!view)
                {
                    if (dead == null)
                    {
                        dead = new List<KeyValuePair<View, object>>();
                    }

                    dead.Add(new KeyValuePair<View, object>(view, view.Session));
                }
            }

            if (dead != null)
            {
                ClearSessions(module, dead);
            }
        }

        #endregion


    }
}
