using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Buff
{

    /// <summary>
    /// 汇集 Buff 定义并提供按 ID 查询的缓存；不保存宿主的运行实例。
    /// </summary>
    [CreateAssetMenu(menuName = "YLFramework/玩法/Buff 配置", order = 13)]
    public class BuffsConfig : ScriptableObject
    {

        /// <summary>编辑器将起始值和表内有效 ID 的最大值加一，作为新条目的 ID。</summary>
        [HideInInspector]
        [global::YLFramework.Excel.ExcelColumnName("start_id")] public int startId;

        /// <summary>供作者工具或业务界面展示的配表名称。</summary>
        [Header("显示名称")]
        public string displayName;

        /// <summary>共享 Buff 定义列表，修改后查询会重新核对条目身份及 ID。</summary>
        [Tooltip("Buff配表集合")]
        public List<BuffConfigData> buffs = new List<BuffConfigData>();

        /// <summary>编辑器限制新建配置类型的脚本 GUID；为空时使用基础配置类型。</summary>
        [global::YLFramework.Excel.ExcelColumnName("type_script_guid")] public string typeScriptGuid;

        private Dictionary<int, BuffConfigData> _index;
        private (BuffConfigData Row, int? Id)[] _snapshot;

        /// <summary>按根内 ID 借读共享定义。编辑列表或条目后重新核对，重复 ID 会阻止整个索引发布。</summary>
        /// <param name="buffId">此配表内的 Buff ID。</param>
        /// <returns>匹配的源定义，没有有效匹配时返回 null。</returns>
        /// <exception cref="InvalidOperationException">多个有效条目使用同一 ID。</exception>
        public BuffConfigData GetBuffData(int buffId)
        {
            if (!CacheMatches())
            {
                var index = new Dictionary<int, BuffConfigData>();
                var snapshot = new (BuffConfigData, int?)[buffs?.Count ?? 0];
                for (var i = 0; i < snapshot.Length; i++)
                {
                    var row = buffs[i];
                    snapshot[i] = (row, row ? row.id : (int?)null);
                    if (row && !index.TryAdd(row.id, row))
                    {
                        throw new InvalidOperationException($"Buff '{name}': duplicate ID {row.id}, row {i}.");
                    }
                }

                _snapshot = snapshot;
                _index = index;
            }

            return _index.TryGetValue(buffId, out var value) ? value : null;
        }

        private bool CacheMatches()
        {
            if (_index == null || _snapshot.Length != (buffs?.Count ?? 0))
            {
                return false;
            }

            for (var i = 0; i < _snapshot.Length; i++)
            {
                var row = buffs[i];
                if (!ReferenceEquals(_snapshot[i].Row, row) || _snapshot[i].Id != (row ? row.id : (int?)null))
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
        }
    }
}
