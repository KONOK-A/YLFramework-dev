using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.ResourceManagement.Util;
using CompressionMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundleCompressionMode;
using PackingMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundlePackingMode;

namespace YLFramework.Editor.Resource
{
    internal static partial class ResourceGroupPolicyEdits
    {
        private static bool _isApplying;
        private const string UndoLabel = "修改 Addressables 分组策略";

        internal enum PathTemplate
        {
            Existing,
            Local,
            Remote
        }

        internal static AddressableAssetSettings ReadGroupSettings(AddressableAssetGroup group)
        {
            if (!group)
            {
                return null;
            }

            // 官方 Group.Settings 可能加载默认 Settings 来填充缺失的归属。
            using var serialized = new SerializedObject(group);
            return serialized.FindProperty("m_Settings")?.objectReferenceValue as AddressableAssetSettings;
        }

        internal static string ReadActiveProfileId(AddressableAssetSettings settings)
        {
            if (!settings)
            {
                return null;
            }

            // 官方取值会初始化缺失的 Profile，浏览时只读已存值。
            using var serialized = new SerializedObject(settings);
            return serialized.FindProperty(ResourceActiveProfiles.ActiveIdProperty)?.stringValue;
        }

        internal static Hash128 GroupHash(AddressableAssetGroup group)
        {
            var hash = ConfigurationHash(group);
            if (group.Schemas == null)
            {
                return hash;
            }
            foreach (var schema in group.Schemas)
            {
                if (schema)
                {
                    var schemaHash = ConfigurationHash(schema);
                    hash.Append(ref schemaHash);
                }
            }
            return hash;
        }

        internal static Hash128 ConfigurationHash(UnityEngine.Object asset)
        {
            using var serialized = new SerializedObject(asset);
            var property = serialized.GetIterator();
            var hash = new Hash128();
            bool first = true;
            while (property.Next(first))
            {
                first = false;
                if (asset is AddressableAssetSettings settings)
                {
                    // 1.29 将临时哈希也写入 Settings。它会随通知重算，组及策略则按实际内容比较。
                    if (property.name is "m_GroupAssets" or "m_currentHash")
                    {
                        continue;
                    }
#if YL_ADDRESSABLES_5
                    if (property.name == "m_SharedBundleSettingsCustomGroupIndex" &&
                        settings.SharedBundleSettings == UnityEditor.AddressableAssets.Build.SharedBundleSettings.CustomGroup)
                    {
                        int index = property.intValue;
                        if (index < 0 || index >= settings.groups.Count)
                        {
                            throw new InvalidOperationException("共享包分组已失效。");
                        }
                        hash.Append(ResourceAddressablesAuthoring.ReadGroupIdentity(settings.groups[index]).Guid);
                        continue;
                    }
#endif
                }
                var field = property.contentHash;
                hash.Append(ref field);
            }
            return hash;
        }

        internal readonly struct PathPair
        {
            internal readonly string BuildId;
            internal readonly string LoadId;

            internal PathPair(string buildId, string loadId)
            {
                BuildId = buildId;
                LoadId = loadId;
            }

            internal bool Available => !string.IsNullOrEmpty(BuildId) && !string.IsNullOrEmpty(LoadId) && BuildId != LoadId;

            internal bool Matches(PathPair other) => BuildId == other.BuildId && LoadId == other.LoadId;
        }

        internal sealed class Draft
        {
            private readonly BundledAssetGroupSchema _schema;
            private readonly AddressableAssetGroup _group;
            private readonly AddressableAssetSettings _settings;
            private readonly PathPair _current;
            private readonly PathPair _local;
            private readonly PathPair _remote;
            private readonly string _original;
            private readonly BuildTarget _target;
            private readonly string _profileId;
            private readonly PathTemplate _initialPath;
            private readonly (PackingMode Packing, CompressionMode Compression, bool InBuild,
                bool AddressKey, bool GuidKey, bool LabelKey) _initialPolicy;
#if YL_ADDRESSABLES_5
            private BundledAssetGroupSchema.DefaultSchemaSettings _inheritedValues;
            private readonly (bool FolderKey, bool FolderChildAddress) _initialFolderPolicy;
            internal bool FolderKey
            {
                get; set;
            }
            internal bool FolderChildAddress
            {
                get; set;
            }
#endif

            internal PathTemplate Path
            {
                get; set;
            }
            internal PackingMode Packing
            {
                get; set;
            }
            internal CompressionMode Compression
            {
                get; set;
            }
            internal bool InBuild
            {
                get; set;
            }
            internal bool AddressKey
            {
                get; set;
            }
            internal bool GuidKey
            {
                get; set;
            }
            internal bool LabelKey
            {
                get; set;
            }
            internal bool InheritsDefaults
            {
                get;
            }
            internal bool OverrideDefaults
            {
                get; private set;
            }
            internal string NotificationWarning
            {
                get; private set;
            }
            internal bool CanOverrideDefaults
            {
                get;
            }

            internal Draft(AddressableAssetGroup group)
            {
                _group = group;
                _settings = ReadGroupSettings(group);
                if (!_settings || _settings.profileSettings == null || !_settings.groups.Contains(group))
                {
                    throw new InvalidOperationException("该分组缺少有效的官方资源设置。");
                }

                _schema = FindStandardSchema(group);
                if (!_schema || _schema.Group != group)
                {
                    throw new InvalidOperationException("此分组的策略由官方 Inspector 管理。");
                }

                using var serialized = new SerializedObject(_schema);
                _profileId = ReadActiveProfileId(_settings);
                _target = EditorUserBuildSettings.activeBuildTarget;
                _current = new PathPair(_schema.BuildPath?.Id, _schema.LoadPath?.Id);
                var variables = ReadVariables(_settings);
                _local = GetPair(variables, PathTemplate.Local);
                _remote = GetPair(variables, PathTemplate.Remote);
                _initialPath = _local.Available && _current.Matches(_local) ? PathTemplate.Local :
                    _remote.Available && _current.Matches(_remote) ? PathTemplate.Remote : PathTemplate.Existing;
                Path = _initialPath;
                Packing = _schema.BundleMode;
                // 官方取值可显示平台默认值，内容构建使用这里的存储字段。
                Compression = (CompressionMode)Property(serialized, "m_Compression").intValue;
                InBuild = ResourceAddressablesAuthoring.IsGroupIncludedInBuild(_group, _schema);
                AddressKey = _schema.IncludeAddressInCatalog;
                GuidKey = _schema.IncludeGUIDInCatalog;
                LabelKey = _schema.IncludeLabelsInCatalog;
                if (!Enum.IsDefined(typeof(PackingMode), Packing) ||
                    !Enum.IsDefined(typeof(CompressionMode), Compression))
                {
                    throw new InvalidOperationException("分组包含未识别的打包或压缩方式，请在官方 Inspector 中核对。");
                }

#if YL_ADDRESSABLES_5
                FolderKey = _schema.IncludeFolderKeysInCatalog;
                FolderChildAddress = _schema.IncludeAddressesForFolderChildren;
                _initialFolderPolicy = (FolderKey, FolderChildAddress);
                InheritsDefaults = _schema.UseDefaultSchemaSettings;
                CanOverrideDefaults = InheritsDefaults && _initialPath != PathTemplate.Existing && HasCurrentProfileFormat(_settings);
#endif
                _initialPolicy = CurrentPolicy;
                _original = EditorJsonUtility.ToJson(_schema);
            }

            internal bool IsFor(AddressableAssetSettings settings, AddressableAssetGroup group) =>
                _settings == settings && _group == group;

            internal bool IsReadOnly => !_group || !_schema || _group.ReadOnly ||
                ((_group.hideFlags | _schema.hideFlags) & HideFlags.NotEditable) != 0 ||
                !EditorUtility.IsPersistent(_schema) || !EditorUtility.IsPersistent(_group);

            internal bool ContainsCustomPath => _initialPath == PathTemplate.Existing;
            internal bool HasPathChange => Path != _initialPath;
            internal bool HasChanges => HasPathChange || CurrentPolicy != _initialPolicy || OverrideDefaults
#if YL_ADDRESSABLES_5
                || (FolderKey, FolderChildAddress) != _initialFolderPolicy
#endif
                ;
            private (PackingMode, CompressionMode, bool, bool, bool, bool) CurrentPolicy =>
                (Packing, Compression, InBuild, AddressKey, GuidKey, LabelKey);

            internal ((string Variable, string Value) Build, (string Variable, string Value) Load, string Error, bool HasMissingValue)
                DescribePaths(bool evaluate)
            {
                if (evaluate)
                {
                    EnsureCurrent();
                    if (!HasCurrentProfileFormat(_settings))
                    {
                        throw new InvalidOperationException("旧格式的路径变量请在官方 Profile 中核对。");
                    }

                    if (Path != PathTemplate.Existing)
                    {
                        ValidatePath(SelectPair(Path));
                    }
                }

                PathPair pair = SelectPair(Path);
                if (Path != PathTemplate.Existing && !pair.Available)
                {
                    return (default, default, "当前资源设置缺少完整的构建与加载路径变量。", false);
                }

                var variables = ReadVariables(_settings);
                var profiles = _settings.profileSettings;
                bool hasProfile = !string.IsNullOrEmpty(_profileId) &&
                    !string.IsNullOrEmpty(profiles.GetProfileName(_profileId));
                bool hasMissingValue = false;
                var build = Describe(pair.BuildId);
                var load = Describe(pair.LoadId);
                return (build, load, null, hasMissingValue);

                (string Variable, string Value) Describe(string id)
                {
                    string variable = variables.Find(item => item.Id == id).Name;
                    string raw = null;
                    if (variable != null && hasProfile)
                    {
                        raw = profiles.GetValueById(_profileId, id);
                    }
                    else if (variable == null && !Guid.TryParse(id, out _))
                    {
                        // 自定义路径可能直接存放文本。无法解析的变量 GUID 不作为路径显示。
                        raw = id;
                    }

                    if (string.IsNullOrWhiteSpace(raw) || raw == AddressableAssetProfileSettings.undefinedEntryValue)
                    {
                        hasMissingValue = true;
                        return (variable, "未配置");
                    }

                    return (variable, evaluate && hasProfile ? profiles.EvaluateString(_profileId, raw) : raw);
                }
            }

            internal (string Build, string Load) PackingPaths()
            {
                if (!HasCurrentProfileFormat(_settings) || string.IsNullOrEmpty(_profileId) ||
                    string.IsNullOrEmpty(_settings.profileSettings.GetProfileName(_profileId)))
                {
                    throw new InvalidOperationException("请核对活动 Profile 和路径变量。");
                }
                try
                {
                    var paths = DescribePaths(evaluate: false);
                    return (_settings.profileSettings.EvaluateString(_profileId, paths.Build.Value),
                        _settings.profileSettings.EvaluateString(_profileId, paths.Load.Value));
                }
                catch (Exception error) when (error is not ExitGUIException)
                {
                    // Profile 可调用工程提供的求值回调。预览不显示可能含私有参数的路径或回调错误。
                    throw new InvalidOperationException("无法解析当前 Profile 的构建或加载路径。", error);
                }
            }

            internal void UseGroupCompression()
            {
#if YL_ADDRESSABLES_5
                EnsureCurrent();
                if (!CanOverrideDefaults)
                {
                    throw new InvalidOperationException("请先在官方 Inspector 核对该分组的继承设置。");
                }

                _inheritedValues = _schema.GetDefaultSchemaSettings();
                OverrideDefaults = true;
#else
                throw new InvalidOperationException("当前 Addressables 版本使用本组压缩设置。");
#endif
            }

            internal bool Apply()
            {
                if (_isApplying)
                {
                    throw new InvalidOperationException("请等待当前分组策略与通知完成。");
                }
                EnsureCurrent();
                if (IsReadOnly || !AssetDatabase.IsOpenForEdit(_schema)
#if YL_ADDRESSABLES_5
                    || (InBuild != ResourceAddressablesAuthoring.IsGroupIncludedInBuild(_group, _schema) &&
                        !AssetDatabase.IsOpenForEdit(_group))
#endif
                    )
                {
                    throw new InvalidOperationException("此分组策略资产不可写。");
                }

                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
                    EditorApplication.isUpdating || BuildPipeline.isBuildingPlayer)
                {
                    throw new InvalidOperationException("请等待编辑器空闲后应用分组策略。");
                }

                var pair = SelectPair(Path);
                // 只有切换模板才要求匹配官方变量。单独修改打包或发布键应原样保留已有的自定义路径。
                if (Path != _initialPath)
                {
                    ValidatePath(pair);
                }

                if (!Enum.IsDefined(typeof(PackingMode), Packing) ||
                    !Enum.IsDefined(typeof(CompressionMode), Compression))
                {
                    throw new InvalidOperationException("分组包含未识别的打包或压缩方式，请在官方 Inspector 中核对。");
                }

                using var serialized = new SerializedObject(_schema);
                if (InheritsDefaults && !OverrideDefaults &&
                    (int)Compression != Property(serialized, "m_Compression").intValue)
                {
                    throw new InvalidOperationException("请先明确选择改用本组压缩设置。");
                }

                SetPathsAndPacking(serialized, _current.Matches(pair) ? null : pair, Packing);
                if (!InheritsDefaults || OverrideDefaults)
                {
                    SetNumber(serialized, "m_Compression", (int)Compression);
                }

#if YL_ADDRESSABLES_5
                using var serializedGroup = new SerializedObject(_group);
                SetFlag(serializedGroup, ResourceAddressablesAuthoring.IncludeInBuildProperty, InBuild);
                SetFlag(serialized, "m_IncludeFolderKeysInCatalog", FolderKey);
                SetFlag(serialized, "m_IncludeAddressesForFolderChildren", FolderChildAddress);
#else
                SetFlag(serialized, ResourceAddressablesAuthoring.IncludeInBuildProperty, InBuild);
#endif
                SetFlag(serialized, "m_IncludeAddressInCatalog", AddressKey);
                SetFlag(serialized, "m_IncludeGUIDInCatalog", GuidKey);
                SetFlag(serialized, "m_IncludeLabelsInCatalog", LabelKey);
#if YL_ADDRESSABLES_5
                if (OverrideDefaults)
                {
                    FreezeInheritedSettings(serialized);
                }
#endif
                if (!serialized.hasModifiedProperties
#if YL_ADDRESSABLES_5
                    && !serializedGroup.hasModifiedProperties
#endif
                    )
                {
                    return false;
                }

#if YL_ADDRESSABLES_5
                if (serializedGroup.hasModifiedProperties)
                {
                    ResourceConfigurationSave.EnsureWritable(AssetDatabase.GetAssetPath(_group), save: false);
                }
#endif
                using var groupsProtection = ResourceGroupsWindowRefresh.Protect(_settings);
                bool groupWasDirty = EditorUtility.IsDirty(_group);
                bool schemaWasDirty = EditorUtility.IsDirty(_schema);
                bool settingsWereDirty = EditorUtility.IsDirty(_settings);
                Undo.IncrementCurrentGroup();
                int undoGroup = Undo.GetCurrentGroup();
                Undo.SetCurrentGroupName(UndoLabel);
                _isApplying = true;
                try
                {
                    bool hasChanges = serialized.ApplyModifiedProperties();
#if YL_ADDRESSABLES_5
                    hasChanges |= serializedGroup.ApplyModifiedProperties();
#endif
                    Undo.CollapseUndoOperations(undoGroup);
                    if (hasChanges)
                    {
                        NotifyAddressables();
                    }
                    return hasChanges;
                }
                catch
                {
                    Undo.RevertAllDownToGroup(undoGroup);
                    if (!groupWasDirty)
                    {
                        EditorUtility.ClearDirty(_group);
                    }
                    if (!schemaWasDirty)
                    {
                        EditorUtility.ClearDirty(_schema);
                    }
                    if (!settingsWereDirty)
                    {
                        EditorUtility.ClearDirty(_settings);
                    }
                    throw;
                }
                finally
                {
                    Undo.IncrementCurrentGroup();
                    ResourceGroupsWindowRefresh.Refresh(_settings);
                    _isApplying = false;
                }
            }

#if YL_ADDRESSABLES_5
            private void FreezeInheritedSettings(SerializedObject serialized)
            {
                // 取消继承同时影响缓存、校验和命名等选项。保留切换时生效的值，避免只改压缩却启用旧的本地配置。
                SetFlag(serialized, "m_UseDefaultSchemaSettings", false);
                SetFlag(serialized, "m_UseAssetBundleCache", _inheritedValues.useAssetBundleCache);
                SetNumber(serialized, "m_CacheClearBehavior", (int)_inheritedValues.assetBundledCacheClearBehavior);
                SetNumber(serialized, "m_CacheProbeMode", (int)_inheritedValues.cacheProbeMode);
                SetFlag(serialized, "m_UseAssetBundleCrc", _inheritedValues.useAssetBundleCrc);
                SetFlag(serialized, "m_UseAssetBundleCrcForCachedBundles", _inheritedValues.useAssetBundleCrcForCachedBundles);
                SetNumber(serialized, "m_BundleNaming", (int)_inheritedValues.bundleNaming);
                SetFlag(serialized, "m_StripDownloadOptions", _inheritedValues.stripDownloadOptions);
            }
#endif

            internal bool IsCurrent()
            {
                // Schema 内容相同也不代表草稿仍有效。构建平台、活动 Profile、路径变量和组上的构建开关都可能独立改变。
                if (!_group || !_schema || !_settings || ReadGroupSettings(_group) != _settings ||
                    !_settings.groups.Contains(_group) || FindStandardSchema(_group) != _schema ||
                    _schema.Group != _group ||
                    EditorJsonUtility.ToJson(_schema) != _original ||
                    ResourceAddressablesAuthoring.IsGroupIncludedInBuild(_group, _schema) != _initialPolicy.InBuild ||
                    ReadActiveProfileId(_settings) != _profileId || EditorUserBuildSettings.activeBuildTarget != _target)
                {
                    return false;
                }

                var variables = ReadVariables(_settings);
                return _local.Matches(GetPair(variables, PathTemplate.Local)) &&
                    _remote.Matches(GetPair(variables, PathTemplate.Remote));
            }

            private void EnsureCurrent()
            {
                if (!IsCurrent())
                {
                    throw new InvalidOperationException("分组策略或构建环境已变化，请重新读取后再编辑。");
                }
            }

            private PathPair SelectPair(PathTemplate template)
            {
                switch (template)
                {
                    case PathTemplate.Existing:
                        return _current;
                    case PathTemplate.Local:
                        return _local;
                    case PathTemplate.Remote:
                        return _remote;
                    default:
                        throw new InvalidOperationException("无法识别所选路径模板。");
                }
            }

            private void ValidatePath(PathPair pair)
            {
                if (Path == PathTemplate.Existing || !pair.Available || !pair.Matches(GetPair(ReadVariables(_settings), Path)))
                {
                    throw new InvalidOperationException("路径模板的构建与加载变量缺失或已变化，请先在官方 Profile 中核对。");
                }
            }

            private void NotifyAddressables()
            {
                const AddressableAssetSettings.ModificationEvent Change = AddressableAssetSettings.ModificationEvent.GroupSchemaModified;
                try
                {
                    _group.SetDirty(Change, _schema, true);
                }
                catch (Exception error)
                {
                    // 编辑已纳入撤销。监听器抛错时仍需使 SDK 哈希失效。
                    _group.SetDirty(Change, _schema, false);
                    NotificationWarning = "已应用分组策略，部分 Addressables 编辑器通知未送达。请重新打开相关工具核对。\n" + error.Message;
                }
            }
        }

        internal static PathPair ReadPathPair(AddressableAssetSettings settings, PathTemplate template) =>
            GetPair(ReadVariables(settings), template);

        private static PathPair GetPair(List<(string Name, string Id)> variables, PathTemplate template)
        {
            string build = template == PathTemplate.Local ? AddressableAssetSettings.kLocalBuildPath : AddressableAssetSettings.kRemoteBuildPath;
            string load = template == PathTemplate.Local ? AddressableAssetSettings.kLocalLoadPath : AddressableAssetSettings.kRemoteLoadPath;
            return new PathPair(variables.Find(variable => variable.Name == build).Id,
                variables.Find(variable => variable.Name == load).Id);
        }

        internal static bool HasCurrentProfileFormat(AddressableAssetSettings settings)
        {
            using var serialized = new SerializedObject(settings);
            return HasCurrentProfileFormat(serialized);
        }

        internal static bool HasCurrentProfileFormat(SerializedObject settings)
        {
            // SDK 路径求值可能迁移旧表。缺少版本字段时也无法确认可安全读取。
            var version = settings.FindProperty("m_ProfileSettings.m_ProfileVersion");
            return version != null && version.propertyType == SerializedPropertyType.Integer && version.intValue >= 1;
        }

        private static List<(string Name, string Id)> ReadVariables(AddressableAssetSettings settings)
        {
            // SDK 公共变量表可能迁移旧 Profile 并移除自定义项。
            using var serialized = new SerializedObject(settings);
            var entries = Property(serialized, "m_ProfileSettings.m_ProfileEntryNames");
            var variables = new List<(string Name, string Id)>(entries.arraySize);
            for (int i = 0; i < entries.arraySize; i++)
            {
                var entry = entries.GetArrayElementAtIndex(i);
                var name = entry.FindPropertyRelative("m_Name")?.stringValue;
                var id = entry.FindPropertyRelative("m_Id")?.stringValue;
                if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(id))
                {
                    variables.Add((name, id));
                }
            }

            return variables;
        }

        private static BundledAssetGroupSchema FindStandardSchema(AddressableAssetGroup group)
        {
            if (group.Schemas == null)
            {
                return null;
            }

            BundledAssetGroupSchema bundled = null;
            foreach (var item in group.Schemas)
            {
                if (!item)
                {
                    return null;
                }

                if (item.GetType() == typeof(BundledAssetGroupSchema) && !bundled)
                {
                    bundled = (BundledAssetGroupSchema)item;
                }
                else if (item.GetType() != typeof(ContentUpdateGroupSchema))
                {
                    return null;
                }
            }

            return bundled && IsStandard(bundled.AssetBundleProviderType, typeof(AssetBundleProvider)) &&
                IsStandard(bundled.BundledAssetProviderType, typeof(BundledAssetProvider)) ? bundled : null;

            static bool IsStandard(SerializedType provider, Type expected)
            {
                // Inspector 直接修改序列化字段后，官方 Value 仍可能是旧缓存。两版分别保存短名或全名。
                return provider.ClassName == expected.FullName &&
                    (provider.AssemblyName == expected.Assembly.GetName().Name ||
                        provider.AssemblyName == expected.Assembly.FullName) && provider.Value == expected;
            }
        }

        // 同一次序列化提交中写入完整路径对和分包方式，避免逐个 setter 在确认完成前向外发出中间状态。
        internal static void SetPathsAndPacking(SerializedObject serialized, PathPair? paths, PackingMode packing)
        {
            if (paths is PathPair pair)
            {
                Property(serialized, "m_BuildPath.m_Id").stringValue = pair.BuildId;
                Property(serialized, "m_LoadPath.m_Id").stringValue = pair.LoadId;
            }
            SetNumber(serialized, "m_BundleMode", (int)packing);
        }

        private static void SetFlag(SerializedObject serialized, string field, bool value)
        {
            var property = Property(serialized, field);
            if (property.boolValue != value)
            {
                property.boolValue = value;
            }
        }

        private static void SetNumber(SerializedObject serialized, string field, int value)
        {
            var property = Property(serialized, field);
            if (property.intValue != value)
            {
                property.intValue = value;
            }
        }

        private static SerializedProperty Property(SerializedObject serialized, string field)
        {
            return serialized.FindProperty(field) ??
                throw new InvalidOperationException("无法识别当前 Addressables 分组策略字段：" + field);
        }
    }
}
