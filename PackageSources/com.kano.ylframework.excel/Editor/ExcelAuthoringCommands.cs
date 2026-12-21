using System;
using System.Collections.Generic;
using System.IO;
using MiniExcelLibs;
using MiniExcelLibs.OpenXml;
using UnityEditor;
using UnityEngine;
using Filter = YLFramework.Integrations.Excel.Editor.ExcelPreviewSelection.Filter;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>用编辑器文件对话框发起工作簿导出或导入预览，取消选择不会创建计划或写入文件。</summary>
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
        /// <exception cref="ArgumentNullException">确认导出后发现集合为 null。</exception>
        /// <exception cref="InvalidOperationException">存在空行、字段协议冲突或没有可导出的字段。</exception>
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
        /// <remarks>确认导入会保存变更，并删除表中缺少的自有旧条目。取消或关闭预览不会执行导入。</remarks>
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
        /// <exception cref="ArgumentNullException">确认导出后发现集合为 null。</exception>
        /// <exception cref="InvalidOperationException">行资产缺失、ID 缺失或重复，或导出字段冲突。</exception>
        public static void ExportScriptableObjects<T>(IEnumerable<T> values) where T : ScriptableObject
        {
            string path = SavePath();
            if (path.Length != 0)
            {
                ExcelAuthoring.ScriptableObjectToExcel(values, path);
            }
        }
        /// <summary>创建独立预览窗口并交给窗口管理计划，停用时自动取消未提交的计划。</summary>
        /// <param name="plan">一次性导入计划，显示失败时也会尝试释放。</param>
        /// <returns>已显示的窗口，可订阅其 Applied 事件。</returns>
        /// <exception cref="ArgumentNullException">导入计划为 null。</exception>
        public static ExcelPreviewWindow ShowPreview(ExcelImportPlan plan) => ShowPreviewWithContext(plan, null, null);

        internal static ExcelPreviewWindow ShowPreviewWithContext(ExcelImportPlan plan, string sourcePath, string targetAssetPath)
        {
            if (plan == null)
            {
                throw new ArgumentNullException(nameof(plan));
            }

            ExcelPreviewWindow window = null;
            try
            {
                window = ScriptableObject.CreateInstance<ExcelPreviewWindow>();
                window.SetPlan(plan);
                window.SetContext(sourcePath, targetAssetPath);
                window.ShowUtility();
                return window;
            }
            catch
            {
                try
                {
                    if (window)
                    {
                        window.Close();
                    }
                }
                finally
                {
                    plan.Dispose();
                }
                throw;
            }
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
    public sealed partial class ExcelPreviewWindow : EditorWindow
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

        private readonly ExcelPreviewSelection _selection = new ExcelPreviewSelection();
        private ExcelImportPlan _plan;
        private IReadOnlyList<ExcelChange> _changes;
        private IReadOnlyList<string> _errors;
        private string _applyError;
        private GUIContent _source;
        private GUIContent _target;

        private bool _showDetails;
        private bool _showRawError;
        private Vector2 _listScroll;
        private Vector2 _detailScroll;
        private GUIStyle _toolbarStyle;
        private GUIStyle _rowStyle;
        private GUIStyle _textStyle;
        private bool _isDarkSkin;

        /// <summary>窗口持有的当前计划，供外部查看结果。脚本重载后可能为 null，不要另行提交或释放。</summary>
        public ExcelImportPlan Plan => _plan;
        /// <summary>窗口提交得到 Applied 后按订阅顺序同步通知，关闭窗口前触发。</summary>
        /// <remarks>
        /// <para>暂存清理失败时仍通知一次并保留错误窗口。监听抛错会中断后续通知，不撤销已提交的变更。</para>
        /// <para>此时计划已终结，不会再次执行写入。提前停止监听时使用 -= 解除订阅。</para>
        /// </remarks>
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

            _selection.Reset(_changes);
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

        private void SetFilter(Filter filter)
        {
            int row = _selection.SetFilter(filter, _changes.Count, ErrorCount);
            _listScroll = Vector2.zero;
            _detailScroll = Vector2.zero;
            _showDetails = false;
            _showRawError = false;
            _listScroll.y = Mathf.Max(0, row) * RowHeightPoints;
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
            string message = $"将应用整批导入计划。\n\n{_selection.ChangeSummary}";
            if (_target != null)
            {
                message += $"\n目标配表  {_target.tooltip}";
            }

            if (_source != null)
            {
                message += $"\n来源工作簿  {_source.tooltip}";
            }

            if (_selection.DeleteCount > 0)
            {
                message += $"\n\n其中 {_selection.DeleteCount} 项将被删除。";
            }

            // 对话框返回时只允许提交被确认的那一份计划，不能将确认沿用到新预览。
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

            // 以提交结果决定是否通知，以清理错误决定是否保留窗口。清理失败不能让用户重复执行已经落盘的导入。
            var result = ExcelPreviewCommit.Apply(_plan, out _applyError);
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
    public sealed partial class ExcelJsonWindow : EditorWindow
    {
        private const float ToolbarPadding = 6;
        private const float ControlHeight = 20;
        private const float ToolbarHeight = ControlHeight + ToolbarPadding * 2;
        private const float FooterHeight = 22;
        private const float PaneInset = 8;
        private const float WideWindowWidth = 720;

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

        private IReadOnlyList<string> ReadSheetNames() =>
            MiniExcel.GetSheetNames(_workbookPath, new OpenXmlConfiguration { EnableSharedStringCache = false });

        private void BeginExportConfirmation()
        {
            if (CanExport)
            {
                _isConfirmingExport = true;
                _confirmationScroll = Vector2.zero;
                _showPreviewPage = true;
            }
        }

        // 这里只退出写入确认，保留当前计划供继续核对。放弃预览或更改设置才会取消计划。
        private void CancelExportConfirmation() => _isConfirmingExport = false;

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
            _workbookIssue = ExcelJsonPaths.CheckWorkbook(_workbook, out _workbookPath);
            _destinationIssue = ExcelJsonPaths.CheckDestination(_destination, out _destinationPath);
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
            // JSON 后端按输出文件生成差异，最多一项。无差异仍可能有可提交的写入计划。
            _change = _preview.Changes.Count == 0 ? null : _preview.Changes[0];
            if (_preview.CanCommit && _change != null)
            {
                _before = ExcelPreviewText.CreateExcerpt(_change.Before);
                _after = ExcelPreviewText.CreateExcerpt(_change.After);
            }

            _showExistingJson = false;
            _showErrors = false;
            _previewScroll = Vector2.zero;
            _showPreviewPage = true;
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
