using System;

namespace YLFramework.Extensions
{
    /// <summary>为普通对象提供链式回调、托管引用判空和引用类型转换。</summary>
    /// <remarks>IsNull 和 IsNotNull 只检查托管引用。判断 Unity 对象是否已销毁时请使用 Unity 的判空规则。</remarks>
    public static class SystemObjectExtension
    {
        /// <summary>在调用链中同步执行操作并保留传入值。</summary>
        /// <typeparam name="T">传给回调的值类型或引用类型。</typeparam>
        /// <param name="self">要传递的值，包括 null。</param>
        /// <param name="onDo">接收该值的操作，传 null 时跳过。</param>
        /// <returns>传入的原值或引用。</returns>
        public static T Self<T>(this T self, Action<T> onDo)
        {
            onDo?.Invoke(self);
            return self;
        }

        /// <summary>在调用链中同步转换当前值并返回转换结果。</summary>
        /// <typeparam name="T">转换前后共用的类型。</typeparam>
        /// <param name="self">交给转换函数的值，包括 null。</param>
        /// <param name="onDo">返回后续步骤所用值的函数。</param>
        /// <returns>函数的返回值，可以与原值不同。</returns>
        /// <exception cref="NullReferenceException">转换函数为 null。</exception>
        public static T Self<T>(this T self, Func<T, T> onDo)
        {
            return onDo.Invoke(self);
        }

        /// <summary>仅检查托管引用是否为空。</summary>
        /// <typeparam name="T">被检查的引用类型。</typeparam>
        /// <param name="selfObj">待测引用。</param>
        /// <returns>仅 null 返回 true，仍有托管引用的已销毁 Unity 对象返回 false。</returns>
        public static bool IsNull<T>(this T selfObj) where T : class
        {
            return null == selfObj;
        }

        /// <summary>仅检查托管引用是否存在。</summary>
        /// <typeparam name="T">被检查的引用类型。</typeparam>
        /// <param name="selfObj">待测引用。</param>
        /// <returns>非 null 时为 true，包括仍有托管引用的已销毁 Unity 对象。</returns>
        public static bool IsNotNull<T>(this T selfObj) where T : class
        {
            return null != selfObj;
        }

        /// <summary>使用 as 尝试转换引用，不调用用户定义的转换。</summary>
        /// <typeparam name="T">希望得到的引用类型。</typeparam>
        /// <param name="selfObj">待转换的对象。</param>
        /// <returns>兼容时返回原对象的目标类型引用，输入为空或不兼容时返回 null。</returns>
        public static T As<T>(this object selfObj) where T : class
        {
            return selfObj as T;
        }
    }
}
