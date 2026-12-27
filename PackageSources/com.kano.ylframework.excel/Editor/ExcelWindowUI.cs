using System;
using UnityEditor;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>Excel 三个窗口共用本包样式、操作行和页签。各窗口自行持有预览与确认状态。</summary>
    internal static class ExcelWindowUI
    {
        internal static bool Apply(VisualElement root)
        {
            root.Clear();
            if (!YLEditorTheme.Apply(root))
            {
                return false;
            }
            var path = FrameworkPackagePaths.AssetPath(typeof(ExcelWindowUI).Assembly, "Editor/ExcelWindow.uss");
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
            if (!sheet)
            {
                root.Add(new HelpBox($"未导入工作簿样式，请检查 {path}。", HelpBoxMessageType.Error));
                return false;
            }
            if (!root.styleSheets.Contains(sheet))
            {
                root.styleSheets.Add(sheet);
            }
            root.AddToClassList("excel-window");
            return true;
        }

        internal static VisualElement AddRegion(VisualElement parent, string style, string name = null)
        {
            var region = new VisualElement { name = name };
            region.AddToClassList(style);
            parent.Add(region);
            return region;
        }

        internal static Button AddButton(VisualElement parent, string name, string text, Action click, string style = null)
        {
            var button = new Button(click) { name = name, text = text, enableRichText = false };
            button.AddToClassList("excel-action");
            if (style != null)
            {
                button.AddToClassList(style);
            }
            parent.Add(button);
            return button;
        }

        internal static Label AddLabel(VisualElement parent, string name, string text, string style = null)
        {
            var label = new Label(text) { name = name, enableRichText = false };
            if (style != null)
            {
                label.AddToClassList(style);
            }
            parent.Add(label);
            return label;
        }

        internal static VisualElement AddTabs(VisualElement parent, string name, string[] labels, Action<int> choose)
        {
            var strip = AddRegion(parent, "yl-tab-strip", name);
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                var item = AddRegion(strip, "yl-tab-item");
                item.Add(new Button(() => choose(index)) { name = name + "-" + index, text = labels[index] });
                AddRegion(item, "yl-tab-underline").pickingMode = PickingMode.Ignore;
            }
            return strip;
        }

        internal static void SelectTab(VisualElement strip, int index)
        {
            for (int i = 0; i < strip.childCount; i++)
            {
                strip[i].EnableInClassList("yl-tab-active", i == index);
            }
        }
    }
}
