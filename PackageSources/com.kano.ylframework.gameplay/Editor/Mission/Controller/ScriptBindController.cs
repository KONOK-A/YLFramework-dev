using UnityEditor;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{
    /// <summary>显式刷新任务运行脚本的绑定。</summary>
    public class ScriptBindController
    {
        [MenuItem("YLFramework/维护/刷新任务脚本绑定", false, 65)]
        private static void RefreshAllScripts()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            var scripts = DomainScriptIndex.Rescan(typeof(MissionBase));
            foreach (var root in MissionsConfigController.GetAllConfigs().ToArray())
            {
                RefreshBindings(root, scripts);
            }
        }

        internal static void RefreshBindings(MissionsConfig root, DomainScriptIndex scripts)
        {
            string folder = MissionAuthoring.GeneratedDirectory(root);
            foreach (var data in root.missions)
            {
                if (data && data.parent == root)
                {
                    scripts.Repair(root, data, folder, ref data.missionTypeGuid, ref data.missionTypeClassFullName);
                }
            }
        }
    }
}
