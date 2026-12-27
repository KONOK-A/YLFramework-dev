using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.Resource
{
    internal static class ResourceWorkbenchMenu
    {
        private const int GroupSearchThreshold = 8;

        // 选择字段按值找索引。占位符和实际组不能共用一个值，重名时才附带身份。
        internal static List<string> GroupChoices(IEnumerable<(string Guid, string Name)> groups, string placeholder)
        {
            var items = groups.ToArray();
            var duplicates = items.GroupBy(item => item.Name, StringComparer.Ordinal).Where(group => group.Count() > 1)
                .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
            duplicates.Add(placeholder);
            var names = new List<string> { placeholder };
            // 先保留真实组名。另一个合法组名可能正好等于追加 GUID 后的文字。
            var reserved = items.Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
            reserved.Add(placeholder);
            foreach (var (guid, name) in items)
            {
                if (!duplicates.Contains(name))
                {
                    names.Add(name);
                    continue;
                }

                string qualified = $"{name}  [{guid}]";
                string caption = qualified;
                for (int suffix = 2; !reserved.Add(caption); suffix++)
                {
                    caption = $"{qualified} ({suffix})";
                }
                names.Add(caption);
            }
            return names;
        }

        internal static YLEditorMenu.SelectField<string> CreateGroupField(string label, List<string> names, string initial)
        {
            return new YLEditorMenu.SelectField<string>(label, names, initial, name => name)
            {
                CreateHeader = CreateGroupSearch
            };
        }

        private static (VisualElement Header, VisualElement InitialFocus) CreateGroupSearch(ScrollView scroll)
        {
            // 每次展开时按实际候选数重新判断，首行占位符不计入分组数。
            var content = scroll.contentContainer;
            if (content.childCount - 1 <= GroupSearchThreshold)
            {
                return default;
            }

            return YLEditorMenu.CreateSearchHeader(scroll, "workbench-menu-group-search", "搜索分组", "未找到匹配分组",
                firstOption: 1);
        }
    }
}
