using System;
using System.Linq;
using YLFramework.Editor.Domain;
using YLFramework.Buff;

namespace YLFramework.Editor.Buff
{
    /// <summary>在 Editor 中解析 Buff 数据类型绑定，并按配表资产归属处理条目命名。</summary>
    internal static class BuffAuthoring
    {
        /// <summary>解析配表指定的具体数据类型；未绑定时使用 BuffConfigData，失效绑定抛错。</summary>
        internal static Type GetDataType(this BuffsConfig config) =>
            DomainTypeRules.DataType<BuffConfigData>(config.typeScriptGuid);

        /// <summary>按 ID 重命名配表拥有的条目并清除查询缓存，不改名外部借用资产。</summary>
        internal static void Rename(this BuffConfigData data)
        {
            DomainAssetOwnership.RenameEntry(data.parent, data, data.id.ToString(), BuffsConfigController.GetBuffConfigDataPath(data.parent));
            data.parent.ClearCache();
        }

        // 独立树和窗口都可能在弹出菜单之后改选或重排。仅操作仍唯一登记的原对象。
        internal static bool ContainsTargets(BuffsConfig root, BuffConfigData[] targets) =>
            root && GameplayEntrySelection.ContainsTargets(root.buffs, targets, data => data.id);

        internal static bool ConfirmDelete(BuffsConfig root, BuffConfigData[] targets,
            Func<string, string, string, string, bool> confirm, Func<bool> isCurrent = null)
        {
            if (!ContainsTargets(root, targets))
            {
                return false;
            }

            var titles = targets.Select(data => $"{data.buffName}（ID {data.id}）").ToArray();
            if (!GameplayEntrySelection.ConfirmDelete(root, " Buff", titles, confirm) ||
                !(isCurrent?.Invoke() ?? true) || !ContainsTargets(root, targets))
            {
                return false;
            }

            string folder = BuffsConfigController.GetBuffConfigDataPath(root);
            foreach (var data in targets)
            {
                DomainAssetOwnership.DeleteEntry(root, root.buffs, data, folder);
            }
            return true;
        }
    }
}
