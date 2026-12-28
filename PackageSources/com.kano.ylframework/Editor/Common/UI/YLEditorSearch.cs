using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Common
{
    /// <summary>共用原生搜索框及其占位与焦点处理。过滤规则和延迟由调用方决定。</summary>
    internal static class YLEditorSearch
    {
        internal static ToolbarSearchField Add(VisualElement parent, string name, string hint,
            string value = "", string className = null)
        {
            var wrapper = new VisualElement();
            wrapper.AddToClassList("yl-search-wrapper");
            if (!string.IsNullOrEmpty(className))
            {
                wrapper.AddToClassList(className);
            }
            var search = new ToolbarSearchField { name = name };
            search.AddToClassList("yl-search");
            search.SetValueWithoutNotify(value);
            wrapper.Add(search);
            var placeholder = new Label(hint) { name = name + "-placeholder", enableRichText = false };
            placeholder.AddToClassList("yl-search-placeholder");
            wrapper.Add(placeholder);
            Bind(search, placeholder);
            parent.Add(wrapper);
            return search;
        }

        private static bool Inside(VisualElement parent, VisualElement target) =>
            target != null && (parent == target || parent.Contains(target));

        internal static void Bind(ToolbarSearchField search, Label placeholder = null)
        {
            var clear = search.Q<Button>(className: "unity-search-field-base__cancel-button");
            if (clear != null && string.IsNullOrEmpty(clear.tooltip))
            {
                clear.tooltip = "清除搜索";
            }
            // 分组菜单会拦截内部的 FocusOutEvent。捕获搜索框子控件实际取得或失去焦点的事件。
            search.RegisterCallback<FocusEvent>(_ => SetSearchFocus(search, placeholder, true), TrickleDown.TrickleDown);
            search.RegisterCallback<BlurEvent>(evt => SetSearchFocus(search, placeholder,
                Inside(search, evt.relatedTarget as VisualElement)), TrickleDown.TrickleDown);
            if (placeholder != null)
            {
                placeholder.pickingMode = PickingMode.Ignore;
                search.RegisterValueChangedCallback(_ => Refresh(search, placeholder));
                Refresh(search, placeholder);
            }
        }

        internal static void Refresh(ToolbarSearchField search, Label placeholder) =>
            SetSearchFocus(search, placeholder,
                Inside(search, search.focusController?.focusedElement as VisualElement));

        private static void SetSearchFocus(ToolbarSearchField search, Label placeholder, bool isFocused)
        {
            search.parent.EnableInClassList("yl-search-wrapper--focused", isFocused);
            if (placeholder != null)
            {
                placeholder.style.display = !isFocused && string.IsNullOrEmpty(search.value)
                    ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }
    }
}
