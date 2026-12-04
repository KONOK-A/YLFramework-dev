#if UNITY_EDITOR
using UnityEditor;
using YLFramework.Attributes;
using YLFramework.Buff;

namespace YLFramework.Editor.Buff
{
    /// <summary>将Buff 条目的配表归属绘制为只读字段，避免直接改挂归属。</summary>
    public class CustomBuffConfigDataParentGui : CustomPropertyGui
    {


        /// <summary>在禁用编辑状态下显示归属字段，不应用任何修改。</summary>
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
