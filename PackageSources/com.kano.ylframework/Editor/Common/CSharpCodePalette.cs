using UnityEngine;

namespace YLFramework.Editor.Common
{
    /// <summary>帮助与代码预览共用的 C# 字形配色，按编辑器主题选取。</summary>
    internal static class CSharpCodePalette
    {
        internal static Color32 SelectionColor(bool isDarkTheme) =>
            isDarkTheme ? new Color32(66, 234, 147, 104) : new Color32(52, 218, 125, 110);

        internal static Color32 ColorFor(CSharpTokenKind kind, bool isDarkTheme)
        {
            return kind switch
            {
                CSharpTokenKind.Keyword => isDarkTheme ? new Color32(147, 189, 255, 255) : new Color32(36, 75, 150, 255),
                CSharpTokenKind.Type => isDarkTheme ? new Color32(114, 208, 191, 255) : new Color32(12, 100, 102, 255),
                CSharpTokenKind.String => isDarkTheme ? new Color32(232, 173, 144, 255) : new Color32(141, 68, 48, 255),
                CSharpTokenKind.Number => isDarkTheme ? new Color32(186, 215, 160, 255) : new Color32(67, 92, 42, 255),
                CSharpTokenKind.Comment => isDarkTheme ? new Color32(151, 165, 155, 255) : new Color32(82, 100, 90, 255),
                CSharpTokenKind.Directive => isDarkTheme ? new Color32(193, 173, 235, 255) : new Color32(98, 72, 135, 255),
                _ => isDarkTheme ? new Color32(224, 227, 230, 255) : new Color32(31, 36, 41, 255)
            };
        }
    }
}
