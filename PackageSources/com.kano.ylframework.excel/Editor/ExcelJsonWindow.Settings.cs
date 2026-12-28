using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using static YLFramework.Integrations.Excel.Editor.ExcelWindowUI;

namespace YLFramework.Integrations.Excel.Editor
{
    public sealed partial class ExcelJsonWindow
    {
        private VisualElement _tabs;
        private VisualElement _panes;
        private VisualElement _settings;
        private VisualElement _result;
        private TextField _workbookField;
        private TextField _destinationField;
        private TextField _prefixField;
        private Button _sheetButton;
        private Button _generate;
        private Label _workbookError;
        private Label _sheetError;
        private Label _destinationError;
        private Label _status;
        private bool _isCompact;

        private void CreateGUI()
        {
            _panes = null;
            var root = rootVisualElement;
            if (!ExcelWindowUI.Apply(root))
            {
                return;
            }

            var bar = AddRegion(root, "excel-bar");
            AddLabel(bar, null, "工作簿");
            _workbookField = AddPath(bar, "json-workbook", _workbook, SetWorkbook, BrowseWorkbook);
            _workbookError = YLEditorForm.AddIssue(root, "json-workbook-error");
            _tabs = AddTabs(root, "json-page", _pages, index =>
            {
                _showPreviewPage = index == 1;
                UpdatePanes();
            });

            _panes = AddRegion(root, "excel-fill", "json-panes");
            _settings = AddRegion(_panes, "excel-fill", "json-settings");
            _result = AddRegion(_panes, "excel-fill", "json-result");
            BuildSettings();
            BuildPreview();
            _isCompact = position.width < WideWindowWidth;
            _panes.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                bool compact = evt.newRect.width < WideWindowWidth;
                if (compact != _isCompact)
                {
                    _isCompact = compact;
                    UpdatePanes();
                }
            });
            RefreshView();
        }

        private void UpdatePanes()
        {
            _tabs.style.display = _isCompact ? DisplayStyle.Flex : DisplayStyle.None;
            SelectTab(_tabs, _showPreviewPage ? 1 : 0);
            _panes.EnableInClassList("json-wide", !_isCompact);
            _settings.style.display = _isCompact && _showPreviewPage ? DisplayStyle.None : DisplayStyle.Flex;
            _result.style.display = _isCompact && !_showPreviewPage ? DisplayStyle.None : DisplayStyle.Flex;
            // 双栏时文件状态已在预览中显示。窄窗切回设置后仍能知道当前预览是否有效。
            _status.style.display = _isCompact || _preview == null ? DisplayStyle.Flex : DisplayStyle.None;
            _fixInput.style.display = _isCompact && _showPreviewPage && _preview == null
                ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void BuildSettings()
        {
            var scroll = new ScrollView();
            scroll.AddToClassList("excel-scroll");
            _settings.Add(scroll);
            var card = AddRegion(scroll, "yl-card");
            var title = AddLabel(card, null, "导出设置", "yl-card-title");
            YLEditorFeedback.AddSectionHelp(card, title, "json-workbook-guide",
                "第 1 至 3 行依次填写字段名、类型和说明，从第 4 行起填写数据。字段名原样用作 JSON 键。" +
                "枚举使用 enum，对象引用使用 objectreference 并填写 GUID[:localFileID]，两者均导出为字符串。");

            AddLabel(card, null, "工作表", "json-caption");
            _sheetButton = AddButton(card, "json-sheet", SheetLabel, OpenSheetMenu, "excel-cut");
            YLEditorIcon.Dropdown(_sheetButton);
            YLEditorMenu.BindTrigger(_sheetButton);
            _sheetError = YLEditorForm.AddIssue(card, "json-sheet-error");
            AddLabel(card, null, "JSON 输出路径", "json-caption");
            var destination = AddRegion(card, "excel-row");
            _destinationField = AddPath(destination, "json-destination", _destination, SetDestination, BrowseDestination);
            _destinationError = YLEditorForm.AddIssue(card, "json-destination-error");
            _workbookError.selection.isSelectable = true;
            _sheetError.selection.isSelectable = true;
            _destinationError.selection.isSelectable = true;

            var options = new Foldout { name = "json-options", text = "导出选项", value = _showExportOptions };
            options.RegisterValueChangedCallback(evt => _showExportOptions = evt.newValue);
            card.Add(options);
            AddLabel(options, null, "排除字段前缀", "json-caption");
            _prefixField = new TextField { name = "json-prefix" };
            YLEditorForm.AddField(options, _prefixField, _excludedPrefix, SetExcludedPrefix);
            AddLabel(options, null, "区分大小写。留空时导出全部字段。", "excel-muted");

            var footer = AddRegion(_settings, "excel-footer");
            _status = AddLabel(footer, "json-status", string.Empty, "excel-cut");
            _status.AddToClassList("excel-fill");
            YLEditorInteraction.ShowClippedText(_status, _status);
            _generate = AddButton(footer, "json-generate", "生成预览", GeneratePreview, "yl-primary");
        }

        private static TextField AddPath(VisualElement parent, string name, string path, Action<string> change, Action browse)
        {
            var field = new TextField { name = name, value = path };
            field.AddToClassList("excel-fill");
            field.RegisterValueChangedCallback(evt => change(evt.newValue));
            parent.Add(field);
            AddButton(parent, name + "-browse", "浏览…", browse);
            return field;
        }

        private void BrowseWorkbook()
        {
            string path = EditorUtility.OpenFilePanel("选择 Excel 工作簿", string.Empty, "xlsx");
            if (!string.IsNullOrEmpty(path))
            {
                SetWorkbook(path);
            }
        }

        private void BrowseDestination()
        {
            string path = EditorUtility.SaveFilePanel("选择 JSON 输出位置", string.Empty, "Data", "json");
            if (!string.IsNullOrEmpty(path))
            {
                SetDestination(path);
            }
        }

        private void OpenSheetMenu()
        {
            IReadOnlyList<string> sheets;
            try
            {
                sheets = ReadSheetNames();
            }
            catch (Exception error) when (!(error is ExitGUIException))
            {
                _worksheetIssue = "读取工作表失败\n" + error.Message;
                RefreshSettings();
                return;
            }

            _worksheetIssue = null;
            RefreshSettings();
            string workbook = _workbook;
            var menu = new YLEditorMenu();
            menu.Add("默认首张", () => ChooseSheet(string.Empty), isChecked: _sheet.Length == 0);
            if (sheets.Count > 0)
            {
                menu.AddSeparator();
            }
            foreach (var sheet in sheets)
            {
                menu.Add(sheet, () => ChooseSheet(sheet), isChecked: _sheet == sheet);
            }
            menu.Open(_sheetButton);

            // 原生菜单关闭后才执行回调，此时窗口可能已切换工作簿。
            void ChooseSheet(string sheet)
            {
                if (workbook == _workbook)
                {
                    SetSheet(sheet);
                }
            }
        }

        private void RefreshSettings()
        {
            if (_panes == null)
            {
                return;
            }
            Sync(_workbookField, _workbook);
            Sync(_destinationField, _destination);
            Sync(_prefixField, _excludedPrefix);
            _sheetButton.text = SheetLabel;
            _sheetButton.tooltip = SheetLabel;
            _sheetButton.SetEnabled(_workbookIssue == null);
            bool showWorkbookIssue = _workbook.Length > 0 || _isPreviewInvalidated;
            YLEditorForm.SetIssue(_workbookError, showWorkbookIssue ? _workbookIssue : null);
            YLEditorForm.SetIssue(_sheetError, _worksheetIssue);
            YLEditorForm.SetIssue(_destinationError, _destination.Length == 0 ? null : _destinationIssue);
            _generate.text = _preview == null ? "生成预览" : "重新预览";
            _generate.EnableInClassList("yl-primary", !CanExport && _preview?.Result != ExcelCommitResult.Applied);
            _generate.SetEnabled(CanGenerate && !_isConfirmingExport);
            _generate.tooltip = _isConfirmingExport ? "先取消导出确认，再重新预览。" : _workbookIssue ?? _destinationIssue;
            _status.text = GetStatus();

            static void Sync(TextField field, string text)
            {
                if (field.value != text)
                {
                    field.SetValueWithoutNotify(text);
                }
                field.tooltip = text;
            }
        }
    }
}
