using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{
    /// <summary>检索任务配表并创建任务条目资产，负责 ID、归属和缓存的编辑器维护。</summary>
    public class MissionsConfigController
    {

        private static readonly List<MissionsConfig> _allConfigs = new();

        /// <summary>扫描配表并返回下次调用时会清空重填的共享列表。</summary>
        /// <returns>当前可加载的根资产。需要跨调用保留结果时请复制列表。</returns>
        public static List<MissionsConfig> GetAllConfigs() =>
            DomainAssetOwnership.FindConfigs(_allConfigs);

        /// <summary>在配表起始 ID 和已有最大 ID 后分配，超出整数范围时拒绝创建。</summary>
        /// <param name="config">提供起始 ID 和任务列表的目标配表。</param>
        /// <returns>起始值和当前表有效任务 ID 中的最大值加一。</returns>
        /// <exception cref="OverflowException">已达到 int 上限。</exception>
        public static int GenerateId(MissionsConfig config) =>
            checked(config.missions.Where(row => row).Select(row => row.id).Append(config.startId).Max() + 1);

        /// <summary>以绑定允许的数据类型创建空白条目。</summary>
        /// <param name="type">配表允许创建的具体任务数据类型。</param>
        /// <param name="config">要写入并保存的源配表。</param>
        /// <returns>新任务 ID。配表为空时返回 -1。</returns>
        /// <exception cref="InvalidOperationException">数据类型不符合绑定、配表不可写或输入不是独立的新对象。</exception>
        /// <exception cref="OverflowException">已无可分配的更大 ID。</exception>
        /// <exception cref="System.IO.IOException">目录、条目创建或配表保存失败。</exception>
        /// <exception cref="AggregateException">创建失败且部分新文件无法安全清理。</exception>
        public static int CreateMissionConfigData(Type type, MissionsConfig config) =>
            Create(type, config, default);

        internal static int Create(Type type, MissionsConfig root, (string Guid, string FullName) script)
        {
            if (!root)
            {
                return -1;
            }
            if (!DomainTypeRules.IsConcrete(root.GetDataType(), type))
            {
                throw new InvalidOperationException($"配表不允许创建该类型: {type}");
            }

            return Append(root, 1, _ => (MissionConfigData)ScriptableObject.CreateInstance(type),
                copy: false, script: script)[0];
        }

        /// <summary>接收尚未保存的独立定义，写入本根的目录并保存。禁止借用已持久化的条目。</summary>
        /// <param name="mission">独立的新对象，会重写 ID、父根和任务名。失败清理可能销毁该对象。</param>
        /// <param name="config">接收新任务的可写配表。</param>
        /// <returns>保存的任务 ID。配表为空时返回 -1。</returns>
        /// <exception cref="InvalidOperationException">数据类型不符合绑定、配表不可写或输入不是独立的新对象。</exception>
        /// <exception cref="OverflowException">已无可分配的更大 ID。</exception>
        /// <exception cref="System.IO.IOException">目录、条目创建或配表保存失败。</exception>
        /// <exception cref="AggregateException">创建失败且部分新文件无法安全清理。</exception>
        public static int CreateMissionConfigData(MissionConfigData mission, MissionsConfig config) =>
            config ? Append(config, 1, _ => mission, copy: false, script: default)[0] : -1;

        internal static int[] Copy(MissionsConfig root, IReadOnlyList<MissionConfigData> sources) =>
            Append(root, sources.Count, i => UnityEngine.Object.Instantiate(sources[i]), copy: true, script: default);

        private static int[] Append(MissionsConfig root, int count, Func<int, MissionConfigData> create, bool copy,
            (string Guid, string FullName) script)
        {
            var names = copy ? root.missions.Where(row => row).Select(row => row.missionName).ToHashSet() : null;
            return DomainAssetOwnership.Append(root, root.missions, MissionAuthoring.GeneratedDirectory(root),
                root.GetDataType(), GenerateId(root), count, create, Initialize, root.ClearCache);

            void Initialize(MissionConfigData data, int id)
            {
                data.id = id;
                data.parent = root;
                data.missionName = copy
                    ? DomainAssetOwnership.CopyName(data.missionName, names, keepAvailable: true)
                    : $"Mission:{id}";
                if (!string.IsNullOrEmpty(script.Guid))
                {
                    data.missionTypeClassFullName = script.FullName;
                    data.missionTypeGuid = script.Guid;
                }
            }
        }

        /// <summary>在指定目录创建独立资产，使用类型名生成不重复的文件名。</summary>
        /// <param name="scriptableObject">尚未持久化的对象。</param>
        /// <param name="path">Assets 或其下的目录，缺失的层级会尝试创建。</param>
        /// <param name="ping">默认选中并高亮新资产，设为 false 时两项都跳过。</param>
        /// <exception cref="InvalidOperationException">对象无效或已经持久化。</exception>
        /// <exception cref="ArgumentException">目录不在 Assets 下或包含非法层级。</exception>
        /// <exception cref="System.IO.IOException">目录无法创建或目标已被占用。</exception>
        public static void CreateAsset(ScriptableObject scriptableObject, string path, bool ping = true) =>
            DomainAssetOwnership.CreateAsset(scriptableObject, path, ping, select: ping);
    }
}
