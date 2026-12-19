using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Mission
{
    /// <summary>
    /// 任务配表
    /// </summary>
    /// <remarks>保存源定义及编辑器查找缓存；运行任务、参数值与监听由 MissionManager 另行创建和持有。</remarks>
    [CreateAssetMenu(menuName = "YLFramework/玩法/任务配置", order = 15)]
    public class MissionsConfig : ScriptableObject
    {

        /// <summary>编辑器分配新任务 ID 时使用的下界，实际新 ID 还会超过现有任务最大值。</summary>
        [HideInInspector]
        [global::YLFramework.Excel.ExcelColumnName("start_id")] public int startId = 0;

        /// <summary>
        /// 任务配置集合
        /// </summary>
        [HideInInspector]
        [Tooltip("任务配置集合")]
        public List<MissionConfigData> missions = new List<MissionConfigData>();

        /// <summary>
        /// 参数集合
        /// </summary>
        [Tooltip("参数集合")]
        [HideInInspector]
        [global::YLFramework.Excel.ExcelColumnName("param")] public List<MissionParameter> parameters = new List<MissionParameter>();

        /// <summary>
        /// 显示名
        /// </summary>
        [Tooltip("显示名")]
        [Header("显示名")]
        [global::YLFramework.Excel.ExcelColumnName("display_name")] public string displayName;

        /// <summary>编辑器限定可创建任务数据类型的脚本 GUID；为空时采用基础数据类型。</summary>
        [global::YLFramework.Excel.ExcelColumnName("type_script_guid")] public string typeScriptGuid;


        private Dictionary<int, MissionConfigData> _index;
        private (MissionConfigData Row, int? Id)[] _snapshot;
        private Dictionary<string, MissionParameter> _parameterIndex;
        private (MissionParameter Row, string Name)[] _parameterSnapshot;

        /// <summary>按根内 ID 借读共享定义。编辑列表或条目后重新核对，重复 ID 会阻止整个索引发布。</summary>
        /// <exception cref="InvalidOperationException">多个有效条目使用同一 ID。</exception>
        public MissionConfigData GetMissionConfigData(int id)
        {
            if (!CacheMatches())
            {
                var index = new Dictionary<int, MissionConfigData>();
                var snapshot = new (MissionConfigData, int?)[missions?.Count ?? 0];
                for (var i = 0; i < snapshot.Length; i++)
                {
                    var row = missions[i];
                    snapshot[i] = (row, row ? row.id : (int?)null);
                    if (row && !index.TryAdd(row.id, row))
                    {
                        throw new InvalidOperationException($"Mission '{name}': duplicate ID {row.id}, row {i}.");
                    }
                }

                _snapshot = snapshot;
                _index = index;
            }

            return _index.TryGetValue(id, out var value) ? value : null;
        }

        private bool CacheMatches()
        {
            if (_index == null || _snapshot.Length != (missions?.Count ?? 0))
            {
                return false;
            }

            for (var i = 0; i < _snapshot.Length; i++)
            {
                var row = missions[i];
                if (!ReferenceEquals(_snapshot[i].Row, row) || _snapshot[i].Id != (row ? row.id : (int?)null))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>按名称借读任务参数定义，空名称或未命中返回 null。重复名称使整次查询失败。</summary>
        public MissionParameter GetMissionParam(string paramName)
        {
            if (string.IsNullOrEmpty(paramName))
            {
                return null;
            }

            if (!ParametersMatch())
            {
                var index = new Dictionary<string, MissionParameter>(StringComparer.Ordinal);
                var snapshot = new (MissionParameter, string)[parameters?.Count ?? 0];
                for (var i = 0; i < snapshot.Length; i++)
                {
                    var row = parameters[i];
                    snapshot[i] = (row, row?.name);
                    if (row == null)
                    {
                        continue;
                    }

                    if (string.IsNullOrEmpty(row.name) || !index.TryAdd(row.name, row))
                    {
                        throw new InvalidOperationException($"任务参数名称为空或重复: {row.name}, row {i}.");
                    }
                }
                _parameterSnapshot = snapshot;
                _parameterIndex = index;
            }

            return _parameterIndex.TryGetValue(paramName, out var value) ? value : null;
        }

        private bool ParametersMatch()
        {
            if (_parameterIndex == null || _parameterSnapshot.Length != (parameters?.Count ?? 0))
            {
                return false;
            }
            for (var i = 0; i < _parameterSnapshot.Length; i++)
            {
                var row = parameters[i];
                if (!ReferenceEquals(_parameterSnapshot[i].Row, row) || _parameterSnapshot[i].Name != row?.name)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>只使源定义索引失效，不修改条目或运行实例。</summary>
        public void ClearCache()
        {
            _index = null;
            _snapshot = null;
            _parameterIndex = null;
            _parameterSnapshot = null;
        }

        /// <summary>
        /// 返回编辑器显示名称；未配置显示名时使用资产名，否则在资产名后附加显示名。
        /// </summary>
        public string GetDisplayName()
        {
            if (string.IsNullOrEmpty(displayName))
            {
                return name;
            }
            else
            {
                return string.Format("{0}({1})", name, displayName);
            }
        }

    }

}
