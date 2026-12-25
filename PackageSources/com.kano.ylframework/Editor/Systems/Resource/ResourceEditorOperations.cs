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
    /// <summary>记录一次成功的 Addressables 内容构建及其输入身份。报告不表示已构建 Player 或上传产物。</summary>
    public sealed class ResourceEditorBuildReport
    {
        /// <summary>官方构建器返回的结果。OutputPath 指向构建输出的运行时设置文件，后续构建可能覆盖该文件。</summary>
        public AddressablesPlayerBuildResult Result
        {
            get; internal set;
        }
        /// <summary>构建时项目默认 Addressables 设置资产的 GUID。</summary>
        public string SettingsGuid
        {
            get; internal set;
        }
        /// <summary>本次构建采用的活动 Profile 标识，区别于可重命名的显示名称。</summary>
        public string ProfileId
        {
            get; internal set;
        }
        internal string ProfileName
        {
            get; set;
        }
        /// <summary>构建内容时编辑器的活动目标平台。</summary>
        public BuildTarget Target
        {
            get; internal set;
        }
        /// <summary>本地内容状态归档的绝对路径。全量构建时指向新归档，更新构建时仍指向作为输入的原归档。</summary>
        public string ContentStatePath
        {
            get; internal set;
        }
        /// <summary>为 true 表示使用已有 Player 的内容状态构建更新，为 false 表示执行全量构建。</summary>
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
        /// <summary>汇总构建类型、平台、Profile 标识、设置输出和状态归档路径，供工作台显示。</summary>
        public string Summary => "Addressables " + (IsContentUpdate ? "Content Update" : "Full Build") +
            "\nTarget=" + Target + " / Profile=" + ProfileId + "\nOutput=" + Result.OutputPath +
            "\nContentState=" + ContentStatePath;
    }

    /// <summary>预检并同步调用当前平台的 Addressables 内容构建器，区分全量构建和基于原 Player 状态的更新。</summary>
    public static class ResourceEditorOperations
    {
        private const string ContentStateFileName = "addressables_content_state.bin";
        private const string WrongSettings = "请在 Addressables 中选择并保存工程默认设置。";
        private const string SaveSettingsAndProfile = "请先保存 Addressables 设置并选择有效的 Profile。";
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
            internal BuildCheck(BuildCheckKind kind, BuildCheckState state, string title, string detail, string buildError,
                Object target, IReadOnlyList<ResourceAuthoringIssue> issues = null)
            {
                Kind = kind;
                State = state;
                Title = title;
                Detail = detail;
                BuildError = buildError;
                Target = target;
                Issues = issues;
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
            internal IReadOnlyList<ResourceAuthoringIssue> Issues
            {
                get;
            }
        }

        internal sealed class BuildPreflight
        {
            internal BuildPreflight(BuildTarget target, string profileId, string profileName, ScriptableObject builder,
                int builderIndex, bool isRemoteCatalogEnabled, IReadOnlyList<BuildCheck> checks)
            {
                Target = target;
                ProfileId = profileId;
                ProfileName = profileName;
                Builder = builder;
                BuilderIndex = builderIndex;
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
            internal int BuilderIndex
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
            internal BuildCheck CompletedConfiguration => Checks.FirstOrDefault(check =>
                check.Kind == BuildCheckKind.Configuration && check.State != BuildCheckState.Pending);
            internal bool CanBuild => Checks.All(check => check.State is BuildCheckState.Ready or BuildCheckState.Warning);
        }

        /// <summary>检查编辑器、资源配置、构建器和未保存的更改，不切换平台、保存场景或修正设置。</summary>
        /// <param name="settings">项目已登记并保存的默认 Addressables 设置，需选定有效的 Profile。</param>
        /// <remarks>一般警告不阻断构建。此检查不验证本地归档路径或旧内容状态。</remarks>
        /// <exception cref="InvalidOperationException">存在阻断项，或尚未完成必要检查。</exception>
        public static void ValidateBuild(AddressableAssetSettings settings) => RequireBuild(settings);

        internal static BuildCheck InspectConfiguration(AddressableAssetSettings settings)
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
            return new BuildCheck(BuildCheckKind.Configuration, state, "资源配置检查", detail,
                validation.Errors.Count == 0 ? null : string.Join("\n", validation.Errors), null, validation.Issues);
        }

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
                "请退出运行模式，等待编译、导入及其他构建结束后再构建内容。");

            if (isDefault && isEditorReady && validateConfiguration)
            {
                checks.Add(InspectConfiguration(settings));
            }
            else
            {
                checks.Add(new BuildCheck(BuildCheckKind.Configuration, BuildCheckState.Pending, "资源配置检查",
                    settings ? "等待重新检查" : "等待选择资源设置", null, null));
            }

            if (settings)
            {
                // 构建器读取 DefaultGroup 时可能修复 ID 或创建分组，须先只读核对。
                var (defaultGroup, isFallback) = ResourceGroupLifecycleEdits.GetDefault(settings);
                Add(BuildCheckKind.DefaultGroup, defaultGroup && !isFallback, "默认分组", "已确认",
                    defaultGroup ? "请在资源编排中确认并保存默认分组。" : "请在资源编排中创建或选择可写分组，再设为默认分组。",
                    "请确认并保存默认 Addressables 分组。", defaultGroup);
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
                builder?.GetType() == builderType ? $"官方 {PlayerBuilderName} 构建器" : $"{PlayerBuilderName} 派生构建器",
                $"请在官方 Groups 工具选择正式 {PlayerBuilderName} 构建器。",
                $"请选择官方 {PlayerBuilderName} 内容构建器，或与其兼容的派生构建器。",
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
                "构建前请保存分组及其 Schema：" + dirtyGroup, firstDirty);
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
                "请在构建内容前保存打开的场景。", sceneAsset);

            return new BuildPreflight(EditorUserBuildSettings.activeBuildTarget, profileId, profileName, builder,
                settings ? settings.ActivePlayerDataBuilderIndex : -1, settings && settings.BuildRemoteCatalog, checks);
        }

        private static ScriptableObject ReadPlayerBuilder(AddressableAssetSettings settings)
        {
            var builders = settings ? settings.DataBuilders : null;
            int index = settings ? settings.ActivePlayerDataBuilderIndex : -1;
            return builders != null && index >= 0 && index < builders.Count ? builders[index] : null;
        }

        private static BuildPreflight RequireBuild(AddressableAssetSettings settings, Action<BuildPreflight> verify = null)
        {
            var preflight = InspectBuild(settings);
            verify?.Invoke(preflight);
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
            if (!preflight.CanBuild)
            {
                throw new InvalidOperationException("构建预检尚未完成，请重新检查。");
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
                throw new FileNotFoundException("请选择随目标 Player 归档的 Addressables 内容状态。", path);
            }

            var full = isUpdate ? RequireStateFileName(path) : RequireNewStatePath(path);
            if (IsLiveContentStatePath(settings, full, evaluateConfiguredPath))
            {
                throw new ArgumentException(isUpdate
                    ? "构建内容更新前，请将目标 Player 的内容状态归档到 Addressables 构建输出目录之外。"
                    : "请将内容状态归档到 Addressables 构建输出目录之外。", nameof(path));
            }
            if (isUpdate && !File.Exists(full))
            {
                throw new FileNotFoundException("请选择随目标 Player 归档的 Addressables 内容状态。", full);
            }
            ResourcePathValidation.RejectLinks(full);
            return full;
        }

        /// <summary>执行全量内容构建，并将本次生成的内容状态另存为供后续更新使用的归档。</summary>
        /// <param name="settings">已保存并能通过 <see cref="ValidateBuild"/> 的项目默认设置。</param>
        /// <param name="contentStateArchivePath">构建输出之外的新本地 .bin 路径，扩展名不区分大小写。
        /// 父目录须存在，目标和相应的 .meta 均不能被占用。</param>
        /// <param name="cancellation">默认不取消。在预检前和官方构建返回后检查，不打断正在执行的官方构建。</param>
        /// <returns>含实际输出和新归档路径的报告。归档成功不代表已经封存用于签名更新的基线。</returns>
        /// <remarks>若在官方构建返回后取消，仍可能已有构建产物，此方法不会回滚官方输出。</remarks>
        /// <exception cref="ArgumentException">归档不是本地 .bin 文件路径，或与正在使用的构建路径冲突。</exception>
        /// <exception cref="IOException">归档路径已占用、父目录不存在、文件读写失败或归档字节与构建输出不一致。</exception>
        /// <exception cref="InvalidDataException">官方构建未生成必要的运行时设置或有效的内容状态文件。</exception>
        /// <exception cref="InvalidOperationException">预检失败、路径经过链接、构建输入身份变化或官方构建器报告失败。</exception>
        /// <exception cref="OperationCanceledException">在取消检查点检测到取消请求。</exception>
        public static ResourceEditorBuildReport BuildContent(AddressableAssetSettings settings, string contentStateArchivePath,
            CancellationToken cancellation = default) =>
            BuildContent(settings, contentStateArchivePath, cancellation, null);

        internal static ResourceEditorBuildReport BuildContent(AddressableAssetSettings settings, string contentStateArchivePath,
            CancellationToken cancellation, Action<BuildPreflight> verify)
        {
            var archive = RequireNewStatePath(contentStateArchivePath);
            cancellation.ThrowIfCancellationRequested();
            var preflight = RequireBuild(settings, verify);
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
                RequireBuildIdentity(settings, preflight, "全量构建");
                AddressableAssetSettings.BuildPlayerContent(out var result);
                RequireResult(result);
                cancellation.ThrowIfCancellationRequested();
                RequireBuildIdentity(settings, preflight, "全量构建");

                var state = result.ContentStateFilePath;
                if (string.IsNullOrEmpty(state) || !File.Exists(state) || new FileInfo(state).Length == 0)
                {
                    throw new InvalidDataException("Addressables 构建未生成 addressables_content_state.bin，未归档 Player 基线。");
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

        /// <summary>从目标 Player 的内容状态归档构建更新。发现内容更新限制时停止，需先在官方工具中处理。</summary>
        /// <param name="settings">已通过预检的项目默认设置，须启用远程 Catalog 并沿用归档记录的加载路径。</param>
        /// <param name="previousContentStatePath">目标 Player 全量构建时另存的本地 .bin 文件，扩展名不区分大小写。
        /// 不能使用随构建覆盖的工作文件。</param>
        /// <param name="cancellation">默认不取消。读取归档和构建前后检查取消，不中断官方构建器或撤销其输出。</param>
        /// <returns>更新构建的结果。报告保留原归档路径，提交给官方工具的是临时副本。</returns>
        /// <exception cref="FileNotFoundException">未提供归档或归档文件不存在。</exception>
        /// <exception cref="ArgumentException">归档路径不符合要求，或指向活动构建输出。</exception>
        /// <exception cref="InvalidDataException">内容状态与当前环境或目录配置不匹配，或缺少必要构建产物。</exception>
        /// <exception cref="InvalidOperationException">构建检查不通过、更新限制未解决、构建身份变化或构建失败。</exception>
        /// <exception cref="IOException">文件读写失败，或发现原归档内容在构建期间发生变化。</exception>
        /// <exception cref="OperationCanceledException">在取消检查点检测到取消请求。</exception>
        public static ResourceEditorBuildReport BuildContentUpdate(AddressableAssetSettings settings, string previousContentStatePath,
            CancellationToken cancellation = default) =>
            BuildContentUpdate(settings, previousContentStatePath, null, cancellation);

        internal static ResourceEditorBuildReport BuildContentUpdate(AddressableAssetSettings settings, string previousContentStatePath,
            string expectedArchiveHash, CancellationToken cancellation, Action<BuildPreflight> verify = null)
        {
            cancellation.ThrowIfCancellationRequested();
            var preflight = RequireBuild(settings, verify);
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
                        throw new InvalidDataException("内容状态格式与当前 Addressables 版本不兼容。请使用构建目标 Player 时的 Unity 编辑器及 Addressables 版本。");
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
                        throw new InvalidDataException("内容状态与当前 Unity 编辑器及远程 Catalog 加载路径不匹配。请重新构建 Player 基线。");
                    }

                    var restricted = ContentUpdateScript.GatherModifiedEntries(settings, temporary);
                    if (restricted == null || restricted.Count != 0)
                    {
                        throw new InvalidOperationException("请在构建前解决 Addressables 内容更新限制：" +
                            (restricted == null ? "无法检查内容状态" : string.Join(", ", restricted.Select(entry => entry.AssetPath))));
                    }

                    cancellation.ThrowIfCancellationRequested();
                    RequireBuildIdentity(settings, preflight, "内容更新");
                    var result = ContentUpdateScript.BuildContentUpdate(settings, temporary);
                    RequireResult(result);
                    using var verifiedArchive = File.OpenRead(archive);
                    if (ResourceContentFileIO.Hash(verifiedArchive, cancellation) != originalHash)
                    {
                        throw new IOException("构建内容更新期间，已归档的 Player 内容状态发生变化。");
                    }
                    RequireBuildIdentity(settings, preflight, "内容更新");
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

        // 官方构建会触发外部回调。成功返回后还要确认所选设置、平台与构建器仍对应预检时的报告。
        private static void RequireBuildIdentity(AddressableAssetSettings settings, BuildPreflight preflight, string operation)
        {
            if (!ResourcePlayModeScripts.IsProjectDefault(settings) ||
                ResourceGroupPolicyEdits.ReadActiveProfileId(settings) != preflight.ProfileId ||
                EditorUserBuildSettings.activeBuildTarget != preflight.Target ||
                settings.profileSettings?.GetProfileName(preflight.ProfileId) != preflight.ProfileName ||
                settings.BuildRemoteCatalog != preflight.IsRemoteCatalogEnabled ||
                settings.ActivePlayerDataBuilderIndex != preflight.BuilderIndex ||
                !preflight.Builder || preflight.Builder.name != preflight.BuilderName ||
                ReadPlayerBuilder(settings) != preflight.Builder)
            {
                throw new InvalidOperationException($"{operation}期间，Addressables 设置、Profile、目标平台、远端 Catalog 开关或构建器发生变化。");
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
            if (!ResourcePathValidation.HasContentStateExtension(path) ||
                ResourceManagerConfig.ShouldPathUseWebRequest(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
                path.StartsWith("//", StringComparison.Ordinal))
            {
                throw new ArgumentException("请指定本地 .bin 内容状态归档文件。", nameof(path));
            }
            return Path.GetFullPath(path);
        }

        private static string RequireNewStatePath(string path)
        {
            var full = RequireStateFileName(path);
            ResourcePathValidation.RejectLinks(full);
            if (File.Exists(full) || Directory.Exists(full) || File.Exists(full + ".meta") || Directory.Exists(full + ".meta"))
            {
                throw new IOException("内容状态归档路径已占用，请选择新的路径：" + full);
            }
            if (!Directory.Exists(Path.GetDirectoryName(full)))
            {
                throw new DirectoryNotFoundException("请先创建 Player 基线归档的父目录。归档路径：" + full);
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
                    throw new IOException("归档的 Addressables 内容状态与构建输出不一致。");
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
                throw new InvalidOperationException("Addressables 构建失败：" + (result?.Error ?? "未返回构建结果"));
            }
            if (string.IsNullOrEmpty(result.OutputPath) || !File.Exists(result.OutputPath))
            {
                throw new InvalidDataException("Addressables 构建未生成运行时设置文件。");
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
