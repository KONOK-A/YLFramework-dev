using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{
    /// <summary>任务作者工具的类型绑定和条目资产身份入口，不参与运行时任务更新。</summary>
    internal static class MissionAuthoring
    {
        internal const string MissionCopyFlag = "YLFramework.Mission.Objects.v1:";

        internal static bool ConfirmDelete(MissionsConfig table, MissionConfigData[] targets,
            Func<string, string, string, string, bool> confirm, Func<bool> isCurrent)
        {
            if (!isCurrent())
            {
                return false;
            }
            var titles = targets.Select(data => $"{data.missionName}（ID {data.id}）").ToArray();
            if (!GameplayEntrySelection.ConfirmDelete(table, "任务", titles, confirm) || !isCurrent())
            {
                return false;
            }

            foreach (var data in targets)
            {
                DomainAssetOwnership.DeleteEntry(table, table.missions, data, GeneratedDirectory(table));
                table.ClearCache();
            }
            return true;
        }

        internal static void CopyToClipboard(IEnumerable<MissionConfigData> targets)
        {
            var objects = new List<string>();
            foreach (var data in targets)
            {
                if (data && AssetDatabase.Contains(data))
                {
                    objects.Add(GlobalObjectId.GetGlobalObjectIdSlow(data).ToString());
                }
            }
            GUIUtility.systemCopyBuffer = MissionCopyFlag + JsonConvert.SerializeObject(objects);
        }

        internal static List<T> ReadClipboard<T>(string prefix)
        {
            string text = GUIUtility.systemCopyBuffer;
            if (!text.StartsWith(prefix, StringComparison.Ordinal))
            {
                return null;
            }

            try
            {
                return JsonConvert.DeserializeObject<List<T>>(text.Substring(prefix.Length),
                    new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None });
            }
            catch (JsonException)
            {
                // 弹出菜单后剪贴板仍可能变化。向窗口报告无效输入，不回显外部内容。
                return null;
            }
        }

        /// <summary>按粘贴时的内容创建副本。任一源已失效则整批拒绝，返回空选区。</summary>
        internal static int[] Paste(MissionsConfig table)
        {
            var identities = ReadClipboard<string>(MissionCopyFlag);
            if (identities == null || identities.Count == 0)
            {
                return Array.Empty<int>();
            }
            var sources = new List<MissionConfigData>();
            foreach (var identity in identities)
            {
                if (string.IsNullOrEmpty(identity) || !GlobalObjectId.TryParse(identity, out var id) ||
                    GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) is not MissionConfigData data)
                {
                    return Array.Empty<int>();
                }

                sources.Add(data);
            }
            return MissionsConfigController.Copy(table, sources);
        }

        /// <summary>按配表 GUID 分目录保存任务条目的生成根目录。</summary>
        internal const string GeneratedRoot = "Assets/YLFrameworkData/Mission";
        /// <summary>由配表资产 GUID 推导其条目目录，避免目录随配表名称变化。</summary>
        internal static string GeneratedDirectory(MissionsConfig config) => GeneratedRoot + "/" + AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(config));
        /// <summary>解析配表绑定的非抽象任务数据类型；未绑定用基础类型，失效绑定直接抛错。</summary>
        internal static Type GetDataType(this MissionsConfig config) =>
            DomainTypeRules.DataType<MissionConfigData>(config.typeScriptGuid);

        /// <summary>按条目 ID 请求重命名受配表拥有的对象或文件，随后清除源定义缓存。</summary>
        /// <remarks>同文件子资产通过对象 Undo 改名；独立受管文件走资产改名，外部借用对象不被改名。</remarks>
        internal static void Rename(this MissionConfigData data)
        {
            DomainAssetOwnership.RenameEntry(data.parent, data, data.id.ToString(), GeneratedDirectory(data.parent));
            data.parent.ClearCache();
        }
    }
}
