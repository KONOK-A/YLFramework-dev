using System;
using System.CodeDom;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CSharp;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;

namespace YLFramework.Editor.Resource
{
    /// <summary>从 Addressables 当前发布的地址和标签生成保留原始键值的 C# 常量。</summary>
    public static class ResourceCodeGenerator
    {
        internal enum ReferenceState
        {
            New,
            Changed,
            Unchanged,
            Blocked
        }

        internal sealed class ReferencePreview
        {
            internal string Source
            {
                get;
            }
            internal int AddressCount
            {
                get;
            }
            internal int LabelCount
            {
                get;
            }
            internal ReferenceState State
            {
                get;
            }
            internal string Message
            {
                get;
            }
            internal string OutputFingerprint
            {
                get;
            }

            internal ReferencePreview(string source, int addressCount, int labelCount, ReferenceState state,
                string outputFingerprint = null, string message = null)
            {
                Source = source;
                AddressCount = addressCount;
                LabelCount = labelCount;
                State = state;
                OutputFingerprint = outputFingerprint;
                Message = message;
            }
        }

        /// <summary>在编辑器空闲时写入资源常量源码，首次生成时同时建立专用的程序集定义。</summary>
        /// <param name="settings">要检查发布键的 Addressables 设置。</param>
        /// <param name="directory">Assets 下的独立输出目录。默认使用 Assets/YLFrameworkData/Generated/ResourceReferences。
        /// 首次写入请选择尚不存在的目录，更新时只能包含本工具的完整输出及对应元数据。</param>
        /// <param name="namespace">生成 ResourceNames 的命名空间，默认为 YLFramework.Resources。</param>
        /// <returns>写入新内容时返回 true。既有结果通过归属检查且内容未变时返回 false。</returns>
        /// <remarks>不主动刷新 AssetDatabase。只读预览见 <see cref="GenerateSource(AddressableAssetSettings, string)"/>。</remarks>
        /// <exception cref="ArgumentNullException">设置为空或已销毁，或目录为 null。</exception>
        /// <exception cref="ArgumentException">目录或命名空间格式无效。</exception>
        /// <exception cref="InvalidOperationException">编辑器状态不允许写入、生成键冲突、输出归属不明或程序集身份重复。</exception>
        /// <exception cref="IOException">读取已有输出或写入文件失败。</exception>
        public static bool GenerateReferences(AddressableAssetSettings settings,
            string directory = ResourceReferenceOutput.DirectoryPath, string @namespace = "YLFramework.Resources")
        {
            RequireSettledEditor();
            return ResourceReferenceOutput.Publish(directory, GenerateSource(settings, @namespace));
        }

        internal static bool GenerateReviewedReferences(string directory, ReferencePreview preview)
        {
            RequireSettledEditor();
            return ResourceReferenceOutput.PublishWithFingerprint(directory, preview.Source, preview.OutputFingerprint);
        }

        private static void RequireSettledEditor()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                throw new InvalidOperationException("请退出运行模式并等待编译和导入结束后，再生成资源常量。");
            }
        }

        /// <summary>读取当前发布键与输出归属，供工作台确认将写入的代码。</summary>
        internal static ReferencePreview PreviewReferences(AddressableAssetSettings settings,
            string directory = ResourceReferenceOutput.DirectoryPath, string @namespace = "YLFramework.Resources")
        {
            string source = null;
            int addressCount = 0;
            int labelCount = 0;
            try
            {
                source = GenerateSource(settings, @namespace, out addressCount, out labelCount, useAuthoringMessages: true);
                var output = ResourceReferenceOutput.Preview(directory, source);
                var state = !output.HasExistingOutput ? ReferenceState.New :
                    output.HasChanges ? ReferenceState.Changed : ReferenceState.Unchanged;
                return new ReferencePreview(source, addressCount, labelCount, state, output.Fingerprint);
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException ||
                error is IOException || error is UnauthorizedAccessException)
            {
                return new ReferencePreview(source, addressCount, labelCount, ReferenceState.Blocked, message: error.Message);
            }
        }

        private const string AddressSection = "Addresses";
        private const string LabelSection = "Labels";

        internal sealed class AddressConstantLookup
        {
            private readonly HashSet<(AddressableAssetGroup Group, string Guid, string Address)> _entries;
            private readonly Dictionary<string, string> _members;
            private readonly string _blockedReason;

            internal AddressConstantLookup(HashSet<(AddressableAssetGroup Group, string Guid, string Address)> entries,
                Dictionary<string, string> members = null, string blockedReason = null)
            {
                _entries = entries;
                _members = members;
                _blockedReason = blockedReason;
            }

            internal bool TryGetName(AddressableAssetGroup group, string guid, string address,
                out string name, out string disabledReason)
            {
                name = null;
                disabledReason = group ? ResourceAddressablesAuthoring.GetAddressPublicationBlock(group) : "该条目缺少分组";
                if (disabledReason != null)
                {
                    return false;
                }
                if (!_entries.Contains((group, guid, address)))
                {
                    disabledReason = "此条目没有可生成的地址常量";
                    return false;
                }
                if (_blockedReason != null)
                {
                    disabledReason = _blockedReason;
                    return false;
                }

                name = "ResourceNames." + AddressSection + "." + _members[address];
                return true;
            }
        }

        /// <summary>按当前发布键建立只读查询，不生成代码或检查输出目录。</summary>
        internal static AddressConstantLookup CreateAddressConstantLookup(AddressableAssetSettings settings)
        {
            var entries = new HashSet<(AddressableAssetGroup Group, string Guid, string Address)>();
            var published = ResourceAddressablesAuthoring.Inspect(settings, onPublishedAddress: (group, entry) =>
                entries.Add((group, entry.guid, entry.address)));
            if (published.Errors.Count != 0)
            {
                return new AddressConstantLookup(entries, blockedReason: "请先处理发布键诊断中的错误");
            }
            if (HasConflictingResourceNamesType("YLFramework.Resources"))
            {
                return new AddressConstantLookup(entries, blockedReason: "已有其他程序集定义了 ResourceNames");
            }

            using var provider = new CSharpCodeProvider();
            try
            {
                var addresses = ReadMembers(AddressSection, published.Addresses, provider, useAuthoringMessages: true);
                ReadMembers(LabelSection, published.Labels, provider, useAuthoringMessages: true);
                return new AddressConstantLookup(entries, addresses.ToDictionary(item => item.Value, item => item.Identifier,
                    StringComparer.Ordinal));
            }
            catch (InvalidOperationException error)
            {
                return new AddressConstantLookup(entries, blockedReason: error.Message);
            }
        }

        /// <summary>在内存中按当前配置生成 ResourceNames 源码，不检查输出目录，也不写文件。</summary>
        /// <param name="settings">提供可发布地址及已用标签的 Addressables 设置。</param>
        /// <param name="namespace">以点号分隔的 C# 命名空间，不接受带 @ 前缀的标识符。默认使用 YLFramework.Resources。</param>
        /// <returns>包含 Addresses 和 Labels 两个常量类的文本。各组按原始键的字符编码顺序排序，常量值保留原始大小写。</returns>
        /// <exception cref="ArgumentNullException">设置为空或已销毁。</exception>
        /// <exception cref="ArgumentException">命名空间为空或无效。</exception>
        /// <exception cref="InvalidOperationException">发布键校验失败、常量名无效或重复，或其他程序集已经声明同名类型。</exception>
        public static string GenerateSource(AddressableAssetSettings settings, string @namespace = "YLFramework.Resources") =>
            GenerateSource(settings, @namespace, out _, out _);

        private static string GenerateSource(AddressableAssetSettings settings, string @namespace,
            out int addressCount, out int labelCount, bool useAuthoringMessages = false)
        {
            if (!settings)
            {
                throw new ArgumentNullException(nameof(settings));
            }
            using var provider = new CSharpCodeProvider();
            if (string.IsNullOrWhiteSpace(@namespace) || @namespace.Contains('@') ||
                @namespace.Split('.').Any(part => !provider.IsValidIdentifier(part)))
            {
                throw new ArgumentException("无效的 C# 命名空间：" + @namespace, nameof(@namespace));
            }
            var published = ResourceAddressablesAuthoring.Inspect(settings);
            if (published.Errors.Count != 0)
            {
                var errors = useAuthoringMessages
                    ? published.Issues.Where(issue => issue.IsError).Select(issue => issue.Title + "\n" + issue.DisplayDetail)
                    : published.Errors;
                throw new InvalidOperationException(string.Join("\n", errors));
            }
            if (HasConflictingResourceNamesType(@namespace))
            {
                throw new InvalidOperationException("已有其他程序集定义了 ResourceNames，请选择不同的命名空间。");
            }
            var text = new StringBuilder("// Generated from official Addressables Entries and Labels. Do not edit.\nnamespace ")
                .Append(@namespace).Append("\n{\n")
                .Append("    /// <summary>根据当前 Addressables 设置生成的资源键。修改条目后需重新生成。</summary>\n")
                .Append("    public static class ResourceNames\n    {\n");
            Append(AddressSection, published.Addresses);
            Append(LabelSection, published.Labels);
            addressCount = published.Addresses.Count;
            labelCount = published.Labels.Count;
            return text.Append("    }\n}\n").ToString();

            void Append(string name, IEnumerable<string> values)
            {
                var isAddress = name == AddressSection;
                text.Append(isAddress
                    ? "        /// <summary>按地址查找单个资源，常量值保留原始路径和大小写。</summary>\n"
                    : "        /// <summary>已使用的资源标签，同一标签可匹配多个资源。</summary>\n");
                text.Append("        public static class ").Append(name).Append("\n        {\n");
                foreach (var (value, member) in ReadMembers(name, values, provider, useAuthoringMessages))
                {
                    using var literal = new StringWriter(CultureInfo.InvariantCulture);
                    provider.GenerateCodeFromExpression(new CodePrimitiveExpression(value), literal, new CodeGeneratorOptions());
                    // 注释独立于 C# 字面量转义，避免键中的 Unicode 分行符截断单行注释。
                    var key = Regex.Replace(SecurityElement.Escape(value), @"[\u2028\u2029\uD800-\uDFFF\uFFFE\uFFFF]",
                        match => $"\\u{(int)match.Value[0]:X4}");
                    text.Append("            /// <summary>").Append(isAddress ? "资源地址" : "资源标签")
                        .Append(" <c>").Append(key).Append("</c>。</summary>\n");
                    text.Append("            public const string ").Append(member).Append(" = ").Append(literal).Append(";\n");
                }
                text.Append("        }\n");
            }
        }

        private static bool HasConflictingResourceNamesType(string @namespace) =>
            AppDomain.CurrentDomain.GetAssemblies().Any(assembly =>
                assembly.GetName().Name != ResourceReferenceOutput.AssemblyName &&
                assembly.GetType(@namespace + ".ResourceNames", false) != null);

        private static List<(string Value, string Identifier)> ReadMembers(string section, IEnumerable<string> values,
            CSharpCodeProvider provider, bool useAuthoringMessages = false)
        {
            var members = new List<(string Value, string Identifier)>();
            // 分隔符和首字母大小写会在生成名称时归一化。除同组重名外，成员名也不能与所在类同名。
            var identifiers = new HashSet<string>(StringComparer.Ordinal) { section };
            foreach (var value in values.OrderBy(value => value, StringComparer.Ordinal))
            {
                if (!TryGetIdentifier(value, provider, out var identifier))
                {
                    throw new InvalidOperationException(useAuthoringMessages
                        ? $"地址或标签「{value}」无法转换为 C# 标识符"
                        : "Address or label cannot form a C# identifier: " + value);
                }
                if (!identifiers.Add(identifier))
                {
                    throw new InvalidOperationException(useAuthoringMessages
                        ? $"常量标识符冲突：{section}.{identifier}"
                        : $"Generated identifier collision: {section}/{value} -> {identifier}");
                }

                members.Add((value, identifier));
            }
            return members;
        }

        private static bool TryGetIdentifier(string value, CSharpCodeProvider provider, out string identifier)
        {
            identifier = null;
            if (string.IsNullOrWhiteSpace(value) || !value.Any(char.IsLetterOrDigit) || value.Any(char.IsControl))
            {
                return false;
            }

            identifier = string.Concat(Regex.Split(value, @"[^\p{L}\p{Nd}]+").Where(part => part.Length != 0)
                .Select(part => char.ToUpperInvariant(part[0]) + part.Substring(1)));
            if (char.IsDigit(identifier[0]))
            {
                identifier = "_" + identifier;
            }
            return provider.IsValidIdentifier(identifier);
        }
    }
}
