using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Domain
{
    /// <summary>玩法配表窗口的工具栏、窄窗导航和详情区。表与选择状态仍由各窗口持有。</summary>
    internal sealed class GameplayWindowView
    {
        private readonly SplitWindow _window;
        private readonly VisualElement _root;
        private readonly VisualElement _tabs = new();
        private readonly Button _listTab = new() { name = "gameplay-list-tab" };
        private readonly YLEditorIcon _backArrow;
        private readonly Button _detailTab = new() { name = "gameplay-detail-tab", text = "详情" };
        private readonly VisualElement _header = new() { name = "gameplay-heading" };
        private readonly Label _title = new() { name = "gameplay-name", enableRichText = false };
        private readonly Label _identity = new() { name = "gameplay-id", enableRichText = false };
        private readonly Button _locate = new() { name = "gameplay-locate", text = "定位条目" };
        private readonly Label _placeholder = new() { name = "gameplay-placeholder" };
        private readonly VisualElement _listEmpty = new() { name = "gameplay-list-empty" };
        private readonly Action<bool> _pageChanged;
        private readonly string _noun;
        private bool _showDetails;
        private string _summary;
        private bool _isDirty;
        private Object _target;

        internal bool HasFocus => _window.hasFocus;
        internal VisualElement Toolbar { get; } = new() { name = "gameplay-toolbar" };
        internal YLEditorSplit Split
        {
            get;
        }
        internal VisualElement ListPane => Split.Left;
        internal ScrollView Details { get; } = new() { name = "gameplay-details" };
        internal Label Status { get; } = new() { name = "gameplay-status", enableRichText = false };
        internal ToolbarSearchField Search
        {
            get; private set;
        }
        internal Button CreateButton
        {
            get; private set;
        }

        internal GameplayWindowView(SplitWindow window, string noun, bool showDetails, Action<bool> pageChanged)
        {
            _window = window;
            _root = window.rootVisualElement;
            _root.Clear();
            YLEditorTheme.Apply(_root);
            var path = FrameworkPackagePaths.AssetPath(typeof(GameplayWindowView).Assembly, "Editor/Shared/GameplayWindow.uss");
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
            if (!sheet)
            {
                _root.Add(new HelpBox($"未导入玩法配置样式，请检查 {path}。", HelpBoxMessageType.Error));
            }
            else if (!_root.styleSheets.Contains(sheet))
            {
                _root.styleSheets.Add(sheet);
            }

            _pageChanged = pageChanged;
            Toolbar.AddToClassList("yl-topbar");
            _root.Add(Toolbar);
            _tabs.AddToClassList("yl-tab-strip");
            _tabs.style.display = DisplayStyle.None;
            AddTab(_listTab, false);
            _backArrow = YLEditorIcon.Leading(_listTab, "arrow-left");
            AddTab(_detailTab, true);
            _root.Add(_tabs);
            Split = new YLEditorSplit(window);
            Split.CompactChanged += _ => UpdateNavigation();
            _root.Add(Split);
            _noun = noun;
            ShowDetails(showDetails);

            Details.contentContainer.AddToClassList("gameplay-content");
            YLEditorForm.AdaptToWidth(Details.contentContainer);
            _header.AddToClassList("yl-form-row");
            _header.Add(_title);
            _identity.AddToClassList("yl-muted");
            YLEditorInteraction.ShowClippedText(_identity, _identity);
            _header.Add(_identity);
            _locate.clicked += () =>
            {
                if (_target)
                {
                    EditorGUIUtility.PingObject(_target);
                }
            };
            _header.Add(_locate);
            Split.Right.Add(Details);
            _placeholder.AddToClassList("yl-empty-copy");
            Split.Right.Add(_placeholder);
            Status.AddToClassList("yl-muted");
            YLEditorInteraction.ShowClippedText(Status, Status);
            _root.Add(Status);
        }

        private void AddTab(Button button, bool showDetails)
        {
            var item = new VisualElement();
            item.AddToClassList("yl-tab-item");
            button.clicked += () =>
            {
                if (CommitFields())
                {
                    ShowDetails(showDetails);
                }
            };
            item.Add(button);
            var underline = new VisualElement { pickingMode = PickingMode.Ignore };
            underline.AddToClassList("yl-tab-underline");
            item.Add(underline);
            _tabs.Add(item);
        }

        internal void ShowStatus(string summary, bool dirty)
        {
            _summary = summary;
            _isDirty = dirty;
            Status.text = dirty ? "未保存 · File → Save Project    ·    " + summary : summary;
            Status.tooltip = dirty ? "通过 File → Save Project 保存修改。此操作也会保存项目中其他已修改的资产。" : null;
        }

        internal void UpdateDirtyState(bool dirty)
        {
            if (_isDirty != dirty)
            {
                ShowStatus(_summary, dirty);
            }
        }

        internal void ShowDetails(bool showDetails)
        {
            _showDetails = showDetails;
            Split.ShowDetails(showDetails);
            UpdateNavigation();
            _listTab.parent.EnableInClassList("yl-tab-active", !showDetails);
            _detailTab.parent.EnableInClassList("yl-tab-active", showDetails);
            _pageChanged(showDetails);
        }

        // 窄窗复用同一份标题和定位命令，避免在导航下方再占一整行。
        private void UpdateNavigation()
        {
            _root.EnableInClassList("gameplay-compact", Split.IsCompact);
            _tabs.style.display = Split.IsCompact ? DisplayStyle.Flex : DisplayStyle.None;
            bool combined = Split.IsCompact && _showDetails && _header.style.display.value != DisplayStyle.None;
            _detailTab.parent.style.display = combined ? DisplayStyle.None : DisplayStyle.Flex;
            _listTab.text = combined ? "列表" : _noun + "列表";
            _backArrow.style.display = combined ? DisplayStyle.Flex : DisplayStyle.None;
            _listTab.style.paddingLeft = combined ? 23 : StyleKeyword.Null;
            _listTab.tooltip = combined ? "返回" + _noun + "列表" : null;
            if (combined && _header.parent != _tabs)
            {
                _tabs.Add(_header);
            }
            else if (!combined && _header.parent != Split.Right)
            {
                Split.Right.Insert(0, _header);
            }
        }

        internal bool CommitFields()
        {
            if (!string.IsNullOrEmpty(Input.compositionString))
            {
                return false;
            }
            if (_root.focusController?.focusedElement is VisualElement current && _root.Contains(current))
            {
                current.Blur();
            }
            return true;
        }

        internal void AddTableToolbar<T>(T current, Func<IEnumerable<T>> tables, Func<T, string> name,
            Action<T> select, Action create, Action refresh = null, Func<bool> canWrite = null, string refreshTooltip = null)
            where T : ScriptableObject
        {
            var picker = new Button
            {
                name = "gameplay-table",
                text = current ? name(current) : "选择配表",
                tooltip = AssetDatabase.GetAssetPath(current),
                enableRichText = false
            };
            YLEditorIcon.Dropdown(picker);
            YLEditorMenu.BindTrigger(picker);
            picker.clicked += () =>
            {
                var menu = new YLEditorMenu();
                foreach (var table in tables())
                {
                    if (!table)
                    {
                        continue;
                    }
                    var path = AssetDatabase.GetAssetPath(table);
                    menu.Add(name(table) + "    " + path, () =>
                    {
                        if (table && path == AssetDatabase.GetAssetPath(table) && CommitFields())
                        {
                            select(table);
                        }
                    }, isChecked: table == current);
                }
                menu.Open(picker);
            };
            Toolbar.Add(picker);
            var locate = new Button(() =>
            {
                if (current)
                {
                    EditorGUIUtility.PingObject(current);
                }
            })
            {
                text = "定位配表",
                tooltip = "在 Project 中定位当前配表"
            };
            locate.SetEnabled(current);
            Toolbar.Add(locate);
            AddAction("新建配表", create, "在 Assets 内创建配表");
            if (refresh != null)
            {
                AddAction("刷新", refresh, refreshTooltip);
            }

            void AddAction(string caption, Action action, string hint)
            {
                bool writable = canWrite?.Invoke() ?? true;
                var button = new Button(() =>
                {
                    if ((canWrite?.Invoke() ?? true) && CommitFields())
                    {
                        action();
                    }
                })
                {
                    text = caption,
                    tooltip = writable ? hint : "退出运行模式后可操作"
                };
                button.SetEnabled(writable);
                Toolbar.Add(button);
            }
        }

        internal void ShowEmpty(string text, string action = null, Action click = null)
        {
            Toolbar.style.display = _tabs.style.display = Split.style.display = Status.style.display = DisplayStyle.None;
            var empty = new VisualElement();
            _root.Add(empty);
            FillEmpty(empty, text, action, click == null ? null : _ => click());
        }

        internal VisualElement AddListTools(string query, Action<string> filter, Action<Button> create,
            string hint = "搜索名称或 ID")
        {
            var tools = new VisualElement { name = "gameplay-list-tools" };
            tools.AddToClassList("yl-form-row");
            ListPane.Add(tools);
            Search = YLEditorSearch.Add(tools, "gameplay-search", hint, query ?? string.Empty);
            Search.RegisterValueChangedCallback(evt => filter(evt.newValue ?? string.Empty));
            CreateButton = new Button { name = "gameplay-create", text = "新建", tooltip = "新建" + _noun };
            YLEditorIcon.Dropdown(CreateButton);
            CreateButton.AddToClassList("yl-primary");
            YLEditorMenu.BindTrigger(CreateButton);
            CreateButton.clicked += () =>
            {
                if (CommitFields())
                {
                    create(CreateButton);
                }
            };
            tools.Add(CreateButton);
            return tools;
        }

        internal void SetSearch(string query)
        {
            Search.SetValueWithoutNotify(query ?? string.Empty);
            YLEditorSearch.Refresh(Search, Search.parent.Q<Label>("gameplay-search-placeholder"));
        }

        internal ListView AddEntryList(Action<int, Vector2> showMenu = null)
        {
            var header = new VisualElement { name = "gameplay-columns" };
            var icon = new Label("图标");
            icon.AddToClassList("gameplay-row-icon");
            header.Add(icon);
            var id = new Label("ID");
            id.AddToClassList("gameplay-row-id");
            header.Add(id);
            header.Add(new Label(_noun + "名称"));
            ListPane.Add(header);
            var list = new ListView
            {
                name = "gameplay-entries",
                fixedItemHeight = 30,
                selectionType = SelectionType.Multiple,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
                makeItem = () => new GameplayEntryRow(),
                unbindItem = (element, _) => ((GameplayEntryRow)element).Unbind()
            };
            ListPane.Add(list);
            if (showMenu != null)
            {
                YLEditorInteraction.BindRowMenu(list, hit =>
                {
                    var row = hit as GameplayEntryRow ?? hit?.GetFirstAncestorOfType<GameplayEntryRow>();
                    return (row?.Slot ?? -1, row?.Binding ?? 0);
                }, showMenu);
            }
            return list;
        }

        internal static Foldout AddReferenceSection(VisualElement parent, string name, bool expanded, out VisualElement actions)
        {
            var section = new Foldout { name = name, value = expanded };
            section.AddToClassList("yl-form-section");
            section.AddToClassList("yl-card");
            section.AddToClassList("gameplay-links");
            // 操作与标题并列，点击按钮不经过 Toggle，折叠和刷新只影响关联列表。
            actions = new VisualElement();
            actions.AddToClassList("yl-form-row");
            section.hierarchy.Insert(section.hierarchy.IndexOf(section.contentContainer), actions);
            parent.Add(section);
            return section;
        }

        // 只记住即将拆除的内容是否持有焦点。折叠标题和其他区域不参与恢复。
        internal static bool ClearReferences(VisualElement section, VisualElement actions = null)
        {
            var content = section.contentContainer;
            bool focused = content.focusController?.focusedElement is VisualElement current &&
                (content.Contains(current) || actions?.Contains(current) == true);
            section.Clear();
            actions?.Clear();
            return focused;
        }

        // 关联技能、效果和任务条件列表只让原生拖拽修改快照，窗口复核原始序列后再写入 SerializedProperty。
        internal static void AddReferenceList<T>(VisualElement parent, ListView list, T[] original,
            bool editable, Action<int, int> edit, int rowHeight = 32)
        {
            list.fixedItemHeight = rowHeight;
            list.reorderable = editable;
            list.reorderMode = ListViewReorderMode.Animated;
            list.itemsSource = original.ToList();
            SetReferenceHeight(list);
            list.style.flexShrink = 0;
            list.itemIndexChanged += edit;
            YLEditorInteraction.BindCollection(list);
            parent.Add(list);
        }

        internal static void SetReferenceHeight(ListView list, int visibleRows = 6)
        {
            list.style.height = Math.Min(visibleRows, list.itemsSource.Count) * list.fixedItemHeight;
        }

        internal static void RevealReference(VisualElement parent, Button add, int revealIndex, bool restoreFocus)
        {
            if (revealIndex < 0)
            {
                return;
            }
            var list = parent.Q<ListView>();
            if (list == null)
            {
                if (restoreFocus)
                {
                    add.schedule.Execute(() => RestoreFocus(add));
                }
                return;
            }
            list.RegisterCallback<GeometryChangedEvent>(Reveal);

            static void RestoreFocus(VisualElement target)
            {
                if (target != null && target.canGrabFocus && target.focusController?.focusedElement == null &&
                    EditorWindow.focusedWindow?.rootVisualElement.Contains(target) == true)
                {
                    target.Focus();
                }
            }

            void Reveal(GeometryChangedEvent evt)
            {
                if (evt.newRect.height <= 0)
                {
                    return;
                }
                list.UnregisterCallback<GeometryChangedEvent>(Reveal);
                int index = Math.Min(revealIndex, list.itemsSource.Count - 1);
                // 2022 在列表第一次布局时尚未算出内层滚动范围。等布局完成再定位，虚拟行挂载后才滚动外层。
                list.schedule.Execute(() =>
                {
                    list.ScrollToItem(index);
                    list.schedule.Execute(() =>
                    {
                        var row = list.GetRootElementForIndex(index);
                        if (row != null)
                        {
                            parent.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(row);
                            if (restoreFocus)
                            {
                                var target = (VisualElement)row.Q<TextField>() ??
                                    row.Query<Button>().Where(button => button.canGrabFocus).First();
                                RestoreFocus(target);
                            }
                        }
                    });
                });
            }
        }

        internal void SetListEmpty(string text, string action = null, Action<Button> click = null)
        {
            if (string.IsNullOrEmpty(text))
            {
                _listEmpty.RemoveFromHierarchy();
                return;
            }

            ListPane.Add(_listEmpty);
            FillEmpty(_listEmpty, text, action, click);
        }

        private static void FillEmpty(VisualElement parent, string text, string action, Action<Button> click)
        {
            parent.Clear();
            parent.AddToClassList("gameplay-empty");
            var label = new Label(text) { enableRichText = false };
            label.AddToClassList("yl-empty-copy");
            parent.Add(label);
            if (click != null)
            {
                var button = new Button { text = action };
                button.clicked += () => click(button);
                button.AddToClassList("yl-secondary");
                parent.Add(button);
            }
        }

        internal void ShowEntry(string title, string subtitle, Object asset)
        {
            _target = asset;
            _locate.style.display = asset ? DisplayStyle.Flex : DisplayStyle.None;
            _locate.tooltip = asset ? AssetDatabase.GetAssetPath(asset) : null;
            UpdateTitle(title, subtitle);
            _header.style.display = Details.style.display = DisplayStyle.Flex;
            Details.Clear();
            Details.scrollOffset = Vector2.zero;
            _placeholder.style.display = DisplayStyle.None;
            UpdateNavigation();
        }

        internal void UpdateTitle(string title, string subtitle)
        {
            _title.text = title;
            _title.tooltip = string.IsNullOrEmpty(subtitle) ? title : $"{title} · {subtitle}";
            _identity.text = subtitle;
        }

        internal void ShowPlaceholder(string text)
        {
            _target = null;
            _header.style.display = Details.style.display = DisplayStyle.None;
            Details.Clear();
            _placeholder.text = text;
            _placeholder.style.display = DisplayStyle.Flex;
            UpdateNavigation();
        }
    }

    internal sealed class GameplayEntryRow : VisualElement
    {
        private readonly Image _icon = new();
        private readonly Label _empty = new();
        private readonly Label _id = new() { enableRichText = false };
        private readonly Label _name = new() { enableRichText = false };
        internal int Binding
        {
            get; private set;
        }
        internal int Slot { get; private set; } = -1;

        internal GameplayEntryRow()
        {
            AddToClassList("gameplay-entry-row");
            var image = new VisualElement();
            image.AddToClassList("gameplay-row-icon");
            _name.AddToClassList("gameplay-row-name");
            _icon.AddToClassList("gameplay-image");
            image.Add(_icon);
            image.Add(_empty);
            Add(image);
            _id.AddToClassList("gameplay-row-id");
            YLEditorInteraction.ShowClippedText(_id, _id);
            Add(_id);
            Add(_name);
        }

        internal void Bind(int slot, EditorAssetTool.IconPreview icon, string id, string title, string description)
        {
            Binding++;
            Slot = slot;
            YLEditorIcon.BindPreview(_icon, icon);
            _empty.text = icon.IsEmpty ? "–" : "";
            _icon.parent.tooltip = icon.Hint;
            _id.text = id;
            _name.text = title;
            _name.tooltip = $"{title} · ID {id}\n{description}".TrimEnd();
        }

        internal void Unbind()
        {
            YLEditorIcon.BindPreview(_icon, default);
            _icon.tooltip = null;
            _icon.parent.tooltip = _name.tooltip = null;
            _name.text = _id.text = _empty.text = "";
            Slot = -1;
        }
    }
}
