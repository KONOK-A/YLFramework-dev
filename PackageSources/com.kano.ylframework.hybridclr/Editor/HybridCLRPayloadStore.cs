using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

namespace YLFramework.Integrations.HybridCLR.Editor
{
    /// <summary>校验载荷输出目录及归属记录，校验通过后提交本配置拥有的文件。</summary>
    internal static class HybridCLRPayloadStore
    {
        private const string OwnerFile = "hybridclr-owner.json";

        // 检查自有 Assets 生成根及独立持久基线，并在写入前验证现有归属。
        internal static void ValidateInputPaths(HybridCLRBuildProfile profile)
        {
            HybridCLRResourcePublisher.ValidateResourceInputs(profile);
            if (!profile || string.IsNullOrWhiteSpace(profile.generatedAssetDirectory) || !profile.generatedAssetDirectory.StartsWith("Assets/", StringComparison.Ordinal) ||
                profile.generatedAssetDirectory.Contains('\\') || profile.generatedAssetDirectory.Split('/').Any(p => p.Length == 0 || p == "." || p == ".."))
            {
                throw new InvalidDataException("请明确指定受管载荷的 Assets 相对目录。");
            }

            if (string.IsNullOrWhiteSpace(profile.baselineDirectory) || profile.baselineDirectory.StartsWith("\\\\", StringComparison.Ordinal) || profile.baselineDirectory.StartsWith("//", StringComparison.Ordinal))
            {
                throw new InvalidDataException("请明确指定本地持久化基线目录。");
            }

            var baseline = Path.GetFullPath(profile.baselineDirectory);
            var generated = Path.GetFullPath(profile.generatedAssetDirectory);
            foreach (var reserved in new[] { "Assets", "Packages", "Library", "Temp", ".git", ".kilo", Path.GetTempPath() })
            {
                if (Within(baseline, reserved))
                {
                    throw new InvalidDataException("基线必须持久化，且位于 Assets、Packages、Library、Temp 和配置目录之外：" + baseline);
                }
            }

            if (Within(generated, baseline) || Within(baseline, generated))
            {
                throw new InvalidDataException("载荷目录与基线根目录重叠。");
            }

            HybridCLRBuildBaseline.RejectLinks(baseline);
            HybridCLRBuildBaseline.RejectLinks(generated);
            ReadOwner(profile);
        }

        /// <summary>生成根的 Profile 归属与已提交文件指纹，不用于认领未知用户文件。</summary>
        private sealed class Owner
        {
            /// <summary>生成归属回执的格式版本。</summary>
            public int SchemaVersion = 2;
            /// <summary>拥有此生成根的已保存 Profile GUID。</summary>
            public string ProfileGuid;
            /// <summary>上次提交的规范代码文件及指纹。</summary>
            public HybridCLRBaselineFile[] Files = Array.Empty<HybridCLRBaselineFile>();
        }

        // 只接纳本配置的完整归属记录及已知目录元数据，拒绝未知或被外部修改的文件。
        private static Owner ReadOwner(HybridCLRBuildProfile profile)
        {
            var root = Path.GetFullPath(profile.generatedAssetDirectory);
            var files = HybridCLRBuildBaseline.SafeFiles(root);
            var folders = new[] { "hybridclr", "hybridclr/assemblies", "hybridclr/metadata" };
            if (Directory.Exists(root) && Directory.GetDirectories(root, "*", SearchOption.AllDirectories)
                .Any(p => !folders.Contains(p.Substring(root.Length + 1).Replace('\\', '/'))))
            {
                throw new InvalidDataException("生成目录包含未知子目录。");
            }

            var path = Path.Combine(root, OwnerFile);
            if (!File.Exists(path))
            {
                if (files.Any(f => !IsPayloadDirectoryMeta(root, f)))
                {
                    throw new InvalidDataException("生成目录包含归属不明的文件，操作已在覆盖前停止。");
                }

                return new Owner { ProfileGuid = ProfileGuid(profile) };
            }
            if (new FileInfo(path).Length > 1024 * 1024)
            {
                throw new InvalidDataException("输出归属记录超出大小限制。");
            }

            Owner owner;
            try
            {
                var data = HybridCLRBuildBaseline.ReadObject(File.ReadAllText(path));
                var serializer = JsonSerializer.Create(new JsonSerializerSettings
                {
                    MissingMemberHandling = MissingMemberHandling.Error
                });
                owner = data.ToObject<Owner>(serializer);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("输出归属记录无效。", exception);
            }
            if (owner == null || owner.SchemaVersion != 2 || owner.ProfileGuid != ProfileGuid(profile) || owner.Files == null || owner.Files.Length > 257)
            {
                throw new InvalidDataException("生成目录属于其他配置，或归属记录不完整。");
            }

            var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { path, path + ".meta" };
            foreach (var record in owner.Files)
            {
                if (record == null || !IsPayloadPath(record.Path) || !HybridCLRBuildBaseline.IsHash(record.Sha256) ||
                    record.Length <= 0 || record.Length > HybridCLRManifest.MaximumPayloadBytes)
                {
                    throw new InvalidDataException("受管载荷记录无效。");
                }

                var file = HybridCLRBuildBaseline.Child(root, record.Path);
                if (!expected.Add(file) || !File.Exists(file) || new FileInfo(file).Length != record.Length || HybridCLRManifest.Hash(File.ReadAllBytes(file)) != record.Sha256)
                {
                    throw new InvalidDataException("所属的已生成载荷文件缺失，或在本管线之外被修改：" + record.Path);
                }

                expected.Add(file + ".meta");
            }
            foreach (var file in files)
            {
                if (!expected.Contains(file) && !IsPayloadDirectoryMeta(root, file))
                {
                    throw new InvalidDataException("未知的生成文件：" + file);
                }
            }
            return owner;
        }

        // 识别允许预先创建的规范代码目录元数据，不扩大可认领范围。
        private static bool IsPayloadDirectoryMeta(string root, string file) => file.EndsWith(".meta", StringComparison.Ordinal) &&
            Directory.Exists(file.Substring(0, file.Length - 5)) && new[] { "hybridclr.meta", "hybridclr/assemblies.meta", "hybridclr/metadata.meta" }
                .Contains(file.Substring(root.Length + 1).Replace('\\', '/'));

        // 识别受管清单及固定两类 DLL 资源路径。
        private static bool IsPayloadPath(string path) => path == HybridCLRManifest.ManifestPath || path != null &&
            (path.StartsWith("hybridclr/assemblies/", StringComparison.Ordinal) || path.StartsWith("hybridclr/metadata/", StringComparison.Ordinal)) &&
            path.EndsWith(".dll.bytes", StringComparison.Ordinal) && path.Split('/').Length == 3;

        // 复核输入后更新自有文件及归属，最后写 manifest；跨文件失败不承诺自动回滚。
        internal static void CommitPayloads(HybridCLRBuildProfile profile, HybridCLRManifest manifest, HybridCLRAssemblySet assemblies)
        {
            ValidateInputPaths(profile);
            manifest.Validate(profile.projectId, profile.appContentCompatibilityId, Application.unityVersion, profile.development);
            var root = Path.GetFullPath(profile.generatedAssetDirectory);
            var owner = ReadOwner(profile);
            var payloads = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var inputs = assemblies.HotUpdate.Concat(assemblies.Aot).ToDictionary(a => a.Name, StringComparer.Ordinal);
            foreach (var payload in manifest.HotUpdateAssemblies.Concat(manifest.AotMetadata))
            {
                var bytes = File.ReadAllBytes(inputs[payload.Name].Path);
                HybridCLRManifest.ValidatePayload(payload, bytes);
                payloads.Add(payload.Address, bytes);
            }
            var descriptor = Encoding.UTF8.GetBytes(manifest.ToJson());
            if (descriptor.Length > HybridCLRManifest.MaximumManifestBytes)
            {
                throw new InvalidDataException("生成的清单超出字节限制。");
            }

            payloads.Add(HybridCLRManifest.ManifestPath, descriptor);
            var retiredEntries = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var record in owner.Files.Where(record => !payloads.ContainsKey(record.Path)))
            {
                var path = profile.generatedAssetDirectory.TrimEnd('/') + "/" + record.Path;
                var guid = AssetDatabase.AssetPathToGUID(path);
                var entry = string.IsNullOrEmpty(guid) ? null : profile.addressableSettings.FindAssetEntry(guid);
                if (entry != null)
                {
                    if (entry.address != HybridCLRManifest.ResourceKey(profile.projectId, record.Path) ||
                        entry.parentGroup != profile.codeGroup || entry.ReadOnly)
                    {
                        throw new InvalidDataException("已退役的生成资源被另一作者工具登记：" + path);
                    }
                    retiredEntries.Add(record.Path, guid);
                }
            }
            var next = new Owner
            {
                ProfileGuid = owner.ProfileGuid,
                Files = payloads.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p =>
                new HybridCLRBaselineFile { Path = p.Key, Length = p.Value.LongLength, Sha256 = HybridCLRManifest.Hash(p.Value) }).ToArray()
            };
            Directory.CreateDirectory(root);
            foreach (var file in payloads.Where(p => p.Key != HybridCLRManifest.ManifestPath))
            {
                WriteOwned(root, file.Key, file.Value);
            }

            foreach (var obsolete in owner.Files.Where(f => !payloads.ContainsKey(f.Path)))
            {
                if (retiredEntries.ContainsKey(obsolete.Path))
                {
                    Undo.RecordObjects(new UnityEngine.Object[] { profile.addressableSettings, profile.codeGroup }, "移除过时的 HybridCLR Addressables 条目");
                }
                if (!AssetDatabase.DeleteAsset(profile.generatedAssetDirectory.TrimEnd('/') + "/" + obsolete.Path))
                {
                    throw new IOException("无法移除已核实的过时受管载荷文件：" + obsolete.Path);
                }
                if (retiredEntries.TryGetValue(obsolete.Path, out var guid))
                {
                    profile.addressableSettings.RemoveAssetEntry(guid);
                }
            }

            WriteOwned(root, OwnerFile, Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(next)));
            WriteOwned(root, HybridCLRManifest.ManifestPath, descriptor);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }

        // 单文件持久写入后原子替换，内容相同时不改写且保留既有 .meta 身份。
        internal static void WriteOwned(string root, string relative, byte[] bytes, Action<string, string> replace = null, Action<int> backoff = null)
        {
            var target = HybridCLRBuildBaseline.Child(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            var previous = File.Exists(target) ? File.ReadAllBytes(target) : null;
            if (previous != null && previous.SequenceEqual(bytes))
            {
                return;
            }

            var pending = target + ".pending-" + Guid.NewGuid().ToString("N");
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (previous == null)
            {
                File.Move(pending, target);
                return;
            }
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (replace == null)
                    {
                        File.Replace(pending, target, null);
                    }
                    else
                    {
                        replace(pending, target);
                    }

                    return;
                }
                catch (IOException error) when (Application.platform == RuntimePlatform.WindowsEditor && (uint)error.HResult == 0x80070497u)
                {
                    // 与 Resource Publisher 一致：1175 保留原名；仅在两边未变化时有限重试，绝不吞掉部分提交类错误。
                    HybridCLRBuildBaseline.RejectLinks(target);
                    HybridCLRBuildBaseline.RejectLinks(pending);
                    if (!File.Exists(target) || !File.Exists(pending) || !File.ReadAllBytes(target).SequenceEqual(previous) || !File.ReadAllBytes(pending).SequenceEqual(bytes))
                    {
                        throw new InvalidOperationException("原子替换失败后受管载荷发生变化，操作已停止。", error);
                    }

                    if (attempt >= 5)
                    {
                        File.Delete(pending);
                        throw;
                    }
                    var delay = attempt == 0 ? 10 : 25 << (attempt - 1);
                    if (backoff == null)
                    {
                        Thread.Sleep(delay);
                    }
                    else
                    {
                        backoff(delay);
                    }
                }
            }
        }

        // 要求 Profile 已保存为有稳定 GUID 的资产，作为归属与基座拥有者身份。
        internal static string ProfileGuid(HybridCLRBuildProfile profile)
        {
            var path = AssetDatabase.GetAssetPath(profile);
            var guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(guid))
            {
                throw new InvalidDataException("需要具有稳定 GUID 的已保存配置。");
            }

            return guid;
        }

        // 按规范绝对路径判断相等或目录包含，避免前缀同名造成边界误判。
        internal static bool Within(string candidate, string directory)
        {
            var full = Path.GetFullPath(candidate).TrimEnd('\\', '/');
            var root = Path.GetFullPath(directory).TrimEnd('\\', '/');
            return full.Equals(root, StringComparison.OrdinalIgnoreCase) || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
    }
}
