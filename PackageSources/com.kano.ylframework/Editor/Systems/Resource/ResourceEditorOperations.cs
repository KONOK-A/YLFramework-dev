using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Build.DataBuilders;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.Util;
using UnityEngine.SceneManagement;
using YLFramework.Resource;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Resource
{
    /// <summary>官方内容构建的实际结果；不代表已上传、部署或完成 Player 验证。</summary>
    public sealed class ResourceEditorBuildReport
    {
        public AddressablesPlayerBuildResult Result
        {
            get; internal set;
        }
        public string SettingsGuid
        {
            get; internal set;
        }
        public string ProfileId
        {
            get; internal set;
        }
        internal string ProfileName
        {
            get; set;
        }
        public BuildTarget Target
        {
            get; internal set;
        }
        public string ContentStatePath
        {
            get; internal set;
        }
        public bool IsContentUpdate
        {
            get; internal set;
        }
        internal (string SettingsPath, string SettingsSha256, string CatalogSha256, string StateSha256) BaselineInputs
        {
            get; set;
        }
        internal Exception BaselineInputsError
        {
            get; set;
        }
        public string Summary => "Addressables " + (IsContentUpdate ? "Content Update" : "Full Build") +
            "\nTarget=" + Target + " / Profile=" + ProfileId + "\nOutput=" + Result.OutputPath +
            "\nContentState=" + ContentStatePath;
    }

    /// <summary>仅编排官方构建，不维护私有 Catalog、BundleMap、发布快照或运行时配置工厂。</summary>
    public static class ResourceEditorOperations
    {
        private const string ContentStateFileName = "addressables_content_state.bin";
        private const string WrongSettings = "Select the existing official default Addressables settings; the build never switches settings implicitly.";
        private const string SaveSettingsAndProfile = "Explicitly save the official Addressables settings and select a valid Profile first.";
        private static bool _isBuilding;

#if YL_ADDRESSABLES_5
        internal const string PlayerBuilderName = "Schema Driven";
        private static Type PlayerBuilderType => typeof(BuildScriptSchemaDriven);
#else
        internal const string PlayerBuilderName = "Packed";
        private static Type PlayerBuilderType => typeof(BuildScriptPackedMode);
#endif

        internal enum BuildCheckKind
        {
            ProjectSettings,
            EditorState,
            Configuration,
            DefaultGroup,
            SettingsSaved,
            Profile,
            Builder,
            GroupsAndSchemasSaved,
            ScenesSaved
        }

        internal enum BuildCheckState
        {
            Ready,
            Warning,
            Blocked,
            Pending
        }

        internal sealed class BuildCheck
        {
            internal BuildCheck(BuildCheckKind kind, BuildCheckState state, string title, string detail, string buildError, Object target)
            {
                Kind = kind;
                State = state;
                Title = title;
                Detail = detail;
                BuildError = buildError;
                Target = target;
            }

            internal BuildCheckKind Kind
            {
                get;
            }
            internal BuildCheckState State
            {
                get;
            }
            internal string Title
            {
                get;
            }
            internal string Detail
            {
                get;
            }
            internal string BuildError
            {
                get;
            }
            internal Object Target
            {
                get;
            }
        }

        internal sealed class BuildPreflight
        {
            internal BuildPreflight(BuildTarget target, string profileId, string profileName, ScriptableObject builder,
                bool isRemoteCatalogEnabled, IReadOnlyList<BuildCheck> checks)
            {
                Target = target;
                ProfileId = profileId;
                ProfileName = profileName;
                Builder = builder;
                BuilderName = builder ? builder.name : null;
                IsRemoteCatalogEnabled = isRemoteCatalogEnabled;
                Checks = checks;
            }

            internal BuildTarget Target
            {
                get;
            }
            internal string ProfileId
            {
                get;
            }
            internal string ProfileName
            {
                get;
            }
            internal string BuilderName
            {
                get;
            }
            internal ScriptableObject Builder
            {
                get;
            }
            internal bool IsRemoteCatalogEnabled
            {
                get;
            }
            internal IReadOnlyList<BuildCheck> Checks
            {
                get;
            }
            internal bool CanBuild => Checks.All(check => check.State is BuildCheckState.Ready or BuildCheckState.Warning);
        }

        /// <summary>只读门禁；不切平台、Profile、Builder，不保存用户场景或自动修复设置。</summary>
        public static void ValidateBuild(AddressableAssetSettings settings) => RequireBuild(settings);

        internal static BuildPreflight InspectBuild(AddressableAssetSettings settings, bool validateConfiguration = true)
        {
            var checks = new List<BuildCheck>();
            void Add(BuildCheckKind kind, bool isReady, string title, string readyDetail, string blockedDetail,
                string buildError, Object target = null)
            {
                checks.Add(new BuildCheck(kind, isReady ? BuildCheckState.Ready : BuildCheckState.Blocked,
                    title, isReady ? readyDetail : blockedDetail, isReady ? null : buildError, isReady ? null : target));
            }

            var isDefault = ResourcePlayModeScripts.IsProjectDefault(settings);
            Add(BuildCheckKind.ProjectSettings, isDefault, "工程默认设置", "当前设置已登记",
                "请在官方 Addressables 工具中选择并保存工程默认设置。", WrongSettings, settings);

            var isEditorReady = !_isBuilding && !BuildPipeline.isBuildingPlayer && !EditorApplication.isPlayingOrWillChangePlaymode &&
                !EditorApplication.isCompiling && !EditorApplication.isUpdating && !EditorUtility.scriptCompilationFailed;
            Add(BuildCheckKind.EditorState, isEditorReady, "编辑器状态", "可执行内容构建",
                "请退出运行状态并等待编译、导入或其他构建结束。若编译失败，请先解决错误。",
                "Addressables content builds require a settled Editor without another build.");

            if (isDefault && isEditorReady && validateConfiguration)
            {
                var validation = ResourceAddressablesAuthoring.Inspect(settings, validateStartup: true);
                var state = validation.Errors.Count > 0 ? BuildCheckState.Blocked :
                    validation.Warnings.Count > 0 ? BuildCheckState.Warning : BuildCheckState.Ready;
                var detail = state switch
                {
                    BuildCheckState.Blocked => $"发现 {validation.Errors.Count} 项错误，请打开配置校验结果。",
                    BuildCheckState.Warning => $"发现 {validation.Warnings.Count} 项警告，仍可构建。",
                    _ => "配置检查通过"
                };
                checks.Add(new BuildCheck(BuildCheckKind.Configuration, state, "资源配置校验", detail,
                    validation.Errors.Count == 0 ? null : string.Join("\n", validation.Errors), null));
            }
            else
            {
                checks.Add(new BuildCheck(BuildCheckKind.Configuration, BuildCheckState.Pending, "资源配置校验",
                    settings ? "等待重新检查" : "等待选择资源设置", null, null));
            }

            if (settings)
            {
                // 构建器读取 DefaultGroup 时可能修复 ID 或创建分组，须先只读核对。
                var (defaultGroup, isFallback) = ResourceGroupLifecycleEdits.GetDefault(settings);
                Add(BuildCheckKind.DefaultGroup, defaultGroup && !isFallback, "默认分组", "已确认",
                    defaultGroup ? "请在资源编排中确认并保存默认分组。" : "请在资源编排中创建或选择可写分组，再设为默认分组。",
                    "Explicitly select and save the default Addressables group before building.", defaultGroup);
            }
            else
            {
                checks.Add(new BuildCheck(BuildCheckKind.DefaultGroup, BuildCheckState.Pending, "默认分组",
                    "等待选择资源设置", null, null));
            }

            var isSettingsSaved = settings && EditorUtility.IsPersistent(settings) && !EditorUtility.IsDirty(settings);
            Add(BuildCheckKind.SettingsSaved, isSettingsSaved, "设置保存状态", "已保存",
                "请保存确认过的 Addressables Settings。", SaveSettingsAndProfile, settings);

            var profileId = ResourceGroupPolicyEdits.ReadActiveProfileId(settings);
            var profileName = settings && !string.IsNullOrEmpty(profileId)
                ? settings.profileSettings?.GetProfileName(profileId) : null;
            var hasNamedProfile = !string.IsNullOrEmpty(profileName);
            var hasCurrentProfileFormat = hasNamedProfile && ResourceGroupPolicyEdits.HasCurrentProfileFormat(settings);
            Add(BuildCheckKind.Profile, hasCurrentProfileFormat, "当前 Profile", profileName,
                hasNamedProfile ? "请在官方 Profiles 工具核对 Profile 格式并保存设置。" : "请在官方工具选择有效 Profile 并保存设置。",
                SaveSettingsAndProfile, settings);

            var builder = ReadPlayerBuilder(settings);
            var builderType = PlayerBuilderType;
            Add(BuildCheckKind.Builder, builder && builderType.IsInstanceOfType(builder), "Player Builder",
                builder?.GetType() == builderType ? $"官方 {PlayerBuilderName} Builder" : $"{PlayerBuilderName} 派生 Builder",
                $"请在官方 Groups 工具选择正式 {PlayerBuilderName} 构建器。",
                $"Select the official {PlayerBuilderName} content builder or a compatible derived builder.",
                builder ? builder : settings);

            var dirtyAssets = new List<Object>();
            string dirtyGroup = null;
            if (settings)
            {
                foreach (var group in settings.groups)
                {
                    if (!group)
                    {
                        continue;
                    }

                    var dirtyBeforeGroup = dirtyAssets.Count;
                    if (EditorUtility.IsDirty(group))
                    {
                        dirtyAssets.Add(group);
                    }
                    dirtyAssets.AddRange(group.Schemas.Where(schema => schema && EditorUtility.IsDirty(schema)));

                    if (dirtyAssets.Count != dirtyBeforeGroup)
                    {
                        dirtyGroup ??= ResourceAddressablesAuthoring.ReadGroupIdentity(group).Name;
                    }
                }
            }

            var affected = dirtyAssets.Select(asset => asset.name).Distinct(StringComparer.Ordinal);
            var firstDirty = dirtyAssets.Count > 0 ? dirtyAssets[0] : null;
            Add(BuildCheckKind.GroupsAndSchemasSaved, dirtyAssets.Count == 0, "分组 / Schema 保存状态", "已保存",
                "请保存以下资产：" + string.Join("、", affected),
                "Explicitly save the official group and schemas before building: " + dirtyGroup, firstDirty);
            if (!settings)
            {
                checks[checks.Count - 1] = new BuildCheck(BuildCheckKind.GroupsAndSchemasSaved, BuildCheckState.Pending,
                    "分组 / Schema 保存状态", "等待选择资源设置", null, null);
            }

            var dirtyScenes = new List<Scene>();
            for (var index = 0; index < SceneManager.sceneCount; index++)
            {
                var scene = SceneManager.GetSceneAt(index);
                if (scene.isDirty)
                {
                    dirtyScenes.Add(scene);
                }
            }

            var sceneAsset = dirtyScenes.Count > 0 && !string.IsNullOrEmpty(dirtyScenes[0].path)
                ? AssetDatabase.LoadAssetAtPath<SceneAsset>(dirtyScenes[0].path) : null;
            Add(BuildCheckKind.ScenesSaved, dirtyScenes.Count == 0, "场景保存状态", "已保存",
                "请保存打开的场景：" + string.Join("、", dirtyScenes.Select(scene => string.IsNullOrEmpty(scene.name) ? "未命名场景" : scene.name)),
                "Save your scenes explicitly before an official content build.", sceneAsset);

            return new BuildPreflight(EditorUserBuildSettings.activeBuildTarget, profileId, profileName, builder,
                settings && settings.BuildRemoteCatalog, checks);
        }

        private static ScriptableObject ReadPlayerBuilder(AddressableAssetSettings settings)
        {
            var builders = settings ? settings.DataBuilders : null;
            int index = settings ? settings.ActivePlayerDataBuilderIndex : -1;
            return builders != null && index >= 0 && index < builders.Count ? builders[index] : null;
        }

        private static BuildPreflight RequireBuild(AddressableAssetSettings settings)
        {
            var preflight = InspectBuild(settings);
            var blocker = preflight.Checks.FirstOrDefault(check => check.State == BuildCheckState.Blocked);
            if (blocker != null)
            {
                var message = blocker.BuildError;
                if (blocker.Kind == BuildCheckKind.Configuration)
                {
                    var defaultError = preflight.Checks.Single(check => check.Kind == BuildCheckKind.DefaultGroup).BuildError;
                    if (defaultError != null)
                    {
                        message += "\n" + defaultError;
                    }
                }
                throw new InvalidOperationException(message);
            }
            return preflight;
        }

        /// <summary>验证用户选择的本地归档路径，不反序列化、解析自定义属性或建立目录。</summary>
        internal static string ValidateArchiveSelection(AddressableAssetSettings settings, string path, bool isUpdate) =>
            ValidateArchivePath(settings, path, isUpdate, evaluateConfiguredPath: false);

        private static string ValidateArchivePath(AddressableAssetSettings settings, string path, bool isUpdate, bool evaluateConfiguredPath)
        {
            if (isUpdate && string.IsNullOrWhiteSpace(path))
            {
                throw new FileNotFoundException("Select the official content state archived with the target Player.", path);
            }

            var full = isUpdate ? RequireStateFileName(path) : RequireNewStatePath(path);
            if (IsLiveContentStatePath(settings, full, evaluateConfiguredPath))
            {
                throw new ArgumentException(isUpdate
                    ? "Archive the Player content state outside the live official build output before building an update."
                    : "Archive the content state outside the live official build output.", nameof(path));
            }
            if (isUpdate && !File.Exists(full))
            {
                throw new FileNotFoundException("Select the official content state archived with the target Player.", full);
            }
            ResourcePathValidation.RejectLinks(full);
            return full;
        }

        /// <summary>构建当前官方配置，并以拒绝覆盖的方式保存该 Player/平台对应的官方内容状态文件。</summary>
        public static ResourceEditorBuildReport BuildContent(AddressableAssetSettings settings, string contentStateArchivePath,
            CancellationToken cancellation = default)
        {
            var archive = RequireNewStatePath(contentStateArchivePath);
            cancellation.ThrowIfCancellationRequested();
            var preflight = RequireBuild(settings);
            _isBuilding = true;
            try
            {
                ValidateArchivePath(settings, archive, isUpdate: false, evaluateConfiguredPath: true);
                // 官方构建器从自身缓存读取默认设置，须确认它仍与只读登记结果一致。
                if (!ResourcePlayModeScripts.IsProjectDefault(settings) ||
                    AddressableAssetSettingsDefaultObject.GetSettings(false) != settings)
                {
                    throw new InvalidOperationException(WrongSettings);
                }
                RequireBuildIdentity(settings, preflight, "content build");
                AddressableAssetSettings.BuildPlayerContent(out var result);
                RequireResult(result);
                cancellation.ThrowIfCancellationRequested();
                RequireBuildIdentity(settings, preflight, "content build");

                var state = result.ContentStateFilePath;
                if (string.IsNullOrEmpty(state) || !File.Exists(state) || new FileInfo(state).Length == 0)
                {
                    throw new InvalidDataException("The official build did not produce addressables_content_state.bin; no baseline was archived.");
                }
                ResourcePathValidation.RejectLinks(state);
                var originalState = File.ReadAllBytes(state);
                var report = Report(settings, result, preflight, archive, false);
                ResourceContentUpdateAuthoring.RecordBaselineInputs(settings, report, originalState);
                PublishArchive(RequireNewStatePath(archive), originalState);
                return report;
            }
            finally
            {
                _isBuilding = false;
            }
        }

        /// <summary>用明确的官方旧内容状态构建更新；限制冲突须先在官方工具中处理，不擅自搬组。</summary>
        public static ResourceEditorBuildReport BuildContentUpdate(AddressableAssetSettings settings, string previousContentStatePath,
            CancellationToken cancellation = default) =>
            BuildContentUpdate(settings, previousContentStatePath, null, cancellation);

        internal static ResourceEditorBuildReport BuildContentUpdate(AddressableAssetSettings settings, string previousContentStatePath,
            string expectedArchiveHash, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var preflight = RequireBuild(settings);
            _isBuilding = true;
            try
            {
                var archive = ValidateArchivePath(settings, previousContentStatePath, isUpdate: true, evaluateConfiguredPath: true);
                // 所有 SDK 读取共用同一份临时副本，避免转换和构建改写用户归档。
                using var input = File.OpenRead(archive);
                var temporary = Path.Combine(Path.GetTempPath(), "yl-addressables-" + Guid.NewGuid().ToString("N") + ".bin");
                bool isTemporaryCreated = false;
                try
                {
                    var originalHash = ResourceContentFileIO.Hash(input, cancellation);
                    if (expectedArchiveHash != null && !string.Equals(expectedArchiveHash, originalHash, StringComparison.Ordinal))
                    {
                        throw new IOException("确认后归档内容已变化，请重新选择并确认。");
                    }

                    input.Position = 0;
#if YL_ADDRESSABLES_5
                    // Addressables 5 会原地替换旧版 BinaryFormatter 状态文件。
                    if (input.ReadByte() != 'A' || input.ReadByte() != 'C' || input.ReadByte() != 'S' || input.ReadByte() != 1)
                    {
                        throw new InvalidDataException("The content state is not in the current Addressables format; use the Editor and package that built the target Player.");
                    }
                    input.Position = 0;
#endif
                    using (var copy = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        isTemporaryCreated = true;
                        input.CopyTo(copy);
                    }

                    var state = ContentUpdateScript.LoadContentState(temporary);
                    if (state == null || state.editorVersion != Application.unityVersion || string.IsNullOrEmpty(state.playerVersion) ||
                        !settings.BuildRemoteCatalog || string.IsNullOrEmpty(state.remoteCatalogLoadPath) ||
                        state.remoteCatalogLoadPath != settings.RemoteCatalogLoadPath.GetValue(settings))
                    {
                        throw new InvalidDataException("The official content state does not match this Editor and remote Catalog destination; build a new Player baseline instead.");
                    }

                    var restricted = ContentUpdateScript.GatherModifiedEntries(settings, temporary);
                    if (restricted == null || restricted.Count != 0)
                    {
                        throw new InvalidOperationException("Resolve official content update restrictions before building: " +
                            (restricted == null ? "state could not be inspected" : string.Join(", ", restricted.Select(entry => entry.AssetPath))));
                    }

                    cancellation.ThrowIfCancellationRequested();
                    RequireBuildIdentity(settings, preflight, "content update");
                    var result = ContentUpdateScript.BuildContentUpdate(settings, temporary);
                    RequireResult(result);
                    using var verifiedArchive = File.OpenRead(archive);
                    if (ResourceContentFileIO.Hash(verifiedArchive, cancellation) != originalHash)
                    {
                        throw new IOException("The frozen Player content state changed during the update build.");
                    }
                    RequireBuildIdentity(settings, preflight, "content update");
                    cancellation.ThrowIfCancellationRequested();
                    return Report(settings, result, preflight, archive, true);
                }
                finally
                {
                    if (isTemporaryCreated)
                    {
                        File.Delete(temporary);
                    }
                }
            }
            finally
            {
                _isBuilding = false;
            }
        }

        private static void RequireBuildIdentity(AddressableAssetSettings settings, BuildPreflight preflight, string operation)
        {
            if (!ResourcePlayModeScripts.IsProjectDefault(settings) ||
                ResourceGroupPolicyEdits.ReadActiveProfileId(settings) != preflight.ProfileId ||
                EditorUserBuildSettings.activeBuildTarget != preflight.Target ||
                ReadPlayerBuilder(settings) != preflight.Builder)
            {
                throw new InvalidOperationException("The official Settings, Profile, target or builder changed during the " + operation + ".");
            }
        }

        private static bool IsLiveContentStatePath(AddressableAssetSettings settings, string path, bool evaluateConfiguredPath)
        {
            var liveRoot = Path.GetFullPath(Addressables.BuildPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (path.StartsWith(liveRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                SamePath(path, ContentUpdateScript.PreviousContentStateFileCachePath))
            {
                return true;
            }
            if (!settings)
            {
                return false;
            }

            using var serialized = new SerializedObject(settings);
            var storedPath = serialized.FindProperty("m_ContentStateBuildPath")?.stringValue;
            var pathVariable = serialized.FindProperty("m_ContentStateBuildPathProfileVariableName")?.stringValue;
            var platform = PlatformMappingService.GetPlatformPathSubFolder();
            var defaultFolder = Path.Combine(AddressableAssetSettingsDefaultObject.kDefaultConfigFolder, platform);
            var fallbackRoot = string.IsNullOrEmpty(storedPath) ? settings.ConfigFolder : storedPath;
            if (IsStateFileIn(defaultFolder) ||
                (!string.IsNullOrEmpty(fallbackRoot) && IsStateFileIn(Path.Combine(fallbackRoot, platform))))
            {
                return true;
            }

            // SDK 的路径查询会创建目录。浏览时仅读取原始路径，显式构建时再解析 Profile。
            var directory = storedPath;
            if (evaluateConfiguredPath)
            {
                var profileId = ResourceGroupPolicyEdits.ReadActiveProfileId(settings);
                directory = settings.profileSettings.EvaluateString(profileId, settings.ContentStateBuildPath);
            }
            else if (string.IsNullOrEmpty(directory) && !string.IsNullOrEmpty(pathVariable))
            {
                if (pathVariable == AddressableAssetProfileSettings.customEntryString)
                {
                    directory = serialized.FindProperty("m_CustomContentStateBuildPath")?.stringValue;
                }
                else if (pathVariable != AddressableAssetProfileSettings.defaultSettingsPathString &&
                    ResourceGroupPolicyEdits.HasCurrentProfileFormat(serialized))
                {
                    var storedProfile = serialized.FindProperty("m_ActiveProfileId")?.stringValue;
                    if (!string.IsNullOrEmpty(storedProfile))
                    {
                        directory = settings.profileSettings?.GetValueByName(storedProfile, pathVariable);
                    }
                }
            }

            return IsStateFileIn(directory);

            bool IsStateFileIn(string folder) =>
                !string.IsNullOrEmpty(folder) && !ResourceManagerConfig.ShouldPathUseWebRequest(folder) &&
                (evaluateConfiguredPath || !folder.Contains("[")) && SamePath(path, Path.Combine(folder, ContentStateFileName));
        }

        private static bool SamePath(string path, string other) =>
            !string.IsNullOrEmpty(other) && Path.GetFullPath(other).Equals(path, StringComparison.OrdinalIgnoreCase);

        private static string RequireStateFileName(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) ||
                ResourceManagerConfig.ShouldPathUseWebRequest(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                path.StartsWith("//", StringComparison.Ordinal))
            {
                throw new ArgumentException("Choose an explicit local .bin content state archive.", nameof(path));
            }
            return Path.GetFullPath(path);
        }

        private static string RequireNewStatePath(string path)
        {
            var full = RequireStateFileName(path);
            ResourcePathValidation.RejectLinks(full);
            if (File.Exists(full) || Directory.Exists(full) || File.Exists(full + ".meta") || Directory.Exists(full + ".meta"))
            {
                throw new IOException("The content state archive already exists and will not be overwritten: " + full);
            }
            if (!Directory.Exists(Path.GetDirectoryName(full)))
            {
                throw new DirectoryNotFoundException("Create the explicit Player baseline parent directory first: " + full);
            }
            return full;
        }

        private static void PublishArchive(string path, byte[] bytes)
        {
            // 同目录发布保留原子移动。临时名长度固定，避免长归档名在 Windows 下二次拼接后越界。
            var temporary = Path.Combine(Path.GetDirectoryName(path), ".yl-" + Path.GetRandomFileName());
            bool isTemporaryCreated = false;
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    isTemporaryCreated = true;
                    stream.Write(bytes, 0, bytes.Length);
                }
                if (!File.ReadAllBytes(temporary).SequenceEqual(bytes))
                {
                    throw new IOException("The archived official content state does not match the build output.");
                }
                File.Move(temporary, RequireNewStatePath(path));
                isTemporaryCreated = false;
            }
            finally
            {
                if (isTemporaryCreated)
                {
                    File.Delete(temporary);
                }
            }
        }

        private static void RequireResult(AddressablesPlayerBuildResult result)
        {
            if (result == null || !string.IsNullOrEmpty(result.Error))
            {
                throw new InvalidOperationException("Official Addressables build failed: " + (result?.Error ?? "no build result"));
            }
            if (string.IsNullOrEmpty(result.OutputPath) || !File.Exists(result.OutputPath))
            {
                throw new InvalidDataException("Official Addressables build returned no runtime settings output.");
            }
        }

        private static ResourceEditorBuildReport Report(AddressableAssetSettings settings, AddressablesPlayerBuildResult result,
            BuildPreflight preflight, string state, bool isUpdate) => new ResourceEditorBuildReport
            {
                Result = result,
                SettingsGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(settings)),
                ProfileId = preflight.ProfileId,
                ProfileName = preflight.ProfileName,
                Target = preflight.Target,
                ContentStatePath = state,
                IsContentUpdate = isUpdate
            };
    }
}
