using UnityEditor;
using YLFramework.Skill;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Skill
{
    /// <summary>为技能配表及其派生类型提供默认检查器。业务自定义检查器优先。</summary>
    [CustomEditor(typeof(SkillsConfig), true, isFallback = true)]
    public class SkillsConfigInspector : UnityEditor.Editor
    {
        private readonly DomainRootInspectorGUI _inspector = new DomainRootInspectorGUI();

        /// <summary>绘制显示名称、类型绑定、只读条目引用和可见的派生字段，提供配置窗口入口。</summary>
        public override void OnInspectorGUI() =>
            _inspector.Draw<SkillsConfig>(serializedObject, typeof(SkillConfigData), nameof(SkillsConfig.skills),
                OpenSkillsConfig, showReferences: true);

        /// <summary>打开配置窗口并切换到指定的源配表。</summary>
        /// <param name="skillsConfig">要编辑的技能配表。传入空引用时不打开窗口。</param>
        public static void OpenSkillsConfig(SkillsConfig skillsConfig)
        {
            if (skillsConfig == null)
            {
                return;
            }

            EditorWindow.GetWindow<ConfigsWindow>().SetCurrentConfigs(skillsConfig);
        }

        /// <summary>解析资产 GUID 并在 Unity 中请求打开该资产。</summary>
        /// <param name="guid">目标资产的 GUID。没有对应路径时不执行打开操作。</param>
        public static void OpenAsset(string guid) => DomainRootInspectorGUI.OpenAsset(guid);

        /// <summary>按 GUID 选中资产并在 Project 中高亮。</summary>
        /// <param name="guid">要在 Project 中选中的资产 GUID。无法解析路径时保留当前选择。</param>
        public static void SelectAsset(string guid) => DomainRootInspectorGUI.SelectAsset(guid);
    }
}
