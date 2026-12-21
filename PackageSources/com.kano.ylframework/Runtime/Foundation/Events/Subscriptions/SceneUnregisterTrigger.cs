using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using YLFramework.DependencyInjection;
using YLFramework.Singletons;

namespace YLFramework.Events
{
    /// <summary>在场景卸载时清理订阅的常驻组件，默认响应任意场景的卸载，包括叠加场景。</summary>
    /// <remarks>运行时通过 <see cref="Instance"/> 获取。指定场景的订阅只匹配登记时的场景。
    /// 宿主销毁或显式调用 <see cref="UnregisterTriggerBase.Unregister"/> 时尝试清理全部订阅。</remarks>
    public class SceneUnregisterTrigger : UnregisterTriggerBase, ISingleton
    {
        private readonly Dictionary<int, SubscriptionSet<IUnregister>> _sceneSubscriptions = new();
        private bool _isCleaningScenes;

        /// <summary>将订阅绑定到已加载的场景。场景无效或已卸载时立即注销，失败则交给基类保留并向外抛错。</summary>
        /// <param name="subscription">待托管的注销句柄；为 null 时忽略。</param>
        /// <param name="scene">捕获卸载归属的场景，后续不随宿主迁移改变。</param>
        /// <returns>原句柄；自动取消不会创建新订阅。</returns>
        public IUnregister AddUnregister(IUnregister subscription, Scene scene)
        {
            if (subscription == null)
            {
                return null;
            }

            if (IsClosed || !scene.IsValid() || !scene.isLoaded)
            {
                if (IsClosed)
                {
                    return base.AddUnregister(subscription);
                }

                try
                {
                    subscription.Unregister();
                }
                catch
                {
                    base.AddUnregister(subscription);
                    throw;
                }
                return subscription;
            }
            if (!_sceneSubscriptions.TryGetValue(scene.handle, out var subscriptions))
            {
                subscriptions = new SubscriptionSet<IUnregister>(ObjectReferenceComparer.Instance);
                _sceneSubscriptions.Add(scene.handle, subscriptions);
            }

            subscriptions.Add(subscription);
            return subscription;
        }

        /// <summary>仅解除该宿主对句柄的全部托管（AnyScene 及指定 Scene），不会取消订阅。</summary>
        /// <param name="subscription">要解除托管的句柄，按引用匹配。</param>
        public override void RemoveUnregister(IUnregister subscription)
        {
            base.RemoveUnregister(subscription);
            foreach (var subscriptions in _sceneSubscriptions.Values)
            {
                subscriptions.Remove(subscription);
            }
        }

        /// <summary>
        /// 全局唯一实例；Play 模式下首次访问时自动创建。
        /// </summary>
        public static SceneUnregisterTrigger Instance =>
            MonoSingletonProperty<SceneUnregisterTrigger>.Instance;

        /// <inheritdoc />
        public void OnSingletonInit()
        {
        }

        /// <summary>将宿主设为常驻隐藏对象，并连接全局场景卸载通知。</summary>
        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
            hideFlags = HideFlags.HideInHierarchy;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
        }

        /// <summary>先解除全局场景通知，再由基类关闭托管并尝试清理全部订阅。</summary>
        protected override void OnDestroy()
        {
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            base.OnDestroy();
        }

        /// <summary>清理任意场景责任及本场景的定向责任，将该轮聚合清理异常记录到 Unity 日志。</summary>
        private void OnSceneUnloaded(Scene scene)
        {
            try
            {
                ReleaseSubscriptions(scene.handle);
            }
            catch (Exception error)
            {
                Debug.LogException(error, this);
            }
        }

        /// <summary>显式清理和宿主销毁时同时注销默认订阅与绑定到各个场景的订阅。</summary>
        protected override void TriggerUnregisters() => ReleaseSubscriptions(null);

        /// <summary>捕获指定场景的本轮责任并逐项清理，同时保留失败项和重入新增项。</summary>
        /// <param name="sceneHandle">指定场景句柄；为 null 时涵盖全部场景，任意场景责任始终参与本轮。</param>
        private void ReleaseSubscriptions(int? sceneHandle)
        {
            if (_isCleaningScenes)
            {
                return;
            }

            _isCleaningScenes = true;
            // 在任何取消回调前捕获本轮场景集合，重入新增场景留到下一轮。
            var snapshot = new Dictionary<int, List<IUnregister>>();
            foreach (var pair in _sceneSubscriptions)
            {
                if (!sceneHandle.HasValue || pair.Key == sceneHandle.Value)
                {
                    snapshot.Add(pair.Key, new List<IUnregister>(pair.Value.DetachAll()));
                }
            }

            List<Exception> errors = null;
            try
            {
                try
                {
                    base.TriggerUnregisters();
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
                foreach (var pair in snapshot)
                {
                    try
                    {
                        SubscriptionCleanup.ReleaseAll(pair.Value, token => token.Unregister());
                    }
                    catch (Exception error)
                    {
                        (errors ??= new List<Exception>()).Add(error);
                    }
                    var subscriptions = _sceneSubscriptions[pair.Key];
                    foreach (var failure in pair.Value)
                    {
                        subscriptions.Add(failure);
                    }

                    if (subscriptions.Count == 0)
                    {
                        _sceneSubscriptions.Remove(pair.Key);
                    }
                }
            }
            finally
            {
                _isCleaningScenes = false;
            }
            SubscriptionCleanup.ThrowErrors(errors);
        }
    }
}
