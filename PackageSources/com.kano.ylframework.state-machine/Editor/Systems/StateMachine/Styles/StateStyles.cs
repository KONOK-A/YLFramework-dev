using UnityEngine;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>为原生状态机 Inspector 提供文本裁切。</summary>
    internal static class StateStyles
    {
        internal static GUIContent FitLabel(string text, GUIStyle style, float width, string tooltip = null)
        {
            var content = new GUIContent(text, tooltip ?? text);
            ImGuiText.FitLabel(content, style, width, hideIfTooNarrow: true);
            return content;
        }
    }
}
