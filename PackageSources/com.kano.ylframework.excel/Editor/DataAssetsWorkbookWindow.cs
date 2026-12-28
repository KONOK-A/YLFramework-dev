using System;
using System.IO;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.DataAssets;
using YLFramework.Editor.Common;
using YLFramework.Editor.DataAssets;
using static YLFramework.Integrations.Excel.Editor.ExcelWindowUI;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>为 DataAssets 配表选择工作簿，导出或打开独立的导入预览。</summary>
    /// <remarks>按配表 GUID 将成功导出或已应用导入的路径记入本机偏好，不把路径写进运行时资产。</remarks>
    public sealed class DataAssetsWorkbookWindow : EditorWindow
    {
        private const string SelectedRootMenu = "Assets/YLFramework/编辑数据工作簿";
        private const double PathRefreshIntervalSeconds = 1.0;

        [SerializeField] private ScriptableObjectConfigs configRoot;
        [SerializeField] private string workbookPath = string.Empty;
        private string _rootIssue;
        private string _pathIssue;
        private string _status;
        private string _exportError;
        private double _nextPathRefresh;
        private YLEditorForm _form;
        private ObjectField _rootField;
        private Label _rootMessage;
        private Label _rootPath;
        private VisualElement _workbookRow;
        private TextField _pathField;
        private Label _pathMessage;
        private Button _menu;
        private Button _export;
        private Button _preview;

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
                UpdateForm();
            }
        }

        private void CreateGUI()
        {
            _form = null;
            var root = rootVisualElement;
            if (!Apply(root))
            {
                return;
            }

            _form = new YLEditorForm(root, "从当前配表导出",
                "先在通用数据配置中保存配表与条目。导出和导入使用同一份配表，路径按配表分别记忆。", "从现有工作簿预览导入");
            _rootField = new ObjectField("配表")
            {
                name = "workbook-root",
                objectType = typeof(ScriptableObjectConfigs),
                allowSceneObjects = false,
                tooltip = "选择 Assets/ 下已保存的通用数据配表"
            };
            YLEditorForm.AddField(_form.Fields, _rootField, configRoot, value => SetRoot(value as ScriptableObjectConfigs));
            _rootMessage = YLEditorForm.AddIssue(_form.Fields, "workbook-root-issue", warning: true);
            _rootPath = AddLabel(_form.Fields, "workbook-root-path", "", "excel-muted");
            _rootPath.AddToClassList("excel-cut");
            _rootPath.style.unityTextOverflowPosition = TextOverflowPosition.Middle;
            _rootPath.selection.isSelectable = true;

            var output = AddRegion(_form.Fields, "excel-row", "workbook-output");
            AddLabel(output, null, "另选输出路径。覆盖会替换整个工作簿，包括其他工作表和格式。", "excel-muted")
                .AddToClassList("workbook-note");
            _export = AddButton(output, "workbook-export", "导出工作簿…", ExportWorkbook);

            _workbookRow = AddRegion(_form.Preview, "excel-row");
            _pathField = new TextField { name = "workbook-path" };
            YLEditorForm.AddField(_workbookRow, _pathField, workbookPath, SetWorkbook);
            AddButton(_workbookRow, "workbook-browse", "浏览…", Browse).tooltip = "选择现有 .xlsx 工作簿";
            _menu = AddButton(_workbookRow, "workbook-menu", "", ShowPathMenu);
            _menu.Add(new YLEditorIcon("ellipsis", 16));
            _menu.tooltip = "工作簿路径操作";
            YLEditorMenu.BindTrigger(_menu);
            var actions = AddRegion(_form.Preview, "excel-row", "workbook-input");
            _pathMessage = YLEditorForm.AddIssue(actions, "workbook-path-issue", warning: true);
            _pathMessage.AddToClassList("workbook-note");
            _preview = AddButton(actions, "workbook-preview", "预览导入", PreviewImport, "yl-primary");
            YLEditorInteraction.ShowClippedText(_form.Status, _form.Status);
            RefreshInputs();
        }

        private void UpdateForm()
        {
            if (_form == null)
            {
                return;
            }
            if (_rootField.value != configRoot)
            {
                _rootField.SetValueWithoutNotify(configRoot);
            }
            _rootPath.text = _rootPath.tooltip = configRoot ? AssetDatabase.GetAssetPath(configRoot) : "";
            _rootPath.style.display = string.IsNullOrEmpty(_rootPath.text) ? DisplayStyle.None : DisplayStyle.Flex;
            YLEditorForm.SetIssue(_rootMessage, _rootIssue);
            _workbookRow.SetEnabled(_rootIssue == null);
            if (_pathField.value != workbookPath)
            {
                _pathField.SetValueWithoutNotify(workbookPath);
            }
            _pathField.tooltip = string.IsNullOrEmpty(workbookPath) ? "选择或输入现有 .xlsx 路径" : workbookPath;
            bool hasInput = !string.IsNullOrWhiteSpace(workbookPath);
            _pathMessage.EnableInClassList("yl-warning", hasInput && _pathIssue != null);
            _pathMessage.EnableInClassList("excel-muted", !hasInput || _pathIssue == null);
            _pathMessage.text = _rootIssue != null ? "" : _pathIssue ?? "预览不会写入配表。";
            _export.SetEnabled(_rootIssue == null);
            _export.tooltip = _rootIssue ?? "另选 .xlsx 输出文件，无需填写下方导入路径。";
            _preview.SetEnabled(_rootIssue == null && _pathIssue == null);
            _preview.tooltip = _rootIssue ?? _pathIssue ?? "先检查变更，再确认应用。";
            _form.Status.text = _status ?? "";
            _form.Actions.style.display = string.IsNullOrEmpty(_status) ? DisplayStyle.None : DisplayStyle.Flex;
            _form.SetFailure(_exportError == null ? null : "无法导出工作簿。", _exportError);
        }

        private void Browse()
        {
            var root = configRoot;
            string path = EditorUtility.OpenFilePanel("选择 Excel 工作簿", string.Empty, "xlsx");
            if (this && configRoot == root && !string.IsNullOrEmpty(path))
            {
                SetWorkbook(path);
            }
        }

        private void ShowPathMenu()
        {
            RefreshInputs();
            var root = configRoot;
            string path = workbookPath;
            var menu = new YLEditorMenu();
            menu.Add("定位工作簿", () =>
            {
                if (this && root && configRoot == root && workbookPath == path)
                {
                    if (File.Exists(path))
                    {
                        EditorUtility.RevealInFinder(path);
                    }
                    RefreshInputs();
                }
            }, _rootIssue ?? _pathIssue);

            bool hasRecord = DataAssetsWorkbookMemory.TryGetPath(root, out string remembered);
            menu.Add("清除路径记录", () =>
            {
                if (!this || configRoot != root || !DataAssetsWorkbookMemory.TryGetPath(root, out string current) ||
                    current != remembered)
                {
                    return;
                }
                DataAssetsWorkbookMemory.Forget(root);
                if (workbookPath == remembered)
                {
                    SetWorkbook(string.Empty);
                }
            }, _rootIssue ?? (hasRecord ? null : "此配表没有路径记录"));
            menu.Open(_menu);
        }

        private void PreviewImport()
        {
            RefreshInputs();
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
                    UpdateForm();
                }
            };
        }

        private void ExportWorkbook()
        {
            RefreshInputs();
            if (_rootIssue != null)
            {
                return;
            }

            var root = configRoot;
            string path = EditorUtility.SaveFilePanel("导出 Excel 工作簿", string.Empty, root.name, "xlsx");
            ExportTo(root, path);
        }

        private void ExportTo(ScriptableObjectConfigs root, string path)
        {
            if (!this || !root || root != configRoot || string.IsNullOrEmpty(path))
            {
                return;
            }

            try
            {
                var output = ExcelOutput.Capture(path, "工作簿目标已变更。请重新选择导出路径。");
                if (output.ExistedAtCapture && !EditorUtility.DisplayDialog("覆盖工作簿",
                        "将覆盖整个工作簿，包括其他工作表和格式。\n\n" + path, "覆盖并导出", "取消"))
                {
                    return;
                }
                if (!this || !root || root != configRoot)
                {
                    return;
                }

                DataAssetsExcelCommands.ExportWorkbook(root, output);
            }
            catch (Exception error) when (error is not ExitGUIException)
            {
                if (this && configRoot == root)
                {
                    _status = "导出失败";
                    _exportError = path + "\n\n" + error;
                    UpdateForm();
                    if (_form != null)
                    {
                        _form.Scroll.scrollOffset = Vector2.zero;
                    }
                }
                return;
            }

            if (this && configRoot == root)
            {
                SetWorkbook(path);
                _status = "已导出工作簿";
                UpdateForm();
            }
        }

        private void SetWorkbook(string path)
        {
            workbookPath = path;
            _status = null;
            _exportError = null;
            RefreshInputs();
        }

        private void RefreshInputs()
        {
            ValidateInputs();
            UpdateForm();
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
                _pathIssue = "选择或输入 .xlsx 路径。";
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
