#if UNITY_EDITOR

using UnityEditor;
using YLFramework.Attributes;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{
    /// <summary>将任务条目的配表归属显示为只读字段。</summary>
    public class CustomMissionConfigDataParentGui : CustomPropertyGui
    {
        /// <summary>以禁用编辑的方式展示当前任务的归属。</summary>
        /// <param name="serializedProperty">任务定义中的父配表引用。</param>
        public override void OnPropertyGui(SerializedProperty serializedProperty)
        {
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.ObjectField("所属配表", serializedProperty.objectReferenceValue, typeof(MissionsConfig), false);
            }
        }
    }
}

#endif
