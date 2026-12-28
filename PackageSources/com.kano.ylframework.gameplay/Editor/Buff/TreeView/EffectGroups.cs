using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using YLFramework.Buff;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.Buff
{
    /// <summary>按项目设置中的脚本分组建立显示索引。窗口和公开扩展树共用筛选、重号处理和旧折叠标识。</summary>
    internal sealed class EffectGroups
    {
        internal sealed class Group
        {
            internal readonly GroupEffectData Source;
            internal readonly int Id;
            internal readonly List<EffectData> Effects = new();
            internal string Title;
            internal string DisplayTitle;
            internal string TypeName;

            internal Group(GroupEffectData source, int id)
            {
                Source = source;
                Id = id;
            }
        }

        internal readonly Dictionary<int, EffectData> ById = new();
        internal readonly List<Group> Visible = new();

        internal void Refresh(string query, int? category, bool synchronize = true)
        {
            ById.Clear();
            Visible.Clear();
            var settings = BuffSystemSettings.Instance;
            var effects = synchronize ? settings.AllEffectDatas : settings.RegisteredEffects;
            var groups = synchronize ? settings.AllEffectDataWithType : settings.RegisteredGroups;
            // 分组和效果共用树节点 ID。先预留所有效果的编号，避免筛选变化后分组占用隐藏条目的选择。
            var groupIds = new HashSet<int>(effects.Where(effect => effect).Select(effect => effect.id)) { 0 };
            query = query.Trim();
            var definitions = groups.Where(group => group != null && !group.IsEmpty())
                .Select(group => (Group: group, Type: group.effectDatas.First(effect => effect).GetType())).ToArray();
            var labels = TypeLabels(definitions.Select(entry => entry.Type));
            foreach (var (group, scriptType) in definitions)
            {
                string groupName = group.GroupName;
                int groupId = (scriptType.FullName ?? scriptType.Name).GetHashCode();
                while (!groupIds.Add(groupId))
                {
                    groupId = unchecked(groupId + 1);
                }

                var header = new Group(group, groupId);
                int groupCount = 0;
                foreach (var effect in group.effectDatas)
                {
                    if (!effect || !ById.TryAdd(effect.id, effect))
                    {
                        continue;
                    }

                    groupCount++;
                    if (!Matches(effect, groupName, query, category))
                    {
                        continue;
                    }

                    header.Effects.Add(effect);
                }

                if (header.Effects.Count > 0)
                {
                    int count = header.Effects.Count;
                    string suffix = count == groupCount ? $"（{count}）" : $"（{count}/{groupCount}）";
                    header.Title = groupName + suffix;
                    header.DisplayTitle = labels[scriptType] + suffix;
                    header.TypeName = scriptType.FullName;
                    Visible.Add(header);
                }
            }
        }

        // 始终用未筛选的类型集消歧，避免同一组在搜索中改名。
        internal static Dictionary<Type, string> TypeLabels(IEnumerable<Type> types)
        {
            var labels = new Dictionary<Type, string>();
            foreach (var type in types.Distinct())
            {
                string name = type == typeof(EffectData) ? "基础效果" : type.GetCustomAttribute<EffectName>()?.Name;
                labels.Add(type, string.IsNullOrWhiteSpace(name) ? type.Name : name);
            }

            // 业务名本身可能正好是另一个类型的缩名。遇到这种情况，类型名再向外展开一级。
            var reserved = new HashSet<string>(labels.Values, StringComparer.Ordinal);
            foreach (var sameName in labels.GroupBy(pair => pair.Value).Where(group => group.Count() > 1))
            {
                var candidates = sameName.Select(pair => pair.Key).ToArray();
                foreach (var type in candidates)
                {
                    string shortName = YLEditorPicker.ShortTypeName(type, candidates, reserved);
                    string title = sameName.Key == type.Name ? shortName : $"{sameName.Key} · {shortName}";
                    // 全名或拼出的标题仍可能被其他业务名占用。只让生成的标题避让。
                    if (!reserved.Add(title))
                    {
                        title = UnityEditor.ObjectNames.GetUniqueName(reserved.ToArray(), title);
                        reserved.Add(title);
                    }
                    labels[type] = title;
                }
            }
            return labels;
        }

        private static bool Matches(EffectData effect, string groupName, string query, int? category)
        {
            if (category.HasValue && effect.type != category.Value)
            {
                return false;
            }
            return query.Length == 0 || Contains(effect.effectName, query) || Contains(effect.id.ToString(), query) ||
                Contains(groupName, query) || Contains(effect.GetType().FullName, query) ||
                Contains(CategoryName(effect.type), query);
        }

        private static bool Contains(string value, string query) =>
            value != null && value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

        internal static string CategoryName(int category)
        {
            if (category == 0)
            {
                return "未分类";
            }

            var registered = BuffSystemSettings.Instance.AllEffectType.FirstOrDefault(item => item != null && item.type == category);
            if (registered == null)
            {
                return $"未登记（{category}）";
            }

            return string.IsNullOrEmpty(registered.name) ? category.ToString() : $"{registered.name}（{category}）";
        }
    }
}
