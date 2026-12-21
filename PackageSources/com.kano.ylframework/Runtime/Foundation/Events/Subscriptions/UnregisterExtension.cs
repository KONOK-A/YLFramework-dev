using UnityEngine;
using UnityEngine.SceneManagement;

namespace YLFramework.Events
{
    /// <summary>
    /// 注销句柄的生命周期绑定扩展：把注册得到的 <see cref="IUnregister"/> 挂到 GameObject 生命周期上自动注销。
    /// </summary>
    public static class UnregisterExtension
    {
        /// <summary>在宿主 GameObject 收到 OnDestroy 时注销本次订阅。</summary>
        /// <param name="subscription">待托管的注销句柄。为 null 时忽略。</param>
        /// <param name="gameObject">传入 null 或已销毁的对象时立即注销。</param>
        /// <returns>传入的注销句柄。</returns>
        /// <remarks>从未激活的宿主可能收不到 OnDestroy，调用方须自行清理。</remarks>
        public static IUnregister UnregisterWhenGameObjectDestroyed(this IUnregister subscription, GameObject gameObject)
        {
            if (subscription == null)
            {
                return null;
            }

            if (!gameObject)
            {
                subscription.Unregister();
                return subscription;
            }
            var trigger = gameObject.GetComponent<OnDestroyUnregisterTrigger>();
            if (!trigger)
            {
                trigger = gameObject.AddComponent<OnDestroyUnregisterTrigger>();
            }
            return trigger.AddUnregister(subscription);
        }

        /// <summary>
        /// 当指定组件的 GameObject 被销毁时自动注销。
        /// </summary>
        /// <typeparam name="T">用来定位宿主 GameObject 的组件类型。</typeparam>
        /// <param name="subscription">待托管的注销句柄。</param>
        /// <param name="component">仅销毁该组件不会触发注销。传入 null 或已销毁组件时立即注销。</param>
        /// <returns>传入的注销句柄。</returns>
        public static IUnregister UnregisterWhenGameObjectDestroyed<T>(this IUnregister subscription, T component)
            where T : Component
        {
            return subscription.UnregisterWhenGameObjectDestroyed(component ? component.gameObject : null);
        }

        /// <summary>
        /// 下一次实际 OnDisable 时注销，不在绑定 inactive 对象时立即取消，也不在 Enable 时自动重订。
        /// </summary>
        /// <param name="subscription">待托管的注销句柄。</param>
        /// <param name="gameObject">监听其停用消息的宿主。为 null 或已销毁时立即注销。</param>
        /// <returns>传入的注销句柄。</returns>
        public static IUnregister UnregisterWhenDisabled(this IUnregister subscription, GameObject gameObject)
        {
            if (subscription == null)
            {
                return null;
            }

            if (!gameObject)
            {
                subscription.Unregister();
                return subscription;
            }
            var trigger = gameObject.GetComponent<OnDisableUnregisterTrigger>();
            if (!trigger)
            {
                trigger = gameObject.AddComponent<OnDisableUnregisterTrigger>();
            }
            return trigger.AddUnregister(subscription);
        }

        /// <summary>
        /// 当指定组件的 GameObject 被禁用（OnDisable）时自动注销。
        /// </summary>
        /// <typeparam name="T">用来定位宿主 GameObject 的组件类型。</typeparam>
        /// <param name="subscription">待托管的注销句柄。</param>
        /// <param name="component">单独禁用此组件不会触发注销。传入 null 或已销毁组件时立即注销。</param>
        /// <returns>传入的注销句柄。</returns>
        public static IUnregister UnregisterWhenDisabled<T>(this IUnregister subscription, T component)
            where T : Component
        {
            return subscription.UnregisterWhenDisabled(component ? component.gameObject : null);
        }

        /// <summary>
        /// 任意场景卸载时自动注销（包括 additive 场景；不区分 active scene）。
        /// 运行时创建常驻单例触发器，语义详见 <see cref="SceneUnregisterTrigger"/>。
        /// </summary>
        /// <param name="subscription">待托管的注销句柄。</param>
        /// <returns>传入的注销句柄。</returns>
        public static IUnregister UnregisterWhenAnySceneUnloaded(this IUnregister subscription)
        {
            if (subscription == null)
            {
                return null;
            }

            return SceneUnregisterTrigger.Instance.AddUnregister(subscription);
        }

        /// <summary>将订阅绑定到指定的场景实例，仅在该场景卸载时自动注销。</summary>
        /// <param name="subscription">需要随场景结束的注销句柄。为 null 时忽略。</param>
        /// <param name="scene">按登记时的场景句柄匹配，不随活动场景切换或对象迁移而改变。</param>
        /// <returns>原句柄。场景无效或未加载时直接尝试注销，无需创建宿主。注销失败时抛出原异常。</returns>
        public static IUnregister UnregisterWhenSceneUnloaded(this IUnregister subscription, Scene scene)
        {
            if (subscription == null)
            {
                return null;
            }

            if (!scene.IsValid() || !scene.isLoaded)
            {
                subscription.Unregister();
                return subscription;
            }
            return SceneUnregisterTrigger.Instance.AddUnregister(subscription, scene);
        }
    }
}
