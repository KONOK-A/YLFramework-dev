using System;
using UnityEngine;
using YLFramework.Singletons;

namespace YLFramework.Actions
{
    /// <summary>当前场景的动作宿主，由 StartCurrentScene 等场景范围入口按需创建，随所在场景卸载。</summary>
    public class ActionKitCurrentScene : MonoSingletonHost<ActionKitCurrentScene>
    {
        /// <summary>当前缓存的场景宿主；保留原公开字段，调用方应通过 SceneComponent 取得实例。</summary>
        public static ActionKitCurrentScene CachedSceneComponent = null;
        /// <summary>自建宿主不设 DontDestroyOnLoad，随所属场景卸载一起销毁并取消其动作。</summary>
        protected override bool PersistentHost => false;

        /// <summary>获取已有场景宿主，缺失时尝试在当前活动场景创建。切换活动场景不迁移旧宿主，无法创建时可能为 null。</summary>
        /// <exception cref="System.InvalidOperationException">模块正在关停时抛出。</exception>
        public static ActionKitCurrentScene SceneComponent
        {
            get
            {
                if (ActionKit.IsShuttingDown)
                {
                    throw new InvalidOperationException("ActionKit is shutting down.");
                }

                if (!CachedSceneComponent || CachedSceneComponent.IsHostReleased)
                {
                    CachedSceneComponent = GetInstance(true);
                }
                return CachedSceneComponent;
            }
        }

        /// <summary>先调用基类 Awake 登记宿主，再隐藏组件。派生类重写时请保留这一步。</summary>
        protected override void Awake()
        {
            base.Awake();
            hideFlags = HideFlags.HideInHierarchy;
        }

        /// <summary>先调用基类释放宿主，再清空仍指向自身的场景缓存。派生类重写时须保留基类清理。</summary>
        protected override void OnDestroy()
        {
            try
            {
                base.OnDestroy();
            }
            finally
            {
                if (CachedSceneComponent == this)
                {
                    CachedSceneComponent = null;
                }
            }
        }

        // Shutdown 专用：只释放模块自建的宿主（借用场景组件时保留组件本身），再清空单例与静态缓存。
        internal static void ReleaseOwnedInstances()
        {
            foreach (var instance in FindObjectsByType<ActionKitCurrentScene>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID))
            {
                if (instance.OwnsHostGameObject)
                {
                    instance.ReleaseHost();
                }
            }
            ResetHostReference();
            CachedSceneComponent = null;
        }
    }
}
