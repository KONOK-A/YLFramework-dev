using UnityEditor;
using UnityEditor.Callbacks;
using YLFramework.Editor.Domain;
using YLFramework.Buff;

namespace YLFramework.Editor.Buff
{
    /// <summary>接入 Buff 配表的打开与删除通知。</summary>
    internal sealed class ListenerFileEvent : AssetModificationProcessor
    {
        private static AssetDeleteResult OnWillDeleteAsset(string path, RemoveAssetOptions options) =>
            DomainRootDeletion.Track(path, (BuffsConfig root) => root.buffs, row => row.parent,
                BuffsConfigController.GetBuffConfigDataPath);

        /// <summary>双击 Buff 配表时打开对应作者窗口，并标记该打开请求已处理。</summary>
        [OnOpenAsset(0)]
        private static bool OnOpenAsset(int insId, int line)
        {
            BuffsConfig obj = EditorUtility.InstanceIDToObject(insId) as BuffsConfig;
            if (obj != null)
            {
                BuffsConfigInspector.OpenBuffsConfig(obj);
            }
            return obj != null;
        }
    }
}
