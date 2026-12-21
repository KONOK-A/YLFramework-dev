using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using YLFramework.DataAssets;
using YLFramework.Editor.DataAssets;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>为 DataAssets 配表选择工作簿，导出或打开独立的导入预览。</summary>
    /// <remarks>按配表 GUID 将成功导出或已应用导入的路径记入本机偏好，不把路径写进运行时资产。</remarks>
    public sealed class DataAssetsWorkbookWindow : EditorWindow
    {
        private const string SelectedRootMenu = "Assets/YLFramework/编辑数据工作簿";
        private const float InsetPoints = 8f;
        private const float RowHeightPoints = 22f;
        private const float LabelWidthPoints = 58f;
        private const float GapPoints = 4f;
        private const float BrowseWidthPoints = 64f;
        private const float MenuWidthPoints = 30f;
        private const float ActionWidthPoints = 104f;
        private const float FooterHeightPoints = 36f;
        private const double PathRefreshIntervalSeconds = 1.0;

        [SerializeField] private ScriptableObjectConfigs configRoot;
        [SerializeField] private string workbookPath = string.Empty;
        private Vector2 _scroll;
        private string _rootIssue;
        private string _pathIssue;
        private string _status;
        private string _exportError;
        private bool _showExportError;
        private GUIStyle _footerStyle;
        private bool _isDarkSkin;
        private double _nextPathRefresh;

        /// <summary>打开或复用工作簿面板，并恢复指定配表的本机路径记录。</summary>
        /// <param name="root">要绑定的配表根，传 null 时等待用户选择。</param>
        /// <returns>已切换到本次目标的面板，打开本身不会读写配表内容。</returns>
        public static DataAssetsWorkbookWindow Open(ScriptableObjectConfigs root)
        {
            var window = GetWindow<DataAssetsWorkbookWindow>();
            window.SetRoot(root);
            return window;
        }

        /// <summary>切换配表并以其最近记录替换窗口中的工作簿路径。</summary>
        /// <param name="root">要操作的配表根，为 null 或没有记录时清空路径栏。</param>
        public void SetRoot(ScriptableObjectConfigs root)
        {
            configRoot = root;
            SetWorkbook(DataAssetsWorkbookMemory.TryGetPath(root, out var remembered) ? remembered : string.Empty);
        }

        [MenuItem("YLFramework/数据/Excel 数据工作簿", false, 31)]
        [MenuItem(SelectedRootMenu, false, 2110)]
        private static void OpenSelected() => Open(Selection.activeObject as ScriptableObjectConfigs);

        [MenuItem(SelectedRootMenu, true)]
        private static bool HasRoot() =>
            DataAssetsExcelCommands.IsSavedRoot(Selection.activeObject as ScriptableObjectConfigs);

        private void OnEnable()
        {
            titleContent = new GUIContent("YL Excel 数据工作簿");
            minSize = new Vector2(360, 240);
            ValidateInputs();
        }

        private void OnFocus() => RefreshInputs();

        private void OnProjectChange() => RefreshInputs();

        private void OnInspectorUpdate()
        {
            double now = EditorApplication.timeSinceStartup;
            if (focusedWindow != this || _rootIssue != null || now < _nextPathRefresh)
            {
                return;
            }

            _nextPathRefresh = now + PathRefreshIntervalSeconds;
            string previousIssue = _pathIssue;
            ValidateWorkbookPath();
            if (previousIssue != _pathIssue)
            {
                Repaint();
            }
        }

        private void OnGUI()
        {
            var footer = new Rect(0, position.height - FooterHeightPoints, position.width, FooterHeightPoints);
            var body = new Rect(InsetPoints, InsetPoints, Mathf.Max(0, position.width - InsetPoints * 2),
                Mathf.Max(0, footer.y - InsetPoints * 2));
            using (new GUILayout.AreaScope(body))
            using (var scroll = new EditorGUILayout.ScrollViewScope(_scroll))
            {
                _scroll = scroll.scrollPosition;
                DrawInputs();
                if (_exportError != null)
                {
                    EditorGUILayout.Space(InsetPoints);
                    DrawExportError(body.width);
                }
            }

            DrawFooter(footer);
        }

        private void DrawInputs()
        {
            var rootRow = EditorGUILayout.GetControlRect(false, RowHeightPoints);
            EditorGUI.LabelField(new Rect(rootRow.x, rootRow.y, LabelWidthPoints, RowHeightPoints),
                new GUIContent("配表", "选择 Assets/ 下已保存的通用数据配表。"));
            float fieldHeight = EditorGUIUtility.singleLineHeight;
            var rootField = new Rect(rootRow.x + LabelWidthPoints, rootRow.center.y - fieldHeight / 2,
                Mathf.Max(0, rootRow.width - LabelWidthPoints), fieldHeight);
            EditorGUI.BeginChangeCheck();
            var selected = (ScriptableObjectConfigs)EditorGUI.ObjectField(rootField, configRoot,
                typeof(ScriptableObjectConfigs), false);
            if (EditorGUI.EndChangeCheck())
            {
                SetRoot(selected);
            }

            if (_rootIssue != null)
            {
                DrawFieldMessage(_rootIssue);
            }

            var row = EditorGUILayout.GetControlRect(false, RowHeightPoints);
            EditorGUI.LabelField(new Rect(row.x, row.y, LabelWidthPoints, RowHeightPoints),
                new GUIContent("工作簿", "选择现有 .xlsx 文件。导出时可另选文件。"));
            var menu = new Rect(row.xMax - MenuWidthPoints, row.y, MenuWidthPoints, RowHeightPoints);
            var browse = new Rect(menu.xMin - GapPoints - BrowseWidthPoints, row.y, BrowseWidthPoints, RowHeightPoints);
            var field = new Rect(row.x + LabelWidthPoints, row.center.y - fieldHeight / 2,
                Mathf.Max(0, browse.xMin - GapPoints - row.x - LabelWidthPoints), fieldHeight);
            using (new EditorGUI.DisabledScope(_rootIssue != null))
            {
                string path = EditorGUI.TextField(field, workbookPath);
                if (path != workbookPath)
                {
                    SetWorkbook(path);
                }

                if (Event.current.type == EventType.Repaint && !string.IsNullOrEmpty(workbookPath))
                {
                    GUI.Label(field, new GUIContent(string.Empty, workbookPath), GUIStyle.none);
                }

                if (GUI.Button(browse, new GUIContent("浏览…", "选择现有 .xlsx 工作簿。")))
                {
                    path = EditorUtility.OpenFilePanel("选择 Excel 工作簿", string.Empty, "xlsx");
                    if (!string.IsNullOrEmpty(path))
                    {
                        SetWorkbook(path);
                        GUI.FocusControl(null);
                    }
                }

                if (GUI.Button(menu, new GUIContent("⋯", "工作簿路径操作")))
                {
                    ShowPathMenu(menu);
                }
            }

            if (_rootIssue == null && _pathIssue != null)
            {
                DrawFieldMessage(_pathIssue);
            }
        }

        private static void DrawFieldMessage(string message)
        {
            using var row = new EditorGUILayout.HorizontalScope();
            GUILayout.Space(LabelWidthPoints + EditorStyles.wordWrappedMiniLabel.margin.left);
            GUILayout.Label(message, EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawFooter(Rect footer)
        {
            bool isDark = EditorGUIUtility.isProSkin;
            if (_footerStyle == null || _isDarkSkin != isDark)
            {
                _isDarkSkin = isDark;
                _footerStyle = new GUIStyle(EditorStyles.toolbar) { fixedHeight = 0 };
            }

            GUI.Box(footer, GUIContent.none, _footerStyle);
            float controlY = footer.center.y - RowHeightPoints / 2;
            var preview = new Rect(footer.xMax - InsetPoints - ActionWidthPoints, controlY, ActionWidthPoints, RowHeightPoints);
            var export = new Rect(preview.xMin - GapPoints - ActionWidthPoints, controlY, ActionWidthPoints, RowHeightPoints);
            if (!string.IsNullOrEmpty(_status))
            {
                var status = new Rect(InsetPoints, controlY, Mathf.Max(0, export.xMin - InsetPoints * 2), RowHeightPoints);
                GUI.Label(status, new GUIContent(_status, _status), EditorStyles.miniLabel);
            }

            using (new EditorGUI.DisabledScope(_rootIssue != null))
            {
                if (GUI.Button(export, new GUIContent("导出工作簿…", "选择 .xlsx 输出文件。覆盖时会替换整个工作簿。")))
                {
                    ExportWorkbook();
                }

                using (new EditorGUI.DisabledScope(_pathIssue != null))
                {
                    if (GUI.Button(preview, new GUIContent("预览导入", "先检查变更，再确认应用。")))
                    {
                        PreviewImport();
                    }
                }
            }
        }

        private void ShowPathMenu(Rect anchor)
        {
            ValidateInputs();
            var root = configRoot;
            string path = workbookPath;
            var menu = new GenericMenu();
            var locate = new GUIContent("定位工作簿");
            if (_pathIssue == null)
            {
                menu.AddItem(locate, false, () =>
                {
                    if (File.Exists(path))
                    {
                        EditorUtility.RevealInFinder(path);
                    }
                    RefreshInputs();
                });
            }
            else
            {
                menu.AddDisabledItem(locate);
            }

            var forget = new GUIContent("清除路径记录");
            if (_rootIssue == null && DataAssetsWorkbookMemory.TryGetPath(root, out string remembered))
            {
                menu.AddItem(forget, false, () =>
                {
                    DataAssetsWorkbookMemory.Forget(root);
                    if (this && configRoot == root && string.Equals(workbookPath, remembered, StringComparison.Ordinal))
                    {
                        SetWorkbook(string.Empty);
                        Repaint();
                    }
                });
            }
            else
            {
                menu.AddDisabledItem(forget);
            }

            menu.DropDown(anchor);
        }

        private void PreviewImport()
        {
            ValidateInputs();
            if (_rootIssue != null || _pathIssue != null)
            {
                return;
            }

            // 预览窗口可能比当前面板存活得更久。路径始终记在发起预览的根上，仅在面板仍显示原目标时更新提示。
            var root = configRoot;
            string path = workbookPath;
            var preview = ExcelAuthoringCommands.ShowPreviewWithContext(DataAssetsExcelCommands.PreviewImport(root, path),
                path, AssetDatabase.GetAssetPath(root));
            preview.Applied += () =>
            {
                if (!root)
                {
                    return;
                }

                DataAssetsWorkbookMemory.Remember(root, path);
                if (this && configRoot == root && workbookPath == path)
                {
                    _status = "已应用导入变更";
                    Repaint();
                }
            };
        }

        private void ExportWorkbook()
        {
            ValidateInputs();
            if (_rootIssue != null)
            {
                return;
            }

            var root = configRoot;
            string path = EditorUtility.SaveFilePanel("导出 Excel 工作簿", string.Empty, root.name, "xlsx");
            if (string.IsNullOrEmpty(path) || (File.Exists(path) && !EditorUtility.DisplayDialog("覆盖工作簿",
                    "将覆盖整个工作簿，包括其他工作表和格式。\n\n" + path, "覆盖并导出", "取消")))
            {
                return;
            }

            _showExportError = false;
            try
            {
                DataAssetsExcelCommands.Export(root, path);
                SetWorkbook(path);
                _status = "已导出工作簿";
            }
            catch (Exception error) when (error is not ExitGUIException)
            {
                _status = "导出失败";
                _exportError = path + "\n\n" + error;
            }
        }

        private void DrawExportError(float width)
        {
            EditorGUILayout.HelpBox("无法导出工作簿。请展开错误详情。", MessageType.Error);
            _showExportError = EditorGUILayout.Foldout(_showExportError, "错误详情", true);
            if (!_showExportError)
            {
                return;
            }

            if (GUILayout.Button("复制错误", GUILayout.Width(ActionWidthPoints)))
            {
                EditorGUIUtility.systemCopyBuffer = _exportError;
            }

            var style = EditorStyles.wordWrappedLabel;
            float textWidth = Mathf.Max(1f, width - InsetPoints * 2 - GUI.skin.verticalScrollbar.fixedWidth);
            float textHeight = style.CalcHeight(new GUIContent(_exportError), textWidth);
            EditorGUILayout.SelectableLabel(_exportError, style, GUILayout.Height(textHeight));
        }

        private void SetWorkbook(string path)
        {
            workbookPath = path;
            _status = null;
            _exportError = null;
            _showExportError = false;
            ValidateInputs();
        }

        private void RefreshInputs()
        {
            ValidateInputs();
            Repaint();
        }

        private void ValidateInputs()
        {
            _rootIssue = !configRoot ? "请选择通用数据配表。" :
                DataAssetsExcelCommands.IsSavedRoot(configRoot) ? null : "请选择 Assets/ 下已保存的配表。";
            ValidateWorkbookPath();
        }

        private void ValidateWorkbookPath()
        {
            if (string.IsNullOrWhiteSpace(workbookPath))
            {
                _pathIssue = "选择或输入现有工作簿的路径。";
            }
            else if (!workbookPath.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                _pathIssue = "请选择 .xlsx 文件。";
            }
            else
            {
                _pathIssue = File.Exists(workbookPath) ? null : "工作簿不存在。";
            }
        }
    }
}
