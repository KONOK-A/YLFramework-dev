using System;

namespace YLFramework.Singletons
{
    /// <summary>
    /// 指定 MonoSingleton 在 Hierarchy 中的查找/创建路径：
    /// 未采用场景候选时，才沿该路径逐级查找或补建承载 GameObject。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public class MonoSingletonPathAttribute : Attribute
    {
        /// <summary>
        /// 层级路径，例如 "YLFramework/Pool/GameObjectPool"（'/' 分隔）。
        /// </summary>
        public string HierarchyPath
        {
            get; private set;
        }

        /// <summary>
        /// 是否将新建的路径根设为跨场景常驻。默认开启，不改变已有父节点。
        /// </summary>
        public bool IsDontDestroy
        {
            get; private set;
        }

        /// <summary>
        /// 创建路径特性。
        /// </summary>
        /// <param name="hierarchyPath">层级路径，'/' 分隔；为空时无法沿路径查找，改在备用节点上添加组件。</param>
        /// <param name="isDontDestroy">是否让新建根节点或空路径的备用节点跨场景常驻。</param>
        public MonoSingletonPathAttribute(string hierarchyPath, bool isDontDestroy = true)
        {
            HierarchyPath = hierarchyPath;
            IsDontDestroy = isDontDestroy;
        }
    }
}
