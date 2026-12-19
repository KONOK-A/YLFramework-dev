using UnityEditor;
using UnityEngine;

namespace YLFramework.Editor.Help
{
    public sealed partial class HelpWindow
    {
        /// <summary>绘制只读代码块及复制反馈，按稳定键保留各块独立的滚动位置。</summary>
        private void DrawCode(string key, string text)
        {
            var textSize = _codeRenderer.GetNaturalSize(text);
            var codeWidth = textSize.x + 20;
            var codeHeight = textSize.y + 20;
            // 高度按文本估算并限制在 96~384；横向需要滚动时额外留出滚动条的空间。
            var height = Mathf.Clamp(codeHeight + 46 + (codeWidth > _readingWidth - 24 ? 16 : 0), 96, 384);
            var block = GUILayoutUtility.GetRect(_readingWidth, height, GUILayout.Width(_readingWidth));
            EditorGUI.DrawRect(block, _palette.CodeBg);
            HelpDraw.Outline(block, _palette.CodeBorder);
            var header = new Rect(block.x, block.y, block.width, 30);
            EditorGUI.DrawRect(header, _palette.CodeHeaderBg);
            HelpDraw.Rule(new Rect(header.x + 1, header.yMax - 1, header.width - 2, 1), _palette.CodeBorder);
            var tag = new GUIContent("C#");
            var tagSize = _tag.CalcSize(tag);
            var tagRect = new Rect(block.x + 10, block.y + 5, tagSize.x + 10, 20);
            EditorGUI.DrawRect(tagRect, _palette.CodeTagBg);
            GUI.Label(tagRect, tag, _tag);
            var copied = _copiedKey == key && EditorApplication.timeSinceStartup < _copyUntil;
            if (GUI.Button(new Rect(block.xMax - 76, block.y + 3, 66, 24), copied ? "已复制" : "复制", _button))
            {
                EditorGUIUtility.systemCopyBuffer = text;
                _copiedKey = key;
                _copyUntil = EditorApplication.timeSinceStartup + 1.6;
                ShowNotification(new GUIContent("已复制到剪贴板"));
                Repaint();
            }
            var view = new Rect(block.x + 10, header.yMax + 6, block.width - 20, Mathf.Max(1, block.height - header.height - 12));
            _codeScroll.TryGetValue(key, out var scroll);
            var content = new Rect(0, 0, Mathf.Max(view.width - 16, codeWidth), Mathf.Max(view.height - 16, codeHeight));
            scroll = GUI.BeginScrollView(view, scroll, content);
            // 把正文与代码的裁剪交集转换到代码内容坐标。Unity 继续负责滚动条与像素裁剪。
            var viewport = Rect.MinMaxRect(Mathf.Max(view.xMin, _readerViewport.xMin), Mathf.Max(view.yMin, _readerViewport.yMin),
                Mathf.Min(view.xMax, _readerViewport.xMax), Mathf.Min(view.yMax, _readerViewport.yMax));
            viewport.position += scroll - view.position;
            var textRect = new Rect(new Vector2(10, 8), textSize);
            var visible = _codeRenderer.GetVisibleRuns(textRect, text, viewport);
            _highlights.SetQuery(search);
            _highlights.DrawVisibleCode(EditorGUI.IndentedRect(textRect), text, _code, visible, _isDarkTheme);
            // 原生选区覆盖行尾空白，并与不换行的着色布局一样使用稳定宽度。滚动视口负责裁剪。
            var selectionWidth = Mathf.Max(textRect.width, position.width);
            var selectionRect = new Rect(textRect.position, new Vector2(selectionWidth, textRect.height));
            _codeRenderer.DrawSelectable(textRect, text, visible, selectionRect);
            GUI.EndScrollView();
            _codeScroll[key] = scroll;
            GUILayout.Space(10);
        }
    }
}
