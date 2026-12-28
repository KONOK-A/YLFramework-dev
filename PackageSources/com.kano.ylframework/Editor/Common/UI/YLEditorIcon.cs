using UnityEngine.UIElements;

namespace YLFramework.Editor.Common
{
    /// <summary>独立窗口中的操作图标。按钮保留原来的文字、焦点与点击区域，图形和着色交给共享样式。</summary>
    internal sealed class YLEditorIcon : VisualElement
    {
        private string _glyph;

        internal YLEditorIcon(string glyph, int? size = null)
        {
            pickingMode = PickingMode.Ignore;
            AddToClassList("yl-icon");
            if (size.HasValue)
            {
                style.width = size.Value;
                style.height = size.Value;
            }
            SetGlyph(glyph);
        }

        internal void SetGlyph(string glyph)
        {
            if (_glyph == glyph)
            {
                return;
            }
            if (_glyph != null)
            {
                RemoveFromClassList("yl-icon-" + _glyph);
            }
            _glyph = glyph;
            if (glyph != null)
            {
                AddToClassList("yl-icon-" + glyph);
            }
        }

        // 行复用时同时复位预览和占位样式，避免给业务纹理着色。
        internal static void BindPreview(Image view, EditorAssetTool.IconPreview preview)
        {
            view.image = preview.Asset && preview.Image ? preview.Image : null;
            view.tooltip = preview.Hint;
            view.EnableInClassList("yl-icon-triangle-alert", preview.Error != null);
            view.EnableInClassList("yl-icon-image-off", preview.Asset && !preview.Image);
        }

        internal static YLEditorIcon Leading(Button button, string glyph)
        {
            var icon = new YLEditorIcon(glyph);
            icon.AddToClassList("yl-icon-leading");
            button.style.paddingLeft = 23;
            button.Add(icon);
            return icon;
        }

        internal static YLEditorIcon Trailing(Button button, string glyph)
        {
            var icon = new YLEditorIcon(glyph, 12);
            icon.AddToClassList("yl-icon-trailing");
            button.style.paddingRight = 20;
            button.Add(icon);
            return icon;
        }

        internal static YLEditorIcon Dropdown(Button button)
        {
            var icon = Trailing(button, "chevron-right");
            icon.AddToClassList("yl-icon-down");
            return icon;
        }
    }
}
