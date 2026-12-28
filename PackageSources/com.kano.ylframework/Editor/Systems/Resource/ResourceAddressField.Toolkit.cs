using System;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.Resource
{
    internal static partial class ResourceAddressField
    {
        // 选择和手输共用原字段的绑定与提交语义，按钮有自己的焦点和热区。
        internal static void AddPicker(VisualElement parent, TextField field, Type assetType,
            Func<bool> canEdit, Func<(string Project, string Value)> read, Action refresh = null)
        {
            bool isProject = assetType == null;
            var row = new VisualElement();
            row.AddToClassList("yl-form-row");
            row.AddToClassList("yl-form-next");
            row.AddToClassList("yl-address-row");
            parent.Add(row);
            field.AddToClassList("yl-form-field");
            row.Add(field);

            var button = new Button { name = field.name + "-picker", tooltip = isProject ? "选择 Project ID" : "选择项目内路径" };
            button.AddToClassList("yl-address-picker");
            var icon = new YLEditorIcon(isProject ? "chevron-right" : "circle-dot");
            if (isProject)
            {
                icon.AddToClassList("yl-icon-down");
            }
            button.Add(icon);
            button.SetEnabled(!field.isReadOnly);
            YLEditorMenu.BindChoiceTrigger(button, Open);
            row.Add(button);
            button.clicked += Open;

            void Open()
            {
                if (!canEdit())
                {
                    return;
                }

                var original = read();
                var menu = new YLEditorMenu();
                try
                {
                    var choices = ResourceAddressablesAuthoring.GetAddressChoices(original.Project, assetType);
                    foreach (string choice in choices)
                    {
                        menu.Add(choice, () => Choose(choice), isChecked: choice == original.Value);
                    }
                    if (choices.Length == 0)
                    {
                        menu.Add("暂无可选项", null, isProject ? "没有可选的 Project ID。" : "该项目下没有匹配的资源。");
                    }
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException)
                {
                    menu.Add("无法选择", null, error.Message);
                }
                menu.Open(button, placement: field.Q(className: "unity-base-field__input"));

                void Choose(string value)
                {
                    if (!canEdit())
                    {
                        return;
                    }
                    // 菜单关闭后才执行回调，期间可能外部改值或切换项目。
                    var current = read();
                    if (current != original)
                    {
                        field.SetValueWithoutNotify(current.Value);
                        refresh?.Invoke();
                        return;
                    }
                    field.value = value;
                }
            }
        }
    }
}
