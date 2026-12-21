using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.Compilation;
using UnityEngine;

namespace YLFramework.Integrations.HybridCLR.Editor
{
    internal sealed class HybridCLRProfileInspection
    {
        public readonly List<string> Errors = new List<string>();
        public readonly List<string> Warnings = new List<string>();
        public string[] Assemblies = Array.Empty<string>();
        public string[] Dependencies = Array.Empty<string>();
        public bool HasSucceeded => Errors.Count == 0;
    }

    /// <summary>创建、检查构建配置或显式登记已有载荷，不自动选择官方设置。</summary>
    internal static class HybridCLRProfileTools
    {
        internal static HybridCLRBuildProfile Create(string assetPath)
        {
            RequireEditMode();
            if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Assets/", StringComparison.Ordinal) ||
                assetPath.Contains('\\') || assetPath.Split('/').Any(part => part.Length == 0 || part == "." || part == "..") ||
                Path.GetExtension(assetPath) != ".asset" || !AssetDatabase.IsValidFolder(Path.GetDirectoryName(assetPath)?.Replace('\\', '/')))
            {
                throw new ArgumentException("请选择 Assets/ 下已存在的目录，并为新配置指定路径。", nameof(assetPath));
            }
            HybridCLRBuildBaseline.RejectLinks(assetPath);
            if (File.Exists(assetPath) || Directory.Exists(assetPath) || File.Exists(assetPath + ".meta"))
            {
                throw new IOException("配置的目标路径已被占用：" + assetPath);
            }
            var profile = ScriptableObject.CreateInstance<HybridCLRBuildProfile>();
            try
            {
                profile.schemaVersion = 2;
                profile.addressableSettings = AddressableAssetSettingsDefaultObject.GetSettings(false);
                profile.projectId = "hot-" + Guid.NewGuid().ToString("N");
                profile.development = EditorUserBuildSettings.development;
                profile.generatedAssetDirectory = assetPath.Substring(0, assetPath.Length - ".asset".Length) + "-Generated";
                profile.baselineDirectory = "Build/HybridCLR/" + profile.projectId + "/aa-base-v2";
                AssetDatabase.CreateAsset(profile, assetPath);
                return profile;
            }
            catch
            {
                if (!EditorUtility.IsPersistent(profile))
                {
                    UnityEngine.Object.DestroyImmediate(profile);
                }
                throw;
            }
        }

        internal static void MapGeneratedResources(HybridCLRBuildProfile profile)
        {
            RequireEditMode();
            HybridCLRResourcePublisher.ValidateResourceInputs(profile);
            HybridCLRPayloadStore.ValidateInputPaths(profile);
            var path = profile.generatedAssetDirectory.TrimEnd('/') + "/" + HybridCLRManifest.ManifestPath;
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("请先生成代码资产。此操作会按 GUID 将已有代码资产登记到 Addressables 代码分组。", path);
            }
            var manifest = HybridCLRManifest.Parse(File.ReadAllText(path));
            HybridCLRResourcePublisher.RegisterResourceEntries(profile, manifest);
        }

        internal static HybridCLRProfileInspection Inspect(HybridCLRBuildProfile profile)
        {
            var result = new HybridCLRProfileInspection();
            if (!profile)
            {
                result.Errors.Add("请选择格式版本为 2 的 HybridCLR 配置。");
                return result;
            }
            void Check(Action action)
            {
                try
                {
                    action();
                }
                catch (Exception error)
                {
                    result.Errors.Add(error.Message);
                }
            }
            Check(() => HybridCLRResourcePublisher.ValidateResourceInputs(profile));
            Check(() => HybridCLRPayloadStore.ValidateInputPaths(profile));
            Check(() => HybridCLRBuildFingerprint.ResolveBaseProfile(profile));
            Check(() =>
            {
                // 输入检查不触发编译。先用 Player 脚本引用图和显式外部 DLL 估算入口依赖，正式构建再核对实际产物。
                var names = HybridCLRAssemblyCompiler.ConfiguredNames();
                var graph = CompilationPipeline.GetAssemblies(AssembliesType.Player).ToDictionary(assembly => assembly.name, StringComparer.Ordinal);
                var external = HybridCLRAssemblyCompiler.ExternalCandidates(names).ToDictionary(assembly => assembly.Name, StringComparer.Ordinal);
                var records = new List<HybridCLRAssemblyRecord>();
                foreach (var name in names)
                {
                    var scripted = graph.TryGetValue(name, out var assembly);
                    if (scripted && external.ContainsKey(name))
                    {
                        throw new InvalidDataException("同一程序集由脚本和外部 DLL 同时提供：" + name);
                    }
                    if (scripted)
                    {
                        records.Add(new HybridCLRAssemblyRecord
                        {
                            Name = name,
                            References = assembly.assemblyReferences.Select(reference => reference.name)
                                .Concat(assembly.compiledAssemblyReferences.Select(Path.GetFileNameWithoutExtension)).Distinct(StringComparer.Ordinal).ToArray()
                        });
                    }
                    else if (external.TryGetValue(name, out var dll))
                    {
                        records.Add(dll);
                    }
                    else
                    {
                        throw new InvalidDataException("Player 脚本和外部 DLL 均未提供该程序集：" + name);
                    }
                }
                var selected = HybridCLRAssemblyCompiler.SelectAssemblies(profile,
                    new HybridCLRAssemblySet { HotUpdate = records, Aot = Array.Empty<HybridCLRAssemblyRecord>() });
                result.Assemblies = selected.HotUpdate.Select(assembly => assembly.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray();
                result.Dependencies = profile.hotUpdateAssemblies == null || profile.hotUpdateAssemblies.Length == 0 ? Array.Empty<string>() :
                    result.Assemblies.Except(profile.hotUpdateAssemblies, StringComparer.Ordinal).ToArray();
            });
            if (EditorUtility.IsDirty(profile))
            {
                result.Warnings.Add("正式构建前请手动保存所选配置。");
            }
            result.Warnings.Add("请另行执行正式构建并验证原生 Player。");
            return result;
        }

        private static void RequireEditMode()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating || BuildPipeline.isBuildingPlayer)
            {
                throw new InvalidOperationException("请等待 Editor 空闲后再编辑配置。");
            }
        }
    }
}
