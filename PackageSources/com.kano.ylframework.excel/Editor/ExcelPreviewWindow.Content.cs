using System.IO;
using UnityEditor;
using UnityEngine;
using Filter = YLFramework.Integrations.Excel.Editor.ExcelPreviewSelection.Filter;

namespace YLFramework.Integrations.Excel.Editor
{
    public sealed partial class ExcelPreviewWindow
    {
        private void OnGUI()
        {
            RefreshStyles();
            float width = position.width;
            float height = position.height;
            if (_plan == null)
            {
                EditorGUI.HelpBox(new Rect(InsetPoints, InsetPoints, width - InsetPoints * 2, 40),
                    "预览已失效。请从原入口重新生成预览。", MessageType.Info);
                DrawFooter(width, height);
                return;
            }

            float bodyTop = DrawHeader(width);
            var body = new Rect(0, bodyTop, width, Mathf.Max(0, height - bodyTop - FooterHeightPoints));
            if (width >= WideWidthPoints)
            {
                float split = Mathf.Clamp(Mathf.Floor(width * 0.36f), 240f, 360f);
                DrawList(new Rect(0, body.y, split, body.height));
                DrawRule(new Rect(split, body.y, 1, body.height));
                DrawDetails(new Rect(split + 1, body.y, width - split - 1, body.height));
            }
            else
            {
                var tabs = new Rect(InsetPoints, body.y + GapPoints, width - InsetPoints * 2, ControlHeightPoints);
                bool showDetails = GUI.Toolbar(tabs, _showDetails ? 1 : 0, _pages) == 1;
                if (_showDetails != showDetails)
                {
                    _showDetails = showDetails;
                    RefreshLayout();
                }

                body.yMin = tabs.yMax + GapPoints;
                if (_showDetails)
                {
                    DrawDetails(body);
                }
                else
                {
                    DrawList(body);
                }
            }

            DrawFooter(width, height);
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
            _rowStyle = new GUIStyle(EditorStyles.label)
            {
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip,
                richText = false
            };
            _textStyle = new GUIStyle(EditorStyles.textArea) { wordWrap = true, richText = false };
        }

        private static GUIContent CreatePathContent(string path)
        {
            return string.IsNullOrEmpty(path) ? null : new GUIContent(Path.GetFileName(path), path);
        }

        private float DrawHeader(float width)
        {
            int contextLines = (_source == null ? 0 : 1) + (_target == null ? 0 : 1);
            const float ContextLineHeight = 19f;
            float headerHeight = InsetPoints * 2 + contextLines * ContextLineHeight +
                ControlHeightPoints * 2 + GapPoints;
            GUI.Box(new Rect(0, 0, width, headerHeight), GUIContent.none, _toolbarStyle);
            float y = InsetPoints;
            float innerWidth = width - InsetPoints * 2;
            if (_source != null)
            {
                DrawContext(new Rect(InsetPoints, y, innerWidth, ContextLineHeight), "来源工作簿", _source);
                y += ContextLineHeight;
            }

            if (_target != null)
            {
                DrawContext(new Rect(InsetPoints, y, innerWidth, ContextLineHeight), "目标配表", _target);
                y += ContextLineHeight;
            }

            string summary = $"{_selection.ChangeSummary}  ·  错误 {ErrorCount}";
            GUI.Label(new Rect(InsetPoints, y, innerWidth, ControlHeightPoints), new GUIContent(summary, summary),
                EditorStyles.boldLabel);
            var tabs = new Rect(InsetPoints, y + ControlHeightPoints + GapPoints, innerWidth, ControlHeightPoints);
            var filter = (Filter)GUI.Toolbar(tabs, (int)_selection.Current, _filters);
            if (filter != _selection.Current)
            {
                SetFilter(filter);
                RefreshLayout();
            }

            return headerHeight;
        }

        private void DrawContext(Rect rect, string caption, GUIContent content)
        {
            const float LabelWidthPoints = 72f;
            GUI.Label(new Rect(rect.x, rect.y, LabelWidthPoints, rect.height), caption, _rowStyle);
            rect.xMin += LabelWidthPoints;
            GUI.Label(rect, content, _rowStyle);
        }

        private void DrawRule(Rect area)
        {
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(area, _isDarkSkin ? new Color(0, 0, 0, 0.45f) : new Color(0, 0, 0, 0.2f));
            }
        }

        private void DrawList(Rect area)
        {
            bool showingErrors = _selection.Current == Filter.Errors;
            var filtered = _selection.FilteredChanges;
            int count = showingErrors ? ErrorCount : filtered?.Count ?? _changes.Count;
            if (count == 0)
            {
                DrawEmpty(area, EmptyListMessage);
                return;
            }

            const float KindWidthPoints = 68f;
            GUI.Box(new Rect(area.x, area.y, area.width, RowHeightPoints), GUIContent.none, _toolbarStyle);
            GUI.Label(new Rect(area.x + InsetPoints, area.y, KindWidthPoints, RowHeightPoints),
                showingErrors ? "错误" : "变更", _rowStyle);
            var heading = new Rect(area.x + InsetPoints + KindWidthPoints, area.y,
                area.width - KindWidthPoints - InsetPoints * 2, RowHeightPoints);
            GUI.Label(heading, showingErrors ? "摘要" : "条目", _rowStyle);
            area.yMin += RowHeightPoints;

            float contentsHeight = count * RowHeightPoints;
            var scrollbar = GUI.skin.verticalScrollbar;
            float scrollbarWidth = contentsHeight > area.height ? scrollbar.fixedWidth + scrollbar.margin.left : 0;
            float contentsWidth = Mathf.Max(0, area.width - scrollbarWidth - 1f);
            var viewport = new Rect(0, 0, contentsWidth, contentsHeight);
            using var scroll = new GUI.ScrollViewScope(area, _listScroll, viewport);
            _listScroll = scroll.scrollPosition;
            // 大工作簿只绘制当前视口内的行。
            int first = Mathf.Clamp(Mathf.FloorToInt(_listScroll.y / RowHeightPoints), 0, count);
            int last = Mathf.Clamp(Mathf.CeilToInt((_listScroll.y + area.height) / RowHeightPoints), first, count);
            for (int row = first; row < last; row++)
            {
                // 筛选只改变显示行号。详情和选中项必须继续使用完整变更表的索引，确认时也提交整份计划。
                int index = filtered == null ? row : filtered[row];
                var rect = new Rect(0, row * RowHeightPoints, contentsWidth, RowHeightPoints);
                bool selected = index == (showingErrors ? _selection.SelectedError : _selection.SelectedChange);
                string kind = showingErrors ? $"{index + 1}" : ChangeLabel(_changes[index].Kind);
                string key = showingErrors ? GetErrorSummary(index) : _changes[index].Key;
                if (Event.current.type == EventType.Repaint)
                {
                    if (selected)
                    {
                        EditorGUI.DrawRect(rect, _isDarkSkin
                            ? new Color(0.22f, 0.37f, 0.54f) : new Color(0.57f, 0.74f, 0.91f));
                    }
                    else if ((row & 1) != 0)
                    {
                        EditorGUI.DrawRect(rect, new Color(0, 0, 0, _isDarkSkin ? 0.12f : 0.04f));
                    }
                }

                if (GUI.Button(rect, GUIContent.none, GUIStyle.none))
                {
                    SelectRow(index, showingErrors);
                    RefreshLayout();
                }

                GUI.Label(new Rect(InsetPoints, rect.y, KindWidthPoints, rect.height), kind, _rowStyle);
                GUI.Label(new Rect(InsetPoints + KindWidthPoints, rect.y,
                    Mathf.Max(0, rect.width - KindWidthPoints - InsetPoints * 2), rect.height),
                    new GUIContent(key, key), _rowStyle);
            }
        }

        private string EmptyListMessage => _selection.Current switch
        {
            Filter.Errors => "没有错误。",
            Filter.All => "没有条目差异。",
            _ => "没有此类变更。"
        };

        private void DrawEmpty(Rect area, string message)
        {
            GUI.Label(new Rect(area.x + InsetPoints, area.y + InsetPoints, area.width - InsetPoints * 2,
                ControlHeightPoints), message, _rowStyle);
        }

        private void SelectRow(int index, bool showingErrors)
        {
            if (_selection.SelectRow(index, showingErrors))
            {
                _detailScroll = Vector2.zero;
                if (showingErrors)
                {
                    _showRawError = false;
                }
            }
            _showDetails = true;
        }

        private static string ChangeLabel(ExcelChangeKind kind) => kind switch
        {
            ExcelChangeKind.Add => "新增",
            ExcelChangeKind.Update => "更新",
            ExcelChangeKind.Delete => "删除",
            _ => kind.ToString()
        };

        private void DrawDetails(Rect area)
        {
            bool showingErrors = _selection.Current == Filter.Errors;
            if (showingErrors ? _selection.SelectedError < 0 : _selection.SelectedChange < 0 || _selection.FilteredChanges?.Count == 0)
            {
                DrawEmpty(area, EmptyListMessage);
                return;
            }

            area.xMin += InsetPoints;
            area.xMax -= InsetPoints;
            using var pane = new GUILayout.AreaScope(area);
            using var scroll = new EditorGUILayout.ScrollViewScope(_detailScroll);
            _detailScroll = scroll.scrollPosition;
            EditorGUILayout.Space(GapPoints);
            if (showingErrors)
            {
                DrawErrorDetails(_selection.SelectedError, area.width);
            }
            else
            {
                var change = _changes[_selection.SelectedChange];
                var heading = EditorGUILayout.GetControlRect();
                GUI.Label(heading, new GUIContent($"{ChangeLabel(change.Kind)}  ·  {change.Key}", change.Key),
                    _rowStyle);
                if (change.Before != null)
                {
                    DrawText("变更前", change.Before, area.width);
                }

                if (change.After != null)
                {
                    DrawText("变更后", change.After, area.width);
                }
            }

            EditorGUILayout.Space(GapPoints);
        }

        private string GetError(int index) => (index < _errors.Count ? _errors[index] : _applyError) ?? string.Empty;

        private string GetErrorSummary(int index) => _plan.GetErrorSummary(index) ?? ExcelPreviewText.ErrorSummary(GetError(index), _source);

        private void DrawErrorDetails(int index, float width)
        {
            EditorGUILayout.LabelField(_plan.Result == ExcelCommitResult.Pending ? "导入检查失败" : StatusText,
                EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(GetErrorSummary(index), MessageType.Error);
            string error = GetError(index);
            if (error.Length == 0)
            {
                return;
            }

            _showRawError = EditorGUILayout.Foldout(_showRawError, "错误详情", true);
            if (_showRawError)
            {
                DrawText("原始错误", error, width);
            }
        }

        private void DrawText(string label, string fullText, float width)
        {
            EditorGUILayout.Space(GapPoints);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(label, EditorStyles.boldLabel);
                if (GUILayout.Button("复制全文", EditorStyles.miniButton, GUILayout.Width(76f)))
                {
                    EditorGUIUtility.systemCopyBuffer = fullText;
                }
            }

            int length = Mathf.Min(fullText.Length, ExcerptCharacterLimit);
            int lines = 1;
            for (int index = 0; index < length; index++)
            {
                if (fullText[index] == '\n' && ++lines > ExcerptLineLimit)
                {
                    length = index;
                    break;
                }
            }

            string excerpt = fullText;
            if (length < fullText.Length)
            {
                if (length > 0 && char.IsHighSurrogate(fullText[length - 1]))
                {
                    length--;
                }

                excerpt = fullText.Substring(0, length);
                EditorGUILayout.LabelField("预览已截取，可复制查看全文。", EditorStyles.wordWrappedMiniLabel);
            }

            float textWidth = Mathf.Max(48f, width - Mathf.Max(16f, GUI.skin.verticalScrollbar.fixedWidth) -
                _textStyle.margin.horizontal);
            float textHeight = Mathf.Max(EditorGUIUtility.singleLineHeight,
                _textStyle.CalcHeight(new GUIContent(excerpt), textWidth));
            var rect = EditorGUILayout.GetControlRect(false, textHeight);
            EditorGUI.SelectableLabel(rect, excerpt, _textStyle);
        }
    }
}
