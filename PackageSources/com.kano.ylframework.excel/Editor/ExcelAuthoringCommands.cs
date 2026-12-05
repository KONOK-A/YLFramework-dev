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
                ShowPreview(ExcelAuthoring.PreviewList(path, values));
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
                ShowPreview(ExcelAuthoring.PreviewScriptableObjects(path, values, owner, assetFolder, initialize: initialize));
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
        public static ExcelPreviewWindow ShowPreview(ExcelImportPlan plan)
        {
            if (plan == null)
            {
                throw new ArgumentNullException(nameof(plan));
            }

            var window = ScriptableObject.CreateInstance<ExcelPreviewWindow>();
            window.SetPlan(plan);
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
        private ExcelImportPlan _plan;
        private Vector2 _scroll;
        /// <summary>窗口当前持有的计划；脚本重载后可能为空。</summary>
        public ExcelImportPlan Plan => _plan;
        /// <summary>窗口确认提交且计划结果为 Applied 后、关闭窗口前同步触发的通知。</summary>
        /// <remarks>订阅者异常不回滚已提交结果；通知结束或抛出异常后均关闭窗口。</remarks>
        public event Action Applied;
        // 释放旧计划后接管新计划。
        internal void SetPlan(ExcelImportPlan value)
        {
            _plan?.Dispose();
            _plan = value;
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("YL Excel 导入预览");
            minSize = new Vector2(620, 380);
        }
        // 展示计划诊断及差异，并处理显式确认、成功通知和取消。
        private void OnGUI()
        {
            if (_plan == null)
            {
                EditorGUILayout.HelpBox("预览已关闭或脚本已重载。请重新生成预览。", MessageType.Info);
                return;
            }
            EditorGUILayout.HelpBox("应用变更前，请检查新增、更新和删除项，并通过版本控制备份可能被覆盖或删除的资产。", MessageType.Info);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (var error in _plan.Errors)
            {
                EditorGUILayout.HelpBox(error, MessageType.Error);
            }

            foreach (var change in _plan.Changes)
            {
                var action = change.Kind switch
                {
                    ExcelChangeKind.Add => "新增",
                    ExcelChangeKind.Update => "更新",
                    ExcelChangeKind.Delete => "删除",
                    _ => change.Kind.ToString()
                };
                EditorGUILayout.LabelField(action + "  " + change.Key, EditorStyles.boldLabel);
                if (change.Before != null)
                {
                    EditorGUILayout.SelectableLabel("变更前：" + change.Before, EditorStyles.textArea, GUILayout.MinHeight(35));
                }

                if (change.After != null)
                {
                    EditorGUILayout.SelectableLabel("变更后：" + change.After, EditorStyles.textArea, GUILayout.MinHeight(35));
                }
            }
            EditorGUILayout.EndScrollView();
            var result = _plan.Result switch
            {
                ExcelCommitResult.Pending => "待确认",
                ExcelCommitResult.Applied => "已应用",
                ExcelCommitResult.Cancelled => "已取消",
                ExcelCommitResult.Failed => "失败",
                _ => _plan.Result.ToString()
            };
            EditorGUILayout.LabelField("结果", result);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!_plan.CanCommit))
                {
                    if (GUILayout.Button("应用变更") && EditorUtility.DisplayDialog("确认应用变更",
                        "是否应用全部变更（含删除项）？", "应用变更", "取消"))
                    {
                        if (_plan.Commit(true) == ExcelCommitResult.Applied)
                        {
                            try
                            {
                                Applied?.Invoke();
                            }
                            finally
                            {
                                Close();
                            }
                        }
                    }
                }
                if (GUILayout.Button("取消"))
                {
                    _plan.Commit(false);
                    Close();
                }
            }
        }
        // 在窗口停用时取消仍未处理的计划并释放暂存资源。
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
        private bool _showPreviewPage;
        private bool _showExportOptions;
        private bool _showWorkbookGuide;
        private bool _showErrors;
        private bool _showExistingJson;
        private bool _isDarkSkin;
        private Vector2 _settingsScroll;
        private Vector2 _previewScroll;
        private GUIStyle _toolbarStyle;
        private GUIStyle _pathStyle;
        private GUIStyle _jsonStyle;

        private bool CanGenerate => _workbookIssue == null && _destinationIssue == null;
        private bool CanExport => _preview?.CanCommit == true;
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
                DrawPane(body, ref _previewScroll, () => DrawPreview(body.width), DrawPreviewActions);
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
                    DrawPane(body, ref _previewScroll, () => DrawPreview(body.width), DrawPreviewActions);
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

            var content = new GUIContent(excerpt.Text);
            // 按可用宽度计算高度，避免一段不换行的字符串撑宽整个滚动区。
            float scrollbarWidth = Mathf.Max(16, GUI.skin.verticalScrollbar.fixedWidth);
            float textWidth = Mathf.Max(48, paneWidth - PaneInset * 2 - scrollbarWidth - _jsonStyle.margin.horizontal);
            float height = _jsonStyle.CalcHeight(content, textWidth);
            var area = GUILayoutUtility.GetRect(0, height, GUILayout.ExpandWidth(true));
            EditorGUI.SelectableLabel(area, excerpt.Text, _jsonStyle);
        }

        private void DrawPreviewActions(Rect area)
        {
            if (_preview == null)
            {
                return;
            }

            var left = new Rect(area.x, area.y, Mathf.Max(0, (area.width - 6) / 2), area.height);
            var right = new Rect(left.xMax + 6, area.y, left.width, area.height);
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
                ConfirmExport();
            }
        }

        private void ConfirmExport()
        {
            var pending = _preview;
            bool isOverwrite = _change == null || _change.Kind == ExcelChangeKind.Update;
            string effect = isOverwrite ? "将覆盖已有 JSON 文件。" : "将新建 JSON 文件。";
            if (EditorUtility.DisplayDialog("确认导出 JSON", effect + "\n\n" + _previewDestination,
                isOverwrite ? "覆盖并导出" : "导出", "取消") && ReferenceEquals(pending, _preview))
            {
                ExportPreview();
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

        private string GetStatus()
        {
            if (_preview != null)
            {
                return _preview.Result switch
                {
                    ExcelCommitResult.Applied => "已导出",
                    ExcelCommitResult.Failed => "导出失败",
                    _ when _preview.Errors.Count > 0 => $"有 {_preview.Errors.Count} 个错误",
                    _ when _change == null => "内容相同",
                    _ when _change.Kind == ExcelChangeKind.Add => "新建文件",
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
            if (CanExport)
            {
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
