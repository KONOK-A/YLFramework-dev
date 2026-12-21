using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Equipment
{
    /// <summary>保存共享装备定义及 ID 查询索引，不持有运行装备或执行资产扫描。</summary>
    [CreateAssetMenu(menuName = "YLFramework/玩法/装备配置", order = 14)]
    public class EquipmentsConfig : ScriptableObject
    {
        /// <summary>供作者工具或业务界面展示的配表名称。</summary>
        public string displayName;
        /// <summary>作者工具从起始值和表内最大 ID 之后查找全项目未占用的编号。</summary>
        [HideInInspector, global::YLFramework.Excel.ExcelColumnName("start_id")] public int startId;
        [SerializeField] private List<EquipmentConfigData> equipments = new();
        /// <summary>编辑器限制新建定义类型的脚本 GUID，为空时使用基础配置类型。</summary>
        [HideInInspector, global::YLFramework.Excel.ExcelColumnName("type_script_guid")] public string typeScriptGuid;
        private Dictionary<int, EquipmentConfigData> _index;
        private EquipmentConfigData[] _snapshot;
        private int[] _ids;

        /// <summary>源装备列表，读取不会扫描或保存资产。登记期间不可更换条目或重排。</summary>
        public List<EquipmentConfigData> Equipments => equipments;

        /// <summary>按表内 ID 借读共享定义，无需登记。查询前会核对列表中的引用和 ID。</summary>
        /// <param name="id">需要查询的装备 ID。</param>
        /// <returns>有效的源定义。未找到或对应资产已销毁时为 null。</returns>
        /// <exception cref="InvalidOperationException">重建索引时发现重复 ID。</exception>
        public EquipmentConfigData GetEquipmentConfigData(int id)
        {
            if (!CacheMatches())
            {
                RebuildCache();
            }

            return _index.TryGetValue(id, out var value) && value ? value : null;
        }

        /// <summary>使定义查询索引与快照失效，不修改定义列表或保存资产。</summary>
        public void ClearCache()
        {
            _index = null;
            _snapshot = null;
            _ids = null;
        }

        /// <summary>检查列表槽位引用与 ID 是否仍与上次建立索引时一致。</summary>
        private bool CacheMatches()
        {
            if (_index == null || _snapshot.Length != equipments.Count)
            {
                return false;
            }

            for (var i = 0; i < _snapshot.Length; i++)
            {
                if (!ReferenceEquals(_snapshot[i], equipments[i]) || _ids[i] != (equipments[i] ? equipments[i].id : 0))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>跳过空项建立新索引，通过重复 ID 检查后再替换原缓存。</summary>
        private void RebuildCache()
        {
            var next = new Dictionary<int, EquipmentConfigData>();
            var entries = equipments.ToArray();
            var keys = new int[entries.Length];
            for (var i = 0; i < entries.Length; i++)
            {
                var data = entries[i];
                if (!data)
                {
                    continue;
                }

                keys[i] = data.id;
                if (next.ContainsKey(data.id))
                {
                    throw new InvalidOperationException($"Equipment '{name}': duplicate ID {data.id}, row {i}.");
                }

                next.Add(data.id, data);
            }
            _index = next;
            _snapshot = entries;
            _ids = keys;
        }
    }
}
