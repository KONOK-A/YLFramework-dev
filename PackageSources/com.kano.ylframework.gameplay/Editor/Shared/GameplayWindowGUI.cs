using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Common;

#if UNITY_6000_2_OR_NEWER
using EntryTree = UnityEditor.IMGUI.Controls.TreeView<int>;
#else
using EntryTree = UnityEditor.IMGUI.Controls.TreeView;
#endif

namespace YLFramework.Editor.Domain
{
    /// <summary>玩法配表的目录和图标规则，以及公开 IMGUI 扩展树仍在使用的绘制方法。</summary>
    internal static class GameplayWindowGUI
    {
        private const float IconWidth = 40;
        private const float IdWidth = 68;

        internal static bool TrySelectTableFolder(EditorWindow window, string title, out string path)
        {
            string folder = EditorUtility.OpenFolderPanel(title, Application.dataPath, string.Empty);
            if (string.IsNullOrEmpty(folder))
            {
                path = null;
                return false;
            }

            path = FileUtil.GetProjectRelativePath(folder);
            if (!string.IsNullOrEmpty(path) &&
                (path == "Assets" || path.StartsWith("Assets/", StringComparison.Ordinal)) &&
                AssetDatabase.IsValidFolder(path))
            {
                return true;
            }
            window.ShowNotification(new GUIContent("请选择 Assets 内的目录。"));
            return false;
        }

        internal static int NextTableStartId(IEnumerable<int> startIds) =>
            Mathf.Max(0, startIds.DefaultIfEmpty().Max()) + 1000;

        internal static IEnumerable<int> VisibleSelection(EntryTree tree, Func<int, bool> contains = null)
        {
            var selected = tree.GetSelection();
            if (selected.Count == 0)
            {
                return selected;
            }
            if (contains != null && string.IsNullOrEmpty(tree.searchString))
            {
                return selected.Where(contains);
            }
            if (selected.Count == 1)
            {
                return tree.GetRows().Any(row => row.id == selected[0]) ? selected : Array.Empty<int>();
            }

            // 筛选后全选时，只扫描一次结果列表。
            var visible = new HashSet<int>(tree.GetRows().Select(row => row.id));
            return selected.Where(visible.Contains);
        }

        internal static GUIContent GetIcon(string project, string address)
        {
            if (string.IsNullOrEmpty(project) && string.IsNullOrEmpty(address))
            {
                return new GUIContent("—", "未设置图标");
            }
            var icon = string.IsNullOrEmpty(project) || string.IsNullOrEmpty(address)
                ? new GUIContent(string.Empty, "请补全图标的 Project ID 和项目内路径。")
                : EditorAssetTool.GetTextureGuiContent(project, address);
            if (!string.IsNullOrEmpty(icon.tooltip))
            {
                icon.image = EditorGUIUtility.IconContent("console.warnicon.sml").image;
            }
            return icon;
        }

        internal static void DrawListRow(Rect row, GUIContent icon, int id, string name, string description,
            bool selected, bool focused)
        {
            var iconRect = new Rect(row.x + 5, row.center.y - 11, 22, 22);
            GUI.Label(iconRect, icon ?? GUIContent.none, icon?.image ? GUIStyle.none : EditorStyles.centeredGreyMiniLabel);
            row.y += (row.height - EditorGUIUtility.singleLineHeight) / 2;
            row.height = EditorGUIUtility.singleLineHeight;
            var idRect = new Rect(row.x + IconWidth, row.y, IdWidth, row.height);
            EntryTree.DefaultGUI.Label(idRect, id.ToString(), selected, focused);
            var nameRect = new Rect(idRect.xMax, row.y, Mathf.Max(0, row.xMax - idRect.xMax - 4), row.height);
            EntryTree.DefaultGUI.Label(nameRect, name, selected, focused);
            GUI.Label(nameRect, new GUIContent(string.Empty, $"{name}  ·  ID {id}\n{description}".TrimEnd()), GUIStyle.none);
        }
    }
}
