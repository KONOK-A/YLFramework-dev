#if UNITY_EDITOR
using UnityEditor;
using YLFramework.Attributes;
using YLFramework.Buff;

namespace YLFramework.Editor.Buff
{
    /// <summary>只读展示 Buff 条目的配表归属。</summary>
    public class CustomBuffConfigDataParentGui : CustomPropertyGui
    {


        /// <summary>在禁用编辑状态下显示归属字段，不应用任何修改。</summary>
        /// <param name="serializedProperty">当前 Buff 定义指向所属配表的引用。</param>
        public override void OnPropertyGui(SerializedProperty serializedProperty)
        {
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.ObjectField("所属配表", serializedProperty.objectReferenceValue, typeof(BuffsConfig),
                    false);
            }
        }


    }

}


#endif
