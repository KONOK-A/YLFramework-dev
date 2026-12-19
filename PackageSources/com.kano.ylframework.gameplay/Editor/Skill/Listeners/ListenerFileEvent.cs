using UnityEditor;
using UnityEditor.Callbacks;
using YLFramework.Editor.Domain;
using YLFramework.Skill;

namespace YLFramework.Editor.Skill
{
    /// <summary>接入技能配表的打开与删除通知。</summary>
    internal sealed class ListenerFileEvent : AssetModificationProcessor
    {
        private static AssetDeleteResult OnWillDeleteAsset(string path, RemoveAssetOptions options) =>
            DomainRootDeletion.Track(path, (SkillsConfig root) => root.skills, row => row.parent,
                SkillsConfigController.GetSkillConfigDataPath);

        /// <summary>识别技能配表并打开专用窗口，返回是否接管本次打开请求。</summary>
        [OnOpenAsset(0)]
        private static bool OnOpenAsset(int insId, int line)
        {
            SkillsConfig obj = EditorUtility.InstanceIDToObject(insId) as SkillsConfig;
            if (obj != null)
            {
                SkillsConfigInspector.OpenSkillsConfig(obj);
            }
            return obj != null;
        }
    }
}
