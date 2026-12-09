using UnityEditor;
using YLFramework.Equipment;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Equipment
{
    /// <summary>绘制配表根资产并提供配置窗口入口。</summary>
    [CustomEditor(typeof(EquipmentsConfig), true)]
    public sealed class EquipmentsConfigInspector : UnityEditor.Editor
    {
        private readonly DomainRootInspectorGUI _inspector = new DomainRootInspectorGUI();

        public override void OnInspectorGUI() =>
            _inspector.Draw<EquipmentsConfig>(serializedObject, typeof(EquipmentConfigData), "equipments",
                OpenEquipmentsConfig, refresh: EquipmentsConfigController.RefreshEntries);

        /// <summary>打开配置窗口并切换到指定的源配表。</summary>
        public static void OpenEquipmentsConfig(EquipmentsConfig root)
        {
            EditorWindow.GetWindow<ConfigsWindow>().SetCurrentConfigs(root);
        }
    }
}
