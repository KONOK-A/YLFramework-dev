using System;
using System.CodeDom;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CSharp;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;

namespace YLFramework.Editor.Resource
{
    /// <summary>直接从官方 Entries/Labels 生成区分大小写的地址常量，不生成平行目录或 Group 运行集合。</summary>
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

        /// <summary>只生成文本；所有值直接读取当前官方配置，冲突时拒绝而非裁掉条目。</summary>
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
                .Append(@namespace).Append("\n{\n    public static class ResourceNames\n    {\n");
            Append(AddressSection, published.Addresses);
            Append(LabelSection, published.Labels);
            addressCount = published.Addresses.Count;
            labelCount = published.Labels.Count;
            return text.Append("    }\n}\n").ToString();

            void Append(string name, IEnumerable<string> values)
            {
                text.Append("        public static class ").Append(name).Append("\n        {\n");
                foreach (var (value, member) in ReadMembers(name, values, provider, useAuthoringMessages))
                {
                    using var literal = new StringWriter(CultureInfo.InvariantCulture);
                    provider.GenerateCodeFromExpression(new CodePrimitiveExpression(value), literal, new CodeGeneratorOptions());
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
