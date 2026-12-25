using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using YLFramework.Resource;
using BuildCheck = YLFramework.Editor.Resource.ResourceEditorOperations.BuildCheck;
using BuildCheckKind = YLFramework.Editor.Resource.ResourceEditorOperations.BuildCheckKind;
using BuildCheckState = YLFramework.Editor.Resource.ResourceEditorOperations.BuildCheckState;
using BuildPreflight = YLFramework.Editor.Resource.ResourceEditorOperations.BuildPreflight;

namespace YLFramework.Editor.Resource
{
    /// <summary>集中比较交付预览、构建输入和已保存配置，供预检和实际执行前复核。</summary>
    internal static class ResourceDeliveryChecks
    {
        internal const string UpdateRequiresRemoteCatalog = "内容更新需要在当前 Settings 中开启并保存远端 Catalog。";

        internal static bool IsPreviousArchive(string lastFullArchive, string path)
        {
            if (string.IsNullOrEmpty(lastFullArchive) || string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            try
            {
                // 只检查已知的本机回执。其他路径在确认和执行前统一校验。
                return string.Equals(Path.GetFullPath(path), lastFullArchive, StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(lastFullArchive);
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
            {
                return false;
            }
        }

        internal static string ReviewDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                return null;
            }

            try
            {
                return ResourceReferenceOutput.NormalizeDirectory(directory);
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
            {
                // 尚未形成有效路径的输入由预览报告问题，不会改动已审阅目录的记录。
                return null;
            }
        }

        // 输入生成的源码相同，磁盘上的输出也可能已被外部修改。两者都匹配才能沿用上次预览。
        internal static bool SamePreview(ResourceCodeGenerator.ReferencePreview previous, ResourceCodeGenerator.ReferencePreview latest) =>
            previous.State != ResourceCodeGenerator.ReferenceState.Blocked &&
            previous.State == latest.State && previous.Source == latest.Source &&
            previous.OutputFingerprint == latest.OutputFingerprint;

        internal static bool SameBuildContext(BuildPreflight previous, BuildPreflight current) =>
            previous.Target == current.Target && previous.ProfileId == current.ProfileId &&
            previous.ProfileName == current.ProfileName && previous.BuilderName == current.BuilderName &&
            previous.Builder == current.Builder && previous.BuilderIndex == current.BuilderIndex &&
            previous.IsRemoteCatalogEnabled == current.IsRemoteCatalogEnabled;

        internal static (BuildCheckKind Kind, BuildCheckState State, string Title, string Detail, UnityEngine.Object Asset)
            CheckIdentity(BuildCheck check) => (check.Kind, check.State, check.Title, check.Detail, check.Target);

        internal static IEnumerable<(BuildCheckKind Kind, BuildCheckState State, string Title, string Detail, UnityEngine.Object Asset)>
            SavedAuthoringChecks(BuildPreflight state) => state.Checks
                .Where(check => check.Kind is BuildCheckKind.SettingsSaved or BuildCheckKind.GroupsAndSchemasSaved)
                .Select(CheckIdentity);

        internal static string BuildBlocker(bool isUpdate, bool hasSettings, BuildPreflight preflight,
            string blockedMessage)
        {
            if (isUpdate && hasSettings && !preflight.IsRemoteCatalogEnabled)
            {
                return UpdateRequiresRemoteCatalog;
            }
            return preflight.CanBuild ? null : blockedMessage;
        }

        internal static string ReadArchiveHash(string path)
        {
            using var input = File.OpenRead(path);
            return ResourceContentFileIO.Hash(input);
        }
    }
}
