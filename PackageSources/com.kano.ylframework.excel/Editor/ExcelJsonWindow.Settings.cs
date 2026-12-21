using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YLFramework.Integrations.Excel.Editor
{
    public sealed partial class ExcelJsonWindow
    {
        private void OnGUI()
        {
            RefreshStyles();
            DrawToolbar(position.width);
            var body = new Rect(0, ToolbarHeight, position.width, Mathf.Max(0, position.height - ToolbarHeight - FooterHeight));
            if (body.width >= WideWindowWidth)
            {
                float split = Mathf.Floor(body.width * 0.42f);
                DrawPane(new Rect(0, body.y, split, body.height), ref _settingsScroll, DrawSettings, DrawSettingsActions);
                if (Event.current.type == EventType.Repaint)
                {
                    var color = new Color(0, 0, 0, _isDarkSkin ? 0.45f : 0.2f);
                    EditorGUI.DrawRect(new Rect(split + PaneInset / 2, body.y, 1, body.height), color);
                }

                body.xMin = split + PaneInset;
                DrawPreviewPane(body);
            }
            else
            {
                var tabs = new Rect(PaneInset, body.y + 6, Mathf.Max(0, body.width - PaneInset * 2), 22);
                bool wasPreview = _showPreviewPage;
                _showPreviewPage = GUI.Toolbar(tabs, wasPreview ? 1 : 0, _pages) == 1;
                if (_showPreviewPage != wasPreview)
                {
                    GUI.FocusControl(null);
                    RefreshLayout();
                }

                body.yMin = tabs.yMax + 2;
                if (_showPreviewPage)
                {
                    DrawPreviewPane(body);
                }
                else
                {
                    DrawPane(body, ref _settingsScroll, DrawSettings, DrawSettingsActions);
                }
            }

            DrawFooter();
        }

        private void RefreshStyles()
        {
            bool isDark = EditorGUIUtility.isProSkin;
            if (_toolbarStyle != null && _isDarkSkin == isDark)
            {
                return;
            }

            _isDarkSkin = isDark;
            _toolbarStyle = new GUIStyle(EditorStyles.toolbar) { fixedHeight = 0 };
            _pathStyle = new GUIStyle(EditorStyles.miniLabel) { clipping = TextClipping.Clip };
            _jsonStyle = new GUIStyle(EditorStyles.textArea) { wordWrap = true, richText = false };
        }

        private void DrawToolbar(float width)
        {
            GUI.Box(new Rect(0, 0, width, ToolbarHeight), GUIContent.none, _toolbarStyle);
            const float LabelWidth = 48;
            const float BrowseWidth = 54;
            const float Gap = 6;
            float fieldHeight = EditorGUIUtility.singleLineHeight;
            var label = new Rect(PaneInset, ToolbarPadding, LabelWidth, ControlHeight);
            var field = new Rect(label.xMax, ToolbarPadding + (ControlHeight - fieldHeight) / 2,
                Mathf.Max(0, width - PaneInset * 2 - LabelWidth - BrowseWidth - Gap), fieldHeight);
            var browse = new Rect(field.xMax + Gap, ToolbarPadding, BrowseWidth, ControlHeight);
            GUI.Label(label, "工作簿", EditorStyles.boldLabel);
            string path = EditorGUI.TextField(field, _workbook);
            if (path != _workbook)
            {
                SetWorkbook(path);
                RefreshLayout();
            }

            if (GUI.Button(browse, new GUIContent("浏览", "选择 Excel 工作簿")))
            {
                path = EditorUtility.OpenFilePanel("选择 Excel 工作簿", string.Empty, "xlsx");
                if (!string.IsNullOrEmpty(path) && path != _workbook)
                {
                    GUI.FocusControl(null);
                    SetWorkbook(path);
                    RefreshLayout();
                }
            }
        }

        private static void DrawPane(Rect pane, ref Vector2 scroll, Action drawContents, Action<Rect> drawActions)
        {
            var content = new Rect(pane.x + PaneInset, pane.y, Mathf.Max(0, pane.width - PaneInset * 2),
                Mathf.Max(0, pane.height - ToolbarHeight));
            using (new GUILayout.AreaScope(content))
            {
                using var view = new EditorGUILayout.ScrollViewScope(scroll);
                scroll = view.scrollPosition;
                EditorGUILayout.Space(8);
                drawContents();
                EditorGUILayout.Space(6);
            }

            drawActions(new Rect(content.x, pane.yMax - ToolbarPadding - ControlHeight, content.width, ControlHeight));
        }

        private void DrawSettings()
        {
            if (position.width >= WideWindowWidth)
            {
                EditorGUILayout.LabelField("导出设置", EditorStyles.boldLabel);
            }

            DrawPathIssue(_workbookIssue, _workbook.Length == 0);

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("工作表", EditorStyles.boldLabel);
            var sheetControl = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
            using (new EditorGUI.DisabledScope(_workbookIssue != null))
            {
                if (EditorGUI.DropdownButton(sheetControl, new GUIContent(SheetLabel, SheetLabel), FocusType.Keyboard))
                {
                    OpenSheetMenu(sheetControl);
                }
            }
            DrawPathIssue(_worksheetIssue);

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("JSON 输出路径", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                string path = EditorGUILayout.TextField(_destination);
                if (path != _destination)
                {
                    SetDestination(path);
                    RefreshLayout();
                }

                if (GUILayout.Button(new GUIContent("浏览", "选择 JSON 输出位置"), GUILayout.Width(54)))
                {
                    path = EditorUtility.SaveFilePanel("选择 JSON 输出位置", string.Empty, "Data", "json");
                    if (!string.IsNullOrEmpty(path) && path != _destination)
                    {
                        GUI.FocusControl(null);
                        SetDestination(path);
                        RefreshLayout();
                    }
                }
            }
            DrawPathIssue(_destinationIssue, _destination.Length == 0);

            EditorGUILayout.Space(8);
            _showExportOptions = DrawFoldout(_showExportOptions, "导出选项");
            if (_showExportOptions)
            {
                EditorGUILayout.LabelField("排除字段前缀", EditorStyles.miniLabel);
                string prefix = EditorGUILayout.TextField(_excludedPrefix);
                if (prefix != _excludedPrefix)
                {
                    SetExcludedPrefix(prefix);
                    RefreshLayout();
                }

                EditorGUILayout.LabelField("按大小写精确匹配。留空时导出全部字段。", EditorStyles.wordWrappedMiniLabel);
            }

            EditorGUILayout.Space(6);
            _showWorkbookGuide = DrawFoldout(_showWorkbookGuide, "工作簿填写说明");
            if (_showWorkbookGuide)
            {
                EditorGUILayout.LabelField("第 1 至 3 行依次填写字段名、类型和说明。从第 4 行开始填数据。" +
                    "导出列的字段名原样用作 JSON 键。第 2 行的枚举类型填 enum，对象引用类型填 objectreference。" +
                    "对象引用值使用 GUID[:localFileID] 格式。两类值均输出为字符串。",
                    EditorStyles.wordWrappedMiniLabel);
            }
        }

        private static bool DrawFoldout(bool isExpanded, string title)
        {
            bool expanded = EditorGUILayout.BeginFoldoutHeaderGroup(isExpanded, title);
            EditorGUILayout.EndFoldoutHeaderGroup();
            return expanded;
        }

        private static void DrawPathIssue(string issue, bool isEmpty = false)
        {
            if (issue == null)
            {
                return;
            }

            if (isEmpty)
            {
                EditorGUILayout.LabelField(issue, EditorStyles.wordWrappedMiniLabel);
            }
            else
            {
                EditorGUILayout.HelpBox(issue, MessageType.Error);
            }
        }

        private void OpenSheetMenu(Rect anchor)
        {
            IReadOnlyList<string> sheets;
            try
            {
                sheets = ReadSheetNames();
            }
            catch (Exception error) when (!(error is ExitGUIException))
            {
                _worksheetIssue = "读取工作表失败\n" + error.Message;
                RefreshLayout();
                return;
            }

            if (_worksheetIssue != null)
            {
                _worksheetIssue = null;
                Repaint();
            }

            // 菜单选择可能晚于工作簿切换，回调只应改变打开菜单时对应的工作簿设置。
            string workbook = _workbook;
            var menu = new GenericMenu { allowDuplicateNames = true };
            menu.AddItem(new GUIContent("默认首张"), _sheet.Length == 0, () => ChooseSheet(string.Empty));
            if (sheets.Count > 0)
            {
                menu.AddSeparator(string.Empty);
            }

            foreach (var sheet in sheets)
            {
                menu.AddItem(new GUIContent(sheet.Replace('/', '／')), _sheet == sheet, () => ChooseSheet(sheet));
            }

            menu.DropDown(anchor);

            void ChooseSheet(string sheet)
            {
                if (workbook == _workbook)
                {
                    SetSheet(sheet);
                }
            }
        }

        private void DrawSettingsActions(Rect area)
        {
            using var disabled = new EditorGUI.DisabledScope(!CanGenerate);
            if (GUI.Button(area, "生成预览"))
            {
                GUI.FocusControl(null);
                GeneratePreview();
                RefreshLayout();
            }
        }
    }
}
