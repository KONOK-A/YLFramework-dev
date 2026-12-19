using System;
using System.Collections.Generic;
using UnityEditor;
using YLFramework.Editor.Domain;
using YLFramework.Skill;

namespace YLFramework.Editor.Skill
{
    /// <summary>显式刷新技能运行脚本的绑定并提供配表类型候选。</summary>
    public class ScriptBindController
    {
        private static readonly List<Type> _configDataTypes = new();

        [MenuItem("YLFramework/维护/刷新技能脚本绑定", false, 63)]
        private static void RefreshAllScripts()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return;
            }

            var scripts = DomainScriptIndex.Rescan(typeof(SkillBase));
            foreach (var root in SkillsConfigController.GetAllConfigs().ToArray())
            {
                RefreshBindings(root, scripts);
            }
        }

        internal static void RefreshBindings(SkillsConfig root, DomainScriptIndex scripts)
        {
            string folder = SkillsConfigController.GetSkillConfigDataPath(root);
            foreach (var data in root.skills)
            {
                if (data && data.parent == root)
                {
                    scripts.Repair(root, data, folder, ref data.skillClassGuid, ref data.skillClassFullName);
                }
            }
        }

        /// <summary>取得数据基类及其派生类型，保留抽象类型；后续调用会重填同一列表。</summary>
        public static List<Type> GetAllSkillConfigDataTypes(Type parent) =>
            DomainScriptIndex.FillTypes(parent, _configDataTypes);
    }
}
