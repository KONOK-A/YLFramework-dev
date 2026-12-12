using System;

namespace YLFramework.Resource
{
    /// <summary>不可变逻辑地址；按 ordinal 匹配，不修正大小写或猜测外部项目名。</summary>
    public readonly struct ResourceAddress : IEquatable<ResourceAddress>
    {
        /// <summary>资源所属项目的稳定标识，不是 Unity 工程目录或 Bundle 名。</summary>
        public string ProjectId
        {
            get;
        }
        /// <summary>项目内登记的逻辑路径；不等同于来源的物理 Locator。</summary>
        public string Path
        {
            get;
        }
        /// <summary>是否由构造器建立了项目和路径；不检查目录登记、资源存在或会话状态。</summary>
        public bool IsValid => ProjectId != null && Path != null;

        /// <summary>生成精确的 Addressables 键 projectId/path，保留原始大小写。</summary>
        /// <exception cref="ResourceException">默认地址不包含项目标识和路径。</exception>
        public string ToKey()
        {
            if (!IsValid)
            {
                throw new ResourceException(ResourceError.InvalidAddress,
                    "A project identifier and resource path are required.");
            }
            return ProjectId + "/" + Path;
        }

        /// <summary>校验并原样保存项目标识和逻辑路径。</summary>
        /// <param name="projectId">仅含允许 ASCII 字符的稳定项目标识。</param>
        /// <param name="path">使用正斜杠且不含空段、当前目录段或父目录段的逻辑路径。</param>
        public ResourceAddress(string projectId, string path)
        {
            ValidateId(projectId, nameof(projectId));
            ValidatePath(path, nameof(path));

            ProjectId = projectId;
            Path = path;
        }

        /// <summary>拒绝空标识、特殊目录名及约定字符集之外的字符。</summary>
        internal static void ValidateId(string value, string parameter)
        {
            if (string.IsNullOrEmpty(value) || value == "." || value == "..")
            {
                throw new ArgumentException("A nonempty stable identifier is required.", parameter);
            }

            foreach (var character in value)
            {
                if (!(character >= 'a' && character <= 'z' || character >= 'A' && character <= 'Z' ||
                      character >= '0' && character <= '9' || character == '_' || character == '-' || character == '.'))
                {
                    throw new ArgumentException("Identifiers only accept ASCII letters, digits, '.', '_' and '-'.", parameter);
                }
            }
        }

        /// <summary>验证精确路径的空白、控制字符和分段约束，不执行文件系统访问。</summary>
        internal static void ValidatePath(string value, string parameter)
        {
            if (string.IsNullOrWhiteSpace(value) || value != value.Trim() || value.IndexOf('\\') >= 0)
            {
                throw new ArgumentException("An exact nonempty forward-slash address is required.", parameter);
            }

            foreach (var character in value)
            {
                if (char.IsControl(character))
                {
                    throw new ArgumentException("Control characters are not allowed.", parameter);
                }
            }

            foreach (var segment in value.Split('/'))
            {
                if (segment.Length == 0 || segment == "." || segment == "..")
                {
                    throw new ArgumentException("Empty, '.' and '..' address segments are not allowed.", parameter);
                }
            }
        }

        /// <summary>按区分大小写的项目标识和路径比较地址。</summary>
        public bool Equals(ResourceAddress other) => ProjectId == other.ProjectId && Path == other.Path;
        /// <summary>按项目标识和路径比较同一类型的地址。</summary>
        public override bool Equals(object obj) => obj is ResourceAddress other && Equals(other);
        /// <summary>为项目标识和路径生成集合散列值，不作为跨进程的持久摘要。</summary>
        public override int GetHashCode()
        {
            unchecked
            {
                return (ProjectId?.GetHashCode() ?? 0) * 397 ^ (Path?.GetHashCode() ?? 0);
            }
        }
        /// <summary>判断两个地址是否具有相同的精确身份。</summary>
        public static bool operator ==(ResourceAddress left, ResourceAddress right) => left.Equals(right);
        /// <summary>判断两个地址的精确身份是否不同。</summary>
        public static bool operator !=(ResourceAddress left, ResourceAddress right) => !left.Equals(right);
        /// <summary>生成用于诊断的项目标识和路径文本。</summary>
        public override string ToString() => $"{ProjectId}:{Path}";
    }
}
