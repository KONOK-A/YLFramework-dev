using System;
using System.Collections.Generic;
using System.IO;
using MiniExcelLibs;
using MiniExcelLibs.OpenXml;
using UnityEditor;
using UnityEngine;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>可选领域Editor接线入口；关闭文件对话框不创建计划，关闭预览即取消。</summary>
    public static class ExcelAuthoringCommands
    {
        /// <summary>选择工作簿并显示普通列表的替换预览，不自动确认导入。</summary>
        /// <typeparam name="T">可通过公开无参构造创建的引用类型。</typeparam>
        /// <param name="values">确认后替换内容的目标列表。</param>
        public static void ImportList<T>(List<T> values) where T : class, new()
        {
            string path = EditorUtility.OpenFilePanel("选择 Excel 工作簿", string.Empty, "xlsx");
            if (path.Length != 0)
            {
                ShowPreviewWithContext(ExcelAuthoring.PreviewList(path, values), path, null);
            }
        }
        /// <summary>选择输出路径并导出普通列表，覆盖已有工作簿前要求确认。</summary>
        /// <typeparam name="T">决定导出字段的声明行类型。</typeparam>
        /// <param name="values">不含 null 行的导出集合。</param>
        public static void ExportList<T>(IEnumerable<T> values)
        {
            string path = SavePath();
            if (path.Length != 0)
            {
                ExcelAuthoring.ListToExcel(values, path);
            }
        }
        /// <summary>选择工作簿并显示自有 ScriptableObject 资产的导入预览。</summary>
        /// <typeparam name="T">行资产的基类型。</typeparam>
        /// <param name="values">owner 实际持有的序列化列表字段。</param>
        /// <param name="owner">位于 Assets/ 下且已保存的主资产。</param>
        /// <param name="assetFolder">显式拥有的独立条目目录；null 仅管理 owner 同文件的子资产。</param>
        /// <param name="initialize">导入前仅初始化暂存对象的回调，不得修改外部状态。</param>
        public static void ImportScriptableObjects<T>(List<T> values, ScriptableObject owner, string assetFolder = null, Action<T> initialize = null) where T : ScriptableObject
        {
            string path = EditorUtility.OpenFilePanel("选择 Excel 工作簿", string.Empty, "xlsx");
            if (path.Length != 0)
            {
                ShowPreviewWithContext(ExcelAuthoring.PreviewScriptableObjects(path, values, owner, assetFolder, initialize: initialize),
                    path, AssetDatabase.GetAssetPath(owner));
            }
        }
        /// <summary>选择输出路径并导出带具体类型列的资产集合，覆盖已有文件前要求确认。</summary>
        /// <typeparam name="T">行资产的基类型。</typeparam>
        /// <param name="values">具备唯一稳定 ID 的资产集合。</param>
        public static void ExportScriptableObjects<T>(IEnumerable<T> values) where T : ScriptableObject
        {
            string path = SavePath();
            if (path.Length != 0)
            {
                ExcelAuthoring.ScriptableObjectToExcel(values, path);
            }
        }
        /// <summary>为非空计划创建独立预览窗口，窗口停用时释放仍待处理的计划。</summary>
        /// <param name="plan">交由窗口持有的一次性导入计划。</param>
        /// <returns>已显示的窗口，可在其上订阅成功应用事件。</returns>
        public static ExcelPreviewWindow ShowPreview(ExcelImportPlan plan) => ShowPreviewWithContext(plan, null, null);

        internal static ExcelPreviewWindow ShowPreviewWithContext(ExcelImportPlan plan, string sourcePath, string targetAssetPath)
        {
            if (plan == null)
            {
                throw new ArgumentNullException(nameof(plan));
            }

            var window = ScriptableObject.CreateInstance<ExcelPreviewWindow>();
            window.SetPlan(plan);
            window.SetContext(sourcePath, targetAssetPath);
            window.ShowUtility();
            return window;
        }
        // 取得整本工作簿的输出路径，取消选择或拒绝覆盖时返回空字符串。
        private static string SavePath()
        {
            string path = EditorUtility.SaveFilePanel("导出 Excel 工作簿", string.Empty, "Data", "xlsx");
            if (path.Length != 0 && File.Exists(path) && !EditorUtility.DisplayDialog("覆盖工作簿", "覆盖整个工作簿？现有工作表和格式将被替换。\n" + path, "覆盖", "取消"))
            {
                return string.Empty;
            }

            return path;
        }
    }

    /// <summary>显示导入错误和前后差异，并承接显式确认或取消的一次性计划窗口。</summary>
    public sealed class ExcelPreviewWindow : EditorWindow
    {
        private const float InsetPoints = 8f;
        private const float GapPoints = 6f;
        private const float ControlHeightPoints = 22f;
        private const float RowHeightPoints = 22f;
        private const float FooterHeightPoints = 34f;
        private const float WideWidthPoints = 760f;
        private const int ExcerptCharacterLimit = 12000;
        private const int ExcerptLineLimit = 160;
        private static readonly string[] _filters = { "全部", "新增", "更新", "删除", "错误" };
        private static readonly string[] _pages = { "列表", "详情" };

        private enum Filter
        {
            All,
            Add,
            Update,
            Delete,
            Errors
        }

        private readonly List<int> _added = new List<int>();
        private readonly List<int> _updated = new List<int>();
        private readonly List<int> _deleted = new List<int>();
        private ExcelImportPlan _plan;
        private IReadOnlyList<ExcelChange> _changes;
        private IReadOnlyList<string> _errors;
        private string _applyError;
        private GUIContent _source;
        private GUIContent _target;
        private Filter _filter;
        private int _selectedChange = -1;
        private int _selectedError = -1;
        private bool _showDetails;
        private bool _showRawError;
        private Vector2 _listScroll;
        private Vector2 _detailScroll;
        private GUIStyle _toolbarStyle;
        private GUIStyle _rowStyle;
        private GUIStyle _textStyle;
        private bool _isDarkSkin;

        /// <summary>窗口当前持有的计划；脚本重载后可能为空。</summary>
        public ExcelImportPlan Plan => _plan;
        /// <summary>窗口确认提交且计划结果为 Applied 后同步触发的通知。</summary>
        /// <remarks>暂存清理失败时仍通知并保留错误窗口。订阅者异常不回滚已提交结果。</remarks>
        public event Action Applied;

        private int ErrorCount => (_errors?.Count ?? 0) + (_applyError == null ? 0 : 1);

        // 释放旧计划后接管新计划。
        internal void SetPlan(ExcelImportPlan value)
        {
            _plan?.Dispose();
            _plan = value;
            _changes = value.Changes;
            _errors = value.Errors;
            _applyError = null;
            _source = null;
            _target = null;
            _added.Clear();
            _updated.Clear();
            _deleted.Clear();
            for (int index = 0; index < _changes.Count; index++)
            {
                GetKindIndices(_changes[index].Kind)?.Add(index);
            }

            _selectedChange = -1;
            _selectedError = -1;
            SetFilter(ErrorCount == 0 ? Filter.All : Filter.Errors);
        }

        internal void SetContext(string sourcePath, string targetAssetPath)
        {
            _source = CreatePathContent(sourcePath);
            _target = CreatePathContent(targetAssetPath);
            Repaint();
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("YL Excel 导入预览");
            minSize = new Vector2(440, 320);
        }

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

            string summary = $"{ChangeSummary}  ·  错误 {ErrorCount}";
            GUI.Label(new Rect(InsetPoints, y, innerWidth, ControlHeightPoints), new GUIContent(summary, summary),
                EditorStyles.boldLabel);
            var tabs = new Rect(InsetPoints, y + ControlHeightPoints + GapPoints, innerWidth, ControlHeightPoints);
            var filter = (Filter)GUI.Toolbar(tabs, (int)_filter, _filters);
            if (filter != _filter)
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

        private string ChangeSummary => $"新增 {_added.Count}  ·  更新 {_updated.Count}  ·  删除 {_deleted.Count}";

        private List<int> GetKindIndices(ExcelChangeKind kind) => kind switch
        {
            ExcelChangeKind.Add => _added,
            ExcelChangeKind.Update => _updated,
            ExcelChangeKind.Delete => _deleted,
            _ => null
        };

        private List<int> FilteredChanges => _filter switch
        {
            Filter.Add => _added,
            Filter.Update => _updated,
            Filter.Delete => _deleted,
            _ => null
        };

        private void SetFilter(Filter filter)
        {
            _filter = filter;
            _listScroll = Vector2.zero;
            _detailScroll = Vector2.zero;
            _showDetails = false;
            _showRawError = false;
            if (filter == Filter.Errors)
            {
                _selectedError = ErrorCount == 0 ? -1 : Mathf.Clamp(_selectedError, 0, ErrorCount - 1);
                _listScroll.y = Mathf.Max(0, _selectedError) * RowHeightPoints;
                return;
            }

            var filtered = FilteredChanges;
            int selectedRow;
            if (filtered == null)
            {
                _selectedChange = _changes.Count == 0 ? -1 : Mathf.Clamp(_selectedChange, 0, _changes.Count - 1);
                selectedRow = _selectedChange;
            }
            else
            {
                selectedRow = filtered.BinarySearch(_selectedChange);
                if (filtered.Count > 0 && selectedRow < 0)
                {
                    selectedRow = 0;
                    _selectedChange = filtered[0];
                }
            }

            _listScroll.y = Mathf.Max(0, selectedRow) * RowHeightPoints;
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
            bool showingErrors = _filter == Filter.Errors;
            var filtered = FilteredChanges;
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
                int index = filtered == null ? row : filtered[row];
                var rect = new Rect(0, row * RowHeightPoints, contentsWidth, RowHeightPoints);
                bool selected = index == (showingErrors ? _selectedError : _selectedChange);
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

        private string EmptyListMessage => _filter switch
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
            if (showingErrors)
            {
                if (_selectedError != index)
                {
                    _selectedError = index;
                    _detailScroll = Vector2.zero;
                    _showRawError = false;
                }
            }
            else if (_selectedChange != index)
            {
                _selectedChange = index;
                _detailScroll = Vector2.zero;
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
            bool showingErrors = _filter == Filter.Errors;
            if (showingErrors ? _selectedError < 0 : _selectedChange < 0 || FilteredChanges?.Count == 0)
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
                DrawErrorDetails(_selectedError, area.width);
            }
            else
            {
                var change = _changes[_selectedChange];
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

        private string GetErrorSummary(int index) => _plan.GetErrorSummary(index) ?? ErrorSummary(GetError(index));

        private string ErrorSummary(string error)
        {
            int lineEnd = error.IndexOf('\n');
            string summary = lineEnd < 0 ? error : error.Substring(0, lineEnd).TrimEnd('\r');
            if (_source != null && summary.StartsWith(_source.tooltip, StringComparison.OrdinalIgnoreCase))
            {
                summary = _source.text + summary.Substring(_source.tooltip.Length);
            }

            int separator = summary.IndexOf(": ", StringComparison.Ordinal);
            if (separator > 0 && summary.Substring(0, separator).EndsWith("Exception", StringComparison.Ordinal))
            {
                summary = summary.Substring(separator + 2);
            }

            if (string.IsNullOrWhiteSpace(summary))
            {
                return "未提供错误详情。";
            }

            const int SummaryCharacterLimit = 400;
            if (summary.Length <= SummaryCharacterLimit)
            {
                return summary;
            }

            int length = SummaryCharacterLimit;
            if (char.IsHighSurrogate(summary[length - 1]))
            {
                length--;
            }

            return summary.Substring(0, length) + "…";
        }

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

        private string StatusText => _plan?.Result switch
        {
            ExcelCommitResult.Applied when _applyError != null => "已应用，暂存清理失败",
            ExcelCommitResult.Applied => "已应用",
            ExcelCommitResult.Cancelled => "已取消",
            ExcelCommitResult.Failed => "应用变更失败",
            ExcelCommitResult.Pending when ErrorCount > 0 => $"有 {ErrorCount} 个错误，无法应用",
            ExcelCommitResult.Pending when _plan.CanCommit => "等待确认",
            ExcelCommitResult.Pending => "当前计划无法应用",
            _ => "预览已失效"
        };

        private void DrawFooter(float width, float height)
        {
            var footer = new Rect(0, height - FooterHeightPoints, width, FooterHeightPoints);
            GUI.Box(footer, GUIContent.none, _toolbarStyle);
            float y = footer.y + (FooterHeightPoints - ControlHeightPoints) * 0.5f;
            var apply = new Rect(width - InsetPoints - 132f, y, 132f, ControlHeightPoints);
            var cancel = new Rect(apply.x - GapPoints - 64f, y, 64f, ControlHeightPoints);
            string status = StatusText;
            GUI.Label(new Rect(InsetPoints, y, Mathf.Max(0, cancel.x - InsetPoints - GapPoints), ControlHeightPoints),
                new GUIContent(status, status), _rowStyle);
            bool pending = _plan?.Result == ExcelCommitResult.Pending;
            if (GUI.Button(cancel, pending ? "取消" : "关闭"))
            {
                _plan?.Commit(false);
                Close();
                GUIUtility.ExitGUI();
            }

            using var disabled = new EditorGUI.DisabledScope(_plan?.CanCommit != true);
            if (GUI.Button(apply, new GUIContent("应用全部变更…", "应用整批变更，包括当前筛选未显示的条目。")))
            {
                ConfirmApply();
            }
        }

        private void ConfirmApply()
        {
            var pending = _plan;
            string message = $"将应用整批导入计划。\n\n{ChangeSummary}";
            if (_target != null)
            {
                message += $"\n目标配表  {_target.tooltip}";
            }

            if (_source != null)
            {
                message += $"\n来源工作簿  {_source.tooltip}";
            }

            if (_deleted.Count > 0)
            {
                message += $"\n\n其中 {_deleted.Count} 项将被删除。";
            }

            if (EditorUtility.DisplayDialog("确认应用全部变更", message, "应用全部变更", "取消") &&
                ReferenceEquals(pending, _plan))
            {
                ApplyPlan();
                GUIUtility.ExitGUI();
            }
        }

        private void ApplyPlan()
        {
            if (_plan?.CanCommit != true)
            {
                return;
            }

            ExcelCommitResult result;
            try
            {
                result = _plan.Commit(true);
            }
            catch (Exception error) when (!(error is ExitGUIException))
            {
                // 若应用后释放暂存资源抛出异常，保留结果与原始错误供核查。
                _applyError = error.ToString();
                result = _plan.Result;
            }

            if (result == ExcelCommitResult.Applied)
            {
                try
                {
                    Applied?.Invoke();
                }
                finally
                {
                    if (_applyError == null)
                    {
                        Close();
                    }
                    else
                    {
                        ShowApplyErrors();
                    }
                }

                return;
            }

            ShowApplyErrors();
        }

        private void ShowApplyErrors()
        {
            SetFilter(Filter.Errors);
            _showDetails = true;
            Repaint();
        }

        private void RefreshLayout()
        {
            GUI.FocusControl(null);
            Repaint();
            GUIUtility.ExitGUI();
        }

        private void OnDisable() => _plan?.Dispose();
    }

    /// <summary>在同一窗口编辑工作簿选项、检查 JSON 预览并明确确认写入。</summary>
    public sealed class ExcelJsonWindow : EditorWindow
    {
        private const float ToolbarPadding = 6;
        private const float ControlHeight = 20;
        private const float ToolbarHeight = ControlHeight + ToolbarPadding * 2;
        private const float FooterHeight = 22;
        private const float PaneInset = 8;
        private const float WideWindowWidth = 720;
        private const int PreviewLineLimit = 200;
        private const int PreviewCharacterLimit = 16000;

        private static readonly string[] _pages = { "设置", "预览与结果" };
        private static readonly string[] _jsonSides = { "现有 JSON", "即将导出" };

        private string _workbook = string.Empty;
        private string _destination = string.Empty;
        private string _sheet = string.Empty;
        private string _excludedPrefix = string.Empty;
        private string _workbookPath;
        private string _destinationPath;
        private string _workbookIssue;
        private string _destinationIssue;
        private string _worksheetIssue;
        private ExcelImportPlan _preview;
        private string _previewWorkbook;
        private string _previewDestination;
        private ExcelChange _change;
        private (string Text, bool IsLimited) _before;
        private (string Text, bool IsLimited) _after;
        private bool _isPreviewInvalidated;
        private bool _isConfirmingExport;
        private bool _showPreviewPage;
        private bool _showExportOptions;
        private bool _showWorkbookGuide;
        private bool _showErrors;
        private bool _showExistingJson;
        private bool _isDarkSkin;
        private Vector2 _settingsScroll;
        private Vector2 _previewScroll;
        private Vector2 _confirmationScroll;
        private GUIStyle _toolbarStyle;
        private GUIStyle _pathStyle;
        private GUIStyle _jsonStyle;

        private bool CanGenerate => _workbookIssue == null && _destinationIssue == null;
        private bool CanExport => _preview?.CanCommit == true;
        private bool IsNewExport => _change?.Kind == ExcelChangeKind.Add;
        private string SheetLabel => _sheet.Length == 0 ? "默认首张" : _sheet;

        [MenuItem("YLFramework/数据/Excel 转 JSON", false, 32)]
        private static void Open() => GetWindow<ExcelJsonWindow>();

        private void OnEnable()
        {
            titleContent = new GUIContent("YL Excel 转 JSON");
            minSize = new Vector2(360, 240);
            ValidatePaths();
        }

        private void OnFocus()
        {
            ValidatePaths();
            Repaint();
        }

        private void OnDisable() => ReleasePreview();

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
            // 背景铺满顶栏，把控件留在底部分隔线以上。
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

        private IReadOnlyList<string> ReadSheetNames() =>
            MiniExcel.GetSheetNames(_workbookPath, new OpenXmlConfiguration { EnableSharedStringCache = false });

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

        private void BeginExportConfirmation()
        {
            if (CanExport)
            {
                _isConfirmingExport = true;
                _confirmationScroll = Vector2.zero;
                _showPreviewPage = true;
            }
        }

        private void CancelExportConfirmation() => _isConfirmingExport = false;

        private void DrawFooter()
        {
            var footer = new Rect(0, position.height - FooterHeight, position.width, FooterHeight);
            GUI.Box(footer, GUIContent.none, EditorStyles.toolbar);
            footer.xMin += PaneInset;
            footer.xMax -= PaneInset;
            string text = GetStatus();
            GUI.Label(footer, new GUIContent(text, text), _pathStyle);
        }

        private string GetStatus()
        {
            if (_isConfirmingExport)
            {
                return "待确认导出";
            }

            if (_preview != null)
            {
                return _preview.Result switch
                {
                    ExcelCommitResult.Applied => "已导出",
                    ExcelCommitResult.Failed => "导出失败",
                    _ when _preview.Errors.Count > 0 => $"有 {_preview.Errors.Count} 个错误",
                    _ when _change == null => "内容相同",
                    _ when IsNewExport => "新建文件",
                    _ => "覆盖已有文件"
                };
            }

            if (_isPreviewInvalidated)
            {
                return "待重新预览";
            }

            if (_workbook.Length == 0)
            {
                return "待选择工作簿";
            }

            if (_destination.Length == 0)
            {
                return "待填写 JSON 输出路径";
            }

            return CanGenerate ? "待预览" : "请检查输入路径";
        }

        private void SetWorkbook(string path)
        {
            if (path == _workbook)
            {
                return;
            }

            _workbook = path;
            _sheet = string.Empty;
            _worksheetIssue = null;
            ValidatePaths();
            InvalidatePreview();
        }

        private void SetDestination(string path)
        {
            if (path != _destination)
            {
                _destination = path;
                ValidatePaths();
                InvalidatePreview();
            }
        }

        private void SetSheet(string sheet)
        {
            if (sheet != _sheet)
            {
                _sheet = sheet;
                InvalidatePreview();
            }
        }

        private void SetExcludedPrefix(string prefix)
        {
            if (prefix != _excludedPrefix)
            {
                _excludedPrefix = prefix;
                InvalidatePreview();
            }
        }

        private void ValidatePaths()
        {
            _workbookIssue = ResolvePath(_workbook, ".xlsx", "请从顶栏选择或填写工作簿。", out _workbookPath);
            if (_workbookIssue == null && !File.Exists(_workbookPath))
            {
                _workbookIssue = "工作簿不存在或无法访问。";
            }

            _destinationIssue = ResolvePath(_destination, ".json", "请选择或填写 JSON 文件路径。", out _destinationPath);
            if (_destinationIssue == null)
            {
                if (!Directory.Exists(Path.GetDirectoryName(_destinationPath)))
                {
                    _destinationIssue = "输出目录不存在或无法访问。";
                }
                else if (Directory.Exists(_destinationPath))
                {
                    _destinationIssue = "JSON 输出路径应指向文件。";
                }
            }
        }

        private static string ResolvePath(string path, string extension, string emptyHint, out string fullPath)
        {
            fullPath = string.Empty;
            if (string.IsNullOrWhiteSpace(path))
            {
                return emptyHint;
            }

            try
            {
                if (!string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
                {
                    return $"文件扩展名必须为 {extension}。";
                }

                fullPath = Path.GetFullPath(path);
                return null;
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return "文件路径无效\n" + error.Message;
            }
        }

        private void GeneratePreview()
        {
            ReleasePreview();
            ValidatePaths();
            _isPreviewInvalidated = false;
            _worksheetIssue = null;
            if (!CanGenerate)
            {
                _showPreviewPage = false;
                return;
            }

            _previewWorkbook = _workbookPath;
            _previewDestination = _destinationPath;
            _preview = ExcelAuthoring.PreviewJson(_previewWorkbook, _previewDestination,
                _excludedPrefix, _sheet.Length == 0 ? null : _sheet);
            _change = _preview.Changes.Count == 0 ? null : _preview.Changes[0];
            if (_preview.CanCommit && _change != null)
            {
                _before = CreateExcerpt(_change.Before);
                _after = CreateExcerpt(_change.After);
            }

            _showExistingJson = false;
            _showErrors = false;
            _previewScroll = Vector2.zero;
            _showPreviewPage = true;
        }

        private static (string Text, bool IsLimited) CreateExcerpt(string json)
        {
            if (json == null)
            {
                return (string.Empty, false);
            }

            int length = Mathf.Min(json.Length, PreviewCharacterLimit);
            int lines = 1;
            for (int i = 0; i < length; i++)
            {
                if (json[i] == '\n' && lines++ == PreviewLineLimit && i + 1 < json.Length)
                {
                    length = i;
                    break;
                }
            }

            if (length == json.Length)
            {
                return (json, false);
            }

            if (length > 0 && char.IsHighSurrogate(json[length - 1]))
            {
                length--;
            }

            return (json.Substring(0, length).TrimEnd('\r'), true);
        }

        private void ExportPreview()
        {
            if (_isConfirmingExport && CanExport)
            {
                _isConfirmingExport = false;
                _preview.Commit(true);
                _previewScroll = Vector2.zero;
            }
        }

        private void DiscardPreview()
        {
            ReleasePreview();
            _showPreviewPage = false;
            _isPreviewInvalidated = false;
        }

        private void InvalidatePreview()
        {
            if (_preview != null)
            {
                _isPreviewInvalidated = true;
                ReleasePreview();
            }

            Repaint();
        }

        private void ReleasePreview()
        {
            _isConfirmingExport = false;
            _preview?.Dispose();
            _preview = null;
            _previewWorkbook = null;
            _previewDestination = null;
            _change = null;
            _before = default;
            _after = default;
        }

        private void RefreshLayout()
        {
            Repaint();
            GUIUtility.ExitGUI();
        }
    }
}
