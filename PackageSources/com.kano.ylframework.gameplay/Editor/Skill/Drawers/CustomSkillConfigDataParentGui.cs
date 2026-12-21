#if UNITY_EDITOR
using UnityEditor;
using YLFramework.Attributes;
using YLFramework.Skill;

namespace YLFramework.Editor.Skill
{
    /// <summary>将技能条目的配表归属绘制为只读字段，避免直接改挂归属。</summary>
    public class CustomSkillConfigDataParentGui : CustomPropertyGui
    {


        /// <summary>在禁用编辑状态下显示归属字段，不应用任何修改。</summary>
        /// <param name="serializedProperty">当前技能指向所属配表的对象引用。</param>
        public override void OnPropertyGui(SerializedProperty serializedProperty)
        {
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.ObjectField("所属配表", serializedProperty.objectReferenceValue, typeof(SkillsConfig),
                    false);
            }
        }


    }

}


#endif
