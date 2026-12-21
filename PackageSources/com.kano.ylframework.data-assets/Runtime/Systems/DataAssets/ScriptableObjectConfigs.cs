using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.DataAssets
{
    /// <summary>按根内 ID 或精确名称查找共享配置条目，查询不复制或加载资产。</summary>
    /// <remarks>在主线程使用。查询忽略空槽和已销毁的引用，索引校验覆盖整个列表。调用方应在配置根和条目有效期间借读。</remarks>
    [CreateAssetMenu(menuName = "YLFramework/通用数据配置", fileName = "DataConfigs", order = 11)]
    public class ScriptableObjectConfigs : ScriptableObject
    {
        /// <summary>编辑器显示名称，不参与管理器按资产对象名进行的根登记。</summary>
        public string displayName;
        /// <summary>作者维护的有序条目引用；查询忽略空槽，但拒绝重复 ID。</summary>
        [HideInInspector]
        public List<ScriptableObjectData> configs = new List<ScriptableObjectData>();
        /// <summary>编辑器允许创建的条目基类脚本 GUID；为空时使用默认条目基类。</summary>
        [HideInInspector]
        [global::YLFramework.Excel.ExcelColumnName("type_script_guid")] public string typeScriptGuid;

        private DataAssetIdIndex _index;
        private ScriptableObjectData[] _indexedItems;
        private int?[] _indexedIds;

        /// <summary>有效条目的最小 ID，空根为 0，需区分 ID 0 时使用 <see cref="TryGetIdRange"/>。</summary>
        /// <exception cref="InvalidOperationException">根内存在重复 ID。</exception>
        public int MinId
        {
            get
            {
                TryGetIdRange(out var min, out _);
                return min;
            }
        }
        /// <summary>有效条目的最大 ID，空根为 0。</summary>
        /// <exception cref="InvalidOperationException">根内存在重复 ID。</exception>
        public int MaxId
        {
            get
            {
                TryGetIdRange(out _, out var max);
                return max;
            }
        }

        /// <summary>取得忽略空槽后的 ID 范围；重复 ID 会使索引校验失败。</summary>
        /// <param name="min">有效条目的最小 ID，无有效条目时为 0。</param>
        /// <param name="max">有效条目的最大 ID，无有效条目时为 0。</param>
        /// <returns>存在有效条目时为真。</returns>
        /// <exception cref="InvalidOperationException">根内存在重复 ID。</exception>
        public bool TryGetIdRange(out int min, out int max) => GetIndex().TryGetRange(out min, out max);

        /// <summary>按 ID 借读有效条目。</summary>
        /// <param name="id">根内的业务标识，允许 0 和负值。</param>
        /// <returns>对应条目，未找到时为 null。</returns>
        /// <exception cref="InvalidOperationException">根内存在重复 ID。</exception>
        public ScriptableObjectData GetScriptableObjectData(int id)
            => GetIndex().TryGetRow(id, out var row) ? configs[row] : null;

        /// <summary>按 ID 借读符合所需类型的条目。</summary>
        /// <typeparam name="T">期望的条目类型，接受其派生类。</typeparam>
        /// <param name="id">根内的业务标识，允许 0 和负值。</param>
        /// <returns>匹配条目，缺失或类型不兼容时为 null。</returns>
        /// <exception cref="InvalidOperationException">根内存在重复 ID。</exception>
        public T GetScriptableObjectData<T>(int id) where T : ScriptableObjectData
            => GetScriptableObjectData(id) as T;

        /// <summary>名称精确匹配；歧义名称明确失败，不按列表顺序静默选取。</summary>
        /// <param name="configName">按 Ordinal 比较的配置名称，不能为 null。</param>
        /// <returns>匹配的借读条目；不存在匹配项时为空引用。</returns>
        /// <exception cref="ArgumentNullException">配置名称为 null。</exception>
        /// <exception cref="InvalidOperationException">根内存在重复 ID 或多个有效条目匹配该名称。</exception>
        public ScriptableObjectData GetScriptableObjectData(string configName)
        {
            if (configName == null)
            {
                throw new ArgumentNullException(nameof(configName));
            }

            GetIndex();
            ScriptableObjectData result = null;
            if (configs == null)
            {
                return null;
            }

            foreach (var item in configs)
            {
                if (!item || !StringComparer.Ordinal.Equals(item.configName, configName))
                {
                    continue;
                }

                if (result)
                {
                    throw new InvalidOperationException($"DataAssets '{name}': ambiguous name '{configName}' (IDs {result.id}, {item.id}).");
                }

                result = item;
            }
            return result;
        }

        /// <summary>按 ID 读取条目的配置名称。</summary>
        /// <param name="id">根内的业务标识，允许 0 和负值。</param>
        /// <returns>条目的 configName，条目缺失或名称未设置时可为 null。</returns>
        /// <exception cref="InvalidOperationException">根内存在重复 ID。</exception>
        public string GetName(int id)
        {
            var item = GetScriptableObjectData(id);
            return item ? item.configName : null;
        }

        /// <summary>按 ID 借读图标定位信息，不加载图片。</summary>
        /// <param name="id">根内的业务标识，允许 0 和负值。</param>
        /// <returns>条目的图标配置，条目或图标配置缺失时为 null。</returns>
        /// <exception cref="InvalidOperationException">根内存在重复 ID。</exception>
        public IconInfo GetIcon(int id)
        {
            var item = GetScriptableObjectData(id);
            return item ? item.icon : null;
        }
        /// <summary>计算当前可用的正 ID，不创建条目或预留结果。</summary>
        /// <returns>优先选用最大 ID 之后的正数，达到整数上限时从 1 开始寻找空位。</returns>
        /// <exception cref="InvalidOperationException">根内有重复 ID 或已没有可用的正整数。</exception>
        public int GenerateId() => GetIndex().NextId();

        /// <summary>核对条目引用和 ID 快照，在缓存失效或数据变化时重新校验并发布索引。</summary>
        private DataAssetIdIndex GetIndex()
        {
            var count = configs?.Count ?? 0;
            var changed = _index == null || _indexedItems == null || _indexedItems.Length != count;
            // 列表长度不变也可能发生条目替换、销毁或 ID 修改。引用与可空 ID 都一致时才可复用旧索引。
            for (var i = 0; !changed && i < count; i++)
            {
                var item = configs[i];
                int? id = item ? item.id : (int?)null;
                changed = !ReferenceEquals(_indexedItems[i], item) || _indexedIds[i] != id;
            }
            if (!changed)
            {
                return _index;
            }

            ClearCache();
            var items = new ScriptableObjectData[count];
            var ids = new int?[count];
            for (var i = 0; i < count; i++)
            {
                items[i] = configs[i];
                ids[i] = items[i] ? items[i].id : (int?)null;
            }
            var rebuilt = new DataAssetIdIndex(ids, name);
            _indexedItems = items;
            _indexedIds = ids;
            _index = rebuilt;
            return _index;
        }

        /// <summary>丢弃查询索引与快照，不清空配置列表，也不释放配置资产。</summary>
        public void ClearCache()
        {
            _index = null;
            _indexedItems = null;
            _indexedIds = null;
        }

        /// <summary>资产启用时丢弃旧索引，派生类在首次查询前调用基类实现。</summary>
        protected virtual void OnEnable() => ClearCache();
        /// <summary>资产停用时移除查询缓存，派生类清理完成后应调用基类实现。</summary>
        protected virtual void OnDisable() => ClearCache();
        /// <summary>校验配置时使索引失效，派生类修改条目后应调用基类实现。</summary>
        protected virtual void OnValidate() => ClearCache();
    }
}
