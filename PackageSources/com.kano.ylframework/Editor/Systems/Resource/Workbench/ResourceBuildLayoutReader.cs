using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.AddressableAssets.Build.Layout;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.AddressableAssets;
using YLFramework.Resource;
using BundleResult = UnityEditor.AddressableAssets.Build.AddressablesPlayerBuildResult.BundleBuildResult;

namespace YLFramework.Editor.Resource
{
    /// <summary>只读打开官方布局。只有能与本轮构建结果一一核对的新增报告才能关联回执。</summary>
    internal static class ResourceBuildLayoutReader
    {
        private static readonly StringComparer _paths =
            Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        internal static bool? IsReportEnabled()
        {
            try
            {
                return ProjectConfigData.GenerateBuildLayout;
            }
            catch (Exception error) when (error is not ExitGUIException)
            {
                // 无法读取偏好时不把它误报成关闭，也不影响正式构建。
                return null;
            }
        }

        internal static string[] CaptureReports()
        {
            try
            {
                // SDK 返回会被原地追加的列表，必须在构建前复制。
                return IsReportEnabled() == true ? ProjectConfigData.BuildReportFilePaths.ToArray() : null;
            }
            catch (Exception error) when (error is not ExitGUIException)
            {
                return null;
            }
        }

        internal static ResourceBuildAnalysis Associate(AddressableAssetSettings settings, ResourceEditorBuildReport report,
            string[] before, out string reason)
        {
            if (before == null)
            {
                reason = "本次构建未启用报告或无法读取报告配置。";
                return null;
            }

            try
            {
                reason = "未找到与本次构建对应的新报告。";
                var previous = before.Select(Path.GetFullPath).ToHashSet(_paths);
                var folder = Path.GetFullPath(Addressables.BuildReportPath).TrimEnd(Path.DirectorySeparatorChar);
                ResourceBuildAnalysis match = null;
                foreach (var entry in ProjectConfigData.BuildReportFilePaths)
                {
                    var path = Path.GetFullPath(entry);
                    if (previous.Contains(path) || !_paths.Equals(Path.GetDirectoryName(path), folder) ||
                        !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var (layout, digest) = ReadLayout(path);
                    var files = MatchFiles(layout, settings, report);
                    if (files == null)
                    {
                        continue;
                    }
                    if (match != null)
                    {
                        reason = "有多份报告符合本次构建，请手动选择查看。";
                        return null;
                    }
                    match = new ResourceBuildAnalysis(layout, path, digest, settings, files, report.IsContentUpdate);
                }
                if (match != null)
                {
                    reason = null;
                }
                return match;
            }
            catch (Exception error) when (error is not ExitGUIException)
            {
                // 报告是构建后的辅助信息。损坏或不可读时仍保留用户已取得的成功回执和归档。
                reason = "无法核对本次构建报告，请检查文件是否完整、可读取。";
                return null;
            }
        }

        internal static ResourceBuildAnalysis Read(string path)
        {
            try
            {
                var fullPath = Path.GetFullPath(path);
                var (layout, digest) = ReadLayout(fullPath);
                return new ResourceBuildAnalysis(layout, fullPath, digest);
            }
            catch (Exception error) when (error is not ExitGUIException)
            {
                throw new InvalidDataException("无法读取构建报告。请确认文件可用，并选择完整的 Addressables Build Layout JSON。");
            }
        }

        internal static bool IsUnchanged(string path, string digest)
        {
            try
            {
                return !string.IsNullOrEmpty(digest) && ResourceDeliveryChecks.ReadArchiveHash(path) == digest;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return false;
            }
        }

        private static (BuildLayout Layout, string Digest) ReadLayout(string path)
        {
            // BuildLayout.ReadFull 使用 File.Open(path, FileMode.Open)，会申请写权限。
            // 同一只读流计算指纹并交给官方反序列化器，关闭后只保留布局对象。
            using var input = File.OpenRead(path);
            var digest = ResourceContentFileIO.Hash(input);
            input.Position = 0;
            using var reader = new StreamReader(input, new UTF8Encoding(false, true));
            var json = reader.ReadToEnd();
            RequireLayoutSections(json);
            var layout = new BuildLayout();
            EditorJsonUtility.FromJsonOverwrite(json, layout);
            if (string.IsNullOrWhiteSpace(layout.UnityVersion) || string.IsNullOrWhiteSpace(layout.PackageVersion) ||
                !string.IsNullOrEmpty(layout.BuildError) || layout.AddressablesEditorSettings == null ||
                layout.BuildType is not (BuildType.NewBuild or BuildType.UpdateBuild))
            {
                throw new InvalidDataException("报告缺少完整的构建信息。");
            }
            return (layout, digest);
        }

        private static void RequireLayoutSections(string json)
        {
            // Unity 把缺失的列表和空列表都还原成空集合。只检查官方顶层数组，避免把残缺报告显示为零重复。
            var required = new HashSet<string>(StringComparer.Ordinal)
            {
                nameof(BuildLayout.Groups), nameof(BuildLayout.BuiltInBundles), nameof(BuildLayout.DuplicatedAssets)
            };
            using var reader = new JsonTextReader(new StringReader(json));
            while (reader.Read())
            {
                if (reader.Depth != 1 || reader.TokenType != JsonToken.PropertyName)
                {
                    continue;
                }
                string name = (string)reader.Value;
                if (!reader.Read())
                {
                    break;
                }
                if (reader.TokenType == JsonToken.StartArray && required.Remove(name) && required.Count == 0)
                {
                    return;
                }
                reader.Skip();
            }
            throw new InvalidDataException("报告缺少资源包或重复资源列表。");
        }

        private static Dictionary<BuildLayout.Bundle, string> MatchFiles(BuildLayout layout,
            AddressableAssetSettings settings, ResourceEditorBuildReport report)
        {
            var profile = layout.AddressablesEditorSettings.ActiveProfile;
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(BuildLayout).Assembly);
            if (!settings || report?.Result == null || !string.IsNullOrEmpty(report.Result.Error) ||
                layout.UnityVersion != Application.unityVersion || package == null ||
                layout.PackageVersion != $"{package.name}: {package.version}" ||
                layout.BuildTarget != report.Target || report.Target != EditorUserBuildSettings.activeBuildTarget ||
                // AA 1.29 / 5.0 的布局任务可能未收到 PreviousContentState，更新也写成 NewBuild。
                // 类型先核对工作台操作与官方构建结果，布局明确标明更新时不能关联到全量构建。
                report.IsContentUpdate != report.Result.IsUpdateContentBuild ||
                (layout.BuildType == BuildType.UpdateBuild && !report.IsContentUpdate) ||
                layout.BuildScript != settings.ActivePlayerDataBuilder?.Name ||
                report.SettingsGuid != AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(settings)) ||
                layout.AddressablesEditorSettings.SettingsHash != settings.currentHash.ToString() ||
                profile == null || profile.Id != report.ProfileId || profile.Name != report.ProfileName ||
                ResourceGroupPolicyEdits.ReadActiveProfileId(settings) != report.ProfileId)
            {
                return null;
            }

            var groups = settings.groups.Where(group => group).ToDictionary(group => group,
                group => ResourceAddressablesAuthoring.ReadGroupIdentity(group).Guid);
            var outputs = new Dictionary<(string Group, string Name), BundleResult>();
            foreach (var output in report.Result.AssetBundleBuildResults)
            {
                if (!output.SourceAssetGroup || !groups.TryGetValue(output.SourceAssetGroup, out var group) ||
                    string.IsNullOrEmpty(group) || string.IsNullOrEmpty(output.InternalBundleName) ||
                    !outputs.TryAdd((group, output.InternalBundleName), output))
                {
                    return null;
                }
            }

            var files = new Dictionary<BuildLayout.Bundle, string>();
            foreach (var bundle in ResourceBuildAnalysis.EnumerateBundles(layout))
            {
                var key = (bundle.Group?.Guid, bundle.InternalName);
                if (!outputs.TryGetValue(key, out var output) || bundle.CRC != output.Crc ||
                    bundle.Hash.ToString() != output.Hash || string.IsNullOrEmpty(bundle.Name) ||
                    !Path.GetFullPath(output.FilePath).Replace('\\', '/')
                        .EndsWith("/" + bundle.Name.Replace('\\', '/'), StringComparison.Ordinal))
                {
                    return null;
                }
                outputs.Remove(key);
                // 即使布局内有路径也只交付官方本次构建回执给出的文件，供核对零字节产物。
                files.Add(bundle, output.FilePath);
            }
            return outputs.Count == 0 && files.Count > 0 ? files : null;
        }
    }
}
