using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace YLFramework.Editor.Resource
{
    internal static class ResourceActiveProfiles
    {
        internal const string ActiveIdProperty = "m_ActiveProfileId";
        private const string UndoName = "切换 Addressables Profile";
        private const string UndoSettingsKey = "YLFramework.Resource.ActiveProfile.Undo.";
        private const AddressableAssetSettings.ModificationEvent Change =
            AddressableAssetSettings.ModificationEvent.ActiveProfileSet;
        private static bool _isNotifying;

        internal readonly struct Profile
        {
            internal readonly string Id;
            internal readonly string Name;

            internal Profile(string id, string name)
            {
                Id = id;
                Name = name;
            }
        }

        internal sealed class Snapshot
        {
            internal readonly string ActiveId;
            internal readonly IReadOnlyList<Profile> Profiles;
            internal readonly string ReadOnlyReason;

            internal Snapshot(string activeId, IReadOnlyList<Profile> profiles, string readOnlyReason)
            {
                ActiveId = activeId;
                Profiles = profiles;
                ReadOnlyReason = readOnlyReason;
            }

            internal string ActiveName => Profiles.FirstOrDefault(profile => profile.Id == ActiveId).Name;
        }

        internal static Snapshot Read(AddressableAssetSettings settings, bool checkFile = false)
        {
            if (!settings)
            {
                return new Snapshot(null, Array.Empty<Profile>(), "请先选择 Addressables Settings。");
            }

            using var serialized = new SerializedObject(settings);
            return Read(settings, serialized, checkFile, forSwitch: false);
        }

        internal static bool TrySwitch(AddressableAssetSettings settings, string expectedActiveId, string profileId,
            out string message)
        {
            if (!settings || _isNotifying)
            {
                message = "当前无法切换 Profile，请重新检查所选 Settings。";
                return false;
            }

            using var serialized = new SerializedObject(settings);
            // 菜单打开后 Settings 可能被其他窗口改写。用本次重新读取的活动 ID 和目标列表核对用户看到的选择。
            var snapshot = Read(settings, serialized, checkFile: true, forSwitch: true);
            if (snapshot.ReadOnlyReason != null)
            {
                message = snapshot.ReadOnlyReason;
                return false;
            }
            if (snapshot.ActiveId != expectedActiveId)
            {
                message = "当前 Profile 已变化，请重新打开列表。";
                return false;
            }

            var target = snapshot.Profiles.FirstOrDefault(profile => profile.Id == profileId);
            if (target.Id == null || target.Id == snapshot.ActiveId)
            {
                message = target.Id == null ? "所选 Profile 已不存在。" : "已是当前 Profile。";
                return false;
            }

            string providers;
            try
            {
                providers = ResourceEntryEdits.CaptureProviderState(settings);
            }
            catch (NotSupportedException error)
            {
                message = error.Message;
                return false;
            }

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(UndoName);
            var active = serialized.FindProperty(ActiveIdProperty);
            active.stringValue = target.Id;
            if (!serialized.ApplyModifiedProperties())
            {
                message = "未能切换 Profile，请重新检查所选 Settings。";
                return false;
            }

            // SDK 的 setter 会在使缓存失效之前通知监听器。先结束单字段 Undo，再发出同一个事件。
            Undo.CollapseUndoOperations(undoGroup);
            SessionState.SetString(UndoSettingsKey + undoGroup,
                GlobalObjectId.GetGlobalObjectIdSlow(settings).ToString());
            SessionState.SetString(UndoSettingsKey + undoGroup + ".Providers", providers ?? string.Empty);
            Undo.IncrementCurrentGroup();
            message = Notify(settings, target.Id);
            return true;
        }

        private static Snapshot Read(AddressableAssetSettings settings, SerializedObject serialized, bool checkFile,
            bool forSwitch)
        {
            // SDK 的 activeProfileId 和 GetAllProfileNames 会初始化缺失的配置。
            var active = serialized.FindProperty(ActiveIdProperty);
            var list = serialized.FindProperty("m_ProfileSettings.m_Profiles");
            if (active?.propertyType != SerializedPropertyType.String || list?.isArray != true)
            {
                return new Snapshot(null, Array.Empty<Profile>(), "无法识别此 Settings 的 Profile 数据。");
            }

            var profiles = new List<Profile>(list.arraySize);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            bool invalid = false;
            for (int i = 0; i < list.arraySize; i++)
            {
                var item = list.GetArrayElementAtIndex(i);
                var id = item.FindPropertyRelative("m_Id")?.stringValue;
                var name = item.FindPropertyRelative("m_ProfileName")?.stringValue;
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || !ids.Add(id))
                {
                    invalid = true;
                    continue;
                }
                profiles.Add(new Profile(id, name));
            }

            string activeId = active.stringValue;
            string readOnlyReason = null;
            if (!ResourceGroupPolicyEdits.HasCurrentProfileFormat(serialized))
            {
                readOnlyReason = "旧格式的 Profile 只读，请在官方 Profiles 窗口中检查。";
            }
            else if (invalid || profiles.Count == 0)
            {
                readOnlyReason = "Profile 数据不完整，请在官方 Profiles 窗口中检查。";
            }
            else if (!ids.Contains(activeId))
            {
                readOnlyReason = "活动 Profile 缺失，请在官方 Profiles 窗口中检查。";
            }
            else
            {
                readOnlyReason = InspectWriteability(settings, checkFile, forSwitch);
            }
            return new Snapshot(activeId, profiles, readOnlyReason);
        }

        private static string InspectWriteability(AddressableAssetSettings settings, bool checkFile, bool forSwitch)
        {
            string path = AssetDatabase.GetAssetPath(settings);
            if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.Ordinal) ||
                !path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) || !AssetDatabase.IsMainAsset(settings))
            {
                return "请选择 Assets 中已有的 Addressables Settings。";
            }
            if ((settings.hideFlags & HideFlags.NotEditable) != 0)
            {
                return "所选 Settings 是只读资产。";
            }
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
                EditorApplication.isUpdating || BuildPipeline.isBuildingPlayer)
            {
                return "请等待编辑器空闲后切换 Profile。";
            }

            try
            {
                if (checkFile)
                {
                    ResourceConfigurationSave.ValidateFile(settings, path);
                    if (AssetDatabase.LoadMainAssetAtPath(path) != settings)
                    {
                        return "所选 Settings 已被替换，请重新选择。";
                    }
                }
                ResourceConfigurationSave.EnsureWritable(path, save: forSwitch);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                return "无法切换 Profile。" + error.Message;
            }
            return null;
        }

        [InitializeOnLoadMethod]
        private static void ListenForProfileUndo()
        {
            Undo.undoRedoEvent -= RefreshUndo;
            Undo.undoRedoEvent += RefreshUndo;
        }

        private static void RefreshUndo(in UndoRedoInfo info)
        {
            string key = UndoSettingsKey + info.undoGroup;
            if (info.undoName != UndoName || !GlobalObjectId.TryParse(SessionState.GetString(key, string.Empty), out var owner) ||
                GlobalObjectId.GlobalObjectIdentifierToObjectSlow(owner) is not AddressableAssetSettings settings || !settings)
            {
                return;
            }

            // 撤销只应切换活动 ID。先还原反序列化时被 SDK 补齐的 Provider，再让监听者读取设置。
            ResourceEntryEdits.RestoreProviderState(settings, SessionState.GetString(key + ".Providers", string.Empty));
            var warning = Notify(settings, ResourceGroupPolicyEdits.ReadActiveProfileId(settings));
            if (warning != null)
            {
                Debug.LogWarning(warning);
            }
        }

        private static string Notify(AddressableAssetSettings settings, string profileId)
        {
            _isNotifying = true;
            try
            {
                settings.SetDirty(Change, profileId, postEvent: false, settingsModified: true);
                // ActiveProfileSet 本身不会保存，但监听者同步发出的分组或条目事件可能触发官方 Groups 保存。
                using var protection = ResourceGroupsWindowRefresh.Protect(settings);
                settings.SetDirty(Change, profileId, postEvent: true, settingsModified: false);
                return null;
            }
            catch (Exception error)
            {
                return "活动 Profile 已更新，部分 Addressables 编辑器通知未送达。\n" + error.Message;
            }
            finally
            {
                _isNotifying = false;
            }
        }
    }
}
