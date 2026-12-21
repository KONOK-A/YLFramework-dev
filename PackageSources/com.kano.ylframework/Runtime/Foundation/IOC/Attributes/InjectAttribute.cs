using System;

namespace YLFramework.DependencyInjection
{
    /// <summary>标记由 IOC 容器注入的实例字段或属性，按成员类型和可选的注册名解析依赖。</summary>
    /// <remarks>只处理容器搜索模式选中的成员。属性有任一公开访问器就按公开成员筛选，可使用私有 setter。
    /// 只读字段、无 setter 的属性和索引器不支持注入。缺少必要依赖时抛出 <see cref="IOCInjectionException"/>，显式注册的 null 可注入。</remarks>
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
    public class InjectAttribute : Attribute
    {
        /// <summary>
        /// 创建无名称（默认注册）的注入标记。
        /// </summary>
        public InjectAttribute()
        {
        }

        /// <summary>
        /// 创建指定注册名称的注入标记。
        /// </summary>
        /// <param name="name">注册名称；null 与空字符串等价于无名注册。</param>
        public InjectAttribute(string name)
        {
            Name = name;
        }

        /// <summary>
        /// 注册名称；null 或空字符串表示使用无名注册。
        /// </summary>
        public string Name
        {
            get; set;
        }
    }
}
