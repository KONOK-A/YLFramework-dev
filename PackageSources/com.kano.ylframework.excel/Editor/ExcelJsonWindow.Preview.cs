using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace YLFramework.Integrations.Excel.Editor
{
    public sealed partial class ExcelJsonWindow
    {
        private void DrawPreviewPane(Rect pane)
        {
            if (_isConfirmingExport)
            {
                DrawPane(pane, ref _confirmationScroll, () => DrawExportConfirmation(pane.width), DrawPreviewActions);
                return;
            }

            DrawPane(pane, ref _previewScroll, () => DrawPreview(pane.width), DrawPreviewActions);
        }

        private void DrawPreview(float paneWidth)
        {
            if (position.width >= WideWindowWidth)
            {
                EditorGUILayout.LabelField("预览与结果", EditorStyles.boldLabel);
            }

            if (_preview == null)
            {
                var hint = _isPreviewInvalidated ? "设置已修改，请重新生成预览。" : "生成预览后，可在此检查将要导出的 JSON。";
                EditorGUILayout.HelpBox(hint, MessageType.Info);
                return;
            }

            EditorGUILayout.Space(5);
            EditorGUILayout.LabelField(GetStatus(), EditorStyles.boldLabel);
            if (_preview.Errors.Count > 0)
            {
                DrawErrors();
                EditorGUILayout.Space(6);
            }

            DrawPath("工作簿", Path.GetFileName(_previewWorkbook), _previewWorkbook);
            DrawPath("工作表", SheetLabel, SheetLabel);
            DrawPath("JSON 输出", _previewDestination, _previewDestination,
                "…" + Path.DirectorySeparatorChar + Path.GetFileName(_previewDestination));

            if (_preview.Errors.Count > 0 || _preview.Result == ExcelCommitResult.Applied)
            {
                return;
            }

            if (_change == null)
            {
                EditorGUILayout.HelpBox("即将导出的 JSON 与现有文件内容相同。", MessageType.Info);
                return;
            }

            EditorGUILayout.Space(8);
            if (_change.Before != null)
            {
                bool showExisting = GUILayout.Toolbar(_showExistingJson ? 0 : 1, _jsonSides) == 0;
                if (showExisting != _showExistingJson)
                {
                    _showExistingJson = showExisting;
                    GUI.FocusControl(null);
                    RefreshLayout();
                }
            }
            else
            {
                EditorGUILayout.LabelField("即将导出", EditorStyles.boldLabel);
            }

            DrawJson(paneWidth);
        }

        private void DrawPath(string label, string text, string tooltip, string compactText = null)
        {
            var area = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
            var content = new GUIContent(label + "  " + text, tooltip);
            if (compactText != null && _pathStyle.CalcSize(content).x > area.width)
            {
                content.text = label + "  " + compactText;
            }

            GUI.Label(area, content, _pathStyle);
        }

        private void DrawErrors()
        {
            var errors = _preview.Errors;
            string first = errors[0];
            int nextLine = first.IndexOf('\n');
            string summary = nextLine < 0 ? first : first.Substring(0, nextLine).TrimEnd('\r');
            if (summary.StartsWith(_previewWorkbook, StringComparison.OrdinalIgnoreCase))
            {
                summary = Path.GetFileName(_previewWorkbook) + summary.Substring(_previewWorkbook.Length);
            }

            EditorGUILayout.Space(6);
            EditorGUILayout.HelpBox(summary, MessageType.Error);
            if (_preview.Result == ExcelCommitResult.Failed)
            {
                EditorGUILayout.LabelField("请处理错误后重新生成预览。", EditorStyles.wordWrappedMiniLabel);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("复制错误", EditorStyles.miniButton, GUILayout.Width(76)))
                {
                    EditorGUIUtility.systemCopyBuffer = string.Join("\n", errors);
                }
            }

            if (errors.Count > 1 || nextLine >= 0)
            {
                _showErrors = DrawFoldout(_showErrors, $"错误详情（{errors.Count}）");
                if (_showErrors)
                {
                    // 首行摘要上方已显示。展开时保留带堆栈的完整错误和其余错误。
                    int start = nextLine >= 0 ? 0 : 1;
                    for (int i = start; i < errors.Count; i++)
                    {
                        EditorGUILayout.HelpBox(errors[i], MessageType.Error);
                    }
                }
            }
        }

        private void DrawJson(float paneWidth)
        {
            string full = _showExistingJson ? _change.Before : _change.After;
            var excerpt = _showExistingJson ? _before : _after;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("复制全文", EditorStyles.miniButton, GUILayout.Width(76)))
                {
                    EditorGUIUtility.systemCopyBuffer = full;
                }
            }

            if (excerpt.IsLimited)
            {
                EditorGUILayout.LabelField("预览已截取，可复制查看全文。", EditorStyles.wordWrappedMiniLabel);
            }

            DrawSelectableText(excerpt.Text, paneWidth);
        }

        private void DrawExportConfirmation(float paneWidth)
        {
            EditorGUILayout.LabelField("确认导出 JSON", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(IsNewExport ? "将新建 JSON 文件。" : "将覆盖已有 JSON 文件。",
                IsNewExport ? MessageType.Info : MessageType.Warning);
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("JSON 输出路径", EditorStyles.miniLabel);
            DrawSelectableText(_previewDestination, paneWidth);
        }

        private void DrawSelectableText(string text, float paneWidth)
        {
            var content = new GUIContent(text);
            // 按可用宽度计算高度，避免一段不换行的字符串撑宽整个滚动区。
            float scrollbarWidth = Mathf.Max(16, GUI.skin.verticalScrollbar.fixedWidth);
            float textWidth = Mathf.Max(48, paneWidth - PaneInset * 2 - scrollbarWidth - _jsonStyle.margin.horizontal);
            float height = _jsonStyle.CalcHeight(content, textWidth);
            var area = GUILayoutUtility.GetRect(0, height, GUILayout.ExpandWidth(true));
            EditorGUI.SelectableLabel(area, text, _jsonStyle);
        }

        private void DrawPreviewActions(Rect area)
        {
            if (_preview == null)
            {
                return;
            }

            var left = new Rect(area.x, area.y, Mathf.Max(0, (area.width - 6) / 2), area.height);
            var right = new Rect(left.xMax + 6, area.y, left.width, area.height);
            var input = Event.current;
            // 右侧在确认入口和取消之间切换，忽略同一次连点中的后续按下。
            if (input.type == EventType.MouseDown && input.button == 0 && input.clickCount > 1 &&
                right.Contains(input.mousePosition) && (_isConfirmingExport || CanExport))
            {
                input.Use();
            }

            if (_isConfirmingExport)
            {
                // 写入按钮与进入确认的按钮错开，避免双击直接写入。
                using (new EditorGUI.DisabledScope(!CanExport))
                {
                    if (GUI.Button(left, IsNewExport ? "导出" : "覆盖并导出"))
                    {
                        ExportPreview();
                        GUI.FocusControl(null);
                        RefreshLayout();
                    }
                }

                if (GUI.Button(right, "取消"))
                {
                    CancelExportConfirmation();
                    GUI.FocusControl(null);
                    RefreshLayout();
                }
                return;
            }

            if (_preview.Result == ExcelCommitResult.Applied)
            {
                if (GUI.Button(left, "复制路径"))
                {
                    EditorGUIUtility.systemCopyBuffer = _previewDestination;
                }

                if (GUI.Button(right, "定位输出"))
                {
                    EditorUtility.RevealInFinder(_previewDestination);
                }

                return;
            }

            if (GUI.Button(left, "放弃预览"))
            {
                DiscardPreview();
                GUI.FocusControl(null);
                RefreshLayout();
            }

            using var disabled = new EditorGUI.DisabledScope(!CanExport);
            if (GUI.Button(right, "确认导出"))
            {
                BeginExportConfirmation();
                GUI.FocusControl(null);
                RefreshLayout();
            }
        }

        private void DrawFooter()
        {
            var footer = new Rect(0, position.height - FooterHeight, position.width, FooterHeight);
            GUI.Box(footer, GUIContent.none, EditorStyles.toolbar);
            footer.xMin += PaneInset;
            footer.xMax -= PaneInset;
            string text = GetStatus();
            GUI.Label(footer, new GUIContent(text, text), _pathStyle);
        }
    }
}
