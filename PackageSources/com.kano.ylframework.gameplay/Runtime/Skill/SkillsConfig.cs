using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Skill
{
    /// <summary>保存共享技能定义。可直接按 ID 查询，装备前须向 <see cref="SkillManager"/> 登记。</summary>
    [CreateAssetMenu(menuName = "YLFramework/玩法/技能配置", order = 12)]
    public class SkillsConfig : ScriptableObject
    {

        /// <summary>编辑器生成新 ID 时与表内有效 ID 一起取最大值，再加一。</summary>
        [HideInInspector]
        [global::YLFramework.Excel.ExcelColumnName("start_id")] public int startId = 0;

        /// <summary>配表显示名称，不替代管理器登记时使用的资产名称。</summary>
        [Header("显示名称")]
        public string displayName;

        /// <summary>供查询和装备的源条目。登记期间保持顺序、条目引用和定义不变。</summary>
        [Tooltip("技能配置集合")]
        public List<SkillConfigData> skills = new List<SkillConfigData>();

        /// <summary>编辑器限制可创建数据类型的脚本 GUID；为空时使用 SkillConfigData。</summary>
        [HideInInspector]
        [global::YLFramework.Excel.ExcelColumnName("type_script_guid")] public string typeScriptGuid;

        private Dictionary<int, SkillConfigData> _index;
        private (SkillConfigData Row, int? Id)[] _snapshot;

        /// <summary>按根内 ID 借读共享定义。编辑列表或条目后重新核对，重复 ID 会阻止整个索引发布。</summary>
        /// <param name="id">当前配表内的技能 ID。</param>
        /// <returns>匹配的源定义，无有效匹配时返回 null。</returns>
        /// <exception cref="InvalidOperationException">多个有效条目使用同一 ID。</exception>
        public SkillConfigData GetSkillConfigData(int id)
        {
            if (!CacheMatches())
            {
                var index = new Dictionary<int, SkillConfigData>();
                var snapshot = new (SkillConfigData, int?)[skills?.Count ?? 0];
                for (var i = 0; i < snapshot.Length; i++)
                {
                    var row = skills[i];
                    snapshot[i] = (row, row ? row.id : (int?)null);
                    if (row && !index.TryAdd(row.id, row))
                    {
                        throw new InvalidOperationException($"Skill '{name}': duplicate ID {row.id}, row {i}.");
                    }
                }

                _snapshot = snapshot;
                _index = index;
            }

            return _index.TryGetValue(id, out var value) ? value : null;
        }

        private bool CacheMatches()
        {
            if (_index == null || _snapshot.Length != (skills?.Count ?? 0))
            {
                return false;
            }

            for (var i = 0; i < _snapshot.Length; i++)
            {
                var row = skills[i];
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
