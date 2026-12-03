using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.AddressableAssets.GUI;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using ModificationCallback = System.Action<UnityEditor.AddressableAssets.Settings.AddressableAssetSettings, UnityEditor.AddressableAssets.Settings.AddressableAssetSettings.ModificationEvent, object>;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace YLFramework.Editor.Resource
{
    /// <summary>为工作台批量编辑分离官方 Groups 窗口的保存式通知与树刷新。</summary>
    internal static class ResourceGroupsWindowRefresh
    {
        private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly Assembly _addressablesAssembly = typeof(AddressableAssetSettings).Assembly;
        private static readonly Type _groupsEditorType = _addressablesAssembly.GetType("UnityEditor.AddressableAssets.GUI.AddressableAssetsSettingsGroupEditor");
        private static readonly FieldInfo _editorSettings = _groupsEditorType?.GetField("m_Settings", InstanceMembers);
        private static readonly FieldInfo _modificationRegistered = _groupsEditorType?.GetField("m_ModificationRegistered", InstanceMembers);
        private static readonly FieldInfo _entryTree = _groupsEditorType?.GetField("m_EntryTree", InstanceMembers);
        private static readonly FieldInfo _editorWindow = _groupsEditorType?.GetField("window", InstanceMembers);
        private static readonly FieldInfo _windowEditor = _editorWindow?.FieldType.GetField("m_GroupEditor", InstanceMembers);
        private static readonly MethodInfo _treeState = _entryTree?.FieldType.GetMethod("GetTreeViewState", Type.EmptyTypes);
        private static readonly MethodInfo _reload = _groupsEditorType?.GetMethod("Reload", Type.EmptyTypes);
        private static readonly MethodInfo _clearEntryCache = typeof(AddressableAssetSettings)
            .GetMethod("ClearFindAssetEntryCache", InstanceMembers, null, Type.EmptyTypes, null);
        private static readonly FieldInfo _labelTable = typeof(AddressableAssetSettings).GetField("m_LabelTable", InstanceMembers);
        private static readonly FieldInfo _labelHash = _labelTable?.FieldType.GetField("m_CurrentHash", InstanceMembers);
        private static readonly FieldInfo _labelMembership = _labelTable?.FieldType.GetField("m_LabelSet", InstanceMembers);
        [ThreadStatic] private static GroupsNotificationScope _activeNotification;

        internal static IDisposable Protect(AddressableAssetSettings settings) =>
            (_activeNotification ??= new GroupsNotificationScope()).Enter(settings);

        internal static void Notify(AddressableAssetSettings settings, string[] changedGuids)
        {
            using var protection = Protect(settings);
            settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, changedGuids,
                postEvent: true, settingsModified: false);
        }

        private sealed class GroupsNotificationScope : IDisposable
        {
            private readonly HashSet<AddressableAssetSettings> _protectedSettings = new();
            private readonly HashSet<AddressableAssetSettings> _queuedSettings = new();
            private readonly List<AddressableAssetSettings> _refreshQueue = new();
            private int _depth;

            internal IDisposable Enter(AddressableAssetSettings settings)
            {
                _depth++;
                try
                {
                    SuppressGroups(settings);
                    AddressableAssetSettings.OnModificationGlobal -= OnGlobalModification;
                    AddressableAssetSettings.OnModificationGlobal += OnGlobalModification;
                    return this;
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                if (_depth > 1)
                {
                    _depth--;
                    return;
                }

                try
                {
                    // Keep the guard active through tree rebuilds. A reentrant notification may queue
                    // a different Settings before its callbacks have been restored.
                    for (int i = 0; i < _refreshQueue.Count; i++)
                    {
                        RefreshSafely(_refreshQueue[i]);
                    }
                }
                finally
                {
                    _depth = 0;
                    AddressableAssetSettings.OnModificationGlobal -= OnGlobalModification;
                    _activeNotification = null;
                    foreach (var settings in _protectedSettings)
                    {
                        RestoreGroups(settings);
                    }
                }
            }

            internal void QueueRefresh(AddressableAssetSettings settings)
            {
                if (settings && _queuedSettings.Add(settings))
                {
                    _refreshQueue.Add(settings);
                }
            }

            private void OnGlobalModification(AddressableAssetSettings source, AddressableAssetSettings.ModificationEvent kind, object data)
            {
                if (!ReferenceEquals(_activeNotification, this))
                {
                    return;
                }

                // An observer of one Settings may notify another Settings whose Groups window can
                // save every dirty asset. Inspect only the instances the SDK actually dispatches.
                SuppressGroups(source);
                if (_protectedSettings.Contains(source))
                {
                    QueueRefresh(source);
                }
            }

            private void SuppressGroups(AddressableAssetSettings settings)
            {
                var callbacks = settings ? settings.OnModification?.GetInvocationList() : null;
                if (callbacks == null || !Array.Exists(callbacks, IsGroupsCallback))
                {
                    return;
                }

                // Replace only the official Groups callbacks. Other listeners retain their identities, even
                // during reentrant events and changes to the SDK's public delegate inside an observer.
                ModificationCallback updated = null;
                foreach (ModificationCallback callback in callbacks)
                {
                    updated += IsGroupsCallback(callback) ? new SuppressedHandler(this, settings, callback).Invoke : callback;
                }

                _protectedSettings.Add(settings);
                settings.OnModification = updated;
            }

            private void RestoreGroups(AddressableAssetSettings settings)
            {
                var callbacks = settings.OnModification?.GetInvocationList();
                if (callbacks == null)
                {
                    return;
                }

                var registered = new HashSet<ModificationCallback>();
                foreach (ModificationCallback callback in callbacks)
                {
                    if (IsGroupsCallback(callback))
                    {
                        registered.Add(callback);
                    }
                }

                ModificationCallback restored = null;
                bool changed = false;
                for (int i = callbacks.Length - 1; i >= 0; i--)
                {
                    var callback = (ModificationCallback)callbacks[i];
                    if (callback.Target is SuppressedHandler handler && ReferenceEquals(handler.Scope, this) &&
                        ReferenceEquals(handler.Settings, settings))
                    {
                        changed = true;
                        // Reopening can register the same editor again. Only the newest live registration
                        // survives, and an observer's changes to the rest of the chain are kept in place.
                        if (settings && IsRegisteredEditor(settings, handler.Original.Target) && registered.Add(handler.Original))
                        {
                            restored = handler.Original + restored;
                        }
                    }
                    else
                    {
                        restored = callback + restored;
                    }
                }

                if (changed)
                {
                    settings.OnModification = restored;
                }
            }

            internal static ModificationCallback GetOriginal(AddressableAssetSettings settings, ModificationCallback callback) =>
                callback.Target is SuppressedHandler handler && ReferenceEquals(handler.Settings, settings) ?
                    handler.Original : callback;

            private sealed class SuppressedHandler
            {
                internal readonly GroupsNotificationScope Scope;
                internal readonly AddressableAssetSettings Settings;
                internal readonly ModificationCallback Original;

                internal SuppressedHandler(GroupsNotificationScope scope, AddressableAssetSettings settings, ModificationCallback original)
                {
                    Scope = scope;
                    Settings = settings;
                    Original = original;
                }

                internal void Invoke(AddressableAssetSettings source, AddressableAssetSettings.ModificationEvent kind, object data)
                {
                    if (!ReferenceEquals(_activeNotification, Scope) || !ReferenceEquals(source, Settings))
                    {
                        Original(source, kind, data);
                    }
                }
            }
        }

        internal static void ClearLookup(AddressableAssetSettings settings, bool resetLabels = false)
        {
            if (_clearEntryCache == null || _clearEntryCache.ReturnType != typeof(void))
            {
                throw new NotSupportedException("当前 Addressables 版本缺少条目查找缓存重置接口。");
            }

            if (resetLabels)
            {
                // Unity restores the serialized names. The SDK keeps a separate, nonserialized
                // membership set in 2.10.3 and a cached label hash in both supported versions.
                var table = _labelTable?.GetValue(settings);
                if (table == null || _labelHash?.FieldType != typeof(Hash128))
                {
                    throw new NotSupportedException("当前 Addressables 版本缺少标签缓存重置接口。");
                }
                if (_labelMembership?.FieldType == typeof(HashSet<string>))
                {
                    _labelMembership.SetValue(table, null);
                }
                _labelHash.SetValue(table, default(Hash128));
            }
            _clearEntryCache.Invoke(settings, null);
        }

        internal static void Refresh(AddressableAssetSettings settings)
        {
            if (_activeNotification != null)
            {
                _activeNotification.QueueRefresh(settings);
                return;
            }

            RefreshSafely(settings);
        }

        private static void RefreshSafely(AddressableAssetSettings settings)
        {
            try
            {
                RefreshOpenEditors(settings);
            }
            catch (Exception error)
            {
                Debug.LogWarning("官方 Addressables Groups 树未能刷新。请重新打开该窗口。" + (error.InnerException ?? error).Message);
            }
        }

        private static void RefreshOpenEditors(AddressableAssetSettings settings)
        {
            var callbacks = settings ? settings.OnModification?.GetInvocationList() : null;
            if (callbacks == null)
            {
                return;
            }

            var editors = new HashSet<object>();
            foreach (ModificationCallback callback in callbacks)
            {
                var original = GroupsNotificationScope.GetOriginal(settings, callback);
                if (IsGroupsCallback(original) && IsRegisteredEditor(settings, original.Target))
                {
                    editors.Add(original.Target);
                }
            }

            if (editors.Count == 0)
            {
                return;
            }

            // Reload can save if the sort state is stale. Only these verified Groups implementations can be rebuilt here.
            string version = PackageInfo.FindForAssembly(_addressablesAssembly)?.version;
            if ((version != "1.25.0" && version != "2.10.3") ||
                _editorSettings == null || _entryTree == null || _editorWindow == null || _windowEditor == null ||
                _treeState == null || _reload == null || _clearEntryCache == null ||
                !TryGetGroupGuids(settings, out var groupGuids))
            {
                return;
            }

            foreach (var editor in editors)
            {
                RefreshEditor(settings, editor, groupGuids);
            }
        }

        private static bool IsGroupsCallback(Delegate callback) =>
            _groupsEditorType != null && callback.Method.DeclaringType == _groupsEditorType &&
            callback.Method.Name == "OnSettingsModification" && callback.Target?.GetType() == _groupsEditorType;

        private static bool IsRegisteredEditor(AddressableAssetSettings settings, object editor)
        {
            // m_Settings has not yet been assigned when OnEnable first registers the editor.
            var owner = _editorSettings?.GetValue(editor) as AddressableAssetSettings;
            return (!owner || owner == settings) && _modificationRegistered?.GetValue(editor) is true &&
                _editorWindow?.GetValue(editor) is EditorWindow window && window &&
                ReferenceEquals(_windowEditor?.GetValue(window), editor);
        }

        private static bool TryGetGroupGuids(AddressableAssetSettings settings, out HashSet<string> groupGuids)
        {
            groupGuids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in settings.groups)
            {
                if (!group || group.GetType() != typeof(AddressableAssetGroup))
                {
                    return false;
                }

                // The public SDK getters may generate a missing GUID/name or resolve a missing owner.
                using var serialized = new SerializedObject(group);
                string guid = serialized.FindProperty("m_GUID")?.stringValue;
                string name = serialized.FindProperty("m_GroupName")?.stringValue;
                var owner = serialized.FindProperty("m_Settings")?.objectReferenceValue;
                if (string.IsNullOrEmpty(guid) || string.IsNullOrEmpty(name) || owner != settings || !groupGuids.Add(guid))
                {
                    return false;
                }

                foreach (var entry in group.entries)
                {
                    if (entry == null || entry.parentGroup != group)
                    {
                        return false;
                    }

#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
                    // The 1.25.0 tree updates labels on obsolete collection members while expanding.
#pragma warning disable CS0618
                    if (AssetDatabase.GetMainAssetTypeAtPath(entry.AssetPath) == typeof(AddressableAssetEntryCollection))
                    {
                        return false;
                    }
#pragma warning restore CS0618
#endif
                }
            }

            return true;
        }

        private static void RefreshEditor(AddressableAssetSettings settings, object editor, HashSet<string> groupGuids)
        {
            if (_editorSettings.GetValue(editor) as AddressableAssetSettings != settings ||
                _editorWindow.GetValue(editor) is not EditorWindow window || !window ||
                !ReferenceEquals(_windowEditor.GetValue(window), editor))
            {
                return;
            }

            var tree = _entryTree.GetValue(editor);
            if (tree == null || _treeState.Invoke(tree, null) is not AddressableAssetEntryTreeViewState treeState ||
                treeState.sortOrderList == null || treeState.sortOrderList.Count != groupGuids.Count ||
                !groupGuids.SetEquals(treeState.sortOrderList))
            {
                return;
            }

            // The SDK reuses implicitly resolved entries from this cache during Reload. Fresh implicit
            // entries avoid firing EntryModified when a folder's child address has changed.
            ClearLookup(settings);
            _reload.Invoke(editor, null);
            window.Repaint();
        }
    }
}
