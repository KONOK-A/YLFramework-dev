using UnityEditor;
using UnityEditor.Callbacks;
using YLFramework.Editor.Domain;
using YLFramework.Equipment;

namespace YLFramework.Editor.Equipment
{
    /// <summary>接入装备配表的打开与删除通知。</summary>
    internal sealed class ListenerFileEvent : AssetModificationProcessor
    {
        private static AssetDeleteResult OnWillDeleteAsset(string path, RemoveAssetOptions options) =>
            DomainRootDeletion.Track(path, (EquipmentsConfig root) => root.Equipments, row => row.parent,
                EquipmentsConfigController.GetEquipmentConfigDataPath);

        /// <summary>双击装备配表时打开对应窗口，其他资产继续交由 Unity 处理。</summary>
        [OnOpenAsset]
        private static bool OnOpen(int id, int line)
        {
            if (!(EditorUtility.InstanceIDToObject(id) is EquipmentsConfig root))
            {
                return false;
            }

            EquipmentsConfigInspector.OpenEquipmentsConfig(root);
            return true;
        }
    }
}
