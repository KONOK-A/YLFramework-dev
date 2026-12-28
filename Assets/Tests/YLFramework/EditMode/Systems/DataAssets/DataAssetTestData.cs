using UnityEngine;
using YLFramework.Attributes;
using YLFramework.DataAssets;

namespace YLFramework.Tests.DataAssets
{
    public sealed class DataAssetTestData : ScriptableObjectData
    {
        public int amount;
        public Vector3 spawnOffset;
        [TextArea(2, 5)] public string itemNotes;
        public int[] bonusLevels = { 1, 3, 5 };
        [DropChance] public int dropChance = 20;

#if UNITY_EDITOR
        [System.NonSerialized] internal bool IncrementRequested;
        [System.NonSerialized] internal float DrawerLabelWidth;
        [System.NonSerialized] internal UnityEditor.SerializedProperty LastCursor;
#endif
    }

    internal sealed class DropChanceAttribute : CustomPropertyGui
    {
#if UNITY_EDITOR
        internal static int Instances { get; private set; }

        public DropChanceAttribute() => Instances++;

        public override void OnPropertyGui(UnityEditor.SerializedProperty property)
        {
            UnityEditor.EditorGUILayout.PropertyField(property, new GUIContent("掉落概率 (%)"));
            if (Event.current.type == EventType.Repaint &&
                property.serializedObject.targetObject is DataAssetTestData item && item.IncrementRequested)
            {
                item.IncrementRequested = false;
                item.DrawerLabelWidth = UnityEditor.EditorGUIUtility.labelWidth;
                item.LastCursor = property;
                property.intValue++;
                GUI.changed = true;
            }
        }
#endif
    }
}
