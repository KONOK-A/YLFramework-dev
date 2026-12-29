using System;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Attributes;

namespace YLFramework.Editor.Common
{
    /// <summary>创建向导共用的滚动表单、输出预览和固定操作区。校验与提交由各窗口负责。</summary>
    internal sealed class YLEditorForm
    {
        // 与 yl-form-details 及 yl-form-compact 的首列一致。
        private const float LabelWidth = 122;
        private const float CompactLabelWidth = 96;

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

        // 勾选与展开互不影响。摘要和标题共用 Foldout 的点击区及键盘焦点。
        internal static Label AddChoice(VisualElement parent, Toggle include, Foldout details)
        {
            var row = new VisualElement();
            row.AddToClassList("yl-form-choice");
            parent.Add(row);
            row.Add(include);
            details.AddToClassList("yl-form-disclosure");
            row.Add(details);
            var header = details.Q<Toggle>();
            var caption = header.Q<Label>(className: "unity-foldout__text");
            caption.enableRichText = false;
            YLEditorInteraction.ShowClippedText(header, caption);
            var summary = new Label { enableRichText = false, pickingMode = PickingMode.Ignore };
            summary.AddToClassList("yl-form-value");
            header.Add(summary);
            return summary;
        }

        // 两行地址控件由调用者按各自的绑定和提交规则填充。这里只显示借用的预览，不持有解析器。
        internal sealed class IconField : Foldout
        {
            internal readonly VisualElement Inputs = new();
            private readonly Button _locate;
            private readonly Image _image = new() { pickingMode = PickingMode.Ignore };
            private readonly Label _issue;
            private string _project;
            private string _path;

            internal IconField(string previewName)
            {
                text = "图标";
                value = false;
                AddToClassList("yl-icon-field");
                this.Q<Label>().enableRichText = false;
                var row = new VisualElement();
                row.AddToClassList("yl-icon-row");
                row.RegisterCallback<GeometryChangedEvent>(evt =>
                    row.EnableInClassList("yl-icon-narrow", evt.newRect.width > 0 && evt.newRect.width < 300));
                Add(row);
                Inputs.AddToClassList("yl-icon-inputs");
                row.Add(Inputs);
                _locate = new Button(Locate) { name = previewName };
                _locate.AddToClassList("yl-icon-preview");
                _locate.Add(_image);
                row.Add(_locate);
                _issue = AddIssue(this, previewName + "-issue", warning: true);
            }

            // 暂时移出面板不代表换了条目，只有持有字段的窗口结束绑定时才清空。
            internal void Release() => Bind(null, null, default);

            internal void Bind(string project, string path, EditorAssetTool.IconPreview preview)
            {
                _project = project;
                _path = path;
                bool empty = string.IsNullOrEmpty(project) && string.IsNullOrEmpty(path);
                bool incomplete = !empty && (string.IsNullOrEmpty(project) || string.IsNullOrEmpty(path));
                string address = empty ? "未配置" : $"{project}/{path}";
                string summary;
                if (empty || incomplete)
                {
                    summary = empty ? "未配置" : "地址不完整";
                }
                else
                {
                    // 资源地址不是文件系统路径。保留最后一级目录，便于区分同名项。
                    int slash = path.LastIndexOf('/');
                    int parent = slash > 0 ? path.LastIndexOf('/', slash - 1) : -1;
                    summary = parent >= 0 ? "…/" + path.Substring(parent + 1) : address;
                    if (preview.Error != null)
                    {
                        summary = "预览失败 · " + summary;
                    }
                }
                text = "图标    " + summary;
                tooltip = preview.Error == null ? address : address + "\n" + preview.Error;
                EnableInClassList("yl-icon-warning", incomplete || preview.Error != null);
                SetIssue(_issue, preview.Error);
                YLEditorIcon.BindPreview(_image, preview);
                bool canLocate = CanLocate(preview.Asset);
                _locate.userData = canLocate ? preview.Asset : null;
                _locate.SetEnabled(canLocate);
                _locate.tooltip = canLocate ? $"在 Project 中定位 {address}" : preview.Hint;
                if (canLocate && !preview.Image)
                {
                    _locate.tooltip += "\n" + preview.Hint;
                }
            }

            private static bool CanLocate(UnityEngine.Object asset) =>
                asset && AssetDatabase.Contains(asset) && AssetDatabase.IsMainAsset(asset);

            private void Locate()
            {
                if (!_locate.enabledInHierarchy)
                {
                    return;
                }
                var asset = _locate.userData as UnityEngine.Object;
                if (!CanLocate(asset))
                {
                    Bind(_project, _path, new EditorAssetTool.IconPreview(null, null, "资产已移除"));
                    return;
                }
                EditorGUIUtility.PingObject(asset);
            }
        }

        // 普通字段继续使用 PropertyField。自绘器只在这次绑定内有效，写回和刷新仍由窗口负责。
        internal static IMGUIContainer CreateCustomDrawer(SerializedProperty property, Func<bool> isCurrent,
            Action<bool> apply, Func<bool> canEdit = null)
        {
            var drawer = property.GetAttribute<CustomPropertyGui>();
            if (drawer == null)
            {
                return null;
            }

            // 由窗口持有并释放稳定的属性游标，绘制器可以在同一次绑定中复用列表等控件。
            var source = property.serializedObject;
            var container = new IMGUIContainer();
            container.onGUIHandler = Draw;
            container.AddToClassList("yl-form-item");
            return container;

            void Draw()
            {
                if (!isCurrent())
                {
                    return;
                }
                source.UpdateIfRequiredOrScript();
                using var disabled = new EditorGUI.DisabledScope(canEdit != null && !canEdit());
                using var change = new EditorGUI.ChangeCheckScope();
                var content = container.GetFirstAncestorOfType<ScrollView>()?.contentContainer;
                float previousWidth = EditorGUIUtility.labelWidth;
                try
                {
                    if (content != null && content.ClassListContains("yl-form-details"))
                    {
                        EditorGUIUtility.labelWidth = content.ClassListContains("yl-form-compact")
                            ? CompactLabelWidth : LabelWidth;
                    }
                    drawer.OnPropertyGui(property);
                }
                finally
                {
                    EditorGUIUtility.labelWidth = previousWidth;
                }
                if (change.changed && isCurrent() && (canEdit == null || canEdit()))
                {
                    apply(drawer.ReloadTreeViewOnValueChange);
                }
            }
        }

        // 用详情内容区的可用宽度。拖动分隔条时只改变排版，不重新绑定字段或打断输入。
        internal static void AdaptToWidth(VisualElement content)
        {
            content.AddToClassList("yl-form-details");
            content.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                float width = evt.newRect.width;
                if (width <= 0 || Mathf.Approximately(width, evt.oldRect.width))
                {
                    return;
                }
                content.EnableInClassList("yl-form-compact", width < 440);
            });
        }

        // 保留 Unity 的 PropertyField 和原生绑定。只整理已知的顶层字段，不进入集合成员或业务绘制器。
        internal static void StyleProperty(PropertyField field, SerializedProperty property)
        {
            field.AddToClassList("yl-form-item");
            var type = property.propertyType;
            if (type is SerializedPropertyType.Generic or SerializedPropertyType.ManagedReference)
            {
                return;
            }

            bool slider = false;
            bool multiline = false;
            foreach (var attribute in property.GetAttributes<PropertyAttribute>())
            {
                switch (attribute)
                {
                    case RangeAttribute:
                        slider = true;
                        break;
                    case TextAreaAttribute:
                    case MultilineAttribute:
                        multiline = true;
                        break;
                    case HeaderAttribute:
                    case SpaceAttribute:
                    case MinAttribute:
                    case TooltipAttribute:
                    case DelayedAttribute:
                        break;
                    default:
                        return;
                }
            }

            if (type == SerializedPropertyType.Boolean)
            {
                field.AddToClassList("yl-property-toggle");
                return;
            }

            field.AddToClassList("yl-property-row");
            if (!slider && type is (SerializedPropertyType.Integer or SerializedPropertyType.Float))
            {
                field.AddToClassList("yl-form-number");
            }
            if (slider || type is SerializedPropertyType.Vector2 or SerializedPropertyType.Vector3 or
                SerializedPropertyType.Vector4 or SerializedPropertyType.Vector2Int or SerializedPropertyType.Vector3Int)
            {
                field.AddToClassList("yl-property-wide");
            }
            if (multiline)
            {
                field.AddToClassList("yl-property-stacked");
                return;
            }
            field.RegisterCallback<GeometryChangedEvent>(FitCaption);
        }

        // PropertyField 在绑定时创建标签。只量一次自然宽度，不根据省略后的结果反复切换布局。
        private static void FitCaption(GeometryChangedEvent evt)
        {
            var field = (PropertyField)evt.currentTarget;
            if (evt.newRect.width <= 0)
            {
                return;
            }
            field.UnregisterCallback<GeometryChangedEvent>(FitCaption);
            var label = field.Q<Label>(className: BaseField<int>.labelUssClassName);
            if (label == null || label.parent.parent != field)
            {
                return;
            }

            YLEditorInteraction.ShowClippedText(label, label);
            // 与主题的两档标签列减去右侧内边距后相同。
            const float NormalCaption = LabelWidth - 8;
            const float CompactCaption = CompactLabelWidth - 8;
            float width = label.MeasureTextSize(label.text, float.NaN, VisualElement.MeasureMode.Undefined,
                float.NaN, VisualElement.MeasureMode.Undefined).x;
            if (width > NormalCaption)
            {
                field.AddToClassList("yl-property-stacked");
                return;
            }

            // 分栏、嵌套缩进和滚动条都会压缩一行的实际空间。
            float minimumWidth = field.ClassListContains("yl-property-wide") || width > CompactCaption ? 384 : 260;
            field.EnableInClassList("yl-property-stacked", evt.newRect.width < minimumWidth);
            field.RegisterCallback<GeometryChangedEvent>(change =>
            {
                if (change.newRect.width > 0 && !Mathf.Approximately(change.oldRect.width, change.newRect.width))
                {
                    field.EnableInClassList("yl-property-stacked", change.newRect.width < minimumWidth);
                }
            });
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
