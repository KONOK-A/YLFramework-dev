using UnityEditor;
using YLFramework.Skill;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Skill
{
    /// <summary>绘制配表根资产并提供配置窗口入口。</summary>
    [CustomEditor(typeof(SkillsConfig))]
    public class SkillsConfigInspector : UnityEditor.Editor
    {
        private readonly DomainRootInspectorGUI _inspector = new DomainRootInspectorGUI();

        public override void OnInspectorGUI() =>
            _inspector.Draw<SkillsConfig>(serializedObject, typeof(SkillConfigData), nameof(SkillsConfig.skills),
                OpenSkillsConfig, showReferences: true);

        /// <summary>打开配置窗口并切换到指定的源配表。</summary>
        public static void OpenSkillsConfig(SkillsConfig skillsConfig)
        {
            if (skillsConfig == null)
            {
                return;
            }

            EditorWindow.GetWindow<ConfigsWindow>().SetCurrentConfigs(skillsConfig);
        }

        /// <summary>解析资产 GUID 并在 Unity 中请求打开该资产。</summary>
        public static void OpenAsset(string guid) => DomainRootInspectorGUI.OpenAsset(guid);

        /// <summary>按 GUID 选中资产并在 Project 中高亮。</summary>
        public static void SelectAsset(string guid) => DomainRootInspectorGUI.SelectAsset(guid);
    }
}
