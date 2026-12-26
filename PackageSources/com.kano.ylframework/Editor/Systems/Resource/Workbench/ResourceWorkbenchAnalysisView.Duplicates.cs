using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;
using Duplicate = YLFramework.Editor.Resource.ResourceBuildAnalysis.Duplicate;
using Selector = YLFramework.Editor.Resource.ResourceWorkbenchMenu.SelectField<string>;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceWorkbenchAnalysisView
    {
        private const string EstimateHelp = "按跨包对象副本估算，实际压缩体积和下载量需在重新构建后核对。";
        private Button _bundleTab;
        private Button _duplicateTab;
        private Label _summary;
        private string _bundleSummary;
        private string _duplicateSummary;
        private Selector _types;
        private MultiColumnListView _duplicateTable;
        private List<Duplicate> _duplicates;
        private Duplicate _selectedDuplicate;
        private bool _duplicateMode;
        private (string Search, string Group, Vector2 Scroll) _other;
        private readonly HashSet<Duplicate> _checked = new();
        private VisualElement _selectionBar;
        private Button _checkAll;
        private Button _clearChecked;
        private Label _checkedSummary;
        private Button _extract;

        private void BuildTabs()
        {
            var tabs = Styled(new VisualElement(), "yl-analysis-tabs");
            var segments = Styled(new VisualElement(), "yl-segments");
            var bundles = _analysis.Bundles;
            var duplicates = _analysis.Duplicates;
            _bundleTab = Button($"资源包 {bundles.Count}", "yl-segment", () => Switch(false));
            _bundleTab.name = "workbench-analysis-packages";
            _bundleTab.AddToClassList("yl-tab-active");
            string countText = _analysis.HasUnresolvedCopies ? "待核对" : duplicates.Count.ToString();
            _duplicateTab = Button($"重复资源 {countText}", "yl-segment", () => Switch(true));
            _duplicateTab.name = "workbench-analysis-duplicates";
            segments.Add(_bundleTab);
            segments.Add(_duplicateTab);
            tabs.Add(segments);
            _summary = Styled(Wrapped(""), "yl-analysis-summary");
            _summary.name = "workbench-analysis-summary";
            tabs.Add(_summary);
            _body.Add(tabs);
            var remote = bundles.Where(row => row.Location == "远端");
            _bundleSummary = "总大小 " + ResourceBuildAnalysis.Total(bundles.Select(row => row.Size));
            if (remote.Any())
            {
                _bundleSummary += "  ·  远端 " + ResourceBuildAnalysis.Total(remote.Select(row => row.Size));
            }
            int unknown = bundles.Count(row => row.Location == "未知");
            if (unknown > 0)
            {
                _bundleSummary += $"  ·  位置未知 {unknown} 个";
            }
            _summary.text = _bundleSummary;
            int count = duplicates.SelectMany(item => item.Bundles).Distinct().Count();
            _duplicateSummary = _analysis.HasUnresolvedCopies
                ? $"报告不完整 · 已确认 {duplicates.Count} 项跨包重复"
                : duplicates.Count == 0 ? "" : $"{count} 个包 · 估算重复 {Estimate(duplicates)}";
        }

        private void BuildDuplicateTable()
        {
            _duplicateTable = CreateTable("repeated");
            _duplicateTable.style.display = DisplayStyle.None;
            _duplicateTable.columns.Add(new Column
            {
                name = "check",
                title = "",
                width = 32,
                minWidth = 32,
                maxWidth = 32,
                resizable = false,
                sortable = false,
                optional = false,
                visible = _analysis.IsLinked,
                makeCell = MakeCheck,
                bindCell = BindCheck,
                unbindCell = (element, _) => element.userData = null
            });
            AddColumn<Duplicate>(_duplicateTable, "name", "重复资源", 150, ShortName, stretch: true);
            AddColumn<Duplicate>(_duplicateTable, "type", "类型", 102, row => row.TypeName);
            AddColumn<Duplicate>(_duplicateTable, "group", "涉及分组", 143, row =>
                string.Join("、", row.Bundles.Select(GroupCaption).Distinct()));
            AddColumn<Duplicate>(_duplicateTable, "count", "包数", 76, row => row.Bundles.Count.ToString());
            AddColumn<Duplicate>(_duplicateTable, "size", "估算重复量", 116, row => row.ExtraBytes.HasValue
                ? ResourceBuildAnalysis.SizeText(row.ExtraBytes) : Estimate(new[] { row }));
            var size = _duplicateTable.columns["size"];
            size.makeHeader = () => new Label(size.title) { tooltip = EstimateHelp };
            _duplicateTable.sortColumnDescriptions.Add(new SortColumnDescription("size", SortDirection.Descending));
            ResourceWorkbenchInteraction.BindColumnLayout(_duplicateTable, width =>
            {
                _duplicateTable.columns["type"].visible = width >= 476;
                _duplicateTable.columns["group"].visible = width >= 600;
            });
            _results.Add(_duplicateTable);
        }

        private string ShortName(Duplicate item) =>
            string.IsNullOrEmpty(item.Path) ? "未识别源资产" : _analysis.AssetName(item.Path);

        private static string Estimate(IEnumerable<Duplicate> items) =>
            ResourceBuildAnalysis.Total(items.SelectMany(item => item.Objects.Select(part => part.ExtraBytes)), "个对象大小");

        private void Switch(bool duplicates)
        {
            if (_duplicateMode == duplicates)
            {
                return;
            }

            var current = _duplicateMode ? _duplicateTable : _table;
            var next = duplicates ? _duplicateTable : _table;
            var saved = _other;
            _other = (_search.value, _groups.value, current.Q<ScrollView>().scrollOffset);
            _duplicateMode = duplicates;
            _search.SetValueWithoutNotify(saved.Search ?? "");
            _groups.SetValueWithoutNotify(saved.Group ?? _groups.Choices[0]);
            _placeholder.text = duplicates ? "搜索重复资源…" : "搜索资源包或资产…";
            ResourceWorkbenchInteraction.RefreshSearch(_search, _placeholder);
            _bundleTab.EnableInClassList("yl-tab-active", !duplicates);
            _duplicateTab.EnableInClassList("yl-tab-active", duplicates);
            _summary.text = duplicates ? _duplicateSummary : _bundleSummary;
            _summary.tooltip = duplicates ? EstimateHelp : null;
            _locations.style.display = duplicates ? DisplayStyle.None : DisplayStyle.Flex;
            _types.style.display = duplicates ? DisplayStyle.Flex : DisplayStyle.None;
            _selectionBar.style.display = duplicates && _analysis.IsLinked && _analysis.Duplicates.Count != 0
                ? DisplayStyle.Flex : DisplayStyle.None;
            _isOpen = false;
            current.style.display = DisplayStyle.None;
            Filter();
            next.schedule.Execute(() => next.Q<ScrollView>().scrollOffset = saved.Scroll);
        }

        private void FilterDuplicates(string query)
        {
            var filtered = _analysis.Duplicates.Where(item =>
                (_groups.Index == 0 || item.Bundles.Any(bundle => GroupCaption(bundle) == _groups.value)) &&
                (_types.Index == 0 || item.TypeName == _types.value) && (query.Length == 0 ||
                    item.Path.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0));
            var sort = _duplicateTable.sortedColumns.FirstOrDefault();
            var column = sort?.column?.name ?? sort?.columnName ?? "size";
            bool descending = sort == null || sort.direction == SortDirection.Descending;
            var sorted = column switch
            {
                "name" => Order(ShortName),
                "type" => Order(row => row.TypeName),
                "group" => Order(row => GroupCaption(row.Bundles[0])),
                "count" => Order(row => row.Bundles.Count),
                _ => descending ? filtered.OrderBy(row => !row.ExtraBytes.HasValue).ThenByDescending(row => row.ExtraBytes)
                    : filtered.OrderBy(row => !row.ExtraBytes.HasValue).ThenBy(row => row.ExtraBytes)
            };
            _duplicates = sorted.ThenBy(item => item.Path, StringComparer.Ordinal).ToList();
            var empty = _analysis.HasUnresolvedCopies
                ? "重复对象的文件引用不完整，请重新构建后核对。"
                : "报告中没有跨包重复的对象。";
            int index = RestoreSelection(_duplicateTable, _duplicates, _selectedDuplicate, query, _types,
                _analysis.Duplicates.Count == 0 ? empty : "没有符合筛选条件的重复资源。");
            _filtered.text = $"匹配 {_duplicates.Count} 项 · 估算重复 {Estimate(_duplicates)}";
            SelectDuplicate(index < 0 ? null : _duplicates[index]);
            RefreshChecked();

            IOrderedEnumerable<Duplicate> Order<T>(Func<Duplicate, T> key) =>
                descending ? filtered.OrderByDescending(key) : filtered.OrderBy(key);
        }

        private VisualElement MakeCheck()
        {
            var toggle = new Toggle { name = "workbench-analysis-check" };
            toggle.AddToClassList("yl-analysis-check");
            toggle.RegisterValueChangedCallback(evt =>
            {
                if (toggle.userData is Duplicate item)
                {
                    if (evt.newValue)
                    {
                        _checked.Add(item);
                    }
                    else
                    {
                        _checked.Remove(item);
                    }
                    RefreshChecked();
                }
            });
            return toggle;
        }

        private void BindCheck(VisualElement element, int index)
        {
            var item = _duplicates[index];
            element.userData = item;
            var reason = _analysis.ExtractionIssue(item);
            element.tooltip = reason ?? "勾选以提取到分组";
            element.SetEnabled(reason == null);
            ((Toggle)element).SetValueWithoutNotify(_checked.Contains(item));
        }

        private void BuildSelectionBar()
        {
            _selectionBar = Styled(new VisualElement(), "yl-analysis-selection");
            _selectionBar.style.display = DisplayStyle.None;
            _checkAll = Button("全选当前", "yl-secondary", () =>
            {
                ApplyPendingFilter();
                foreach (var item in _duplicates.Where(item => _analysis.ExtractionIssue(item) == null))
                {
                    _checked.Add(item);
                }
                _duplicateTable.RefreshItems();
                RefreshChecked();
            });
            _checkAll.name = "workbench-analysis-all";
            _clearChecked = Button("清空选择", "yl-secondary", () =>
            {
                _checked.Clear();
                _duplicateTable.RefreshItems();
                RefreshChecked();
            });
            _clearChecked.name = "workbench-analysis-none";
            _checkedSummary = Styled(LiteralLabel(""), "yl-analysis-count");
            _checkedSummary.name = "workbench-analysis-selection";
            _extract = Button("提取到分组…", "yl-primary", BeginExtraction);
            _extract.name = "workbench-analysis-extract";
            _extract.SetEnabled(false);
            _selectionBar.Add(_checkAll);
            _selectionBar.Add(_clearChecked);
            _selectionBar.Add(_checkedSummary);
            _selectionBar.Add(_extract);
            _results.Add(_selectionBar);
        }

        private int HiddenSelectionCount => _checked.Count - _duplicates.Count(_checked.Contains);

        private void RefreshChecked()
        {
            var selected = $"已选 {_checked.Count} 项";
            if (_checked.Count == 0)
            {
                var available = _duplicates.Count(item => _analysis.ExtractionIssue(item) == null);
                selected += $" · 当前可提取 {available} 项";
                _checkAll.SetEnabled(available > 0);
            }
            else
            {
                int hidden = HiddenSelectionCount;
                if (hidden > 0)
                {
                    selected += $"（筛选外 {hidden} 项）";
                }
                else if (_checked.Count < _duplicates.Count)
                {
                    selected += $" · 估算 {Estimate(_checked)}";
                }
                _checkAll.SetEnabled(_duplicates.Any(item =>
                    !_checked.Contains(item) && _analysis.ExtractionIssue(item) == null));
            }
            _checkedSummary.text = selected;
            _clearChecked.SetEnabled(_checked.Count > 0);
            _extract.SetEnabled(_checked.Count > 0 && _checked.All(item => _analysis.ExtractionIssue(item) == null));
        }

        private void ShowEligibility(Label hint, Duplicate item)
        {
            // 整份报告的限制只在页首展示，详情仅补充当前资产的限制。
            var issue = _analysis.IsLinked && _analysis.ReadOnlyReason == null ? _analysis.ExtractionIssue(item) : null;
            hint.text = issue ?? "";
            hint.style.display = issue == null ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void SelectDuplicate(Duplicate item)
        {
            _history.Clear();
            _current = null;
            _selectedDuplicate = item;
            _inspect.SetEnabled(item != null);
            _previous.style.display = DisplayStyle.None;
            _detailTitle.text = item == null ? "重复资源详情" : ShortName(item);
            _detailBody.Clear();
            _detailBody.scrollOffset = Vector2.zero;
            if (item == null)
            {
                return;
            }

            var info = Styled(new VisualElement(), "yl-form-row", "yl-analysis-asset-info");
            info.Add(Styled(Wrapped($"{item.TypeName} · {item.Bundles.Count} 个包"), "yl-muted"));
            _detailBody.Add(info);
            if (Exists(item.Guid, item.Path))
            {
                var ping = Button("定位", "yl-secondary", () => PingReportedAsset(item.Guid, item.Path));
                ping.name = "workbench-analysis-locate";
                ping.tooltip = "在项目中定位\n" + item.Path;
                info.Add(Styled(ping, "yl-tool-action"));
            }
            AddPathCopy(info, item.Path);
            var hint = Styled(Wrapped(""), "yl-muted", "yl-form-next");
            hint.name = "workbench-analysis-eligibility";
            ShowEligibility(hint, item);
            _detailBody.Add(hint);
            var group = GroupCaption(item.Bundles[0]);
            bool sameGroup = item.Bundles.All(bundle => GroupCaption(bundle) == group);
            var heading = sameGroup ? $"引用来源 · {group}" : "引用来源";
            _detailBody.Add(Styled(Wrapped(heading), "yl-card-title", "yl-form-section"));
            foreach (var bundle in item.Bundles)
            {
                var sources = item.Sources(bundle);
                var title = sameGroup ? bundle.Caption : $"{GroupCaption(bundle)} / {bundle.Caption}";
                var link = BundleLink(bundle, title, "source-bundle");
                if (sources.Count == 1 && bundle.SingleAssetPath != null && bundle.SingleAssetPath == sources[0].AssetPath)
                {
                    AddAsset(_detailBody, sources[0].Guid, sources[0].AssetPath, link);
                    continue;
                }
                _detailBody.Add(Styled(link, "yl-form-next"));
                if (sources.Count == 0)
                {
                    _detailBody.Add(Styled(Wrapped("报告未列出引用来源。"), "yl-muted"));
                }
                foreach (var source in sources)
                {
                    AddAsset(_detailBody, source.Guid, source.AssetPath);
                }
            }

            var metadata = new Foldout { text = "资产路径与对象明细", value = false };
            _detailBody.Add(metadata);
            Selectable(metadata, item.Path);
            Selectable(metadata, item.Guid);
            metadata.Add(Styled(Wrapped(EstimateHelp), "yl-muted"));
            foreach (var part in item.Objects)
            {
                string sizes = part.ExtraBytes.HasValue
                    ? $"序列化 {ResourceBuildAnalysis.SizeText(part.SerializedSize)} + " +
                        $"流数据 {ResourceBuildAnalysis.SizeText(part.StreamedSize)}"
                    : "对象数据不完整或副本大小不同";
                Selectable(metadata, $"对象 {part.LocalId} · {part.Bundles.Count} 个包\n{sizes}");
            }
        }

        private void ReleaseDuplicates()
        {
            _duplicateTable.selectionChanged -= Selected;
            _duplicateTable.columnSortingChanged -= Filter;
            _duplicateTable.itemsSource = null;
            _checked.Clear();
            _selectedDuplicate = null;
            _duplicateMode = false;
            _duplicates = null;
            _other = default;
            _duplicateTable = null;
            _types = null;
            _selectionBar = null;
            _checkAll = null;
            _clearChecked = null;
            _checkedSummary = null;
            _extract = null;
            _bundleTab = null;
            _duplicateTab = null;
            _summary = null;
        }
    }
}
