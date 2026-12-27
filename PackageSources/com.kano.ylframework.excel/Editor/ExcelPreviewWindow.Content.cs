using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using static YLFramework.Integrations.Excel.Editor.ExcelWindowUI;
using Filter = YLFramework.Integrations.Excel.Editor.ExcelPreviewSelection.Filter;

namespace YLFramework.Integrations.Excel.Editor
{
    public sealed partial class ExcelPreviewWindow
    {
        private VisualElement _filtersBar;
        private VisualElement _panes;
        private VisualElement _listPane;
        private VisualElement _searchBar;
        private Label _matchCount;
        private Label _errorCount;
        private Label _empty;
        private Label _status;
        private Button _changePane;
        private Button _cancel;
        private Button _apply;
        private ListView _list;
        private ScrollView _details;
        private bool _compact;

        private static GUIContent CreatePathContent(string path) =>
            string.IsNullOrEmpty(path) ? null : new GUIContent(Path.GetFileName(path), path);

        private void CreateGUI()
        {
            _list = null;
            var root = rootVisualElement;
            if (!Apply(root))
            {
                return;
            }
            if (_plan == null)
            {
                root.Add(new HelpBox("预览已失效。请从原入口重新生成预览。", HelpBoxMessageType.Info));
                AddButton(root, "preview-close", "关闭", Close);
                return;
            }

            var header = AddRegion(root, "preview-header");
            AddContext(header, "preview-source", "来源工作簿", _source);
            AddContext(header, "preview-target", "目标配表", _target);
            var totals = AddRegion(header, "excel-row", "preview-counts");
            AddLabel(totals, null, "整批");
            AddLabel(totals, null, $"新增 {_selection.AddCount}");
            AddLabel(totals, null, $"更新 {_selection.UpdateCount}");
            var deletes = AddLabel(totals, "preview-summary", $"删除 {_selection.DeleteCount}");
            deletes.EnableInClassList("yl-warning", _selection.DeleteCount > 0);
            _errorCount = AddLabel(totals, "preview-errors", "");
            var tools = AddRegion(root, "excel-row", "preview-tools");
            _filtersBar = AddTabs(tools, "preview-filter", _filters, index => SetFilter((Filter)index));
            _changePane = AddButton(tools, "preview-switch", "查看详情", () => ShowDetails(!_showDetails));

            _panes = AddRegion(root, "excel-fill", "preview-panes");
            _listPane = AddRegion(_panes, "preview-list-pane");
            _searchBar = AddRegion(_listPane, "excel-row", "preview-search-bar");
            var search = YLEditorSearch.Add(_searchBar, "preview-search",
                _selection.HasNames ? "搜索名称或键" : "搜索键", _selection.Search);
            search.tooltip = _selection.HasNames ? "按变更前后的名称或键筛选。没有名称的条目按键查找。" : "按键筛选，如 ID、行键或输出路径。";
            search.RegisterValueChangedCallback(evt =>
            {
                _selection.Search = evt.newValue ?? "";
                SetFilter(_selection.Current);
            });
            _matchCount = AddLabel(_searchBar, "preview-match-count", "", "excel-muted");
            _list = new ListView
            {
                name = "preview-list",
                fixedItemHeight = 30,
                selectionType = SelectionType.Single,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
                makeItem = () => new ChangeRow(),
                bindItem = BindRow
            };
            _list.AddToClassList("excel-fill");
            YLEditorInteraction.BindCollection(_list);
            _listPane.Add(_list);
            _empty = AddLabel(_listPane, "preview-empty", "", "excel-muted");
            _list.selectionChanged += _ => SelectCurrent();
            _list.itemsChosen += _ => ShowDetails(true);
            _list.RegisterCallback<ClickEvent>(evt =>
            {
                int index = _list.selectedIndex;
                if (evt.button == 0 && index >= 0 && _list.GetRootElementForIndex(index)?.worldBound.Contains(evt.position) == true)
                {
                    ShowDetails(true);
                }
            });

            _details = new ScrollView { name = "preview-details" };
            _details.AddToClassList("excel-scroll");
            _panes.Add(_details);
            _compact = position.width < WideWidthPoints;
            _panes.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                bool compact = evt.newRect.width < WideWidthPoints;
                if (_compact != compact)
                {
                    _compact = compact;
                    UpdatePanes();
                }
            });

            var footer = AddRegion(root, "excel-footer");
            _status = AddLabel(footer, "preview-status", "", "excel-cut");
            _status.AddToClassList("excel-fill");
            YLEditorInteraction.ShowClippedText(_status, _status);
            _cancel = AddButton(footer, "preview-close", "取消", Close);
            _apply = AddButton(footer, "preview-apply", "应用全部变更…", ConfirmApply, "yl-primary");
            RefreshFilter(_selection.Current);
        }

        private static void AddContext(VisualElement header, string name, string caption, GUIContent path)
        {
            if (path == null)
            {
                return;
            }
            var row = AddRegion(header, "excel-row");
            AddLabel(row, null, caption, "excel-muted").AddToClassList("preview-context-caption");
            var value = AddLabel(row, name, path.tooltip, "excel-cut");
            value.AddToClassList("excel-fill");
            value.tooltip = path.tooltip;
            value.style.unityTextOverflowPosition = TextOverflowPosition.Middle;
            value.selection.isSelectable = true;
        }

        private void SetFilter(Filter filter)
        {
            _showDetails = false;
            _showRawError = false;
            RefreshFilter(filter);
        }

        private void RefreshFilter(Filter filter)
        {
            int row = _selection.SetFilter(filter, ErrorCount);
            if (_list == null)
            {
                return;
            }

            SelectTab(_filtersBar, (int)filter);
            _errorCount.text = $"错误 {ErrorCount}";
            _errorCount.EnableInClassList("yl-error", ErrorCount > 0);
            _status.text = StatusText;
            _cancel.text = _plan.Result == ExcelCommitResult.Pending ? "取消" : "关闭";
            _apply.SetEnabled(_plan.CanCommit);
            _apply.tooltip = _plan.CanCommit ? "包括当前筛选未显示的条目。" : StatusText;
            _status.EnableInClassList("yl-error", ErrorCount > 0);

            // 全量视图直接借用只读变更表。分类使用已有索引，错误列表包含可能的暂存清理错误。
            _list.SetSelectionWithoutNotify(System.Array.Empty<int>());
            _list.itemsSource = filter == Filter.Errors
                ? Enumerable.Range(0, ErrorCount).ToArray()
                : (IList)_selection.FilteredChanges ?? (IList)_changes;
            _searchBar.style.display = filter == Filter.Errors ? DisplayStyle.None : DisplayStyle.Flex;
            _matchCount.text = $"{_list.itemsSource.Count} 项";
            _list.style.display = row < 0 ? DisplayStyle.None : DisplayStyle.Flex;
            _empty.text = EmptyListMessage;
            _empty.style.display = row < 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _changePane.SetEnabled(row >= 0);
            if (row >= 0)
            {
                _list.SetSelectionWithoutNotify(new[] { row });
                _list.ScrollToItem(row);
            }
            UpdatePanes();
            RefreshDetails();
        }

        private void BindRow(VisualElement element, int row)
        {
            bool error = _selection.Current == Filter.Errors;
            int index = _selection.FilteredChanges?[row] ?? row;
            var item = (ChangeRow)element;
            if (error)
            {
                item.Bind($"错误 {index + 1}", GetErrorSummary(index), null);
            }
            else
            {
                var change = _changes[index];
                item.Bind(ChangeLabel(change.Kind), change.Key, change.Kind, _selection.RowName(index));
            }
        }

        private void SelectCurrent()
        {
            int row = _list.selectedIndex;
            if (row < 0 || row >= _list.itemsSource.Count)
            {
                return;
            }
            int index = _selection.FilteredChanges?[row] ?? row;
            if (_selection.SelectRow(index, _selection.Current == Filter.Errors))
            {
                _showRawError = false;
                RefreshDetails();
            }
        }

        private void ShowDetails(bool show)
        {
            _showDetails = show;
            if (_list == null)
            {
                return;
            }
            UpdatePanes();
            if (_compact && !show)
            {
                _list.Focus();
                _list.ScrollToItem(_list.selectedIndex);
            }
        }

        private void UpdatePanes()
        {
            _panes.EnableInClassList("preview-compact", _compact);
            _changePane.style.display = _compact ? DisplayStyle.Flex : DisplayStyle.None;
            _changePane.text = _showDetails ? "返回列表" : "查看详情";
            _listPane.style.display = !_compact || !_showDetails ? DisplayStyle.Flex : DisplayStyle.None;
            _details.style.display = !_compact || _showDetails ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private string EmptyListMessage => _selection.Current switch
        {
            Filter.Errors => "没有错误。",
            _ when !string.IsNullOrWhiteSpace(_selection.Search) => "没有匹配项，请清除搜索或切换分类。",
            Filter.All => "没有条目差异。",
            _ => "没有此类变更。"
        };

        private static string ChangeLabel(ExcelChangeKind kind) => kind switch
        {
            ExcelChangeKind.Add => "新增",
            ExcelChangeKind.Update => "更新",
            ExcelChangeKind.Delete => "删除",
            _ => kind.ToString()
        };

        private void RefreshDetails()
        {
            _details.Clear();
            _details.scrollOffset = Vector2.zero;
            if (_list.selectedIndex < 0)
            {
                AddLabel(_details, null, EmptyListMessage, "excel-muted");
                return;
            }
            if (_selection.Current == Filter.Errors)
            {
                AddErrorDetails(_selection.SelectedError);
                return;
            }

            var change = _changes[_selection.SelectedChange];
            AddLabel(_details, "preview-heading", $"{ChangeLabel(change.Kind)}  ·  {change.Key}", "preview-title");
            VisualElement original = _details;
            if (change.Kind == ExcelChangeKind.Update)
            {
                var differences = ExcelPreviewText.CompareFields(change, ExcerptCharacterLimit, out string fallback);
                if (differences.Count > 0)
                {
                    var table = AddRegion(_details, "preview-table", "preview-differences");
                    AddDifferenceRow(table, "字段", "修改前", "修改后").AddToClassList("preview-table-header");
                    foreach (var difference in differences)
                    {
                        AddDifferenceRow(table, difference.Field, difference.Before, difference.After);
                    }
                    original = new Foldout { name = "preview-original", text = "查看完整数据", value = false };
                    _details.Add(original);
                }
                else
                {
                    AddLabel(_details, "preview-fallback", fallback, "yl-warning");
                }
            }

            if (change.Before != null)
            {
                AddExcerpt(original, "preview-before", "变更前", change.Before);
            }
            if (change.After != null)
            {
                AddExcerpt(original, "preview-after", "变更后", change.After);
            }
        }

        private static VisualElement AddDifferenceRow(VisualElement parent, string field, string before, string after)
        {
            var row = AddRegion(parent, "preview-table-row");
            AddLabel(row, null, field, "preview-field").selection.isSelectable = true;
            AddLabel(row, null, before, "preview-previous").selection.isSelectable = true;
            AddLabel(row, null, after, "preview-next").selection.isSelectable = true;
            return row;
        }

        private string GetError(int index) => (index < _errors.Count ? _errors[index] : _applyError) ?? string.Empty;

        private string GetErrorSummary(int index) =>
            _plan.GetErrorSummary(index) ?? ExcelPreviewText.ErrorSummary(GetError(index), _source);

        private void AddErrorDetails(int index)
        {
            string title = _plan.Result == ExcelCommitResult.Pending ? "导入检查失败" : StatusText;
            AddLabel(_details, "preview-heading", title, "preview-title");
            _details.Add(new HelpBox(GetErrorSummary(index), HelpBoxMessageType.Error));
            string error = GetError(index);
            if (error.Length > 0)
            {
                var raw = new Foldout { name = "preview-error", text = "错误详情", value = _showRawError };
                raw.RegisterValueChangedCallback(evt => _showRawError = evt.newValue);
                _details.Add(raw);
                AddExcerpt(raw, "preview-raw", "原始错误", error);
            }
        }

        private static void AddExcerpt(VisualElement parent, string name, string title, string text)
        {
            var row = AddRegion(parent, "excel-row");
            AddLabel(row, null, title, "excel-muted").AddToClassList("excel-fill");
            AddButton(row, name + "-copy", "复制全文", () => YLEditorFeedback.CopyToClipboard(row, text, "已复制全文"));
            var (excerpt, limited) = ExcelPreviewText.CreateExcerpt(text, ExcerptCharacterLimit, ExcerptLineLimit);
            if (limited)
            {
                AddLabel(parent, null, "预览已截取，可复制查看全文。", "excel-muted");
            }
            var label = AddLabel(parent, name, excerpt, "excel-code");
            label.selection.isSelectable = true;
        }

        private sealed class ChangeRow : VisualElement
        {
            private readonly Label _kind;
            private readonly Label _key;
            private readonly Label _name;

            internal ChangeRow()
            {
                AddToClassList("preview-change");
                _kind = AddLabel(this, "preview-kind", "", "preview-kind");
                _key = AddLabel(this, "preview-key", "", "excel-cut");
                _key.AddToClassList("excel-fill");
                YLEditorInteraction.ShowClippedText(_key, _key);
                _name = AddLabel(this, "preview-name", "", "excel-cut");
                _name.AddToClassList("excel-muted");
                YLEditorInteraction.ShowClippedText(_name, _name);
            }

            internal void Bind(string caption, string key, ExcelChangeKind? kind, string displayName = null)
            {
                _kind.text = caption;
                _kind.EnableInClassList("preview-danger", kind is null or ExcelChangeKind.Delete);
                _kind.EnableInClassList("preview-add", kind == ExcelChangeKind.Add);
                _kind.EnableInClassList("preview-update", kind == ExcelChangeKind.Update);
                _key.text = key;
                _name.text = displayName;
                _name.style.display = string.IsNullOrWhiteSpace(displayName) || key == displayName
                    ? DisplayStyle.None : DisplayStyle.Flex;
            }
        }
    }
}
