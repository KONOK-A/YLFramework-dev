using System;
using System.Collections.Generic;
using System.Linq;
#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
using UnityEditor;
#endif
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace YLFramework.Editor.Resource
{
    /// <summary>投影继承条目，保留 Addressables 对来源和标签的语义。</summary>
    internal static class ResourceEntryCollection
    {
#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
#pragma warning disable CS0618
        internal static bool IsCollection(string path) =>
            !string.IsNullOrEmpty(path) && AssetDatabase.GetMainAssetTypeAtPath(path) == typeof(AddressableAssetEntryCollection);
#pragma warning restore CS0618

        internal static IReadOnlyList<AddressableAssetEntry> ReadMembers(string path)
        {
            // The SDK's expansion touches group hashes and can mark the group dirty while applying inherited labels.
            if (!IsCollection(path))
            {
                return null;
            }
#pragma warning disable CS0618
            var collection = AssetDatabase.LoadAssetAtPath<AddressableAssetEntryCollection>(path);
#pragma warning restore CS0618
            return collection ?
                collection.Entries.Where(member => member != null && !string.IsNullOrEmpty(member.guid)).ToArray() :
                Array.Empty<AddressableAssetEntry>();
        }

        internal static AddressableAssetEntry ProjectMember(AddressableAssetEntry member, AddressableAssetEntry container) =>
            ProjectEntry(member.guid, member.address, container,
                member.labels.Union(container.labels, StringComparer.Ordinal), member.IsInResources);
#endif

        internal static AddressableAssetEntry ProjectEntry(string guid, string address, AddressableAssetEntry container,
            IEnumerable<string> labels, bool isInResources = false, bool isInSceneList = false)
        {
            // 只序列化临时记录，避免重建来源条目的标签字段或把投影写入分组。
            var serialized = new SerializedEntry
            {
                m_GUID = guid,
                m_Address = address,
                m_SerializedLabels = labels.ToArray()
            };
            var projected = JsonUtility.FromJson<AddressableAssetEntry>(JsonUtility.ToJson(serialized));
            projected.parentGroup = container.parentGroup;
            projected.ParentEntry = container;
            projected.IsSubAsset = true;
#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
            projected.IsInResources = isInResources;
            projected.IsInSceneList = isInSceneList;
#endif
            projected.BundleFileId = container.BundleFileId;
            return projected;
        }

        [Serializable]
        private sealed class SerializedEntry
        {
            public string m_GUID;
            public string m_Address;
            public bool m_ReadOnly = true;
            public string[] m_SerializedLabels;
        }
    }
}
