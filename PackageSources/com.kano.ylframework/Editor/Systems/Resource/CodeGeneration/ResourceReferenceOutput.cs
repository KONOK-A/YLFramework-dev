using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;

namespace YLFramework.Editor.Resource
{
    /// <summary>项目生成物的窄承载契约，不为未知业务源码创建/改写程序集。</summary>
    internal static class ResourceReferenceOutput
    {
        internal const string DirectoryPath = "Assets/YLFrameworkData/Generated/ResourceReferences";
        internal const string AssemblyName = "YLFramework.Generated.ResourceNames";
        internal const string SourceName = "YLResourceReferences.cs";
        private const string Header = "// YL Addressables references v2 SHA256: ";
        internal const string AssemblyDefinition = "{\n  \"name\": \"" + AssemblyName + "\",\n  \"references\": [],\n  \"autoReferenced\": true,\n  \"overrideReferences\": true,\n  \"precompiledReferences\": [],\n  \"noEngineReferences\": true\n}\n";

        internal sealed class OutputChangedException : IOException
        {
            internal OutputChangedException(string directory) : base("现有生成物在写入前发生变化，请重新预览：" + directory)
            {
            }
        }

        /// <summary>检查当前归属及目标字节，用现有文件身份识别预览后的变更。</summary>
        internal static (bool HasExistingOutput, bool HasChanges, string Fingerprint) Preview(string directory, string source)
        {
            var output = InspectOwnership(directory);
            if (output.ExistingContent == null)
            {
                return (false, true, string.Empty);
            }

            return (true, output.ExistingContent != AddHeader(source), Fingerprint(output.Directory));
        }

        internal static string NormalizeDirectory(string directory) => Path.GetFullPath(directory).TrimEnd('/', '\\');

        private static (string Directory, string ExistingContent) InspectOwnership(string directory)
        {
            directory = NormalizeDirectory(directory);
            var path = Path.Combine(directory, SourceName);
            var asmdef = Path.Combine(directory, AssemblyName + ".asmdef");
            ResourcePathValidation.ValidateAssetPath(directory);
            if (Directory.Exists(directory + ".meta"))
            {
                throw new InvalidOperationException("生成目录的 meta 路径被文件夹占用：" + directory);
            }
            ResourcePathValidation.RejectLinks(directory + ".meta");
            // 根级 asmdef/asmref 会改变新目录的身份；不能静默改为本工具的子程序集。
            var parent = Path.GetDirectoryName(Path.GetFullPath(directory));
            while (parent != null && parent.Length >= Path.GetFullPath("Assets").Length)
            {
                if (!Directory.Exists(parent) && (File.Exists(parent) || File.Exists(parent + ".meta")))
                {
                    throw new InvalidOperationException("生成位置的上级目录被文件或未知孤立 meta 占用，拒绝接管：" + parent);
                }
                if (Directory.Exists(parent))
                {
                    foreach (var configuration in Directory.EnumerateFiles(parent).Where(file =>
                        file.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".asmref", StringComparison.OrdinalIgnoreCase)))
                    {
                        if (configuration.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase) &&
                            ReadAssemblyName(File.ReadAllText(configuration)) == AssemblyName)
                        {
                            throw new InvalidOperationException("生成程序集 " + AssemblyName + " 已存在于其他位置：" + configuration +
                                "\n请保留原文件及 .meta，按 Documentation~/Modules/Resource/Authoring.md 核对程序集归属并处理冲突。");
                        }
                        throw new InvalidOperationException("生成位置已有上级程序集配置，请先确定消费者承载：" + configuration);
                    }
                }

                parent = Path.GetDirectoryName(parent);
            }
            if (File.Exists(directory))
            {
                throw new InvalidOperationException("生成目录被文件占用：" + directory);
            }

            var existed = Directory.Exists(directory);
            if (!existed && File.Exists(directory + ".meta"))
            {
                throw new InvalidOperationException("生成目录存在未知孤立 meta，拒绝接管：" + directory);
            }

            if (existed)
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    if (Directory.Exists(entry) || (entry != path && entry != asmdef && entry != path + ".meta" && entry != asmdef + ".meta"))
                    {
                        throw new InvalidOperationException("生成目录含未知源码或资产，拒绝改变程序集身份：" + entry);
                    }
                }
            }

            var hadSource = File.Exists(path);
            var hadAssembly = File.Exists(asmdef);
            if (existed && !hadSource)
            {
                throw new InvalidOperationException("生成目录没有本工具的完整归属，拒绝接管：" + directory);
            }

            if (hadSource != hadAssembly || (!hadSource && (File.Exists(path + ".meta") || File.Exists(asmdef + ".meta"))))
            {
                throw new InvalidOperationException("生成文件或程序集配置不完整，请先核对目录归属：" + directory);
            }

            string existingContent = null;
            if (hadSource)
            {
                existingContent = File.ReadAllText(path);
                var newline = existingContent.IndexOf('\n');
                if (newline < 0 || existingContent.Substring(0, newline) != Header + Hash(existingContent.Substring(newline + 1)) ||
                    File.ReadAllText(asmdef) != AssemblyDefinition)
                {
                    throw new InvalidOperationException("已有源码被手写/修改或程序集配置不匹配，拒绝覆盖：" + directory);
                }
            }
            foreach (var guid in AssetDatabase.FindAssets("t:AssemblyDefinitionAsset"))
            {
                var other = AssetDatabase.GUIDToAssetPath(guid);
                if (string.Equals(Path.GetFullPath(other), Path.GetFullPath(asmdef), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var asset = AssetDatabase.LoadAssetAtPath<UnityEditorInternal.AssemblyDefinitionAsset>(other);
                if (!asset)
                {
                    throw new InvalidOperationException("程序集资产不可读取：" + other);
                }

                if (ReadAssemblyName(asset.text) == AssemblyName)
                {
                    throw new InvalidOperationException("生成程序集 " + AssemblyName + " 已存在于其他位置：" + other +
                        "\n请保留原文件及 .meta，按 Documentation~/Modules/Resource/Authoring.md 核对程序集归属并处理冲突。");
                }
            }
            return (directory, existingContent);
        }

        /// <summary>
        /// 验证源码正文摘要、固定 asmdef 和目录闭包后写入受管常量；无变化返回 false。
        /// 摘要用于识别既有生成正文是否改变，不是签名或任意目录的接管许可；两份文件不构成跨文件事务。
        /// </summary>
        internal static bool Publish(string directory, string source) => PublishWithFingerprint(directory, source, null);

        internal static bool PublishWithFingerprint(string directory, string source, string expectedFingerprint)
        {
            var output = InspectOwnership(directory);
            directory = output.Directory;
            var existed = output.ExistingContent != null;
            if (expectedFingerprint != null && expectedFingerprint != (existed ? Fingerprint(directory) : string.Empty))
            {
                throw new OutputChangedException(directory);
            }

            var content = AddHeader(source);
            // 无变化也必须先查程序集占用，不能因提前返回接受重复身份。
            if (output.ExistingContent == content)
            {
                return false;
            }

            var path = Path.Combine(directory, SourceName);
            var asmdef = Path.Combine(directory, AssemblyName + ".asmdef");
            var temporary = Path.Combine(directory, ".yl-names-" + Guid.NewGuid().ToString("N"));
            var assemblyTemporary = temporary + ".asmdef-tmp";
            var createdAssembly = false;
            try
            {
                Directory.CreateDirectory(directory);
                File.WriteAllText(temporary, content, new UTF8Encoding(false));
                if (!existed)
                {
                    File.WriteAllText(assemblyTemporary, AssemblyDefinition, new UTF8Encoding(false));
                    File.Move(assemblyTemporary, asmdef);
                    createdAssembly = true;
                }
                // 同目录暂存后替换文件本体，绝不删除/重建已有 .meta。
                if (existed)
                {
                    if (File.ReadAllText(path) != output.ExistingContent || File.ReadAllText(asmdef) != AssemblyDefinition)
                    {
                        if (expectedFingerprint != null)
                        {
                            throw new OutputChangedException(directory);
                        }

                        throw new InvalidOperationException("现有生成物在写入前发生变化，请重新预览：" + directory);
                    }

                    if (expectedFingerprint != null && expectedFingerprint != Fingerprint(directory))
                    {
                        throw new OutputChangedException(directory);
                    }

                    File.Replace(temporary, path, null);
                }
                else
                {
                    File.Move(temporary, path);
                }

                return true;
            }
            catch
            {
                if (createdAssembly)
                {
                    File.Delete(asmdef);
                }

                throw;
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }

                if (File.Exists(assemblyTemporary))
                {
                    File.Delete(assemblyTemporary);
                }

                if (!existed && Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                }
            }
        }

        private static string AddHeader(string source) => Header + Hash(source) + "\n" + source;

        private static string Fingerprint(string directory)
        {
            var source = Path.Combine(directory, SourceName);
            var asmdef = Path.Combine(directory, AssemblyName + ".asmdef");
            var files = new[] { source, asmdef, source + ".meta", asmdef + ".meta", directory + ".meta" };
            using var hash = SHA256.Create();
            return string.Join(":", files.Select(path => File.Exists(path)
                ? Convert.ToBase64String(hash.ComputeHash(File.ReadAllBytes(path)))
                : "-"));
        }

        /// <summary>计算 UTF-8 正文的 SHA-256 并编码为生成头使用的 Base64。</summary>
        private static string Hash(string text)
        {
            using var hash = SHA256.Create();
            return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }

        /// <summary>只读取 asmdef 名称的最小 JSON 映射，不改写程序集定义。</summary>
        [Serializable]
        private sealed class AssemblyIdentity
        {
            /// <summary>asmdef JSON 中原样映射的程序集名称。</summary>
            public string name;
        }
        /// <summary>从程序集 JSON 中提取名称以检测其他位置的身份占用。</summary>
        private static string ReadAssemblyName(string json) =>
            UnityEngine.JsonUtility.FromJson<AssemblyIdentity>(json)?.name;
    }
}
