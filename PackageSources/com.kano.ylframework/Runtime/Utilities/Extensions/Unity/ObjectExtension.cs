using UnityEngine;

namespace YLFramework.Extensions
{
    /// <summary>为 Unity 对象提供克隆、命名、销毁及跨场景保留操作。</summary>
    /// <remarks>Gracefully 系列会跳过空引用和已销毁的对象，其他销毁方法直接调用 Object.Destroy。
    /// 克隆实例可与原对象共享引用的资源，销毁克隆体不会代为释放共享资源。</remarks>
    public static class ObjectExtension
    {
        /// <summary>按 Unity 的存活规则判断对象是否失效。</summary>
        /// <param name="selfObj">待检查的 Unity 引用。</param>
        /// <returns>引用为空或底层对象已销毁时返回 true，仅提交销毁请求时仍可能为 false。</returns>
        public static bool IsDestroy(this Object selfObj) => !selfObj;

        /// <summary>使用 Unity 的默认变换规则克隆对象。</summary>
        /// <typeparam name="T">原对象与克隆结果的 Unity 类型。</typeparam>
        /// <param name="selfObj">要克隆的存活对象。</param>
        /// <returns>由调用方管理生命周期的克隆体，克隆组件时返回副本上的对应组件。</returns>
        public static T Instantiate<T>(this T selfObj) where T : Object
        {
            return Object.Instantiate(selfObj);
        }

        /// <summary>在指定世界位置和旋转下克隆对象。</summary>
        /// <typeparam name="T">原对象与克隆结果的 Unity 类型。</typeparam>
        /// <param name="selfObj">要克隆的存活对象。</param>
        /// <param name="position">克隆体的世界位置。</param>
        /// <param name="rotation">克隆体的世界旋转。</param>
        /// <returns>由调用方管理生命周期的克隆体，克隆组件时返回副本上的对应组件。</returns>
        public static T Instantiate<T>(this T selfObj, Vector3 position, Quaternion rotation)
            where T : Object
        {
            return Object.Instantiate(selfObj, position, rotation);
        }


        /// <summary>在指定父级下克隆对象，显式指定世界位置和旋转。</summary>
        /// <typeparam name="T">原对象与克隆结果的 Unity 类型。</typeparam>
        /// <param name="selfObj">要克隆的存活对象。</param>
        /// <param name="position">克隆体的世界位置。</param>
        /// <param name="rotation">克隆体的世界旋转。</param>
        /// <param name="parent">克隆体的父变换，传 null 时挂到场景根。</param>
        /// <returns>由调用方管理生命周期的克隆体，克隆组件时返回副本上的对应组件。</returns>
        public static T Instantiate<T>(this T selfObj, Vector3 position, Quaternion rotation, Transform parent)
            where T : Object
        {
            return Object.Instantiate(selfObj, position, rotation, parent);
        }


        /// <summary>在父变换下克隆对象，选择保留世界变换或局部变换。</summary>
        /// <typeparam name="T">原对象与克隆结果的 Unity 类型。</typeparam>
        /// <param name="selfObj">要克隆的存活对象。</param>
        /// <param name="parent">克隆体的父变换，传 null 时挂到场景根。</param>
        /// <param name="worldPositionStays">true 保留原世界变换，false 沿用原局部变换。</param>
        /// <returns>由调用方管理生命周期的克隆体，克隆组件时返回副本上的对应组件。</returns>
        public static T InstantiateWithParent<T>(this T selfObj, Transform parent, bool worldPositionStays)
            where T : Object
        {
            return (T)Object.Instantiate((Object)selfObj, parent, worldPositionStays);
        }

        /// <summary>以组件所在对象为父级克隆，选择保留世界变换或局部变换。</summary>
        /// <typeparam name="T">原对象与克隆结果的 Unity 类型。</typeparam>
        /// <param name="selfObj">要克隆的存活对象。</param>
        /// <param name="parent">以该组件的 Transform 作为父级，组件为空或已销毁时挂到场景根。</param>
        /// <param name="worldPositionStays">true 保留原世界变换，false 沿用原局部变换。</param>
        /// <returns>由调用方管理生命周期的克隆体，克隆组件时返回副本上的对应组件。</returns>
        public static T InstantiateWithParent<T>(this T selfObj, Component parent, bool worldPositionStays)
            where T : Object
        {
            // 已销毁的 parent 按 Unity fake-null 视为 null，避免访问 parent.transform 抛异常
            var parentTransform = parent == null ? null : parent.transform;
            return (T)Object.Instantiate((Object)selfObj, parentTransform, worldPositionStays);
        }

        /// <summary>在父变换下克隆并沿用原局部变换。</summary>
        /// <typeparam name="T">原对象与克隆结果的 Unity 类型。</typeparam>
        /// <param name="selfObj">要克隆的存活对象。</param>
        /// <param name="parent">克隆体的父变换，传 null 时挂到场景根。</param>
        /// <returns>由调用方管理生命周期的克隆体，克隆组件时返回副本上的对应组件。</returns>
        public static T InstantiateWithParent<T>(this T selfObj, Transform parent) where T : Object
        {
            return Object.Instantiate(selfObj, parent, false);
        }

        /// <summary>在组件所在对象下克隆并沿用原局部变换。</summary>
        /// <typeparam name="T">原对象与克隆结果的 Unity 类型。</typeparam>
        /// <param name="selfObj">要克隆的存活对象。</param>
        /// <param name="parent">以该组件的 Transform 作为父级，组件为空或已销毁时挂到场景根。</param>
        /// <returns>由调用方管理生命周期的克隆体，克隆组件时返回副本上的对应组件。</returns>
        public static T InstantiateWithParent<T>(this T selfObj, Component parent) where T : Object
        {
            var parentTransform = parent == null ? null : parent.transform;
            return Object.Instantiate(selfObj, parentTransform, false);
        }


        /// <summary>修改 Unity 对象名称，组件与所属对象共享名称。</summary>
        /// <typeparam name="T">待命名的 Unity 对象类型。</typeparam>
        /// <param name="selfObj">要改名的对象。</param>
        /// <param name="name">写入 name 属性的新名称。</param>
        /// <returns>原对象。</returns>
        public static T Name<T>(this T selfObj, string name) where T : Object
        {
            selfObj.name = name;
            return selfObj;
        }


        /// <summary>直接请求 Unity 延迟销毁对象，返回时销毁可能尚未生效。</summary>
        /// <typeparam name="T">待销毁的 Unity 对象类型。</typeparam>
        /// <param name="selfObj">销毁目标，传入组件时仅销毁该组件。</param>
        public static void DestroySelf<T>(this T selfObj) where T : Object
        {
            Object.Destroy(selfObj);
        }

        /// <summary>仅对存活对象请求 Unity 延迟销毁。</summary>
        /// <typeparam name="T">待销毁的 Unity 对象类型。</typeparam>
        /// <param name="selfObj">销毁目标，传入组件时仅销毁该组件。</param>
        /// <returns>原引用，包括被跳过的空引用或已销毁对象。</returns>
        public static T DestroySelfGracefully<T>(this T selfObj) where T : Object
        {
            if (selfObj)
            {
                Object.Destroy(selfObj);
            }

            return selfObj;
        }

        /// <summary>请求 Unity 在指定秒数后销毁对象。</summary>
        /// <typeparam name="T">待销毁的 Unity 对象类型。</typeparam>
        /// <param name="selfObj">销毁目标，传入组件时仅销毁该组件。</param>
        /// <param name="afterDelay">受 Time.timeScale 影响的等待秒数。</param>
        /// <returns>原引用，销毁生效后不可再访问其 Unity 状态。</returns>
        public static T DestroySelfWithDelay<T>(this T selfObj, float afterDelay) where T : Object
        {
            Object.Destroy(selfObj, afterDelay);
            return selfObj;
        }

        /// <summary>仅对存活对象安排定时销毁。</summary>
        /// <typeparam name="T">待销毁的 Unity 对象类型。</typeparam>
        /// <param name="selfObj">销毁目标，传入组件时仅销毁该组件。</param>
        /// <param name="delay">受 Time.timeScale 影响的等待秒数。</param>
        /// <returns>原引用，包括被跳过的空引用或已销毁对象。</returns>
        public static T DestroySelfWithDelayGracefully<T>(this T selfObj, float delay) where T : Object
        {
            if (selfObj)
            {
                Object.Destroy(selfObj, delay);
            }

            return selfObj;
        }

        /// <summary>请求跨场景保留根对象及其整个子层级。</summary>
        /// <typeparam name="T">根对象或其组件的类型。</typeparam>
        /// <param name="selfObj">场景根对象或挂在其上的组件。</param>
        /// <returns>原引用，是否满足保留条件由 Unity 检查。</returns>
        public static T DontDestroyOnLoad<T>(this T selfObj) where T : Object
        {
            Object.DontDestroyOnLoad(selfObj);
            return selfObj;
        }
    }
}
