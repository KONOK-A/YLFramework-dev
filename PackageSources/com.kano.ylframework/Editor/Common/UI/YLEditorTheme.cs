using UnityEditor;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Common
{
    /// <summary>将 YL 编辑器主题限定在独立窗口的内容根。原生 Inspector 不使用此入口。</summary>
    internal static class YLEditorTheme
    {
        private const string Controls = "Editor/Common/UI/Styles/YLEditorControls.uss";

        internal static bool Apply(VisualElement root)
        {
            var path = FrameworkPackagePaths.AssetPath(typeof(YLEditorTheme).Assembly, Controls);
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
            if (!sheet)
            {
                root.Add(new HelpBox($"未导入编辑器样式，请检查 {path}。", HelpBoxMessageType.Error));
                return false;
            }

            if (!root.styleSheets.Contains(sheet))
            {
                root.styleSheets.Add(sheet);
            }
            root.AddToClassList("yl-shell");
            YLEditorInteraction.BindWindow(root);
            SetDark(root, EditorGUIUtility.isProSkin);
            return true;
        }

        // 工作台的 UXML 自带内容根，包含浮层的窗口外根只切换主题。
        internal static void SetDark(VisualElement root, bool dark)
        {
            root.EnableInClassList("yl-dark", dark);
            root.EnableInClassList("yl-light", !dark);
        }
    }
}
