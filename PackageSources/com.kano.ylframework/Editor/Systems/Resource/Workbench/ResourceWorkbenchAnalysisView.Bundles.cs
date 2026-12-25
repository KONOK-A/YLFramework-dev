using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;
using static YLFramework.Editor.Resource.ResourceWorkbenchFocus;
using Bundle = YLFramework.Editor.Resource.ResourceBuildAnalysis.Bundle;
using Selector = YLFramework.Editor.Resource.ResourceWorkbenchMenu.SelectField<string>;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceWorkbenchAnalysisView
    {
        private VisualElement _workspace;
        private VisualElement _results;
        private VisualElement _detail;
        private VisualElement _shade;
        private Button _dismiss;
        private Button _previous;
        private Button _inspect;
        private Label _detailTitle;
        private ScrollView _detailBody;
        private ToolbarSearchField _search;
        private Label _placeholder;
        private Selector _groups;
        private Dictionary<(string Guid, string Name), string> _groupChoices;
        private Selector _locations;
        private MultiColumnListView _table;
        private VisualElement _empty;
        private Label _filtered;
        private IVisualElementScheduledItem _query;
        private List<Bundle> _rows;
        private Bundle _selected;
        private Bundle _current;
        private readonly Stack<(Bundle From, Bundle To, string Trigger, Vector2 Scroll)> _history = new();
        private bool _isRefreshing;
        private bool _isNarrow;
        private bool _isOpen;

        private void BuildTable()
        {
            var bundles = _analysis.Bundles;
            BuildTabs();

            _workspace = Styled(new VisualElement(), "yl-analysis-workspace");
            _body.Add(_workspace);
            _results = Styled(new VisualElement(), "yl-analysis-results");
            _workspace.Add(_results);
            var toolbar = Styled(new VisualElement(), "yl-analysis-tools");
            _results.Add(toolbar);
            var wrapper = Styled(new VisualElement(), "yl-search-wrapper");
            _search = new ToolbarSearchField { name = "workbench-analysis-search" };
            wrapper.Add(_search);
            _placeholder = Styled(LiteralLabel("搜索资源包或资产…"), "yl-search-placeholder");
            _placeholder.pickingMode = PickingMode.Ignore;
            wrapper.Add(_placeholder);
            toolbar.Add(wrapper);
            _search.RegisterValueChangedCallback(_ =>
            {
                _placeholder.style.display = string.IsNullOrEmpty(_search.value) ? DisplayStyle.Flex : DisplayStyle.None;
                _query?.Pause();
                _query = _results.schedule.Execute(Filter).StartingIn(100);
            });
            var groups = bundles.Select(row => (Guid: row.Data.Group?.Guid, Name: row.GroupName)).Distinct()
                .OrderBy(group => group.Name, StringComparer.Ordinal).ToArray();
            var choices = ResourceWorkbenchMenu.GroupChoices(groups, "全部分组");
            _groupChoices = groups.Select((group, i) => (group, caption: choices[i + 1]))
                .ToDictionary(item => item.group, item => item.caption);
            _groups = FilterBy(toolbar, "group", choices);
            _locations = FilterBy(toolbar, "location", new List<string> { "全部位置", "本地", "远端", "未知" });
            var types = _analysis.Duplicates.Select(item => item.TypeName).Distinct()
                .OrderBy(type => type, StringComparer.Ordinal).Prepend("全部类型").ToList();
            _types = FilterBy(toolbar, "type", types);
            _types.style.display = DisplayStyle.None;
            _inspect = Button("详情", "yl-secondary", OpenSelection);
            _inspect.name = "workbench-analysis-details";
            toolbar.Add(_inspect);

            _table = CreateTable("bundles");
            AddColumn<Bundle>(_table, "name", "资源包", 160, row => row.Caption, stretch: true);
            AddColumn<Bundle>(_table, "group", "所属组", 143, GroupCaption);
            AddColumn<Bundle>(_table, "location", "位置", 68, row => row.Location);
            AddColumn<Bundle>(_table, "size", "大小", 102, row => ResourceBuildAnalysis.SizeText(row.Size));
            AddColumn<Bundle>(_table, "count", "资产数", 76, row => row.Assets.Length.ToString());
            AddColumn<Bundle>(_table, "dependencies", "依赖", 66, row => row.Dependencies.Count.ToString());
            _table.sortColumnDescriptions.Add(new SortColumnDescription("size", SortDirection.Descending));
            _results.Add(_table);
            BuildDuplicateTable();
            _empty = Styled(new VisualElement(), "yl-analysis-empty");
            _empty.Add(Wrapped(""));
            var clear = Button("清空筛选", "yl-secondary", ClearFilters);
            clear.name = "workbench-analysis-clear";
            _empty.Add(clear);
            _results.Add(_empty);
            _filtered = Styled(LiteralLabel(""), "yl-muted", "yl-analysis-filtered");
            _results.Add(_filtered);
            BuildSelectionBar();
            BuildDetail();
            ResourceWorkbenchInteraction.BindColumnLayout(_table, width =>
            {
                _table.columns["group"].visible = width >= 570;
                _table.columns["location"].visible = width >= 650;
                _table.columns["count"].visible = width >= 485;
            });
            _workspace.RegisterCallback<GeometryChangedEvent>(_ => Adapt());
            Filter();
        }

        private MultiColumnListView CreateTable(string key)
        {
            var table = Styled(new MultiColumnListView
            {
                name = "workbench-analysis-" + key,
                fixedItemHeight = 28,
                selectionType = SelectionType.Single,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly
            }, "yl-entry-table");
            ResourceWorkbenchInteraction.BindCollection(table);
            table.columns.stretchMode = Columns.StretchMode.GrowAndFill;
#if UNITY_6000_0_OR_NEWER
            table.sortingMode = ColumnSortingMode.Custom;
#else
            table.sortingEnabled = true;
#endif
            table.selectionChanged += Selected;
            table.columnSortingChanged += Filter;
            table.itemsChosen += _ => OpenSelection();
            table.RegisterCallback<ClickEvent>(evt =>
            {
                if (_isNarrow && evt.button == 0 && FindItem(table, evt.target as VisualElement) != null)
                {
                    OpenSelection();
                }
            });
            table.RegisterCallback<ContextualMenuPopulateEvent>(evt =>
            {
                var row = FindItem(table, evt.target as VisualElement);
                if (row != null)
                {
                    evt.menu.AppendAction("查看详情", _ =>
                    {
                        table.SetSelection(table.itemsSource.IndexOf(row));
                        OpenSelection();
                    });
                    if (row is Bundle bundle)
                    {
                        evt.menu.AppendAction("复制完整包名", _ => EditorGUIUtility.systemCopyBuffer = bundle.Data.Name);
                    }
                    else if (row is ResourceBuildAnalysis.Duplicate item && !string.IsNullOrEmpty(item.Path))
                    {
                        evt.menu.AppendAction("复制资产路径", _ => EditorGUIUtility.systemCopyBuffer = item.Path);
                    }
                }
            });
            return table;
        }

        private string GroupCaption(Bundle bundle) => _groupChoices[(bundle.Data.Group?.Guid, bundle.GroupName)];

        private Selector FilterBy(VisualElement parent, string key, List<string> choices)
        {
            var selector = new Selector("", choices, choices[0], text => text) { name = "workbench-analysis-" + key };
            selector.RegisterValueChangedCallback(_ => Filter());
            parent.Add(Styled(selector, "yl-analysis-filter"));
            return selector;
        }

        private static void AddColumn<T>(MultiColumnListView table, string key, string title, int width,
            Func<T, string> caption, bool stretch = false)
        {
            table.columns.Add(new Column
            {
                name = key,
                title = title,
                width = width,
                minWidth = stretch ? 110 : width - 12,
                stretchable = stretch,
                optional = false,
                makeCell = () =>
                {
                    var cell = Styled(LiteralLabel(""), "yl-entry-cell-text", "yl-analysis-cell");
                    ResourceWorkbenchInteraction.ShowClippedText(cell, cell);
                    return cell;
                },
                bindCell = (element, index) =>
                {
                    var row = (T)table.itemsSource[index];
                    element.userData = row;
                    ((Label)element).text = caption(row);
                },
                unbindCell = (element, _) =>
                {
                    element.userData = null;
                    ((Label)element).text = "";
                }
            });
        }

        private static object FindItem(MultiColumnListView table, VisualElement target)
        {
            for (; target != null && target != table; target = target.parent)
            {
                if (target is Toggle)
                {
                    return null;
                }
                if (target.userData is Bundle or ResourceBuildAnalysis.Duplicate)
                {
                    return target.userData;
                }
            }
            return null;
        }

        private void ClearFilters()
        {
            _groups.SetValueWithoutNotify(_groups.Choices[0]);
            var secondary = _duplicateMode ? _types : _locations;
            secondary.SetValueWithoutNotify(secondary.Choices[0]);
            _search.SetValueWithoutNotify("");
            _placeholder.style.display = DisplayStyle.Flex;
            Filter();
            _search.Focus();
        }

        private void Filter()
        {
            _query?.Pause();
            _query = null;
            var query = (_search.value ?? "").Trim();
            if (_duplicateMode)
            {
                FilterDuplicates(query);
                return;
            }
            var filtered = _analysis.Bundles.Where(row => (_groups.Index == 0 || GroupCaption(row) == _groups.value) &&
                (_locations.Index == 0 || row.Location == _locations.value) &&
                (query.Length == 0 || Contains(row.Data.Name) || Contains(row.Caption) ||
                    row.Assets.Any(asset => Contains(asset.Path))));
            var sort = _table.sortedColumns.FirstOrDefault();
            var column = sort?.column?.name ?? sort?.columnName ?? "size";
            bool descending = sort == null || sort.direction == SortDirection.Descending;
            IOrderedEnumerable<Bundle> sorted = column switch
            {
                "name" => Order(row => row.Caption),
                "group" => Order(GroupCaption),
                "location" => Order(row => row.Location),
                "count" => Order(row => row.Assets.Length),
                "dependencies" => Order(row => row.Dependencies.Count),
                _ => descending ? filtered.OrderBy(row => !row.Size.HasValue).ThenByDescending(row => row.Size)
                    : filtered.OrderBy(row => !row.Size.HasValue).ThenBy(row => row.Size)
            };
            _rows = sorted.ThenBy(row => row.Data.Name, StringComparer.Ordinal).ToList();
            int index = RestoreSelection(_table, _rows, _selected, query, _locations,
                _analysis.Bundles.Count == 0 ? "这份报告没有资源包。" : "没有符合筛选条件的资源包。");
            _filtered.text = $"筛选结果 {_rows.Count} 个资源包 · {ResourceBuildAnalysis.Total(_rows.Select(row => row.Size))}";
            Select(index < 0 ? null : _rows[index]);

            bool Contains(string value) => value?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            IOrderedEnumerable<Bundle> Order<T>(Func<Bundle, T> key) =>
                descending ? filtered.OrderByDescending(key) : filtered.OrderBy(key);
        }

        private int RestoreSelection<T>(MultiColumnListView table, List<T> rows, T selected, string query,
            Selector secondary, string empty)
        {
            var index = rows.IndexOf(selected);
            if (index < 0 && rows.Count > 0)
            {
                index = 0;
            }
            _isRefreshing = true;
            try
            {
                table.itemsSource = rows;
                table.SetSelectionWithoutNotify(index < 0 ? Array.Empty<int>() : new[] { index });
            }
            finally
            {
                _isRefreshing = false;
            }
            _empty.Q<Label>().text = empty;
            bool filtered = query.Length > 0 || _groups.Index != 0 || secondary.Index != 0;
            _empty.Q<Button>().style.display = filtered ? DisplayStyle.Flex : DisplayStyle.None;
            _empty.style.display = rows.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            table.style.display = rows.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            _filtered.style.display = filtered && rows.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            Adapt();
            return index;
        }

        private void Selected(IEnumerable<object> selected)
        {
            if (_isRefreshing)
            {
                return;
            }
            if (_duplicateMode)
            {
                SelectDuplicate(selected.OfType<ResourceBuildAnalysis.Duplicate>().FirstOrDefault());
            }
            else
            {
                Select(selected.OfType<Bundle>().FirstOrDefault());
            }
        }

        private void Select(Bundle bundle)
        {
            _selected = bundle;
            _inspect.SetEnabled(bundle != null);
            _history.Clear();
            Display(bundle);
        }

        private void RestoreDetail()
        {
            if (_duplicateMode)
            {
                SelectDuplicate(_selectedDuplicate);
            }
            else
            {
                Select(_selected);
            }
        }

        private void OpenSelection()
        {
            if (_query != null)
            {
                Filter();
            }
            if (!_inspect.enabledSelf)
            {
                return;
            }
            RestoreDetail();
            _isOpen = true;
            Adapt();
            if (_isNarrow)
            {
                _dismiss.Focus();
            }
            else
            {
                _detailTitle.Focus();
            }
        }

        private void BuildDetail()
        {
            _shade = Styled(new VisualElement(), "yl-authoring-details-overlay", "yl-drawer-shade");
            Fill(_shade);
            _shade.RegisterCallback<PointerDownEvent>(_ => CloseDetail());
            _detail = Styled(new VisualElement { name = "workbench-analysis-detail" }, "yl-analysis-detail");
            var bar = Styled(new VisualElement(), "yl-analysis-heading");
            _previous = Button("‹ 返回", "yl-secondary", Previous);
            _previous.name = "workbench-analysis-previous";
            _detailTitle = Styled(LiteralLabel(""), "yl-card-title", "yl-analysis-title");
            _detailTitle.name = "workbench-analysis-detail-title";
            _detailTitle.focusable = true;
            _detailTitle.tabIndex = -1;
            ResourceWorkbenchInteraction.ShowClippedText(_detailTitle, _detailTitle);
            _dismiss = Button("关闭", "yl-secondary", CloseDetail);
            _dismiss.name = "workbench-analysis-close-detail";
            bar.Add(_previous);
            bar.Add(_detailTitle);
            bar.Add(_dismiss);
            _detail.Add(bar);
            _detailBody = Styled(new ScrollView(), "yl-analysis-scroll");
            _detail.Add(_detailBody);
            _workspace.Add(_shade);
            _workspace.Add(_detail);
        }

        private void ReleaseTable()
        {
            if (_table == null)
            {
                return;
            }
            ReleaseDuplicates();
            _table.selectionChanged -= Selected;
            _table.columnSortingChanged -= Filter;
            _table.itemsSource = null;
            _table = null;
            _workspace = null;
            _results = null;
            _detailBody = null;
            _detail = null;
            _shade = null;
            _detailTitle = null;
            _previous = null;
            _dismiss = null;
            _inspect = null;
            _empty = null;
            _search = null;
            _groups = null;
            _groupChoices = null;
            _locations = null;
            _placeholder = null;
            _filtered = null;
        }

        private void Adapt()
        {
            bool narrow = Root.resolvedStyle.width < 960;
            if (_isNarrow != narrow)
            {
                var focused = Root.focusController?.focusedElement as VisualElement;
                _isOpen = narrow && IsInside(_detail, focused);
                if (narrow && !_isOpen && _history.Count > 0)
                {
                    // 焦点留在列表或搜索框时，收起的详情不应再占用 Esc。
                    RestoreDetail();
                }
                if (!narrow && (focused == _dismiss || focused == _inspect))
                {
                    _detailTitle.Focus();
                }
                _isNarrow = narrow;
            }
            _detail.EnableInClassList("yl-analysis-drawer", narrow);
            bool hasRows = (_duplicateMode ? _duplicates?.Count : _rows?.Count) > 0;
            if (!hasRows)
            {
                _isOpen = false;
            }
            _detail.style.display = hasRows && (!narrow || _isOpen) ? DisplayStyle.Flex : DisplayStyle.None;
            _shade.style.display = narrow && _isOpen ? DisplayStyle.Flex : DisplayStyle.None;
            _dismiss.style.display = narrow ? DisplayStyle.Flex : DisplayStyle.None;
            _inspect.style.display = narrow ? DisplayStyle.Flex : DisplayStyle.None;
            _results.SetEnabled(!narrow || !_isOpen);
        }

        private void Previous()
        {
            if (_history.Count > 0)
            {
                var previous = _history.Pop();
                if (previous.From == null && _duplicateMode)
                {
                    SelectDuplicate(_selectedDuplicate);
                }
                else
                {
                    Display(previous.From);
                }

                // 详情会重建。按原链接与目标包找回按钮，避免在历史栈中保留已经卸载的控件。
                var trigger = _detailBody.Query<Button>(previous.Trigger).ToList()
                    .FirstOrDefault(link => link.userData == previous.To);
                if (trigger != null)
                {
                    trigger.Focus();
                    var body = _detailBody;
                    trigger.schedule.Execute(() => body.scrollOffset = previous.Scroll);
                }
                else
                {
                    _detailTitle.Focus();
                }
            }
        }

        private void CloseDetail()
        {
            if (_history.Count > 0)
            {
                RestoreDetail();
            }
            _isOpen = false;
            Adapt();
            (_duplicateMode ? _duplicateTable : _table).Focus();
        }

        private void Display(Bundle row)
        {
            _current = row;
            _previous.style.display = _history.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _detailBody.Clear();
            _detailBody.scrollOffset = Vector2.zero;
            _detailTitle.text = row?.Caption ?? "资源包详情";
            if (row == null)
            {
                return;
            }

            string compression = string.IsNullOrEmpty(row.Data.Compression) ? "" : " · " + row.Data.Compression;
            _detailBody.Add(Wrapped($"{row.Location} · {ResourceBuildAnalysis.SizeText(row.Size)}{compression}"));
            var group = _settings && !string.IsNullOrEmpty(row.Data.Group?.Guid)
                ? _settings.groups.FirstOrDefault(item => item &&
                    ResourceAddressablesAuthoring.ReadGroupIdentity(item).Guid == row.Data.Group.Guid)
                : null;
            var groupButton = Button("定位分组 · " + GroupCaption(row), "yl-secondary", () =>
            {
                if (group && _settings && _settings.groups.Contains(group) &&
                    ResourceAddressablesAuthoring.ReadGroupIdentity(group).Guid == row.Data.Group?.Guid)
                {
                    EditorGUIUtility.PingObject(group);
                }
            });
            groupButton.SetEnabled(group);
            _detailBody.Add(groupButton);
            var metadata = new Foldout { text = "包名与加载路径", value = false };
            _detailBody.Add(metadata);
            Selectable(metadata, row.Data.Name);
            Selectable(metadata, row.LoadPath);
            Links("依赖的包", row.Dependencies, "dependency");
            Links("被哪些包依赖", row.Dependents, "dependent");
            Assets("显式条目", false);
            Assets("隐式依赖", true);

            void Assets(string title, bool implicitlyIncluded)
            {
                var items = row.Assets.Where(asset => asset.Implicit == implicitlyIncluded).ToArray();
                if (items.Length == 0)
                {
                    return;
                }
                Section(title, items.Length);
                var section = new VisualElement();
                _detailBody.Add(section);
                int offset = 0;
                Append();

                void Append()
                {
                    const int PageSize = 24;
                    int end = Math.Min(items.Length, offset + PageSize);
                    for (; offset < end; offset++)
                    {
                        var asset = items[offset];
                        AddAsset(section, asset.Guid, asset.Path);
                    }
                    if (offset < items.Length)
                    {
                        var more = Button($"继续查看（余 {items.Length - offset} 项）", "yl-secondary", null);
                        more.clicked += () =>
                        {
                            more.RemoveFromHierarchy();
                            Append();
                        };
                        section.Add(more);
                    }
                }
            }
        }

        private void Section(string text, int count)
        {
            var label = Styled(LiteralLabel($"{text}  {count}"), "yl-card-title", "yl-form-section");
            _detailBody.Add(label);
        }

        private void Links(string title, IReadOnlyList<Bundle> bundles, string key)
        {
            if (bundles.Count == 0)
            {
                return;
            }
            Section(title, bundles.Count);
            foreach (var related in bundles)
            {
                var button = BundleLink(related, related.Caption + "  ›", key);
                _detailBody.Add(Styled(button, "yl-analysis-link"));
            }
        }

        private Button BundleLink(Bundle target, string caption, string key)
        {
            string name = "workbench-analysis-" + key;
            var link = Button(caption, "yl-secondary", () =>
            {
                _history.Push((_current, target, name, _detailBody.scrollOffset));
                Display(target);
                _detailTitle.Focus();
            });
            link.name = name;
            link.tooltip = target.Data.Name;
            link.userData = target;
            return link;
        }

        private void AddAsset(VisualElement parent, string guid, string path, Button sourceBundle = null)
        {
            var line = Styled(new VisualElement(), "yl-analysis-asset");
            var caption = string.IsNullOrEmpty(path) ? "无源路径" : _analysis.AssetName(path);
            if (sourceBundle != null)
            {
                line.Add(Styled(sourceBundle, "yl-analysis-link"));
            }
            var locate = Button(sourceBundle == null ? caption : "定位", "yl-secondary", () =>
            {
                if (Exists(guid, path))
                {
                    EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(path));
                }
            });
            locate.SetEnabled(Exists(guid, path));
            locate.tooltip = path;
            line.Add(sourceBundle == null ? Styled(locate, "yl-analysis-link") : locate);
            if (!string.IsNullOrEmpty(path))
            {
                ResourceWorkbenchWindow.AddCopyAction(line, "workbench-copy-path", "复制路径", "已复制资产路径",
                    () => EditorGUIUtility.systemCopyBuffer = path);
            }
            parent.Add(line);
        }

        private static bool Exists(string guid, string path) =>
            Guid.TryParseExact(guid, "N", out _) && !string.IsNullOrEmpty(path) &&
            (path.StartsWith("Assets/", StringComparison.Ordinal) || path.StartsWith("Packages/", StringComparison.Ordinal)) &&
            AssetDatabase.GUIDToAssetPath(guid) == path &&
            AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets) == guid;

        private static void Selectable(VisualElement parent, string value)
        {
            var label = Styled(Wrapped(value), "yl-muted");
            label.selection.isSelectable = true;
            parent.Add(label);
        }
    }
}
