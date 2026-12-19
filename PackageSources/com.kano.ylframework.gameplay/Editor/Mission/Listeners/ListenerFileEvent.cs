using UnityEditor;
using UnityEditor.Callbacks;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{
    /// <summary>接入任务配表的打开与删除通知。</summary>
    internal sealed class ListenerFileEvent : AssetModificationProcessor
    {
        private static AssetDeleteResult OnWillDeleteAsset(string path, RemoveAssetOptions options) =>
            DomainRootDeletion.Track(path, (MissionsConfig root) => root.missions, row => row.parent,
                MissionAuthoring.GeneratedDirectory);

        /// <summary>打开任务配表时转到专用编辑窗口，并返回是否已处理该资产。</summary>
        [OnOpenAsset(0)]
        private static bool OnOpenAsset(int insId, int line)
        {
            MissionsConfig obj = EditorUtility.InstanceIDToObject(insId) as MissionsConfig;
            if (obj != null)
            {
                MissionConfigInspector.OpenMissionsConfig(obj);
            }
            return obj != null;
        }
    }
}
