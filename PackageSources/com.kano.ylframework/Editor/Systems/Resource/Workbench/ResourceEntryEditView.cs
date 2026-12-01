using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.UIElements;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;

namespace YLFramework.Editor.Resource
{
    /// <summary>编辑草稿和应用预览。操作目标保留 GUID，预览后再由命令验证实际归属。</summary>
    internal sealed class ResourceEntryEditView
    {
        internal enum Operation { Add, Move, Address, Labels, Remove, NewLabel }

        private readonly ResourceEntryEdits.Draft _draft;
        private readonly Operation _operation;
        private readonly Action _applied;
        private readonly VisualElement _messages;
        private readonly ListView _previewList;
        private readonly Button _applyButton;
        private readonly List<ResourceEntryEdits.Row> _entries = new();
        private readonly Dictionary<string, string> _addresses = new(StringComparer.Ordinal);
        private readonly HashSet<string> _addLabels = new(StringComparer.Ordinal);
        private readonly HashSet<string> _removeLabels = new(StringComparer.Ordinal);
        private AddressableAssetGroup _targetGroup;
        private TextField _newLabel;
        private DropdownField _addressMode;
        private TextField _pattern;
        private TextField _replacement;
        private (ResourceEntryEdits.Edit Edit, ResourceEntryEdits.Preview Result) _previewed;

        internal static VisualElement Create(ResourceEntryEdits.Draft draft, Operation operation, int count,
            ResourceWorkbenchQuery.Group[] groups, string[] labels, AddressableAssetGroup target,
            IReadOnlyList<string> skipped, Action applied, Action cancel) =>
            new ResourceEntryEditView(draft, operation, count, groups, labels, target, skipped, applied, cancel).Root;

        private VisualElement Root { get; }

        private ResourceEntryEditView(ResourceEntryEdits.Draft draft, Operation operation, int count,
            ResourceWorkbenchQuery.Group[] groups, string[] labels, AddressableAssetGroup target,
            IReadOnlyList<string> skipped, Action applied, Action cancel)
        {
            _draft = draft;
            _operation = operation;
            _applied = applied;
            Root = Styled(new VisualElement { name = "workbench-edit-preview" }, "yl-card", "yl-entry-edit-dialog");
            Root.Add(Styled(new Label(Title(operation)), "yl-card-title", "yl-entry-edit-title"));

            var scroll = Styled(new ScrollView { name = "workbench-edit-scroll" }, "yl-entry-edit-scroll");
            Root.Add(scroll);
            var body = Styled(new VisualElement(), "yl-entry-edit-content");
            scroll.Add(body);
            if (count > 0)
                body.Add(Styled(Wrapped($"{count} 个资源条目。先查看预览，再应用修改。"), "yl-muted"));

            if (skipped != null)
            {
                foreach (var note in skipped)
                    body.Add(Styled(Wrapped(note), "yl-muted"));
            }

            switch (operation)
            {
                case Operation.Add:
                case Operation.Move:
                    BuildTargetSelector(body, groups, target);
                    break;
                case Operation.Address:
                    BuildAddressForm(body);
                    break;
                case Operation.Labels:
                    BuildLabelForm(body, labels);
                    break;
                case Operation.Remove:
                    body.Add(Wrapped("移除所选条目的 Addressables 登记。项目里的资源文件会保留。"));
                    break;
                case Operation.NewLabel:
                    _newLabel = Watch(new TextField("标签名称"));
                    body.Add(_newLabel);
                    break;
            }

            _messages = new VisualElement { name = "workbench-edit-messages" };
            body.Add(_messages);
            _previewList = new ListView
            {
                name = "workbench-edit-changes",
                fixedItemHeight = 44,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.None,
                makeItem = () => LiteralLabel(""),
                bindItem = (element, index) => ((Label)element).text = (string)_previewList.itemsSource[index],
                unbindItem = (element, _) => ((Label)element).text = ""
            };
            _previewList.style.minHeight = 0;
            _previewList.style.flexShrink = 0;
            _previewList.style.display = DisplayStyle.None;
            body.Add(_previewList);

            var footer = Styled(Toolbar(), "yl-entry-edit-actions");
            footer.name = "workbench-edit-actions";
            var cancelButton = Button("取消", "yl-secondary", cancel);
            cancelButton.name = "workbench-cancel-edit";
            footer.Add(cancelButton);
            var previewButton = Button("查看预览", "yl-secondary", ShowPreview);
            previewButton.name = "workbench-preview-edit";
            footer.Add(previewButton);
            _applyButton = Button(operation == Operation.Remove ? "确认移除" : "应用修改",
                operation == Operation.Remove ? "yl-danger" : "yl-primary", Apply);
            _applyButton.name = "workbench-apply-edit";
            _applyButton.SetEnabled(false);
            footer.Add(_applyButton);
            Root.Add(footer);

            Root.RegisterCallback<AttachToPanelEvent>(_ => Root.schedule.Execute(() =>
                (Root.Q<TextField>() as VisualElement ?? footer.Q<Button>())?.Focus()));
        }

        private static string Title(Operation operation) => operation switch
        {
            Operation.Add => "添加资源条目",
            Operation.Move => "移动到分组",
            Operation.Address => "编辑资源地址",
            Operation.Labels => "编辑条目标签",
            Operation.Remove => "从分组移除",
            Operation.NewLabel => "新建标签",
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

        private void BuildTargetSelector(VisualElement root, ResourceWorkbenchQuery.Group[] groups, AddressableAssetGroup target)
        {
            var names = new List<string> { "请选择目标分组" };
            var duplicates = groups.GroupBy(group => group.Name).Where(group => group.Count() > 1)
                .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
            names.AddRange(groups.Select(group => duplicates.Contains(group.Name) || group.Name == names[0]
                ? $"{group.Name}  [{group.Guid}]" : group.Name));

            var index = Array.FindIndex(groups, item => item.Asset == target);
            _targetGroup = index >= 0 ? groups[index].Asset : null;
            var selector = new DropdownField("目标分组", names, index + 1);
            DisableRichText(selector);
            selector.RegisterValueChangedCallback(_ =>
            {
                _targetGroup = selector.index > 0 ? groups[selector.index - 1].Asset : null;
                InvalidatePreview();
            });
            root.Add(selector);
        }

        private void BuildAddressForm(VisualElement root)
        {
            var current = _draft.Preview(new ResourceEntryEdits.Edit());
            _entries.AddRange(current.Rows);
            foreach (var row in _entries)
                _addresses.Add(row.Guid, row.OldAddress ?? "");

            if (_entries.Count == 0)
                return;

            var list = new ListView
            {
                name = "workbench-edit-address-list",
                fixedItemHeight = 30,
                itemsSource = _entries,
                selectionType = SelectionType.None,
                makeItem = () =>
                {
                    var field = new TextField();
                    DisableRichText(field);
                    field.RegisterValueChangedCallback(change =>
                    {
                        if (field.userData is string guid)
                        {
                            _addresses[guid] = change.newValue;
                            InvalidatePreview();
                        }
                    });
                    return field;
                },
                bindItem = (element, index) =>
                {
                    var row = _entries[index];
                    var field = (TextField)element;
                    field.userData = row.Guid;
                    var filename = System.IO.Path.GetFileName(row.Path);
                    field.label = string.IsNullOrEmpty(filename) ? row.Guid : filename;
                    field.tooltip = row.Path;
                    field.SetValueWithoutNotify(_addresses[row.Guid]);
                },
                unbindItem = (element, _) =>
                {
                    var field = (TextField)element;
                    field.userData = null;
                    field.label = "";
                    field.tooltip = "";
                    field.SetValueWithoutNotify("");
                }
            };
            list.style.height = Mathf.Min(_entries.Count * 30 + 4, 154);
            list.style.flexShrink = 0;

            if (_entries.Count > 1)
            {
                _addressMode = new DropdownField("修改方式", new List<string> { "逐项编辑", "添加前缀", "替换文字" }, 0);
                _pattern = Watch(new TextField("地址前缀"));
                _replacement = Watch(new TextField("替换为"));
                _pattern.style.display = DisplayStyle.None;
                _replacement.style.display = DisplayStyle.None;
                _addressMode.RegisterValueChangedCallback(_ =>
                {
                    list.style.display = _addressMode.index == 0 ? DisplayStyle.Flex : DisplayStyle.None;
                    _pattern.style.display = _addressMode.index == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                    _pattern.label = _addressMode.index == 1 ? "地址前缀" : "查找文字";
                    _replacement.style.display = _addressMode.index == 2 ? DisplayStyle.Flex : DisplayStyle.None;
                    InvalidatePreview();
                });
                root.Add(_addressMode);
                root.Add(_pattern);
                root.Add(_replacement);
            }
            root.Add(list);
        }

        private void BuildLabelForm(VisualElement root, string[] labels)
        {
            if (labels.Length == 0)
                root.Add(Styled(Wrapped("当前没有已登记的标签。可以直接创建标签并应用到所选条目。"), "yl-muted"));

            var list = new ListView
            {
                name = "workbench-edit-label-list",
                fixedItemHeight = 28,
                itemsSource = labels,
                selectionType = SelectionType.None,
                makeItem = MakeLabelRow,
                bindItem = (element, index) =>
                {
                    var row = (LabelRow)element;
                    var label = labels[index];
                    row.userData = label;
                    row.Caption.text = label;
                    row.Caption.tooltip = label;
                    row.AddToggle.SetValueWithoutNotify(_addLabels.Contains(label));
                    row.RemoveToggle.SetValueWithoutNotify(_removeLabels.Contains(label));
                },
                unbindItem = (element, _) =>
                {
                    var row = (LabelRow)element;
                    row.userData = null;
                    row.Caption.text = "";
                    row.Caption.tooltip = "";
                    row.AddToggle.SetValueWithoutNotify(false);
                    row.RemoveToggle.SetValueWithoutNotify(false);
                }
            };
            list.style.height = Mathf.Min(labels.Length * 28 + 4, 148);
            list.style.flexShrink = 0;
            if (labels.Length > 0)
                root.Add(list);
            _newLabel = Watch(new TextField("新建并添加标签"));
            root.Add(_newLabel);
        }

        private VisualElement MakeLabelRow()
        {
            var row = new LabelRow();
            row.AddToggle.RegisterValueChangedCallback(change =>
            {
                if (row.userData is string label)
                {
                    if (change.newValue)
                    {
                        _addLabels.Add(label);
                        _removeLabels.Remove(label);
                        row.RemoveToggle.SetValueWithoutNotify(false);
                    }
                    else
                    {
                        _addLabels.Remove(label);
                    }

                    InvalidatePreview();
                }
            });
            row.RemoveToggle.RegisterValueChangedCallback(change =>
            {
                if (row.userData is string label)
                {
                    if (change.newValue)
                    {
                        _removeLabels.Add(label);
                        _addLabels.Remove(label);
                        row.AddToggle.SetValueWithoutNotify(false);
                    }
                    else
                    {
                        _removeLabels.Remove(label);
                    }

                    InvalidatePreview();
                }
            });
            return row;
        }

        private sealed class LabelRow : VisualElement
        {
            internal readonly Label Caption = Styled(LiteralLabel(""), "yl-form-label");
            internal readonly Toggle AddToggle = new("添加");
            internal readonly Toggle RemoveToggle = new("移除");

            internal LabelRow()
            {
                style.flexDirection = FlexDirection.Row;
                Caption.style.flexGrow = 1;
                Caption.style.minWidth = 0;
                AddToggle.style.width = 66;
                RemoveToggle.style.width = 66;
                hierarchy.Add(Caption);
                hierarchy.Add(AddToggle);
                hierarchy.Add(RemoveToggle);
            }
        }

        private TextField Watch(TextField field)
        {
            DisableRichText(field);
            field.RegisterValueChangedCallback(_ => InvalidatePreview());
            return field;
        }

        private void InvalidatePreview()
        {
            _previewed = default;
            _applyButton.SetEnabled(false);
            _messages.Clear();
            _previewList.style.display = DisplayStyle.None;
        }

        private ResourceEntryEdits.Edit BuildEdit()
        {
            switch (_operation)
            {
                case Operation.Add:
                case Operation.Move:
                    if (!_targetGroup)
                        throw new InvalidOperationException("请选择目标分组。");
                    return new ResourceEntryEdits.Edit { TargetGroup = _targetGroup };
                case Operation.Address:
                    return new ResourceEntryEdits.Edit { Addresses = ReadAddresses() };
                case Operation.Labels:
                    var newLabel = string.IsNullOrEmpty(_newLabel.value) ? null : _newLabel.value;
                    return new ResourceEntryEdits.Edit
                    {
                        AddLabels = newLabel == null ? _addLabels.ToArray() : _addLabels.Append(newLabel).Distinct(StringComparer.Ordinal).ToArray(),
                        RemoveLabels = _removeLabels.ToArray(),
                        NewLabel = newLabel
                    };
                case Operation.Remove:
                    return new ResourceEntryEdits.Edit { Remove = true };
                case Operation.NewLabel:
                    return new ResourceEntryEdits.Edit { NewLabel = _newLabel.value ?? "" };
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        private IReadOnlyDictionary<string, string> ReadAddresses()
        {
            var mode = _addressMode?.index ?? 0;
            if (mode == 0)
                return new Dictionary<string, string>(_addresses, StringComparer.Ordinal);

            var pattern = _pattern.value ?? "";
            if (pattern.Length == 0)
                throw new InvalidOperationException(mode == 1 ? "请输入要添加的前缀。" : "请输入要替换的文字。");
            return _entries.ToDictionary(row => row.Guid, row => mode == 1
                ? pattern + row.OldAddress : (row.OldAddress ?? "").Replace(pattern, _replacement.value ?? ""), StringComparer.Ordinal);
        }

        private void ShowPreview()
        {
            InvalidatePreview();
            try
            {
                var edit = BuildEdit();
                var preview = _draft.Preview(edit);
                foreach (var error in preview.Errors.Distinct())
                    _messages.Add(Styled(Wrapped(error), "yl-error"));

                var rows = preview.Rows.Select(FormatRow).ToList();
                _previewList.itemsSource = rows;
                _previewList.style.height = Mathf.Min(rows.Count * 44 + 4, 190);
                _previewList.style.display = rows.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;

                if (preview.NewLabel != null)
                    _messages.Add(Wrapped($"新建标签“{preview.NewLabel}”。"));
                if (preview.Errors.Count > 0)
                    return;
                var changed = preview.Rows.Count(row => row.Changed);
                if (changed == 0 && preview.NewLabel == null)
                {
                    _messages.Add(Styled(Wrapped("没有需要应用的修改。"), "yl-muted"));
                    return;
                }

                if (changed > 0)
                    _messages.Add(Wrapped($"将更新 {changed} 个条目。"));
                _previewed = (edit, preview);
                _applyButton.SetEnabled(true);
            }
            catch (InvalidOperationException error)
            {
                _messages.Add(Styled(Wrapped(error.Message), "yl-error"));
            }
        }

        private void Apply()
        {
            if (_previewed.Result == null)
                return;
            try
            {
                _draft.Apply(_previewed.Edit, _previewed.Result);
            }
            catch (InvalidOperationException error)
            {
                _previewed = default;
                _applyButton.SetEnabled(false);
                _messages.Add(Styled(Wrapped(error.Message), "yl-error"));
                return;
            }

            _applied();
        }

        private static string FormatRow(ResourceEntryEdits.Row row)
        {
            var path = string.IsNullOrEmpty(row.Path) ? row.Guid : row.Path;
            if (!row.Changed)
                return $"{path}\n无变化";
            var parts = new List<string>();
            if (row.OldGroup != row.NewGroup)
                parts.Add($"{GroupName(row.OldGroup)} → {GroupName(row.NewGroup)}");
            if (row.OldAddress != row.NewAddress)
                parts.Add($"{row.OldAddress ?? "无地址"} → {row.NewAddress ?? "无地址"}");
            var added = row.NewLabels.Except(row.OldLabels, StringComparer.Ordinal).ToArray();
            var removed = row.OldLabels.Except(row.NewLabels, StringComparer.Ordinal).ToArray();
            if (added.Length > 0)
                parts.Add("添加 " + string.Join("、", added));
            if (removed.Length > 0)
                parts.Add("移除 " + string.Join("、", removed));
            return path + "\n" + string.Join("   ·   ", parts);
        }

        private static string GroupName(AddressableAssetGroup group) =>
            group ? ResourceAddressablesAuthoring.ReadGroupIdentity(group).Name : "未登记";

        private static Label Wrapped(string text)
        {
            var label = LiteralLabel(text);
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }
    }
}
