using UnityEngine;

namespace YLFramework.Samples.Resource
{
    /// <summary>由样例创建并登记到 Addressables 的配置资产，运行时通过场景中保存的资产引用加载。</summary>
    public sealed class ResourceStartupExampleData : ScriptableObject
    {
        /// <summary>在所属 Scope 存活期间借读的示例文本。</summary>
        public string text;
    }
}
