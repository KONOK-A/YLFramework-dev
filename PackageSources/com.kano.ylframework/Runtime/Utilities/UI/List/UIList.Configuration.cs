using UnityEngine;
using UnityEngine.UI;

namespace YLFramework.UI
{
    /// <summary>在 UIList Inspector 选择实例数量策略，开始绘制前设置。</summary>
    public enum UIListMode
    {
        /// <summary>默认全量展示，可省略滚动组件。</summary>
        Normal,

        /// <summary>仅展示视口和缓冲范围，必须配置 ScrollRect。</summary>
        Virtual
    }

    /// <summary>在 UIList Inspector 选择条目排列方式。</summary>
    public enum UIListLayout
    {
        /// <summary>默认从上向下排列，支持动态高度。</summary>
        Vertical,

        /// <summary>从左向右排列，支持动态宽度。</summary>
        Horizontal,

        /// <summary>按固定列数从左向右填满一行再向下，统一单元格尺寸。</summary>
        Grid
    }

    /// <summary>在 UIList Inspector 选择允许的选中数量，由业务代码设置选中项。</summary>
    public enum UIListSelection
    {
        /// <summary>默认不允许选择。</summary>
        None,

        /// <summary>允许零个或一个选中项。</summary>
        Single,

        /// <summary>允许同时选择多个条目。</summary>
        Multiple
    }

    public sealed partial class UIList
    {
        private bool IsHorizontal => layout == UIListLayout.Horizontal;
        private bool IsGrid => layout == UIListLayout.Grid;
        private bool UsesMeasuredSize => dynamicSize && !IsGrid;

        internal string GetConfigurationError()
        {
            if (!content)
            {
                return "请为 UIList 指定 Content。";
            }
            if (!itemPrefab)
            {
                return "请为 UIList 指定 Item Prefab 资产的根 RectTransform。";
            }
#if UNITY_EDITOR
            if (!Application.isPlaying && !UnityEditor.EditorUtility.IsPersistent(itemPrefab))
            {
                return "请把 Project 中的 Prefab 资产赋给 Item Prefab，不能使用场景对象。";
            }
#endif
            if (itemPrefab.parent || itemPrefab == content || content.IsChildOf(itemPrefab) ||
                itemPrefab.GetComponent<UIList>())
            {
                return "Item Prefab 应指向独立的条目根，不能使用列表本身或其容器。";
            }
            var parentLayout = DrivingLayout(content.parent, content);
            if (parentLayout && (scrollRect || ControlsMainSize(parentLayout)))
            {
                return "Content 的父级 LayoutGroup 会改写列表控制的位置或尺寸，请让 Content 忽略父布局或改用独立容器。";
            }
            if (DrivingLayout(content, itemPrefab) || HasSizeConflict(content,
                ownsWidth: scrollRect || IsHorizontal, ownsHeight: scrollRect || !IsHorizontal))
            {
                return "Content 的 LayoutGroup 或 Fitter 会与 UIList 布局冲突，请改用独立容器。";
            }
            if (HasSizeConflict(itemPrefab, ownsWidth: true, ownsHeight: true))
            {
                return "Item Prefab 根上的 Fitter 会覆盖条目尺寸，请改用 LayoutElement 或内部布局。";
            }
            if ((mode != UIListMode.Normal && mode != UIListMode.Virtual) ||
                (uint)layout > (uint)UIListLayout.Grid || (uint)selection > (uint)UIListSelection.Multiple)
            {
                return "请重新选择 UIList 的 Mode、Layout 与 Selection。";
            }
            if (!IsPositive(IsHorizontal ? cellSize.x : cellSize.y) || IsGrid && !IsPositive(cellSize.x))
            {
                return "Cell Size 的主轴长度须为正有限数，Grid 的宽高都须为正有限数。";
            }
            if (!IsGap(IsHorizontal ? spacing.x : spacing.y) || IsGrid && !IsGap(spacing.x) ||
                padding == null || padding.left < 0 || padding.top < 0 || padding.right < 0 || padding.bottom < 0)
            {
                return "Spacing 和 Padding 须为非负有限数。";
            }
            if (IsGrid && columns < 1)
            {
                return "Grid 的 Columns 至少为 1。";
            }
            if (mode == UIListMode.Virtual && buffer < 0)
            {
                return "Virtual 的 Buffer 为额外行数，不能小于 0。";
            }
            if (!scrollRect)
            {
                return mode == UIListMode.Virtual ? "Virtual 需要指定 Scroll Rect。" : null;
            }
            if (scrollRect.content != content || !scrollRect.viewport || content.parent != scrollRect.viewport)
            {
                return "请为 Scroll Rect 指定 Viewport 并使用它的直接子节点作为同一个 Content。";
            }
            if (scrollRect.horizontal != IsHorizontal || scrollRect.vertical == IsHorizontal)
            {
                return "请在 Scroll Rect 中仅勾选布局主轴，Grid 使用 Vertical。";
            }
            if (content.anchorMin != Vector2.up || content.anchorMax != Vector2.up || content.pivot != Vector2.up ||
                content.localScale != Vector3.one || content.localRotation != Quaternion.identity)
            {
                return "滚动 Content 须使用左上角锚点与轴心 (0,1)，局部缩放为 1 且无局部旋转。";
            }
            return null;
        }

        private static bool IsPositive(float size) => size > 0 && !float.IsInfinity(size);
        private static bool IsGap(float gap) => gap >= 0 && !float.IsInfinity(gap);

        private bool ControlsMainSize(LayoutGroup group) =>
            group is not HorizontalOrVerticalLayoutGroup linear ||
            (IsHorizontal ? linear.childControlWidth : linear.childControlHeight);

        private static LayoutGroup DrivingLayout(Transform parent, RectTransform child)
        {
            // 未激活的 Prefab 仍要检查启用的布局。与 uGUI 一致，仅全部忽略时才排除该子节点。
            if (!parent || !parent.TryGetComponent<LayoutGroup>(out var group) || !group.enabled)
            {
                return null;
            }
            var ignorers = child.GetComponents<ILayoutIgnorer>();
            foreach (var ignorer in ignorers)
            {
                if (!ignorer.ignoreLayout)
                {
                    return group;
                }
            }
            return ignorers.Length == 0 ? group : null;
        }

        private static bool HasSizeConflict(RectTransform target, bool ownsWidth, bool ownsHeight)
        {
            if (target.TryGetComponent<ContentSizeFitter>(out var size) && size.enabled &&
                ((ownsWidth && size.horizontalFit != ContentSizeFitter.FitMode.Unconstrained) ||
                 (ownsHeight && size.verticalFit != ContentSizeFitter.FitMode.Unconstrained)))
            {
                return true;
            }
            if (!target.TryGetComponent<AspectRatioFitter>(out var aspect) || !aspect.enabled)
            {
                return false;
            }
            return aspect.aspectMode switch
            {
                AspectRatioFitter.AspectMode.None => false,
                AspectRatioFitter.AspectMode.HeightControlsWidth => ownsWidth,
                AspectRatioFitter.AspectMode.WidthControlsHeight => ownsHeight,
                _ => true
            };
        }
    }
}
