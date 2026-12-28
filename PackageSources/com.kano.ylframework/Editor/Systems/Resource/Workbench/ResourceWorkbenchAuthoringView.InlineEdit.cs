using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using static YLFramework.Editor.Resource.ResourceWorkbenchFocus;

namespace YLFramework.Editor.Resource
{
    internal sealed partial class ResourceWorkbenchAuthoringView
    {
        private sealed class SingleEntryDetail
        {
            internal ResourceWorkbenchQuery.Row Row;
            internal Image Icon;
            internal Label Heading;
            internal Button Group;
            internal Button Locate;
            internal Label Path;
            internal Label Type;
            internal Label LabelCount;
            internal Label NoLabels;
            internal ScrollView LabelScroll;
            internal VisualElement LabelOptions;
            internal readonly Dictionary<string, Button> Chips = new(StringComparer.Ordinal);
            internal VisualElement AddressEditor;
            internal Label AddressState;
            internal bool? LastAddressApplied;
            internal TextField AddressInput;
            internal Button ApplyAddress;
            internal VisualElement AddressConflict;
            internal string BaselineAddress;
            internal InlineAddressDraft? AddressSelection;
            internal Button CopyAddress;
            internal Button CopyConstant;
            internal VisualElement Actions;
            internal Label SourceNote;
            internal bool CanEdit;
            internal bool CanMove;
            internal string FolderAction;
            internal string SourceAddress;
        }

        internal readonly struct InlineAddressDraft
        {
            internal readonly string BaselineAddress;
            internal readonly string Value;
            internal readonly int CursorIndex;
            internal readonly int SelectIndex;

            internal InlineAddressDraft(string baselineAddress, TextField field)
            {
                BaselineAddress = baselineAddress;
                Value = field.value;
                CursorIndex = field.cursorIndex;
                SelectIndex = field.selectIndex;
            }
        }

        private void ResetSingleEntryDetail()
        {
            if (_singleEntryDetail is not { } detail)
            {
                return;
            }
            var identity = detail.Row.Identity;
            if (_selection.Contains(identity) && detail.AddressInput.value != detail.BaselineAddress &&
                _query.ContainsIdentity(identity.Group, identity.Guid, identity.Source))
            {
                var input = detail.AddressInput;
                var focused = Root.focusController?.focusedElement as VisualElement;
                _state.AddressDrafts[identity] = !IsInside(input, focused) &&
                    detail.AddressSelection is { } selection && selection.Value == input.value
                        ? selection
                        : new InlineAddressDraft(detail.BaselineAddress, input);
            }
            _focusInlineControl?.Pause();
            _restoreAddressSelection?.Pause();
            _addressBeforeWindowSwitch = null;
            _singleEntryDetail = null;
            _inlineLabelDraft = null;
            _detailContent.Clear();
        }

        private void RefreshSingleEntryDetail(ResourceWorkbenchQuery.Row row, bool canEdit, bool canEditAssets, bool canMove)
        {
            if (_singleEntryDetail?.Row.Identity != row.Identity)
            {
                ResetSingleEntryDetail();
                _detailContent.Clear();
                _singleEntryDetail = CreateSingleEntryDetail(row);
            }

            var detail = _singleEntryDetail;
            var previous = detail.Row;
            detail.Row = row;
            if (previous == null || previous.Path != row.Path || previous.IsMissingAsset != row.IsMissingAsset)
            {
                detail.Icon.image = GetAssetIcon(row);
            }
            detail.Heading.text = row.Address ?? "未设置地址";
            detail.Group.text = row.Group.Name;
            detail.Locate.style.display = string.IsNullOrEmpty(row.Path) ? DisplayStyle.None : DisplayStyle.Flex;
            detail.CopyAddress.SetEnabled(!string.IsNullOrEmpty(row.Address));
            detail.CopyConstant.userData = row;
            detail.Path.text = string.IsNullOrEmpty(row.Path) ? "未找到资产" : row.Path;
            detail.Type.text = row.Type;
            detail.LabelCount.text = $"已选 {row.Labels.Length}";
            UpdateInlineLabels(detail, canEditAssets);
            detail.AddressEditor.style.display = canEditAssets ? DisplayStyle.Flex : DisplayStyle.None;
            detail.AddressEditor.SetEnabled(canEditAssets);
            // 没有本地编辑时跟随登记值。保留草稿的同时保留原地址，才能在外部修改后提示冲突。
            if (detail.AddressInput.value == detail.BaselineAddress)
            {
                if (previous?.Address != row.Address)
                {
                    detail.LastAddressApplied = null;
                }
                AcceptRegisteredAddress(detail, row.Address);
            }
            UpdateInlineAddressState(detail);

            string folderAction = _filter.Length != 0 ? "查看全部成员" :
                _expanded.Contains((row.Group.Asset, row.AssetGuid)) ? "折叠继承条目" : "展开继承条目";
            var source = row.IsInherited ? _query.ReadSource(row) : null;
            if (previous == null || previous.Path != row.Path || previous.IsContainer != row.IsContainer ||
                previous.Address != row.Address || detail.CanEdit != canEdit || detail.CanMove != canMove ||
                detail.FolderAction != folderAction || detail.SourceAddress != source?.Address)
            {
                detail.CanEdit = canEdit;
                detail.CanMove = canMove;
                detail.FolderAction = folderAction;
                detail.SourceAddress = source?.Address;
                detail.Actions.Clear();
                if (ResourceAtlasCreateView.CanOpenSourcesInInspector(row.Path))
                {
                    var atlas = Button("编辑图集来源", "yl-secondary",
                        () => ResourceAtlasCreateView.OpenSourcesInInspector(detail.Row.Path));
                    atlas.name = "workbench-edit-atlas-sources";
                    detail.Actions.Add(atlas);
                }
                if (row.IsInherited)
                {
                    string kind = source?.IsCollection == true ? "官方集合" : "文件夹";
                    detail.SourceNote.text = $"此条目继承自{kind}：{source?.Address ?? row.SourceGuid}";
                    detail.Actions.Add(Button("定位来源" + kind, "yl-secondary", () => FocusEntry(row.Group.Guid, row.SourceGuid)));
                }
                if (row.IsContainer && !row.IsInherited)
                {
                    detail.Actions.Add(Button(folderAction, "yl-secondary", () => ToggleFolder(row)));
                }
                AddOwnershipActions(detail.Actions, canEdit, canMove);
            }
            RefreshConstantAction();
        }

        private SingleEntryDetail CreateSingleEntryDetail(ResourceWorkbenchQuery.Row row)
        {
            var detail = new SingleEntryDetail();
            var card = Styled(new VisualElement(), "yl-card");
            var heading = Styled(new VisualElement(), "yl-entry-heading");
            detail.Icon = Styled(new Image { pickingMode = PickingMode.Ignore }, "yl-detail-icon");
            heading.Add(detail.Icon);
            var headingCopy = Styled(new VisualElement(), "yl-entry-heading-copy");
            detail.Heading = Styled(LiteralLabel(""), "yl-entry-heading-address");
            detail.Group = Button("", "yl-group-badge", () => ShowGroupDetails(detail.Row.Group.Asset));
            YLEditorIcon.Trailing(detail.Group, "chevron-right");
            detail.Group.name = "workbench-detail-group";
            detail.Group.tooltip = "返回分组设置";
            YLEditorInteraction.ShowClippedText(detail.Group, detail.Group);
            headingCopy.Add(detail.Heading);
            headingCopy.Add(detail.Group);
            heading.Add(headingCopy);
            detail.Locate = Button("定位", "yl-secondary", () => PingAsset(detail.Row));
            detail.Locate.name = "workbench-detail-locate";
            detail.Locate.tooltip = "在项目中定位";
            detail.Locate.AddToClassList("yl-tool-action");
            detail.Locate.AddToClassList("yl-detail-locate");
            heading.Add(detail.Locate);
            card.Add(heading);

            var metadata = Styled(new VisualElement { name = "workbench-detail-metadata" }, "yl-entry-metadata");
            detail.Path = LiteralLabel("");
            detail.Path.selection.isSelectable = true;
            detail.Type = LiteralLabel("");
            AddMetadata(metadata, "路径", detail.Path);
            AddMetadata(metadata, "类型", detail.Type);
            var guid = LiteralLabel(string.IsNullOrEmpty(row.AssetGuid) ? "—" : row.AssetGuid);
            guid.selection.isSelectable = true;
            AddMetadata(metadata, "GUID", Styled(guid, "yl-metadata-guid"));
            detail.LabelScroll = Styled(new ScrollView
            {
                name = "workbench-inline-label-scroll",
                verticalScrollerVisibility = ScrollerVisibility.Auto,
                horizontalScrollerVisibility = ScrollerVisibility.Hidden
            }, "yl-entry-label-scroll");
            detail.LabelOptions = Styled(new VisualElement { name = "workbench-inline-labels" }, "yl-entry-label-chips");
            detail.LabelScroll.Add(detail.LabelOptions);
            var labels = new VisualElement();
            detail.LabelCount = Styled(new Label { name = "workbench-inline-label-count" }, "yl-inline-label-count");
            detail.NoLabels = LiteralLabel("—");
            labels.Add(detail.LabelCount);
            labels.Add(detail.NoLabels);
            labels.Add(detail.LabelScroll);
            AddMetadata(metadata, "标签", labels);
            card.Add(metadata);

            _inlineLabelDraft = CreateInlineLabelDraft();
            detail.LabelOptions.Add(_inlineLabelDraft.Add);
            detail.LabelOptions.Add(_inlineLabelDraft.Input);
            card.Add(CreateInlineAddressEditor(detail, row.Address));
            var copy = Styled(Toolbar(), "yl-detail-copy");
            copy.name = "workbench-detail-copy";
            detail.CopyAddress = Button("复制地址", "yl-secondary", () => CopyAddresses(new[] { detail.Row }));
            detail.CopyAddress.name = "workbench-copy-address";
            detail.CopyAddress.tooltip = "复制已登记的地址";
            detail.CopyAddress.AddToClassList("yl-tool-action");
            copy.Add(detail.CopyAddress);
            detail.CopyConstant = Button("复制常量名", "yl-secondary", () => CopyConstants(new[] { detail.Row }));
            detail.CopyConstant.name = "workbench-copy-constant";
            detail.CopyConstant.AddToClassList("yl-tool-action");
            copy.Add(detail.CopyConstant);
            card.Add(copy);

            detail.SourceNote = Styled(Wrapped(""), "yl-muted");
            detail.SourceNote.style.display = row.IsInherited ? DisplayStyle.Flex : DisplayStyle.None;
            card.Add(detail.SourceNote);
            detail.Actions = CreateDetailActions();
            card.Add(detail.Actions);
            _detailContent.Add(card);
            if (_state.AddressDrafts.Remove(row.Identity, out var draft))
            {
                RestoreAddressDraft(detail, draft);
            }
            return detail;
        }

        private void RestoreAddressDraft(SingleEntryDetail detail, InlineAddressDraft draft)
        {
            detail.BaselineAddress = draft.BaselineAddress;
            detail.AddressInput.SetValueWithoutNotify(draft.Value);
            detail.AddressSelection = draft;
            RestoreAddressSelection(detail, draft, hasFocus: false);
        }

        private void RestoreAddressSelection(SingleEntryDetail detail, InlineAddressDraft selection, bool hasFocus,
            bool deferUntilLayout = false)
        {
            var input = detail.AddressInput;
            if (!deferUntilLayout)
            {
                input.SelectRange(selection.CursorIndex, selection.SelectIndex);
            }
            // Unity 2022 在文本控件首次布局时初始化编辑器的选区。
            _restoreAddressSelection?.Pause();
            _restoreAddressSelection = Root.schedule.Execute(() =>
                _restoreAddressSelection = Root.schedule.Execute(RestoreAfterLayout));

            void RestoreAfterLayout()
            {
                if (!_isDetailsWindowUnfocused && _singleEntryDetail == detail && input.panel != null &&
                    input.value == selection.Value && detail.BaselineAddress == selection.BaselineAddress &&
                    IsInside(input, Root.focusController?.focusedElement as VisualElement) == hasFocus)
                {
                    input.SelectRange(selection.CursorIndex, selection.SelectIndex);
                }
            }
        }

        private VisualElement CreateInlineAddressEditor(SingleEntryDetail detail, string address)
        {
            var editor = Styled(new VisualElement { name = "workbench-inline-address-editor" }, "yl-inline-address-editor");
            detail.AddressEditor = editor;
            detail.AddressState = Styled(LiteralLabel("地址"), "yl-inline-address-title");
            detail.AddressState.name = "workbench-inline-address-state";
            editor.Add(detail.AddressState);
            var line = Styled(new VisualElement(), "yl-form-row", "yl-inline-address");
            var field = Styled(new TextField { name = "workbench-inline-address" }, "yl-form-field");
            detail.AddressInput = field;
            AcceptRegisteredAddress(detail, address);
            var apply = Button("应用", "yl-primary", Apply);
            apply.name = "workbench-apply-address";
            detail.ApplyAddress = apply;
            bool isAddressPointerDown = false;
            field.RegisterValueChangedCallback(_ =>
            {
                _restoreAddressSelection?.Pause();
                ClearOutcome();
                UpdateInlineAddressState(detail);
            });
            field.RegisterCallback<PointerDownEvent>(_ =>
            {
                isAddressPointerDown = true;
                _restoreAddressSelection?.Pause();
            }, TrickleDown.TrickleDown);
            field.RegisterCallback<PointerUpEvent>(_ => isAddressPointerDown = false, TrickleDown.TrickleDown);
            field.RegisterCallback<PointerCancelEvent>(_ => isAddressPointerDown = false, TrickleDown.TrickleDown);
            field.RegisterCallback<PointerCaptureOutEvent>(_ => isAddressPointerDown = false, TrickleDown.TrickleDown);
            field.RegisterCallback<DetachFromPanelEvent>(_ => isAddressPointerDown = false);
            field.RegisterCallback<FocusOutEvent>(evt =>
            {
                if (!_isDetailsWindowUnfocused && !IsInside(field, evt.relatedTarget as VisualElement))
                {
                    detail.AddressSelection = new InlineAddressDraft(detail.BaselineAddress, field);
                }
            }, TrickleDown.TrickleDown);
            field.RegisterCallback<FocusInEvent>(evt =>
            {
                if (!isAddressPointerDown && !IsInside(field, evt.relatedTarget as VisualElement) &&
                    detail.AddressSelection is { } selection && field.value == selection.Value)
                {
                    RestoreAddressSelection(detail, selection, hasFocus: true);
                }
            }, TrickleDown.TrickleDown);
            field.RegisterCallback<KeyDownEvent>(evt =>
            {
                _restoreAddressSelection?.Pause();
                if ((evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter) && !IsComposingText())
                {
                    ConsumeEditorInput(evt);
                    Apply();
                }
            }, TrickleDown.TrickleDown);
            line.Add(field);
            line.Add(apply);
            editor.Add(line);

            var conflict = Styled(Toolbar(), "yl-inline-address-conflict");
            conflict.name = "workbench-inline-address-conflict";
            conflict.Add(Wrapped("已登记地址在编辑期间发生变化。"));
            var reload = Button("载入当前地址", "yl-secondary", () =>
            {
                ClearOutcome();
                AcceptRegisteredAddress(detail, detail.Row.Address);
                UpdateInlineAddressState(detail);
                field.Focus();
            });
            reload.name = "workbench-reload-inline-address";
            conflict.Add(reload);
            detail.AddressConflict = conflict;
            editor.Add(conflict);
            return editor;

            void ClearOutcome()
            {
                if (detail.LastAddressApplied == false)
                {
                    _showStatus?.Invoke(null);
                }
                detail.LastAddressApplied = null;
            }

            void Apply()
            {
                if (_singleEntryDetail != detail || !detail.ApplyAddress.enabledInHierarchy)
                {
                    return;
                }

                var row = detail.Row;
                bool applied = ApplyInline(row, new ResourceEntryEdits.Edit
                {
                    Addresses = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [row.AssetGuid] = field.value
                    }
                }, address => AcceptRegisteredAddress(detail, address));
                if (_singleEntryDetail == detail)
                {
                    if (applied)
                    {
                        ClearOutcome();
                    }
                    detail.LastAddressApplied = applied;
                    UpdateInlineAddressState(detail);
                }
            }
        }

        private static void AcceptRegisteredAddress(SingleEntryDetail detail, string address)
        {
            detail.BaselineAddress = address ?? "";
            if (detail.AddressInput.value != detail.BaselineAddress)
            {
                detail.AddressSelection = null;
                detail.AddressInput.SetValueWithoutNotify(detail.BaselineAddress);
            }
        }

        private static void UpdateInlineAddressState(SingleEntryDetail detail)
        {
            bool hasDraft = detail.AddressInput.value != detail.BaselineAddress;
            bool hasConflict = detail.BaselineAddress != (detail.Row.Address ?? "");
            detail.AddressConflict.style.display = hasConflict ? DisplayStyle.Flex : DisplayStyle.None;
            detail.ApplyAddress.SetEnabled(hasDraft && !hasConflict);
            var title = detail.AddressState;
            title.text = (hasConflict, detail.LastAddressApplied, hasDraft) switch
            {
                (true, _, _) => "地址 · 冲突",
                (_, false, _) => "地址 · 应用失败",
                (_, _, true) => "地址 · 待应用",
                (_, true, _) => "地址 · 已应用",
                _ => "地址"
            };
            title.EnableInClassList("yl-warning", hasConflict);
            title.EnableInClassList("yl-error", !hasConflict && detail.LastAddressApplied == false);
            title.EnableInClassList("yl-success", !hasConflict && !hasDraft && detail.LastAddressApplied == true);
        }

        private void UpdateInlineLabels(SingleEntryDetail detail, bool canEdit)
        {
            var row = detail.Row;
            var selectedLabels = new HashSet<string>(row.Labels, StringComparer.Ordinal);
            var labels = canEdit ? _query.Labels.Concat(row.Labels).Distinct(StringComparer.Ordinal) : row.Labels;
            // 首次展示时已选在前。当前条目内只增删按钮，防止连续点击时误改移到原位置的其他标签。
            var available = new HashSet<string>(labels, StringComparer.Ordinal);
            foreach (var name in detail.Chips.Keys.Where(name => !available.Contains(name)).ToArray())
            {
                detail.Chips[name].RemoveFromHierarchy();
                detail.Chips.Remove(name);
            }
            var added = available.Where(name => !detail.Chips.ContainsKey(name))
                .OrderByDescending(selectedLabels.Contains).ThenBy(name => name, StringComparer.Ordinal);
            foreach (var name in added)
            {
                var chip = Button(name, "yl-entry-label-chip", () => ToggleInlineLabel(detail, name));
                chip.userData = name;
                detail.LabelOptions.Insert(detail.Chips.Count, chip);
                detail.Chips.Add(name, chip);
            }
            foreach (var (name, chip) in detail.Chips)
            {
                chip.EnableInClassList("yl-entry-label-chip--selected", selectedLabels.Contains(name));
                chip.SetEnabled(canEdit);
            }

            _inlineLabelDraft.Row = row;
            _inlineLabelDraft.Add.style.display = canEdit ? DisplayStyle.Flex : DisplayStyle.None;
            _inlineLabelDraft.Input.SetEnabled(canEdit);
            bool hasLabels = canEdit || detail.Chips.Count != 0;
            detail.LabelScroll.style.display = hasLabels ? DisplayStyle.Flex : DisplayStyle.None;
            detail.LabelCount.style.display = hasLabels ? DisplayStyle.Flex : DisplayStyle.None;
            detail.NoLabels.style.display = hasLabels ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void ToggleInlineLabel(SingleEntryDetail detail, string name)
        {
            if (_singleEntryDetail != detail || !detail.Chips.TryGetValue(name, out var chip) || !chip.enabledInHierarchy)
            {
                return;
            }
            var row = detail.Row;
            bool isSelected = row.Labels.Contains(name, StringComparer.Ordinal);
            bool shouldRestoreChipFocus = YLEditorInteraction.IsKeyboard(Root) &&
                IsInside(chip, Root.focusController?.focusedElement as VisualElement);
            if (ApplyInline(row, new ResourceEntryEdits.Edit
            {
                AddLabels = isSelected ? null : new[] { name },
                RemoveLabels = isSelected ? new[] { name } : null
            }) && shouldRestoreChipFocus)
            {
                if (!_isNarrow && _singleEntryDetail?.Row.Identity != row.Identity)
                {
                    // 标签区标题和搜索框在窗口的延迟刷新中仍保留。
                    var target = _label.HasValue ? _clearLabel : _searchField?.Q<TextField>() ?? _searchField;
                    if (CanReturnFocus(target) && CanRestoreInlineLabelFocus(chip, target))
                    {
                        target.Focus();
                    }
                    return;
                }
                FocusInlineLabel(row, name);
            }
        }

        private sealed class InlineLabelDraft
        {
            internal ResourceWorkbenchQuery.Row Row;
            internal Button Add;
            internal TextField Input;
            internal bool IsOpen => Input.style.display.value == DisplayStyle.Flex;
        }

        private InlineLabelDraft CreateInlineLabelDraft()
        {
            const string PasteCommand = "Paste";
            var field = Styled(new TextField { name = "workbench-inline-new-label" }, "yl-entry-label-input");
            field.tooltip = "输入标签名，按 Enter 新建并添加，按 Esc 取消。";
            field.style.display = DisplayStyle.None;
            var draft = new InlineLabelDraft { Input = field };
            var add = Button("新标签", "yl-entry-label-chip", () =>
            {
                field.style.display = DisplayStyle.Flex;
                FocusInlineLabelInput(draft, Root.focusController?.focusedElement as VisualElement);
            });
            YLEditorIcon.Leading(add, "plus");
            add.name = "workbench-inline-add-label";
            add.AddToClassList("yl-entry-label-chip--add");
            draft.Add = add;
            field.RegisterCallback<ExecuteCommandEvent>(evt =>
            {
                if (evt.commandName == PasteCommand && RejectMultilinePaste())
                {
                    ConsumeEditorInput(evt);
                }
            }, TrickleDown.TrickleDown);
            field.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (_inlineLabelDraft != draft || IsComposingText())
                {
                    return;
                }
                if (!evt.altKey && ((evt.actionKey && evt.keyCode == KeyCode.V) ||
                    (evt.shiftKey && evt.keyCode == KeyCode.Insert)) && RejectMultilinePaste())
                {
                    ConsumeEditorInput(evt);
                    return;
                }
                if (evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
                {
                    ConsumeEditorInput(evt);
                    var label = field.value ?? "";
                    if (_settings.GetLabels().Contains(label, StringComparer.Ordinal))
                    {
                        _showError($"标签“{label}”已存在，请点击对应的标签芯片。");
                        return;
                    }
                    var row = draft.Row;
                    if (ApplyInline(row, new ResourceEntryEdits.Edit
                    {
                        NewLabel = label,
                        AddLabels = new[] { label }
                    }))
                    {
                        field.SetValueWithoutNotify("");
                        field.style.display = DisplayStyle.None;
                        FocusInlineLabel(row, label);
                    }
                }
                else if (evt.keyCode == KeyCode.Escape)
                {
                    ConsumeEditorInput(evt);
                    field.SetValueWithoutNotify("");
                    field.style.display = DisplayStyle.None;
                    add.Focus();
                }
            }, TrickleDown.TrickleDown);
            return draft;

            bool RejectMultilinePaste()
            {
                bool hasMultipleLines = EditorGUIUtility.systemCopyBuffer?.Any(
                    character => character is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029') == true;
                if (IsComposingText() || !hasMultipleLines)
                {
                    return false;
                }

                // 单行输入控件可能在值校验前移除换行。
                _showError("一次只能粘贴一个标签名。");
                return true;
            }
        }

        private void FocusInlineLabelInput(InlineLabelDraft draft, VisualElement previousFocus)
        {
            _focusInlineControl?.Pause();
            draft.Input.Focus();
            if (IsInside(draft.Input, Root.focusController?.focusedElement as VisualElement))
            {
                return;
            }
            // 新显示的输入框可能还未完成布局，重试时尊重期间发生的下一次焦点切换。
            _focusInlineControl = Root.schedule.Execute(() =>
            {
                var input = draft.Input;
                if (_inlineLabelDraft == draft && draft.IsOpen && input.enabledInHierarchy &&
                    _detailContent.Contains(input) && (!_isNarrow || _isDrawerOpen) &&
                    (CanRestoreInlineLabelFocus(previousFocus, input) ||
                        Root.focusController?.focusedElement == draft.Add))
                {
                    input.Focus();
                }
            });
        }

        private void FocusInlineLabel(ResourceWorkbenchQuery.Row row, string label)
        {
            var detail = _singleEntryDetail;
            if ((_isNarrow && !_isDrawerOpen) || detail?.Row.Identity != row.Identity ||
                !detail.Chips.TryGetValue(label, out var chip) || !chip.enabledInHierarchy)
            {
                return;
            }
            var previousFocus = Root.focusController?.focusedElement as VisualElement;
            chip.Focus();
            _focusInlineControl?.Pause();
            _focusInlineControl = Root.schedule.Execute(() =>
            {
                if (_singleEntryDetail == detail && (!_isNarrow || _isDrawerOpen) && chip.panel != null &&
                    chip.enabledInHierarchy &&
                    CanRestoreInlineLabelFocus(previousFocus, chip))
                {
                    detail.LabelScroll.ScrollTo(chip);
                    chip.Focus();
                }
            });
        }

        private bool CanRestoreInlineLabelFocus(VisualElement previousFocus, VisualElement target)
        {
            var focused = Root.focusController?.focusedElement as VisualElement;
            return focused == null || focused == previousFocus || IsInside(target, focused);
        }

        private bool ApplyInline(ResourceWorkbenchQuery.Row row, ResourceEntryEdits.Edit edit,
            Action<string> addressApplied = null)
        {
            if (!CanAuthor)
            {
                _showError(AuthoringBusy);
                return false;
            }

            try
            {
                // 行来自上一次刷新。提交时重新读取登记，防止用旧行覆盖外部修改或重新创建已被移除的条目。
                edit.RequiresExistingEntry = true;
                var draft = ResourceEntryEdits.Capture(_settings, new[] { row.AssetGuid });
                var registered = draft.Selection.SingleOrDefault();
                bool hasChanged = registered == null || registered.Group != row.Group.Asset ||
                    registered.Address != row.Address || registered.Path != row.Path ||
                    !registered.Labels.SequenceEqual(row.Labels);
                var preview = draft.Preview(edit);
                if (hasChanged)
                {
                    _showError(preview.Errors.Count == 0
                        ? "条目已变化，请重新选择后编辑。"
                        : string.Join("\n", preview.Errors));
                    Refresh();
                    return false;
                }

                int applied = draft.Apply(edit, preview);
                addressApplied?.Invoke(preview.Rows.Single().NewAddress);
                if (applied > 0)
                {
                    Refresh();
                    _changed(true);
                }
                return true;
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException)
            {
                _showError(error.Message);
                return false;
            }
        }
    }
}
