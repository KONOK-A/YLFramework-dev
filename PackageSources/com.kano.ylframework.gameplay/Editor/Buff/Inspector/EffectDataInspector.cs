using UnityEditor;
using UnityEngine;
using YLFramework.Buff;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Buff
{
    /// <summary>原生 Inspector 只读展示定义，并可在效果配置中定位。</summary>
    [CustomEditor(typeof(EffectData))]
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

        /// <summary>只读展示效果资产，并提供定位到配置窗口的入口。</summary>
        public override void OnInspectorGUI()
        {
            DomainInspectorFields.DrawReadOnly(serializedObject);
            if (GUILayout.Button("编辑效果"))
            {
                EffectConfigsWindow.OpenEffect((EffectData)target);
            }
        }
    }
}
