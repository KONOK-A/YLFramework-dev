using UnityEditor;
using YLFramework.Mission;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Mission
{
    /// <summary>绘制配表根资产并提供配置窗口入口。</summary>
    [CustomEditor(typeof(MissionsConfig))]
    public class MissionConfigInspector : UnityEditor.Editor
    {
        private readonly DomainRootInspectorGUI _inspector = new DomainRootInspectorGUI();

        public override void OnInspectorGUI() =>
            _inspector.Draw<MissionsConfig>(serializedObject, typeof(MissionConfigData), nameof(MissionsConfig.missions),
                OpenMissionsConfig, parametersPath: nameof(MissionsConfig.parameters));

        /// <summary>打开配置窗口并切换到指定的源配表。</summary>
        public static void OpenMissionsConfig(MissionsConfig missionsConfig)
        {
            if (missionsConfig == null)
            {
                return;
            }

            EditorWindow.GetWindow<ConfigsWindow>().SetCurrentConfigs(missionsConfig);
        }

        /// <summary>解析资产 GUID 并在 Unity 中请求打开该资产。</summary>
        public static void OpenAsset(string guid) => DomainRootInspectorGUI.OpenAsset(guid);

        /// <summary>按 GUID 选中资产并在 Project 中高亮。</summary>
        public static void SelectAsset(string guid) => DomainRootInspectorGUI.SelectAsset(guid);
    }
}
