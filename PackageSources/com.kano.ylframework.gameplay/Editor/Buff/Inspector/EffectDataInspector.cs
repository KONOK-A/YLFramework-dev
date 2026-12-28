using UnityEditor;
using UnityEngine;
using YLFramework.Buff;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Buff
{
    /// <summary>默认只读展示效果及其派生类型，并可在效果配置中定位。业务自定义检查器优先。</summary>
    [CustomEditor(typeof(EffectData), true, isFallback = true)]
    public class EffectDataInspector : UnityEditor.Editor
    {
        private static EffectDataInspector _instance;
        /// <summary>供原有调用方访问的效果检查器实例。</summary>
        public static EffectDataInspector Instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = CreateInstance<EffectDataInspector>();
                }
                return _instance;
            }
        }

        /// <summary>只读展示效果。点击编辑时核对登记，无法定位原资产时说明原因。</summary>
        public override void OnInspectorGUI()
        {
            DomainInspectorFields.DrawReadOnly(serializedObject);
            if (GUILayout.Button("编辑效果"))
            {
                var effect = (EffectData)target;
                string issue = EffectConfigsWindow.InspectorOpenIssue(effect);
                if (issue != null)
                {
                    EditorUtility.DisplayDialog("无法定位效果", issue, "确定");
                    return;
                }
                EffectConfigsWindow.OpenEffect(effect);
            }
        }
    }
}
