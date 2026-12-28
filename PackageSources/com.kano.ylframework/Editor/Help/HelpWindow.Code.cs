using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.Help
{
    public sealed partial class HelpWindow
    {
        private static readonly CustomStyleProperty<Color> _codeMatchColor = new("--yl-warning-surface");
        private readonly Dictionary<string, ScrollView> _codeViews = new();

        private VisualElement AddCodeBlock(VisualElement parent, string title, string text)
        {
            var block = AddElement(parent, "help-code-block");
            var header = AddElement(block, "help-code-header");
            header.Add(new Label(title));
            AddButton(header, "help-copy", "复制", () =>
                YLEditorFeedback.CopyToClipboard(header, text, "已复制到剪贴板"));
            EnsureCodeStyles();
            return block;
        }

        private void AddCode(string key, string text)
        {
            var block = AddCodeBlock(_reader, "C#", text);
            var size = _codeRenderer.GetNaturalSize(text);
            // 短代码随正文纵向滚动，只在过长时开放第二层纵向滚动。
            const float MaxHeight = 340;
            float height = Mathf.Ceil(size.y) + 18;
            bool shortBlock = height + 18 <= MaxHeight;
            var scroll = new ScrollView(shortBlock ? ScrollViewMode.Horizontal : ScrollViewMode.VerticalAndHorizontal)
            {
                name = "help-code-scroll",
                nestedInteractionKind = ScrollView.NestedInteractionKind.ForwardScrolling
            };
            _codeViews.Add(key, scroll);
            block.Add(scroll);
            var code = new IMGUIContainer { name = "help-code", cullingEnabled = true };
            code.AddToClassList("help-source");
            scroll.Add(code);
            code.style.width = Mathf.Ceil(size.x);
            code.style.height = Mathf.Ceil(size.y);
            if (shortBlock)
            {
                scroll.verticalScrollerVisibility = ScrollerVisibility.Hidden;
                scroll.style.height = height;
                // 横条只在内容宽于实际视口时预留。左右各留 10 点内边距。
                scroll.RegisterCallback<GeometryChangedEvent>(evt =>
                {
                    if (!Mathf.Approximately(evt.newRect.width, evt.oldRect.width))
                    {
                        scroll.style.height = height + (Mathf.Ceil(size.x) + 20 > evt.newRect.width ? 18 : 0);
                    }
                });
            }
            else
            {
                scroll.style.height = MaxHeight;
            }
            code.onGUIHandler = () =>
            {
                EnsureCodeStyles();
                var rect = new Rect(Vector2.zero, size);
                // 将外层阅读器与代码视口的交集转换到原文坐标，保留只露出部分的首尾行。
                var inner = scroll.contentViewport.worldBound;
                var outer = _reader.contentViewport.worldBound;
                var viewport = Rect.MinMaxRect(Mathf.Max(inner.xMin, outer.xMin), Mathf.Max(inner.yMin, outer.yMin),
                    Mathf.Min(inner.xMax, outer.xMax), Mathf.Min(inner.yMax, outer.yMax));
                viewport.position -= code.worldBound.position;
                var visible = _codeRenderer.GetVisibleRuns(rect, text, viewport);
                _highlights.DrawVisibleCode(EditorGUI.IndentedRect(rect), text, _code, visible, MatchColor(code));
                var selection = new Rect(0, 0, Mathf.Max(size.x, code.layout.width), size.y);
                _codeRenderer.DrawSelectable(rect, text, visible, selection);
            };
        }

        private void AddSignature(VisualElement parent, string text, bool isDeclaration = false)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }
            var block = AddCodeBlock(parent, isDeclaration ? "C# 声明" : "C# 签名", text);
            var code = new IMGUIContainer
            {
                name = isDeclaration ? "help-declaration" : "help-signature",
                cullingEnabled = true
            };
            code.AddToClassList("help-source");
            block.Add(code);
            var content = new GUIContent(text);
            code.style.height = _codeWrap.lineHeight;
            code.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                var width = evt.newRect.width;
                if (width > 0 && !Mathf.Approximately(evt.oldRect.width, width))
                {
                    code.style.height = Mathf.Ceil(Mathf.Max(_codeWrap.lineHeight, _codeWrap.CalcHeight(content, width)));
                }
            });
            code.onGUIHandler = () =>
            {
                EnsureCodeStyles();
                var rect = code.contentRect;
                _highlights.Draw(EditorGUI.IndentedRect(rect), text, _codeWrap, MatchColor(code));
                _wrappedCodeRenderer.DrawSelectable(rect, text);
            };
        }

        private static Color MatchColor(VisualElement code)
        {
            // 直接使用提示底色，避免亮色混合过多后降低注释和指令的对比度。
            code.customStyle.TryGetValue(_codeMatchColor, out var color);
            return color;
        }
    }
}
