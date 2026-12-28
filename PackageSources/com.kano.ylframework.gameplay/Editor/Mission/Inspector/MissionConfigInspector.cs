using UnityEditor;
using YLFramework.Mission;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Mission
{
    /// <summary>为任务配表及其派生类型提供默认检查器。业务自定义检查器优先。</summary>
    [CustomEditor(typeof(MissionsConfig), true, isFallback = true)]
    public class MissionConfigInspector : UnityEditor.Editor
    {
        private readonly DomainRootInspectorGUI _inspector = new DomainRootInspectorGUI();

        /// <summary>显示任务与参数数量、数据类型绑定和可见的派生字段，提供任务配置窗口入口。</summary>
        public override void OnInspectorGUI() =>
            _inspector.Draw<MissionsConfig>(serializedObject, typeof(MissionConfigData), nameof(MissionsConfig.missions),
                OpenMissionsConfig, parametersPath: nameof(MissionsConfig.parameters));

        /// <summary>打开配置窗口并切换到指定的源配表。</summary>
        /// <param name="missionsConfig">要编辑的任务配表。为空时不打开窗口。</param>
        public static void OpenMissionsConfig(MissionsConfig missionsConfig)
        {
            if (missionsConfig == null)
            {
                return;
            }

            EditorWindow.GetWindow<ConfigsWindow>().SetCurrentConfigs(missionsConfig);
        }

        /// <summary>解析资产 GUID 并在 Unity 中请求打开该资产。</summary>
        /// <param name="guid">目标资产的 GUID。没有对应路径时不执行打开操作。</param>
        public static void OpenAsset(string guid) => DomainRootInspectorGUI.OpenAsset(guid);

        /// <summary>按 GUID 选中资产并在 Project 中高亮。</summary>
        /// <param name="guid">要在 Project 中选中的资产 GUID。无法解析路径时保留当前选择。</param>
        public static void SelectAsset(string guid) => DomainRootInspectorGUI.SelectAsset(guid);
    }
}
