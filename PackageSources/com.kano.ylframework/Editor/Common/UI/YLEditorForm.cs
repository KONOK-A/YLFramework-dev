using System;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Common
{
    /// <summary>创建向导共用的滚动表单、输出预览和固定操作区。校验与提交由各窗口负责。</summary>
    internal sealed class YLEditorForm
    {
        internal readonly ScrollView Scroll = new() { name = "form-scroll" };
        internal readonly VisualElement Fields = new();
        internal readonly VisualElement Preview = new() { name = "form-preview" };
        internal readonly VisualElement PreviewHeading = new();
        internal readonly VisualElement Actions = new();
        internal readonly Label Status = new() { name = "form-status" };

        private readonly VisualElement _failure = new();
        private readonly Label _summary = new() { name = "form-failure", enableRichText = false };
        private readonly Foldout _details = new() { name = "form-details", text = "错误详情" };
        private readonly Label _errorText = new() { name = "form-error-text", enableRichText = false };

        internal YLEditorForm(VisualElement root, string title, string help, string previewTitle)
        {
            root.Add(Scroll);
            Scroll.style.minHeight = 0;
            Scroll.style.flexGrow = 1;
            var body = new VisualElement();
            body.AddToClassList("yl-page-body");
            body.style.paddingLeft = 10;
            body.style.paddingRight = 10;
            body.style.paddingTop = 10;
            body.style.paddingBottom = 0;
            Scroll.Add(body);
            body.RegisterCallback<FocusInEvent>(evt => Scroll.ScrollTo((VisualElement)evt.target));

            _failure.AddToClassList("yl-card");
            _summary.AddToClassList("yl-error");
            _failure.Add(_summary);
            _details.SetValueWithoutNotify(false);
            var copy = new Button { name = "form-copy-error", text = "复制错误" };
            copy.AddToClassList("yl-secondary");
            copy.clicked += () => YLEditorFeedback.CopyToClipboard(copy, _errorText.text, "已复制错误详情");
            _details.Add(copy);
            _errorText.style.whiteSpace = WhiteSpace.Normal;
            _details.Add(_errorText);
            _failure.Add(_details);
            body.Add(_failure);

            Fields.AddToClassList("yl-card");
            var heading = new Label(title);
            heading.AddToClassList("yl-card-title");
            Fields.Add(heading);
            YLEditorFeedback.AddSectionHelp(Fields, heading, "form-help", help);
            body.Add(Fields);

            Preview.AddToClassList("yl-card");
            PreviewHeading.AddToClassList("yl-form-row");
            PreviewHeading.AddToClassList("yl-form-heading");
            var caption = new Label(previewTitle);
            caption.AddToClassList("yl-card-title");
            PreviewHeading.Add(caption);
            PreviewHeading.style.marginBottom = 6;
            Preview.Add(PreviewHeading);
            body.Add(Preview);

            Actions.AddToClassList("yl-topbar");
            Actions.AddToClassList("yl-form-row");
            Status.AddToClassList("yl-muted");
            Status.style.flexGrow = 1;
            Actions.Add(Status);
            root.Add(Actions);
        }

        internal static void AddField<T>(VisualElement parent, BaseField<T> field, T initial, Action<T> change)
        {
            field.AddToClassList("yl-form-field");
            field.AddToClassList("yl-form-item");
            field.SetValueWithoutNotify(initial);
            field.RegisterValueChangedCallback(evt => change(evt.newValue));
            parent.Add(field);
        }

        internal static Label AddIssue(VisualElement parent, string name, bool warning = false)
        {
            var label = new Label { name = name, enableRichText = false };
            label.AddToClassList(warning ? "yl-warning" : "yl-error");
            label.style.whiteSpace = WhiteSpace.Normal;
            label.AddToClassList("yl-form-item");
            parent.Add(label);
            return label;
        }

        internal static void SetIssue(Label label, string message)
        {
            label.text = message ?? string.Empty;
            label.style.display = message == null ? DisplayStyle.None : DisplayStyle.Flex;
        }

        internal static Label AddOutput(VisualElement parent, string caption, string name)
        {
            var row = new VisualElement();
            row.AddToClassList("yl-form-row");
            row.AddToClassList("yl-form-item");
            row.style.alignItems = Align.FlexStart;
            var label = new Label(caption);
            label.AddToClassList("yl-form-label");
            label.AddToClassList("yl-form-caption");
            row.Add(label);
            var value = new Label { name = name, enableRichText = false };
            value.selection.isSelectable = true;
            value.style.flexGrow = 1;
            value.style.flexBasis = 0;
            value.style.minWidth = 0;
            value.style.whiteSpace = WhiteSpace.Normal;
            row.Add(value);
            parent.Add(row);
            return value;
        }

        internal void SetFailure(string summary, string details)
        {
            _failure.style.display = summary == null ? DisplayStyle.None : DisplayStyle.Flex;
            _summary.text = summary ?? string.Empty;
            if (details != _errorText.text)
            {
                _details.SetValueWithoutNotify(false);
                _errorText.text = details ?? string.Empty;
            }
        }
    }
}
