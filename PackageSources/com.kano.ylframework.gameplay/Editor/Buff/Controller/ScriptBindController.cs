using UnityEditor;
using YLFramework.Editor.Domain;
using YLFramework.Buff;

namespace YLFramework.Editor.Buff
{
    /// <summary>显式刷新 Buff 运行脚本的绑定。</summary>
    public class ScriptBindController
    {
        [MenuItem("YLFramework/维护/刷新 Buff 脚本绑定", false, 64)]
        private static void RefreshAllScripts()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            var scripts = DomainScriptIndex.Rescan(typeof(BuffBase));
            foreach (var root in BuffsConfigController.GetAllConfigs().ToArray())
            {
                RefreshBindings(root, scripts);
            }
        }

        internal static void RefreshBindings(BuffsConfig root, DomainScriptIndex scripts)
        {
            string folder = BuffsConfigController.GetBuffConfigDataPath(root);
            foreach (var data in root.buffs)
            {
                if (data && data.parent == root)
                {
                    scripts.Repair(root, data, folder, ref data.buffClassGuid, ref data.buffClassFullName);
                }
            }
        }
    }
}
