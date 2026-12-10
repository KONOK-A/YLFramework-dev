using UnityEditor;
using YLFramework.Buff;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Buff
{
    /// <summary>绘制配表根资产并提供配置窗口入口。</summary>
    [CustomEditor(typeof(BuffsConfig))]
    public class BuffsConfigInspector : UnityEditor.Editor
    {
        private readonly DomainRootInspectorGUI _inspector = new DomainRootInspectorGUI();

        public override void OnInspectorGUI() =>
            _inspector.Draw<BuffsConfig>(serializedObject, typeof(BuffConfigData), nameof(BuffsConfig.buffs),
                OpenBuffsConfig, showReferences: true);

        /// <summary>打开配置窗口并切换到指定的源配表。</summary>
        public static void OpenBuffsConfig(BuffsConfig buffsConfig)
        {
            if (buffsConfig == null)
            {
                return;
            }

            EditorWindow.GetWindow<BuffConfigsWindow>().SetCurrentConfigs(buffsConfig);
        }

        /// <summary>解析资产 GUID 并在 Unity 中请求打开该资产。</summary>
        public static void OpenAsset(string guid) => DomainRootInspectorGUI.OpenAsset(guid);

        /// <summary>按 GUID 选中资产并在 Project 中高亮。</summary>
        public static void SelectAsset(string guid) => DomainRootInspectorGUI.SelectAsset(guid);
    }
}
