using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Core
{
    /// <summary>按 OpenPanel 使用的项目内路径或直接 Prefab 引用匹配的可选显示规则。</summary>
    public readonly struct PanelRule
    {
        /// <summary>与 OpenPanel 的 assetPath 完全一致，严格区分大小写。直接 Prefab 规则为 null。</summary>
        public string AssetName
        {
            get;
        }
        /// <summary>直接 Prefab 引用；地址规则为 null，不以 InstanceID 代替存活引用。</summary>
        public GameObject Prefab
        {
            get;
        }
        /// <summary>开窗使用的地址或 Prefab 命中这条规则时，逐字段应用的配置。</summary>
        public PanelOverrides Overrides
        {
            get;
        }
        /// <summary>创建地址规则；绑定 Module 时统一校验并复制，不触发资源加载。</summary>
        /// <param name="assetName">与开窗时完全相同的项目内非空白路径。</param>
        /// <param name="overrides">优先于模板默认值、低于单次打开参数的字段覆盖。</param>
        public PanelRule(string assetName, PanelOverrides overrides)
        {
            AssetName = assetName;
            Prefab = null;
            Overrides = overrides;
        }
        /// <summary>创建直接来源规则；绑定时拒绝空引用、销毁引用和重复规则。</summary>
        /// <param name="prefab">用于引用匹配的存活模板根对象，绑定规则不会接管其生命周期。</param>
        /// <param name="overrides">命中该模板时应用的配置，单次打开仍可按字段覆盖。</param>
        public PanelRule(GameObject prefab, PanelOverrides overrides)
        {
            AssetName = null;
            Prefab = prefab;
            Overrides = overrides;
        }
    }

    /// <summary>Module 绑定时复制的规则快照；后续请求不会观察调用方集合的增删。</summary>
    internal sealed class PanelRuleSnapshot
    {
        internal static readonly PanelRuleSnapshot Empty = new PanelRuleSnapshot(Array.Empty<PanelRule>());
        private readonly PanelRule[] _rows;
        /// <summary>接管已完成校验的私有规则数组，不再次枚举调用方数据。</summary>
        private PanelRuleSnapshot(PanelRule[] rows)
        {
            this._rows = rows;
        }

        /// <summary>完整校验身份、覆盖值和重复规则后生成快照；失败时由调用方保留原绑定。</summary>
        internal static PanelRuleSnapshot Capture(IEnumerable<PanelRule> rules)
        {
            if (rules == null)
            {
                return Empty;
            }

            var values = new List<PanelRule>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rules)
            {
                row.Overrides.Validate();
                bool named = row.AssetName != null;
                bool invalidSource = named
                    ? string.IsNullOrWhiteSpace(row.AssetName) || !ReferenceEquals(row.Prefab, null)
                    : ReferenceEquals(row.Prefab, null) || !row.Prefab;
                if (invalidSource)
                {
                    throw new ArgumentException("PanelRule 必须指定与 OpenPanel 相同的项目内路径或存活 Prefab，且只能指定一种身份。");
                }

                if (named && !names.Add(row.AssetName))
                {
                    throw new ArgumentException("重复 Panel 地址规则：" + row.AssetName);
                }

                if (!named)
                {
                    foreach (var other in values)
                    {
                        if (ReferenceEquals(other.Prefab, row.Prefab))
                        {
                            throw new ArgumentException("重复 Panel Prefab 规则。");
                        }
                    }
                }

                values.Add(row);
            }
            return values.Count == 0 ? Empty : new PanelRuleSnapshot(values.ToArray());
        }

        /// <summary>按项目内路径或存活 Prefab 引用寻找唯一规则；两种身份命中不同规则时拒绝猜测。</summary>
        internal int Match(string assetName, GameObject prefab)
        {
            int match = -1;
            for (int i = 0; i < _rows.Length; i++)
            {
                var row = _rows[i];
                bool matches = row.AssetName != null
                    ? StringComparer.Ordinal.Equals(row.AssetName, assetName)
                    : !ReferenceEquals(prefab, null) && ReferenceEquals(row.Prefab, prefab);
                if (!matches)
                {
                    continue;
                }

                if (match >= 0)
                {
                    throw new ArgumentException("地址与 Prefab 命中同一资源的多条 Panel 规则。");
                }

                match = i;
            }
            return match;
        }
        /// <summary>返回唯一命中项的覆盖值，无规则时返回全部未指定的覆盖值。</summary>
        internal PanelOverrides Resolve(string assetName, GameObject prefab)
        {
            int index = Match(assetName, prefab);
            return index < 0 ? default : _rows[index].Overrides;
        }
    }
}
