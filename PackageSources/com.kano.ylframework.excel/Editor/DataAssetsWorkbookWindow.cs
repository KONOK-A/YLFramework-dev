using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using YLFramework.DataAssets;
using YLFramework.Editor.DataAssets;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>Excel拥有的DataAssets工作簿面板；不要求Gameplay，也不向普通Inspector添加后端依赖。</summary>
    public sealed class DataAssetsWorkbookWindow : EditorWindow
    {
        private const string SelectedRootMenu = "Assets/YLFramework/编辑数据工作簿";

        [SerializeField] private ScriptableObjectConfigs _root;
        [SerializeField] private string _path = string.Empty;

        /// <summary>打开面板并读取根的既有GUID偏好，不改配置资产。</summary>
        public static DataAssetsWorkbookWindow Open(ScriptableObjectConfigs root)
        {
            var window = GetWindow<DataAssetsWorkbookWindow>();
            window.SetRoot(root);
            return window;
        }

        /// <summary>切换根并恢复该根的本机工作簿路径。</summary>
        public void SetRoot(ScriptableObjectConfigs root)
        {
            _root = root;
            _path = DataAssetsWorkbookMemory.TryGetPath(root, out var remembered) ? remembered : string.Empty;
        }

        [MenuItem("YLFramework/数据/Excel 数据工作簿", false, 31)]
        [MenuItem(SelectedRootMenu, false, 2110)]
        private static void OpenSelected() => Open(Selection.activeObject as ScriptableObjectConfigs);

        [MenuItem(SelectedRootMenu, true)]
        private static bool HasRoot() =>
            DataAssetsExcelCommands.IsSavedRoot(Selection.activeObject as ScriptableObjectConfigs);

        private void OnEnable() => titleContent = new GUIContent("YL Excel 数据工作簿");

        private void OnGUI()
        {
            EditorGUI.BeginChangeCheck();
            var selected = (ScriptableObjectConfigs)EditorGUILayout.ObjectField("配置根", _root, typeof(ScriptableObjectConfigs), false);
            if (EditorGUI.EndChangeCheck())
                SetRoot(selected);
            _path = EditorGUILayout.TextField("工作簿", _path);
            using (new EditorGUI.DisabledScope(!DataAssetsExcelCommands.IsSavedRoot(_root)))
            {
                if (GUILayout.Button("选择已有工作簿"))
                {
                    var path = EditorUtility.OpenFilePanel("选择通用数据工作簿", string.Empty, "xlsx");
                    if (!string.IsNullOrEmpty(path))
                        _path = path;
                }
                using (new EditorGUI.DisabledScope(!File.Exists(_path)))
                {
                    if (GUILayout.Button("预览导入"))
                    {
                        var root = _root;
                        var path = _path;
                        var preview = ExcelAuthoringCommands.ShowPreview(DataAssetsExcelCommands.PreviewImport(root, path));
                        preview.Applied += () =>
                        {
                            if (!root)
                                return;
                            root.ClearCache();
                            DataAssetsWorkbookMemory.Remember(root, path);
                        };
                    }
                    if (GUILayout.Button("打开工作簿所在目录"))
                        EditorUtility.RevealInFinder(_path);
                }
                if (GUILayout.Button("导出工作簿"))
                {
                    var path = EditorUtility.SaveFilePanel("导出通用数据工作簿", string.Empty, _root.name, "xlsx");
                    if (!string.IsNullOrEmpty(path) && (!File.Exists(path) || EditorUtility.DisplayDialog("覆盖工作簿",
                        "覆盖整个工作簿？现有工作表和格式将被替换。\n" + path, "覆盖", "取消")))
                    {
                        try
                        {
                            DataAssetsExcelCommands.Export(_root, path);
                            _path = path;
                        }
                        catch (Exception error) { EditorUtility.DisplayDialog("Excel 导出失败", error.Message, "关闭"); }
                    }
                }
                if (GUILayout.Button("忘记工作簿路径"))
                {
                    DataAssetsWorkbookMemory.Forget(_root);
                    _path = string.Empty;
                }
            }
            EditorGUILayout.HelpBox(
                "导出或应用变更成功后，会在本机记录当前配置根的工作簿路径。「忘记工作簿路径」只清除此记录。",
                MessageType.Info);
        }
    }
}
