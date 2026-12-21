using UnityEngine;

namespace YLFramework.Extensions
{
    /// <summary>切换存活 Behaviour 的启用状态，保持所属对象的激活设置。</summary>
    public static class MonoBehaviourExtension
    {
        /// <summary>设置组件的 enabled 状态，默认启用。</summary>
        /// <typeparam name="T">待切换的 Behaviour 类型。</typeparam>
        /// <param name="selfBehaviour">待切换的组件。</param>
        /// <param name="enable">true 启用，false 禁用。</param>
        /// <returns>原组件。</returns>
        public static T Enable<T>(this T selfBehaviour, bool enable = true) where T : Behaviour
        {
            selfBehaviour.enabled = enable;
            return selfBehaviour;
        }

        /// <summary>禁用指定组件。</summary>
        /// <typeparam name="T">待禁用的 Behaviour 类型。</typeparam>
        /// <param name="selfBehaviour">要禁用的组件。</param>
        /// <returns>原组件。</returns>
        public static T Disable<T>(this T selfBehaviour) where T : Behaviour
        {
            selfBehaviour.enabled = false;
            return selfBehaviour;
        }
    }
}
