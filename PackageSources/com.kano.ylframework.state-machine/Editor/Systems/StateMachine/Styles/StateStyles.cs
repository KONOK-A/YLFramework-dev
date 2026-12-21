using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>节点配色、选中态与六边形样式的内部组合键；数值排列用于映射编辑器样式名。</summary>
    internal enum Style
    {
        Normal = 0,
        Blue,
        Mint,
        Green,
        Yellow,
        Orange,
        Red,
        NormalOn,
        BlueOn,
        MintOn,
        GreenOn,
        YellowOn,
        OrangeOn,
        RedOn,

        NormalHEX,
        BlueHEX,
        MintHEX,
        GreenHEX,
        YellowHEX,
        OrangeHEX,
        RedHEX,
        NormalOnHEX,
        BlueOnHEX,
        MintOnHEX,
        GreenOnHEX,
        YellowOnHEX,
        OrangeOnHEX,
        RedOnHEX,
    }

    /// <summary>缓存节点 GUIStyle，并为编辑器命名样式提供缺失时的后备样式。</summary>
    internal class StateStyles
    {
        private static readonly Dictionary<Style, GUIStyle> _styleDictionary;

        /// <summary>按样式键的数值布局生成编辑器样式名称，并缓存独立 GUIStyle 副本。</summary>
        static StateStyles()
        {
            const int ColorsPerGroup = 7;
            _styleDictionary = new Dictionary<Style, GUIStyle>();

            foreach (Style style in Enum.GetValues(typeof(Style)))
            {
                int value = (int)style;
                // 每七个枚举值共用一套颜色顺序，第二、四组表示选中，后两组使用六边形样式。
                int colorIndex = value % ColorsPerGroup;
                int group = value / ColorsPerGroup;
                string shapePrefix = group >= 2 ? "hex " : string.Empty;
                string selectedSuffix = group % 2 == 1 ? " on" : string.Empty;
                string name = $"flow node {shapePrefix}{colorIndex}{selectedSuffix}";
                _styleDictionary.Add(style, new GUIStyle(Named(name, EditorStyles.helpBox)));
            }
        }

        /// <summary>读取已缓存的节点样式，不重新创建样式对象。</summary>
        /// <param name="style">节点样式组合键。</param>
        /// <returns>缓存样式；键未定义时为 null。</returns>
        public static GUIStyle Get(Style style)
        {
            return _styleDictionary.TryGetValue(style, out var cached) ? cached : null;
        }

        /// <summary>从当前 GUI 皮肤查找命名样式，缺失时使用指定后备或标准标签样式。</summary>
        /// <param name="name">编辑器样式名称。</param>
        /// <param name="fallback">可选后备样式。</param>
        /// <returns>找到的样式或后备样式。</returns>
        public static GUIStyle Named(string name, GUIStyle fallback = null)
            => GUI.skin.FindStyle(name) ?? fallback ?? EditorStyles.label;

        internal static GUIContent FitLabel(string text, GUIStyle style, float width, string tooltip = null)
        {
            var content = new GUIContent(text, tooltip ?? text);
            ImGuiText.FitLabel(content, style, width, hideIfTooNarrow: true);
            return content;
        }

    }

}
