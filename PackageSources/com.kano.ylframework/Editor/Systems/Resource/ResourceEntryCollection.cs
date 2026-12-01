#if YL_ADDRESSABLES_LEGACY_PLAYER_DATA
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace YLFramework.Editor.Resource
{
    /// <summary>只读获取 Addressables 1.25 已登记为条目的官方集合成员。</summary>
    internal static class ResourceEntryCollection
    {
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

        internal static AddressableAssetEntry ProjectMember(AddressableAssetEntry member, AddressableAssetEntry container)
        {
            // In 1.25 the entry constructor is internal and OnBeforeSerialize rebuilds the source entry's label list.
            // Serialize a temporary record, then attach only the projected entry to the group.
            var serialized = new SerializedEntry
            {
                m_GUID = member.guid,
                m_Address = member.address,
                m_SerializedLabels = member.labels.Union(container.labels, StringComparer.Ordinal).ToArray()
            };
            var projected = JsonUtility.FromJson<AddressableAssetEntry>(JsonUtility.ToJson(serialized));
            projected.parentGroup = container.parentGroup;
            projected.ParentEntry = container;
            projected.IsSubAsset = true;
            projected.IsInResources = member.IsInResources;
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
#endif
