using System;
using UnityEngine;
using YLFramework.Async;

namespace YLFramework.Core
{
    public partial class PanelManager
    {
        /// <summary>同步解析并提交打开请求，交付前复核原会话及资源；无论成败都释放本请求输入。</summary>
        internal static T Load<T>(Module owner, string name, PanelBase prefab, PanelOpenData data, UIRootContext root, PanelOverrides overrides) where T : PanelBase
        {
            PanelOperation operation = null;
            owner?.BeginPresentationInput();
            try
            {
                operation = Accept(owner, name, prefab, data, root, overrides, typeof(T), asynchronous: false);
                operation.ResolveSync();
                Instance.Execute(operation);
                if (operation.Failure != null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(operation.Failure).Throw();
                }

                if (operation.Status != PanelOpenStatus.Succeeded)
                {
                    throw new InvalidOperationException("同步 Panel 交付前原 Session 已结束。");
                }

                return (T)operation.Result;
            }
            catch (Exception error)
            {
                if (operation?.IsPending == true)
                {
                    operation.Fail(error);
                }
                throw;
            }
            finally
            {
                try
                {
                    operation?.CompleteIfInterrupted();
                }
                finally
                {
                    owner?.EndPresentationInput();
                }
            }
        }

        /// <summary>接受独立异步消费者并启动协程；启动失败也通过该消费者的终态交付。</summary>
        internal static OpenPanelRequest<T> Start<T>(Module owner, string name, PanelBase prefab, PanelOpenData data, UIRootContext root, PanelOverrides overrides) where T : PanelBase
        {
            owner?.BeginPresentationInput();
            try
            {
                var operation = Accept(owner, name, prefab, data, root, overrides, typeof(T), asynchronous: true);
                var request = new OpenPanelRequest<T>(operation);
                try
                {
                    operation.SetCoroutine(CoroutineStarter.Start(operation.Run()));
                }
                catch (Exception error)
                {
                    operation.Fail(error);
                    operation.CompleteIfInterrupted();
                }
                return request;
            }
            finally
            {
                owner?.EndPresentationInput();
            }
        }

        /// <summary>校验打开入口，固定本次请求的模块登记、实际根和规则快照。</summary>
        private static PanelOperation Accept(Module owner, string name, PanelBase prefab, PanelOpenData data, UIRootContext root,
            PanelOverrides overrides, Type expected, bool asynchronous)
        {
            ViewManager.EnsureOwner(owner);
            ViewManager.EnsurePanelOpenAllowed(owner);

            bool named = name != null;
            if (named ? string.IsNullOrWhiteSpace(name) || !ReferenceEquals(prefab, null) : !prefab)
            {
                throw new ArgumentException("Panel 入口需要非空项目内路径或存活 Prefab。");
            }

            overrides.Validate();
            owner.ViewTransactions++;
            try
            {
                // 只有真正的 null 才继续回退；已销毁的显式根和绑定根均报错。
                var selected = root ?? owner.PanelRoot;
                if (ReferenceEquals(selected, null))
                {
                    selected = YLFrameworkRoot.Instance.GetPanelRoot();
                }
                else
                {
                    if (!selected)
                    {
                        throw new InvalidOperationException("显式或 Module 绑定的 Panel 根已销毁，不能回退默认根。");
                    }
                    RegisterPanelRoot(selected, overrides.Layer);
                }

                return new PanelOperation(owner, name, named ? null : prefab.gameObject, data, selected, owner.PanelRules, overrides,
                    expected, checked(++Instance._sequence), asynchronous);
            }
            finally
            {
                owner.EndViewTransaction();
            }
        }

        /// <summary>登记现有实际根，不抢占宿主默认角色、不改变场景或对象寿命。</summary>
        /// <param name="root">已加载场景中具有 Canvas、GraphicRaycaster 和有效层配置的 UI 根。</param>
        /// <exception cref="ArgumentNullException">根为空或已销毁。</exception>
        /// <exception cref="InvalidOperationException">根、层容器或遮罩结构无效。</exception>
        public static void RegisterRoot(UIRootContext root) => RegisterPanelRoot(root, null);

        private static void RegisterPanelRoot(UIRootContext root, int? layer)
        {
            if (!root)
            {
                throw new ArgumentNullException(nameof(root));
            }

            root.ValidateStructure(layer);
            var manager = Instance;
            manager._registeredRoots.Add(root);
            manager.RefreshInput();
            manager.SyncLateSubscription();
        }
        /// <summary>撤销根登记并协调依赖它的面板，不创建新的协调器或替代根。</summary>
        internal static void UnregisterRoot(UIRootContext root)
        {
            var manager = _instance;
            if (manager == null)
            {
                return;
            }

            manager._registeredRoots.Remove(root);
            manager.Reconcile();
        }
        internal static void RootChanged() => _instance?.Reconcile();
        /// <summary>从已有面板的真实祖先查找根；显式挂载不使用 Module 绑定或宿主默认根。</summary>
        internal static UIRootContext RequireAttachedRoot(PanelBase panel)
        {
            var root = panel.GetComponentInParent<UIRootContext>(true);
            if (!root)
            {
                throw new InvalidOperationException("已有 Panel 必须位于真实 UIRootContext 下；不会补根或搬到默认根。");
            }

            root.ValidateRoot();
            return root;
        }
    }
}
