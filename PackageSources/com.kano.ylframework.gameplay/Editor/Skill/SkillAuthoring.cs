using System;
using System.Linq;
using YLFramework.Editor.Domain;
using YLFramework.Skill;

namespace YLFramework.Editor.Skill
{
    /// <summary>技能作者工具的类型绑定与资产改名入口，不改变宿主的运行技能。</summary>
    internal static class SkillAuthoring
    {
        /// <summary>解析配表绑定的非抽象技能数据类型；未绑定用基础类型，绑定失效时抛错。</summary>
        internal static Type GetDataType(this SkillsConfig config) =>
            DomainTypeRules.DataType<SkillConfigData>(config.typeScriptGuid);

        /// <summary>按技能 ID 请求重命名归属配表的条目对象或文件，并清除配表查找缓存。</summary>
        /// <remarks>同文件子资产记录对象 Undo；独立受管文件使用资产改名，外部借用对象不改名。</remarks>
        internal static void Rename(this SkillConfigData data)
        {
            DomainAssetOwnership.RenameEntry(data.parent, data, data.id.ToString(), SkillsConfigController.GetSkillConfigDataPath(data.parent));
            data.parent.ClearCache();
        }

        // 独立树和窗口都可能在弹出菜单之后改选或重排。仅操作仍唯一登记的原对象。
        internal static bool ContainsTargets(SkillsConfig root, SkillConfigData[] targets) =>
            root && GameplayEntrySelection.ContainsTargets(root.skills, targets, data => data.id);

        internal static bool ConfirmDelete(SkillsConfig root, SkillConfigData[] targets,
            Func<string, string, string, string, bool> confirm, Func<bool> isCurrent = null)
        {
            if (!ContainsTargets(root, targets))
            {
                return false;
            }

            var titles = targets.Select(data => $"{data.skillName}（ID {data.id}）").ToArray();
            if (!GameplayEntrySelection.ConfirmDelete(root, "技能", titles, confirm) ||
                !(isCurrent?.Invoke() ?? true) || !ContainsTargets(root, targets))
            {
                return false;
            }

            string folder = SkillsConfigController.GetSkillConfigDataPath(root);
            foreach (var data in targets)
            {
                DomainAssetOwnership.DeleteEntry(root, root.skills, data, folder);
            }
            return true;
        }
    }
}
