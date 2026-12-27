using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Help
{
    public sealed partial class HelpWindow
    {
        private void BuildReader()
        {
            if (tab == ApiTab)
            {
                var type = _visibleTypes.FirstOrDefault(entry => entry.Id == apiId);
                if (type != null)
                {
                    AddType(type);
                }
                else
                {
                    AddEmpty(_reader);
                }
            }
            else
            {
                var page = tab == GuideTab
                    ? _visibleTopics.FirstOrDefault(entry => entry.Id == guideId)
                    : _visibleAbout.FirstOrDefault(entry => entry.Id == aboutId);
                if (page != null)
                {
                    AddPageContent(page);
                }
                else
                {
                    AddEmpty(_reader);
                }
            }
            if (tab != AboutTab && _module != null && _module.About.Length > 0)
            {
                AddLink(_reader, "关于", "查看模块信息", () => Navigate(AboutTab, _module.About[0].Id, clearSearch: true));
            }
        }

        private void AddEmpty(VisualElement parent)
        {
            string message;
            if (_module == null)
            {
                message = "暂无已注册的帮助模块。模块提供方注册内容后即可在这里查阅。";
            }
            else if (tab == AboutTab && _module.About.Length == 0)
            {
                message = "该模块未提供关于信息";
            }
            else
            {
                message = string.IsNullOrWhiteSpace(search)
                    ? "该模块未提供" + _tabs[tab] + "内容"
                    : "没有匹配内容。可减少关键词或清空搜索。";
            }
            AddText(parent, message, "help-body").name = "help-empty";
        }

        private void AddPageContent(HelpPage page)
        {
            if (tab == GuideTab && !string.IsNullOrWhiteSpace(page.Group) && page.Group != _tabs[tab])
            {
                AddText(_reader, page.Group, "help-small");
            }
            AddText(_reader, page.Title, "help-title");
            AddText(_reader, page.Summary);

            for (var i = 0; i < page.Blocks.Length; i++)
            {
                var block = page.Blocks[i];
                if (block.Kind == HelpBlockKind.Link)
                {
                    AddLink(_reader, block.Title, block.Url, () => Application.OpenURL(block.Url));
                    continue;
                }
                AddText(_reader, block.Title, "help-heading");
                if (block.Kind == HelpBlockKind.Code)
                {
                    AddText(_reader, block.Context);
                    if (block.Content.Length != 0)
                    {
                        AddCode(page.Id + ":" + i, block.Content);
                    }
                }
                else if (block.Kind == HelpBlockKind.Notice)
                {
                    AddText(AddElement(_reader, "help-notice"), block.Content);
                }
                else
                {
                    AddText(_reader, block.Content);
                }
            }
            var related = _index.Where(entry => page.FeaturedTypes.Contains(entry.Type)).ToArray();
            if (related.Length == 0)
            {
                return;
            }

            AddText(_reader, "相关 API", "help-heading");
            foreach (var type in related)
            {
                AddLink(_reader, type.Name, type.Summary, () => Navigate(ApiTab, type.Id, clearSearch: true));
            }
        }

        private void AddType(HelpApiType type)
        {
            // 类型内筛选随当前类型重置。详情和折叠状态各自按稳定标识保存。
            if (_apiStateId != type.Id)
            {
                _apiStateId = type.Id;
                apiCategory = "";
                memberSearch = "";
                _overloadKey = null;
            }
            AddText(_reader, "API 参考  ›  " + type.Group, "help-small");
            AddText(_reader, type.Name, "help-title");
            AddText(_reader, "命名空间：" + (type.Type.Namespace ?? "（全局）"), "help-small");
            AddTypeSummary(type);
            AddSignature(_reader, type.Declaration, isDeclaration: true);
            AddInheritance(type);
            AddTypeNotes(type);
            AddMemberBrowser(type);
            if (type.RelatedPages.Length > 0)
            {
                var guides = AddSection(type.Id + ":related", "相关指南", type.RelatedPages.Length);
                foreach (var topic in type.RelatedPages)
                {
                    AddLink(guides, topic.Title, topic.Summary, () => Navigate(GuideTab, topic.Id, clearSearch: true));
                }
            }
        }

        private void AddTypeSummary(HelpApiType type)
        {
            if (string.IsNullOrWhiteSpace(type.Summary))
            {
                AddText(_reader, "未提供摘要说明。", "help-small");
                return;
            }
            var clip = AddElement(_reader, "help-summary");
            var text = AddText(clip, type.Summary);
            var toggle = AddButton(_reader, "help-summary-toggle", "");
            toggle.clicked += () =>
            {
                if (!_apiSummaryExpanded.Remove(type.Id))
                {
                    _apiSummaryExpanded.Add(type.Id);
                }
                UpdateLimit();
            };
            toggle.style.display = DisplayStyle.None;
            text.RegisterCallback<GeometryChangedEvent>(_ => UpdateLimit());

            void UpdateLimit()
            {
                // 只裁剪外层，在真实字体或可用宽度变化时仍能测到完整摘要高度。
                var limit = text.MeasureTextSize("示例\n示例\n示例", 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined).y;
                var expanded = _apiSummaryExpanded.Contains(type.Id);
                toggle.style.display = text.layout.height > limit + 1 ? DisplayStyle.Flex : DisplayStyle.None;
                toggle.text = expanded ? "收起说明" : "展开全部说明";
                clip.style.maxHeight = expanded ? StyleKeyword.None : limit;
            }
        }

        private Foldout AddSection(string key, string title, int count)
        {
            var section = new Foldout { text = count > 0 ? title + "  " + count : title };
            section.AddToClassList("help-section");
            section.SetValueWithoutNotify(_apiSections.Contains(key));
            section.RegisterValueChangedCallback(evt =>
            {
                if (evt.target != section)
                {
                    return;
                }
                if (evt.newValue)
                {
                    _apiSections.Add(key);
                }
                else
                {
                    _apiSections.Remove(key);
                }
            });
            _reader.Add(section);
            return section;
        }

        private void AddInheritance(HelpApiType type)
        {
            var bases = type.Type.GetInterfaces()
                .Concat(type.Type.BaseType == null ? Type.EmptyTypes : new[] { type.Type.BaseType })
                .Where(contract => contract != typeof(object) && contract != typeof(ValueType) && contract != typeof(Enum))
                .Distinct().ToArray();
            if (bases.Length == 0)
            {
                return;
            }

            var section = AddSection(type.Id + ":bases", "继承与接口", bases.Length);
            AddText(section, "本页展示当前类型声明的成员。继承成员可从下面的基类与接口查阅。");
            foreach (var contract in bases)
            {
                var definition = contract.IsGenericType ? contract.GetGenericTypeDefinition() : contract;
                var entry = _index.FirstOrDefault(item => item.Type == definition);
                var name = HelpApiFormatter.FormatType(contract, _shortNamespaces);
                if (entry == null)
                {
                    AddText(section, name);
                }
                else
                {
                    AddLink(section, name, entry.Summary, () => Navigate(ApiTab, entry.Id, clearSearch: true));
                }
            }
        }

        private void AddTypeNotes(HelpApiType type)
        {
            var parameters = type.Help.TypeParameters;
            var remarks = type.Help.Remarks;
            if (parameters.Length == 0 && string.IsNullOrWhiteSpace(remarks))
            {
                return;
            }
            var section = AddSection(type.Id + ":notes", "类型参数与备注", parameters.Length);
            if (parameters.Length != 0)
            {
                AddText(section, "类型参数", "help-subheading");
                foreach (var parameter in parameters)
                {
                    AddParameter(section, parameter.Name, "", parameter.Description);
                }
            }
            if (!string.IsNullOrWhiteSpace(remarks))
            {
                AddText(section, "备注", "help-subheading");
                AddText(section, remarks);
            }
        }

        private void AddLink(VisualElement parent, string label, string tooltip, Action clicked)
        {
            var button = AddButton(parent, "help-link", "", clicked);
            button.AddToClassList("help-link");
            button.tooltip = tooltip;
            AddText(button, label, "help-link-title", selectable: false);
        }
    }
}
