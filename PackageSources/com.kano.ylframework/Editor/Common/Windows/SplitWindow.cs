using UnityEditor;
using UnityEngine;

namespace YLFramework.Editor.Common
{
    /// <summary>提供可拖动分隔线的左右分栏窗口框架，派生窗口分别绘制两侧内容。</summary>
    public class SplitWindow : EditorWindow
    {
        const int PanePadding = 1;

        /// <summary>随窗口序列化的左栏宽度比例，拖动时限制在 0.1 至 0.8 之间。</summary>
        [SerializeField]
        protected float horizontalSplitPercent = 0.3f;

        private Rect _horizontalSplitRect;

        private bool _isResizingHorizontal;

        /// <summary>是否在左右内容区域外绘制边框。</summary>
        protected bool ShowBorder = false;

        private bool _isLayout;

        /// <summary>读写左栏宽度比例；直接赋值不经过拖动时的范围限制，也不记录 Undo。</summary>
        public float HorizontalSplitPercent
        {
            get
            {
                return horizontalSplitPercent;
            }
            set
            {
                horizontalSplitPercent = value;
            }
        }


        /// <summary>处理分隔线的鼠标按下、拖动和释放，更新比例并在拖动期间请求重绘。</summary>
        private void HorizontalResize()
        {
            _horizontalSplitRect.Set(position.width * horizontalSplitPercent - PanePadding - 1, 0, PanePadding * 2 + 1, position.height);

            if (Event.current != null)
            {

                EditorGUIUtility.AddCursorRect(_horizontalSplitRect, MouseCursor.ResizeHorizontal);

                if (Event.current.type == EventType.MouseDown && _horizontalSplitRect.Contains(Event.current.mousePosition))
                {
                    _isResizingHorizontal = true;
                }

                if (_isResizingHorizontal)
                {
                    horizontalSplitPercent = Mathf.Clamp(Event.current.mousePosition.x / position.width, 0.1f, 0.8f);
                }

                if (Event.current.type == EventType.MouseUp)
                {
                    _isResizingHorizontal = false;
                }

                if (_isResizingHorizontal)
                {
                    Repaint();
                }
            }
        }

        /// <summary>处理分隔线拖动，依次绘制左栏、右栏和可选边框。</summary>
        /// <remarks>要保留默认布局，重写时调用基类一次，或只重写两侧的绘制钩子。完全接管布局时自行分配两侧区域。</remarks>
        protected virtual void OnGUI()
        {
            // 仅接受紧随 Layout 的 Repaint，避免在本窗口尚无对应布局时进入内容绘制。
            if (Event.current != null && Event.current.type == EventType.Repaint)
            {
                if (!_isLayout)
                {
                    return;
                }
            }

            _isLayout = Event.current != null && Event.current.type == EventType.Layout;

            Rect left = new Rect(0, 0, position.width * horizontalSplitPercent - PanePadding, position.height);
            Rect right = new Rect(left.width + _horizontalSplitRect.width, 0, position.width * (1 - horizontalSplitPercent) - PanePadding - 1, position.height);

            HorizontalResize();
            DrawGuiLeft(left);
            DrawGuiRight(right);

            if (ShowBorder)
            {
                GUI.Box(left, string.Empty, "GroupBox");
                GUI.Box(right, string.Empty, "GroupBox");
            }


            Vector2 half = Vector2.up * _horizontalSplitRect.height / 2;

            Color origin = Handles.color;
            Handles.color = _isResizingHorizontal ? Color.green : Color.white;
            Handles.DrawLine(_horizontalSplitRect.center - half, _horizontalSplitRect.center + half);

            Handles.color = origin;
        }

        /// <summary>默认布局先调用此钩子绘制左栏。基类留空，重写时无需调用基类。</summary>
        /// <param name="rect">窗口坐标系内分配给左栏的区域。</param>
        protected virtual void DrawGuiLeft(Rect rect)
        {
        }

        /// <summary>默认布局在左栏之后调用此钩子绘制右栏。基类留空，重写时无需调用基类。</summary>
        /// <param name="rect">窗口坐标系内分配给右栏的区域。</param>
        protected virtual void DrawGuiRight(Rect rect)
        {
        }

    }

    /// <summary>左右分栏的拖动与绘制，每个分隔条独立保存按下位置，分栏比例由窗口持有。</summary>
    internal struct WindowDivider
    {
        internal const float Width = 8;
        private float _dragOffset;

        internal static Color SeparatorColor => EditorGUIUtility.isProSkin
            ? new Color(0, 0, 0, 0.45f) : new Color(0, 0, 0, 0.2f);

        internal (Rect Left, Rect Right) Draw(EditorWindow window, Rect body, ref float split,
            float minLeftWidth, float minRightWidth)
        {
            float maxLeftWidth = body.width - minRightWidth - Width;
            float leftWidth = Mathf.Clamp(Mathf.Round(body.width * split), minLeftWidth, maxLeftWidth);
            var rect = new Rect(body.x + leftWidth, body.y, Width, body.height);
            int control = GUIUtility.GetControlID(FocusType.Passive, rect);
            var evt = Event.current;
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.ResizeHorizontal);
            switch (evt.GetTypeForControl(control))
            {
                case EventType.MouseDown when evt.button == 0 && rect.Contains(evt.mousePosition):
                    GUIUtility.hotControl = control;
                    _dragOffset = evt.mousePosition.x - rect.x;
                    evt.Use();
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == control:
                    float dragged = evt.mousePosition.x - _dragOffset - body.x;
                    split = Mathf.Clamp(dragged, minLeftWidth, maxLeftWidth) / body.width;
                    evt.Use();
                    window.Repaint();
                    break;
                case EventType.MouseUp when GUIUtility.hotControl == control:
                    GUIUtility.hotControl = 0;
                    evt.Use();
                    break;
                case EventType.Repaint:
                    var color = GUIUtility.hotControl == control ? GUI.skin.settings.selectionColor : SeparatorColor;
                    EditorGUI.DrawRect(new Rect(rect.center.x, rect.y, 1, rect.height), color);
                    break;
            }

            var left = body;
            left.xMax = rect.xMin;
            var right = body;
            right.xMin = rect.xMax;
            return (left, right);
        }
    }
}
