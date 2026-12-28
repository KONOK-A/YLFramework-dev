using System.Linq;
using System.Reflection;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.Help
{
    public sealed partial class HelpWindow
    {
        private void AddMemberBrowser(HelpApiType type)
        {
            AddText(_reader, "成员", "help-heading");
            if (type.Entries.Length == 0)
            {
                AddText(_reader, "没有额外声明的成员。可从类型声明和相关接口了解其契约。");
                return;
            }

            var field = YLEditorSearch.Add(_reader, MemberSearchControl, _memberSearchHint.text, memberSearch);
            field.tooltip = _memberSearchHint.tooltip;
            var categories = AddElement(_reader, "help-categories");
            var rows = AddElement(_reader, "help-entries");
            AddCategory("", "全部", type.Entries.Length);
            foreach (var group in _memberGroups)
            {
                int count = type.Entries.Count(entry => entry.Group == group);
                if (count > 0)
                {
                    AddCategory(group, group, count);
                }
            }
            // 搜索框与分类按钮保留在原位，只重建成员行，避免连续输入时焦点丢失。
            field.RegisterValueChangedCallback(evt =>
            {
                memberSearch = evt.newValue;
                AddMemberRows(rows, type);
            });
            AddMemberRows(rows, type);

            void AddCategory(string category, string label, int count)
            {
                var button = AddButton(categories, "help-category-" + category, label + "  " + count, () =>
                {
                    if (category == apiCategory)
                    {
                        return;
                    }
                    apiCategory = category;
                    foreach (var item in categories.Children())
                    {
                        item.EnableInClassList("help-current", item.name == "help-category-" + apiCategory);
                    }
                    AddMemberRows(rows, type);
                });
                button.EnableInClassList("help-current", category == apiCategory);
            }
        }

        private void AddMemberRows(VisualElement rows, HelpApiType type)
        {
            rows.Clear();
            _memberTarget = null;
            var entries = HelpResultFilter.Members(type, apiCategory, memberSearch);
            if (entries.Length == 0)
            {
                AddText(rows, "没有匹配的成员。清空搜索或切换分类可恢复全部成员。");
                return;
            }

            Foldout current = null;
            foreach (var overloads in entries.GroupBy(entry => entry.Name))
            {
                var items = overloads.ToArray();
                if (items.Length == 1)
                {
                    AddMemberRow(rows, type, items[0]);
                    continue;
                }
                var key = type.Id + "\n#" + overloads.Key;
                var name = HelpMemberPresentation.DisplayName(type, items[0]);
                var group = new Foldout { text = $"{name}  ·  {items.Length} 个重载" };
                group.AddToClassList("help-overloads");
                group.Q<Label>().enableRichText = false;
                group.SetValueWithoutNotify(_overloadKey == key);
                if (group.value)
                {
                    current = group;
                }
                group.RegisterValueChangedCallback(evt =>
                {
                    if (evt.target != group)
                    {
                        return;
                    }
                    if (evt.newValue)
                    {
                        current?.SetValueWithoutNotify(false);
                        current = group;
                        _overloadKey = key;
                    }
                    else
                    {
                        current = null;
                        _overloadKey = null;
                    }
                });
                rows.Add(group);
                foreach (var entry in items)
                {
                    AddMemberRow(group, type, entry);
                }
            }
        }

        private void AddMemberRow(VisualElement parent, HelpApiType type, HelpApiMember entry)
        {
            var key = type.Id + "\n" + entry.Signature;
            var row = AddElement(parent, "help-member");
            if (_revealMemberKey == key)
            {
                _memberTarget = row;
            }
            var header = AddButton(row, "help-member-toggle", "");
            header.tooltip = entry.Signature;
            header.AddToClassList("help-member-header");
            var heading = AddElement(header, "help-member-heading");
            heading.pickingMode = PickingMode.Ignore;
            var marker = new YLEditorIcon("chevron-right", 12);
            heading.Add(marker);
            var display = HelpMemberPresentation.DisplayName(type, entry);
            var brief = HelpMemberPresentation.DescribeBrief(entry.Member, _shortNamespaces);
            AddText(heading, display + brief, "help-member-name", selectable: false);
            foreach (var badge in HelpMemberPresentation.MemberBadges(type, entry, search))
            {
                AddText(heading, badge, "help-badge", selectable: false);
            }
            var summary = string.IsNullOrWhiteSpace(entry.Help.Summary) ? "未提供摘要说明。" : entry.Help.Summary;
            AddText(header, summary, "help-member-summary", selectable: false);
            var details = AddElement(row, "help-member-details");
            header.clicked += () =>
            {
                if (!_detailExpanded.Remove(key))
                {
                    _detailExpanded.Add(key);
                }
                UpdateDetail();
            };
            UpdateDetail();

            void UpdateDetail()
            {
                bool expanded = _detailExpanded.Contains(key);
                row.EnableInClassList("help-expanded", expanded);
                marker.EnableInClassList("yl-icon-down", expanded);
                details.style.display = expanded ? DisplayStyle.Flex : DisplayStyle.None;
                if (expanded && details.childCount == 0)
                {
                    AddMemberDetail(details, entry);
                }
            }
        }

        private void AddMemberDetail(VisualElement parent, HelpApiMember entry)
        {
            var help = entry.Help;
            AddSignature(parent, entry.Signature);
            if (help.TypeParameters.Length > 0)
            {
                AddText(parent, "类型参数", "help-subheading");
                foreach (var parameter in help.TypeParameters)
                {
                    AddParameter(parent, parameter.Name, "", parameter.Description);
                }
            }
            if (help.Parameters.Length > 0)
            {
                AddText(parent, "参数", "help-subheading");
                foreach (var parameter in help.Parameters)
                {
                    var type = HelpMemberPresentation.ParameterType(entry.Member, parameter.Name, _shortNamespaces);
                    AddParameter(parent, parameter.Name, type, parameter.Description);
                }
            }
            if (!string.IsNullOrWhiteSpace(help.Returns))
            {
                AddText(parent, entry.Member is PropertyInfo ? "属性值" : "返回值", "help-subheading");
                AddText(parent, help.Returns);
            }
            if (!string.IsNullOrWhiteSpace(help.Remarks))
            {
                AddText(parent, "备注与注意事项", "help-subheading");
                AddText(parent, help.Remarks);
            }
            if (help.TypeParameters.Length == 0 && help.Parameters.Length == 0 &&
                string.IsNullOrWhiteSpace(help.Returns) && string.IsNullOrWhiteSpace(help.Remarks))
            {
                AddText(parent, "未提供参数、返回值或备注说明。", "help-small");
            }
        }

        private void AddParameter(VisualElement parent, string name, string type, string description)
        {
            var row = AddElement(parent, "help-parameter");
            AddText(row, name, "help-parameter-name");
            AddText(row, type, "help-parameter-type");
            AddText(row, description, "help-parameter-text");
            row.RegisterCallback<GeometryChangedEvent>(evt =>
                row.EnableInClassList("help-stacked", evt.newRect.width < 340));
        }
    }
}
