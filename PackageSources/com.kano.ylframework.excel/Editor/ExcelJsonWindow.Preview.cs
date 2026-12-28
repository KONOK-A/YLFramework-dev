using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using static YLFramework.Integrations.Excel.Editor.ExcelWindowUI;

namespace YLFramework.Integrations.Excel.Editor
{
    public sealed partial class ExcelJsonWindow
    {
        private ScrollView _previewBody;
        private ScrollView _confirmation;
        private Label _empty;
        private Button _fixInput;
        private VisualElement _previewActions;
        private VisualElement _confirmActions;

        private void BuildPreview()
        {
            _previewBody = new ScrollView { name = "json-preview" };
            _previewBody.AddToClassList("excel-scroll");
            _result.Add(_previewBody);
            _fixInput = AddButton(_result, "json-fix-input", "返回设置", () =>
            {
                _showPreviewPage = false;
                UpdatePanes();
                if (_workbookIssue != null)
                {
                    _workbookField.Focus();
                }
                else
                {
                    _tabs.Q<Button>("json-page-0").Focus();
                }
            });
            _confirmation = new ScrollView { name = "json-confirmation" };
            _confirmation.AddToClassList("excel-scroll");
            _result.Add(_confirmation);
            _previewActions = AddRegion(_result, "excel-footer", "json-actions");
            _confirmActions = AddRegion(_result, "excel-footer", "json-confirm-actions");
            _empty = null;
        }

        private void RefreshView()
        {
            if (_panes == null)
            {
                return;
            }

            // 输入路径时只更新提示，保留设置字段的焦点与插入位置。
            if (_preview == null && _empty != null)
            {
                RefreshSettings();
                UpdatePanes();
                return;
            }

            _previewBody.Clear();
            _previewBody.scrollOffset = Vector2.zero;
            _previewActions.Clear();
            _confirmation.Clear();
            _confirmActions.Clear();
            _empty = null;
            if (_preview == null)
            {
                _empty = AddLabel(_previewBody, "json-empty", _isPreviewInvalidated
                    ? "设置已修改，请重新生成预览。"
                    : "生成预览后，可在此核对 JSON。", "excel-muted");
            }
            else
            {
                AddLabel(_previewBody, "json-preview-status", GetPreviewStatus(), "yl-card-title");
                AddLabel(_previewBody, null, Path.GetFileName(_previewWorkbook) + "  ·  " + SheetLabel,
                    "excel-cut").tooltip = _previewWorkbook + "\n" + SheetLabel;
                var path = AddLabel(_previewBody, "json-output", _previewDestination, "excel-cut");
                path.tooltip = _previewDestination;
                path.selection.isSelectable = true;

                if (_preview.Errors.Count > 0)
                {
                    AddErrors();
                }
                else if (_preview.Result != ExcelCommitResult.Applied)
                {
                    if (_change == null)
                    {
                        AddLabel(_previewBody, null, "导出内容与已有文件相同。", "excel-muted");
                    }
                    else
                    {
                        AddJson();
                    }
                }

                if (_preview.Result == ExcelCommitResult.Applied)
                {
                    AddCopy(_previewActions, "json-copy-path", "复制路径", () => _previewDestination);
                    AddButton(_previewActions, "json-locate", "定位输出", () =>
                        EditorUtility.RevealInFinder(_previewDestination), "yl-primary");
                }
                else
                {
                    AddButton(_previewActions, "json-discard", "放弃预览", DiscardPreview);
                    var review = AddButton(_previewActions, "json-review", "核对导出…", BeginExportConfirmation,
                        CanExport ? "yl-primary" : null);
                    review.SetEnabled(CanExport);
                    review.RegisterCallback<PointerDownEvent>(BlockRepeat, TrickleDown.TrickleDown);
                    if (CanExport)
                    {
                        BuildConfirmation();
                    }
                }
            }

            ShowConfirmation();
        }

        private void AddErrors()
        {
            var errors = _preview.Errors;
            var source = new GUIContent(Path.GetFileName(_previewWorkbook), _previewWorkbook);
            var summary = _preview.GetErrorSummary(0) ?? ExcelPreviewText.ErrorSummary(errors[0], source);
            var issue = AddLabel(_previewBody, "json-error", summary, "yl-error");
            issue.style.whiteSpace = WhiteSpace.Normal;
            if (_preview.Result == ExcelCommitResult.Failed)
            {
                AddLabel(_previewBody, null, "请处理错误后重新生成预览。", "excel-muted");
            }

            var actions = AddRegion(_previewBody, "excel-row");
            AddCopy(actions, "json-copy-errors", "复制错误", () => string.Join("\n", errors));
            var details = new Foldout { name = "json-errors", text = $"错误详情（{errors.Count}）", value = false };
            _previewBody.Add(details);
            details.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue && details.childCount == 0)
                {
                    foreach (var error in errors)
                    {
                        AddLabel(details, null, error, "excel-code").selection.isSelectable = true;
                    }
                }
            });
        }

        private void AddJson()
        {
            var bar = AddRegion(_previewBody, "excel-row", "json-side-bar");
            var hint = AddLabel(_previewBody, "json-limited", "仅预览片段，可复制全文。", "excel-muted");
            var scroll = new ScrollView(ScrollViewMode.Horizontal)
            {
                name = "json-code-scroll",
                nestedInteractionKind = ScrollView.NestedInteractionKind.ForwardScrolling
            };
            _previewBody.Add(scroll);
            // Label 绘制时会折叠行首空白。只读多行输入保留原文，选区也能按原字符复制。
            var code = new TextField { name = "json-content", multiline = true, isReadOnly = true };
            if (EditorGUIUtility.Load("Fonts/RobotoMono/RobotoMono-Regular.ttf") is Font mono)
            {
                code.style.unityFontDefinition = FontDefinition.FromFont(mono);
            }
            scroll.Add(code);
            VisualElement sides = null;
            if (_change.Before == null)
            {
                AddLabel(bar, null, "即将导出", "excel-fill");
            }
            else
            {
                sides = AddTabs(bar, "json-side", _jsonSides, index =>
                {
                    _showExistingJson = index == 0;
                    UpdateJson();
                });
            }

            AddCopy(bar, "json-copy-content", "复制全文", () => _showExistingJson ? _change.Before : _change.After);
            UpdateJson();

            void UpdateJson()
            {
                if (sides != null)
                {
                    SelectTab(sides, _showExistingJson ? 0 : 1);
                }
                var excerpt = _showExistingJson ? _before : _after;
                hint.style.display = excerpt.IsLimited ? DisplayStyle.Flex : DisplayStyle.None;
                code.SetValueWithoutNotify(excerpt.Text);
                code.SelectRange(0, 0);
                scroll.scrollOffset = Vector2.zero;
            }
        }

        private void BuildConfirmation()
        {
            AddLabel(_confirmation, null, "确认导出 JSON", "yl-card-title");
            AddLabel(_confirmation, null, IsNewExport ? "将新建 JSON 文件。" : "将覆盖已有 JSON 文件。",
                IsNewExport ? "excel-muted" : "yl-warning");
            var target = AddLabel(_confirmation, "json-target", _previewDestination, "excel-code");
            target.selection.isSelectable = true;

            // 进入确认在右，实际写入在左。后续连点既不能写入，也不能取消这次确认。
            var pending = _preview;
            var export = AddButton(_confirmActions, "json-export", IsNewExport ? "导出" : "覆盖并导出", () =>
            {
                if (ReferenceEquals(_preview, pending) && _confirmActions.panel != null)
                {
                    ExportPreview();
                }
            }, IsNewExport ? "yl-primary" : "yl-danger");
            var cancel = AddButton(_confirmActions, "json-cancel", "取消", CancelExportConfirmation);
            export.RegisterCallback<PointerDownEvent>(BlockRepeat, TrickleDown.TrickleDown);
            cancel.RegisterCallback<PointerDownEvent>(BlockRepeat, TrickleDown.TrickleDown);
        }

        private static void BlockRepeat(PointerDownEvent evt)
        {
            if (evt.clickCount > 1 && evt.button == 0)
            {
#if !UNITY_6000_0_OR_NEWER
                // 2022 的 Clickable 还会收到同一次按下产生的兼容鼠标事件。
                evt.PreventDefault();
#endif
                evt.StopImmediatePropagation();
            }
        }

        private void ShowConfirmation()
        {
            if (_panes == null)
            {
                return;
            }

            RefreshSettings();
            UpdatePanes();
            _confirmation.style.display = _confirmActions.style.display =
                _isConfirmingExport ? DisplayStyle.Flex : DisplayStyle.None;
            _previewBody.style.display = _isConfirmingExport ? DisplayStyle.None : DisplayStyle.Flex;
            _previewActions.style.display = _isConfirmingExport || _preview == null ? DisplayStyle.None : DisplayStyle.Flex;
            if (_isConfirmingExport)
            {
                _confirmation.scrollOffset = Vector2.zero;
                _confirmActions.Q<Button>("json-cancel")?.Focus();
            }
            else if (_previewActions.style.display.value == DisplayStyle.Flex)
            {
                _previewActions.Q<Button>("json-review")?.Focus();
            }
        }

        private static void AddCopy(VisualElement parent, string name, string caption, Func<string> content)
        {
            var button = AddButton(parent, name, caption, null);
            button.clicked += () => YLEditorFeedback.CopyToClipboard(button, content(), "已复制到剪贴板");
        }
    }
}
