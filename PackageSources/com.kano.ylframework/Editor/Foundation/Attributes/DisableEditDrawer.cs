using UnityEditor;
using UnityEngine;


namespace YLFramework.Editor.Foundation
{
    /// <summary>在 Editor Inspector 中只读展示 DisableEdit 标记的字段，不限制运行时代码写入。</summary>
    [CustomPropertyDrawer(typeof(YLFramework.Attributes.DisableEdit))]
    public class DisableEditDrawer : PropertyDrawer
    {


        /// <summary>在禁用输入的作用域中绘制字段及其子字段，退出时恢复原有 GUI 状态。</summary>
        /// <param name="position">Inspector 为整个字段分配的矩形。</param>
        /// <param name="property">带有 DisableEdit 标记的序列化字段。</param>
        /// <param name="label">随字段传给 Unity 原生绘制器的标签。</param>
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {

            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUI.PropertyField(position, property, label, true);
            }
        }

        /// <summary>按当前展开状态为只读字段及其可见子项预留空间。</summary>
        /// <param name="property">与绘制时相同的序列化字段。</param>
        /// <param name="label">参与原生布局计算的字段标签。</param>
        /// <returns>Unity 为该字段及其展开子项计算的总高度，单位为 GUI 点。</returns>
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            return EditorGUI.GetPropertyHeight(property, label, true);
        }

    }
}
