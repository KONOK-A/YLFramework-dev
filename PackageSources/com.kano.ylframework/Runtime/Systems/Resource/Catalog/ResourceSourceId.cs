using System;

namespace YLFramework.Resource
{
    /// <summary>区分资源来源的稳定标识。构造或选择标识不会注册或切换加载后端。</summary>
    public readonly struct ResourceSourceId : IEquatable<ResourceSourceId>
    {
        /// <summary>Unity Resources 共享借用来源。</summary>
        public static ResourceSourceId Resources { get; } = new ResourceSourceId("resources");
        /// <summary>标识来自 AssetBundle 的内容。</summary>
        public static ResourceSourceId AssetBundle { get; } = new ResourceSourceId("asset-bundle");
        /// <summary>从绝对本地文件路径创建纹理的来源。</summary>
        public static ResourceSourceId LocalTexture { get; } = new ResourceSourceId("local-texture");
        /// <summary>从显式 HTTP(S) URL 创建纹理的来源。</summary>
        public static ResourceSourceId UrlTexture { get; } = new ResourceSourceId("url-texture");
        /// <summary>由 Editor 模拟装配提供的来源；声明标识本身不会注册后端。</summary>
        public static ResourceSourceId Editor { get; } = new ResourceSourceId("editor");
        /// <summary>精确的来源标识文本；默认结构体为 null。</summary>
        public string Value
        {
            get;
        }
        /// <summary>是否已通过构造器建立标识，不表示对应后端已装配。</summary>
        public bool IsValid => Value != null;
        /// <summary>校验稳定标识的字符集并原样保存。</summary>
        /// <param name="value">区分大小写的非空标识，仅含 ASCII 字母、数字、点、下划线和连字符。</param>
        /// <exception cref="ArgumentException">标识为空、是单点或双点，或含不允许的字符。</exception>
        public ResourceSourceId(string value)
        {
            ResourceAddress.ValidateId(value, nameof(value));
            Value = value;
        }
        /// <summary>按区分大小写的标识文本比较来源。</summary>
        /// <param name="other">待比较的来源标识。</param>
        /// <returns>标识文本完全相同时为 true，两个默认值也相等。</returns>
        public bool Equals(ResourceSourceId other) => Value == other.Value;
        /// <summary>判断给定对象是否为具有相同标识文本的 ResourceSourceId。</summary>
        /// <param name="obj">可能装箱的来源标识。</param>
        /// <returns>仅当对象是等值的 ResourceSourceId 时为 true。</returns>
        public override bool Equals(object obj) => obj is ResourceSourceId other && Equals(other);
        /// <summary>生成集合查找用散列值，不作为持久化身份。</summary>
        /// <returns>标识文本的散列值，未初始化时为零。</returns>
        public override int GetHashCode() => Value?.GetHashCode() ?? 0;
        /// <summary>返回来源文本，默认结构体使用无效标识提示。</summary>
        /// <returns>原始文本，未初始化时为 <c>&lt;invalid-source&gt;</c>。</returns>
        public override string ToString() => Value ?? "<invalid-source>";
    }

}
