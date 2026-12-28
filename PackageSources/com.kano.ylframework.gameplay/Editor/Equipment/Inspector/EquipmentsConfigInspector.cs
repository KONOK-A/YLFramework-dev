using UnityEditor;
using YLFramework.Equipment;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Equipment
{
    /// <summary>为装备配表及其派生类型提供默认检查器。业务自定义检查器优先。</summary>
    [CustomEditor(typeof(EquipmentsConfig), true, isFallback = true)]
    public sealed class EquipmentsConfigInspector : UnityEditor.Editor
    {
        private readonly DomainRootInspectorGUI _inspector = new DomainRootInspectorGUI();

        /// <summary>绘制配表名称、类型、条目数量和可见的派生字段，提供打开窗口和显式刷新目录的操作。</summary>
        public override void OnInspectorGUI() =>
            _inspector.Draw<EquipmentsConfig>(serializedObject, typeof(EquipmentConfigData), "equipments",
                OpenEquipmentsConfig, refresh: EquipmentsConfigController.RefreshEntries);

        /// <summary>打开配置窗口并切换到指定的源配表。</summary>
        /// <param name="root">要编辑的装备配表。传入 null 仍打开窗口，并清空当前配表。</param>
        public static void OpenEquipmentsConfig(EquipmentsConfig root)
        {
            EditorWindow.GetWindow<ConfigsWindow>().SetCurrentConfigs(root);
        }
    }
}
