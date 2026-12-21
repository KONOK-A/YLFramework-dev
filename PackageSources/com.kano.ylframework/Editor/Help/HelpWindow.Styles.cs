using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.Help
{
    public sealed partial class HelpWindow
    {
        /// <summary>在样式缺失或皮肤变化时重建窗口样式副本及自有背景纹理。</summary>
        private void EnsureStyles()
        {
            var dark = EditorGUIUtility.isProSkin;
            // 域重载会丢失未序列化的样式，即使主题没变也可能需要重新创建。
            if (_body != null && _searchPlaceholder != null && _notice != null && _isDarkTheme == dark)
            {
                return;
            }

            _isDarkTheme = dark;
            _palette = new HelpPalette(dark);
            if (!_monoFont)
            {
                _monoFont = Font.CreateDynamicFontFromOSFont(new[] { "Consolas", "Menlo", "DejaVu Sans Mono", "Liberation Mono", "Microsoft YaHei UI" }, 13);
            }

            _body = new GUIStyle(EditorStyles.label)
            {
                fontSize = 14,
                wordWrap = true,
                richText = false,
                alignment = TextAnchor.UpperLeft,
                padding = new RectOffset(0, 0, 3, 6)
            };
            _body.normal.textColor = dark ? new Color(0.86f, 0.87f, 0.88f) : new Color(0.17f, 0.18f, 0.20f);
            _title = new GUIStyle(_body) { fontSize = 24, fontStyle = FontStyle.Bold, padding = new RectOffset(0, 0, 3, 10) };
            _title.normal.textColor = dark ? new Color(0.96f, 0.97f, 0.98f) : new Color(0.10f, 0.11f, 0.13f);
            _heading = new GUIStyle(_body) { fontSize = 18, fontStyle = FontStyle.Bold, padding = new RectOffset(0, 0, 20, 8) };
            _heading.normal.textColor = dark ? new Color(0.92f, 0.93f, 0.95f) : new Color(0.12f, 0.13f, 0.15f);
            _subheading = new GUIStyle(_body) { fontSize = 15, fontStyle = FontStyle.Bold, padding = new RectOffset(0, 0, 12, 5) };
            _subheading.normal.textColor = dark ? new Color(0.88f, 0.89f, 0.91f) : new Color(0.15f, 0.16f, 0.18f);
            _small = new GUIStyle(_body) { fontSize = 12, padding = new RectOffset(0, 0, 1, 3) };
            _small.normal.textColor = _palette.Muted;
            _nav = new GUIStyle(EditorStyles.label)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 13,
                richText = false,
                padding = new RectOffset(22, 10, 0, 0),
                clipping = TextClipping.Clip,
                wordWrap = false
            };
            _nav.normal.textColor = dark ? new Color(0.82f, 0.83f, 0.85f) : new Color(0.22f, 0.23f, 0.25f);
            _selectedNav = new GUIStyle(_nav) { fontStyle = FontStyle.Bold };
            _selectedNav.normal.textColor = dark ? Color.white : new Color(0.06f, 0.13f, 0.20f);
            _link = new GUIStyle(EditorStyles.linkLabel) { wordWrap = true, richText = false, fontSize = 14, alignment = TextAnchor.MiddleLeft };
            _code = new GUIStyle(EditorStyles.label)
            {
                font = _monoFont,
                fontSize = 13,
                wordWrap = false,
                richText = false,
                alignment = TextAnchor.UpperLeft,
                padding = new RectOffset(0, 0, 0, 0)
            };
            _code.normal.textColor = dark ? new Color(0.88f, 0.89f, 0.90f) : new Color(0.12f, 0.14f, 0.16f);
            _signature = new GUIStyle(_body) { font = _monoFont, fontSize = 13, padding = new RectOffset(0, 0, 2, 4) };
            _signature.normal.textColor = dark ? new Color(0.84f, 0.88f, 0.94f) : new Color(0.12f, 0.20f, 0.32f);
            _navGroup = new GUIStyle(EditorStyles.foldout)
            {
                fontSize = 13,
                richText = false,
                fixedHeight = 0,
                alignment = TextAnchor.MiddleLeft,
                fontStyle = FontStyle.Bold
            };
            _apiGroup = new GUIStyle(_navGroup) { fontSize = 18, fontStyle = FontStyle.Bold };
            _detailFoldout = new GUIStyle(_navGroup) { fontSize = 15, fontStyle = FontStyle.Bold };
            _popup = new GUIStyle(EditorStyles.popup)
            {
                fixedHeight = 0,
                fontSize = 13,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(8, 20, 4, 4)
            };
            // label 基础样式不自带 Toolbar 皮肤变体查找，纯自绘背景；名称保持唯一避免命中皮肤样式。
            _tabButton = new GUIStyle(EditorStyles.label)
            {
                fixedHeight = 0,
                fixedWidth = 0,
                fontSize = 13,
                name = "HelpKitTabButton",
                alignment = TextAnchor.MiddleCenter,
                richText = false,
                wordWrap = false,
                padding = new RectOffset(6, 6, 4, 4)
            };
            _tabButton.normal.textColor = dark ? new Color(0.72f, 0.73f, 0.75f) : new Color(0.35f, 0.36f, 0.38f);
            _tabButton.hover.textColor = dark ? new Color(0.90f, 0.91f, 0.93f) : new Color(0.16f, 0.17f, 0.20f);
            _tabCurrent = new GUIStyle(_tabButton) { fontStyle = FontStyle.Bold };
            _tabCurrent.normal.textColor = dark ? new Color(0.97f, 0.98f, 1f) : new Color(0.09f, 0.15f, 0.23f);
            _searchField = new GUIStyle(EditorStyles.toolbarSearchField)
            {
                fixedHeight = 0,
                fontSize = 14,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(Mathf.Max(20, EditorStyles.toolbarSearchField.padding.left), 6, 4, 4)
            };
            _searchPlaceholder = new GUIStyle(_small)
            {
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip,
                wordWrap = false,
                padding = _searchField.padding
            };
            _button = new GUIStyle(GUI.skin.button)
            {
                fixedHeight = 0,
                fontSize = 13,
                alignment = TextAnchor.MiddleCenter,
                padding = new RectOffset(8, 8, 4, 4)
            };
            _notice = new GUIStyle(EditorStyles.helpBox) { fixedHeight = 0, richText = false, padding = new RectOffset(14, 12, 10, 10) };
            _tag = new GUIStyle(_small) { alignment = TextAnchor.MiddleCenter, padding = new RectOffset(7, 7, 1, 2) };
            _tag.normal.textColor = dark ? new Color(0.72f, 0.75f, 0.79f) : new Color(0.35f, 0.38f, 0.42f);
            _sectionTitle = new GUIStyle(_body) { fontSize = 16, fontStyle = FontStyle.Bold, padding = new RectOffset(0, 0, 6, 4) };
            _sectionTitle.normal.textColor = dark ? new Color(0.90f, 0.91f, 0.93f) : new Color(0.14f, 0.15f, 0.17f);
            _sectionFoldout = new GUIStyle(EditorStyles.foldout)
            {
                fixedHeight = 0,
                fontSize = 16,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                richText = false
            };
            _sectionFoldout.normal.textColor = dark ? new Color(0.88f, 0.89f, 0.92f) : new Color(0.16f, 0.17f, 0.20f);
            _memberName = new GUIStyle(EditorStyles.label)
            {
                font = _monoFont,
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                wordWrap = false,
                richText = false,
                clipping = TextClipping.Clip,
                alignment = TextAnchor.UpperLeft,
                padding = new RectOffset(0, 0, 0, 0)
            };
            _memberName.normal.textColor = dark ? new Color(0.93f, 0.94f, 0.96f) : new Color(0.10f, 0.12f, 0.15f);
            _memberBrief = new GUIStyle(_memberName) { fontStyle = FontStyle.Normal };
            _memberBrief.normal.textColor = _palette.Muted;
            _memberSummary = new GUIStyle(_body)
            {
                fontSize = 13,
                wordWrap = false,
                richText = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 0)
            };
            _memberSummary.normal.textColor = dark ? new Color(0.66f, 0.68f, 0.71f) : new Color(0.38f, 0.40f, 0.44f);
            _badge = new GUIStyle(_small)
            {
                fontSize = 11,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = false,
                richText = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(6, 6, 1, 1)
            };
            _badge.normal.textColor = dark ? new Color(0.74f, 0.76f, 0.80f) : new Color(0.36f, 0.39f, 0.44f);
            _chip = new GUIStyle(EditorStyles.label)
            {
                fixedHeight = 0,
                fontSize = 13,
                alignment = TextAnchor.MiddleCenter,
                richText = false,
                wordWrap = false,
                clipping = TextClipping.Clip,
                padding = new RectOffset(8, 8, 3, 3)
            };
            _chip.normal.textColor = dark ? new Color(0.80f, 0.81f, 0.84f) : new Color(0.22f, 0.24f, 0.27f);
            _chip.hover.textColor = dark ? new Color(0.94f, 0.95f, 0.97f) : new Color(0.10f, 0.12f, 0.16f);
            _chipSelected = new GUIStyle(_chip) { fontStyle = FontStyle.Bold };
            _chipSelected.normal.textColor = dark ? Color.white : new Color(0.06f, 0.13f, 0.20f);
            _codeWrap = new GUIStyle(_code) { wordWrap = true };
            _codeRenderer = new CSharpCodeRenderer(_code, dark);
            _wrappedCodeRenderer = new CSharpCodeRenderer(_codeWrap, dark);
            _bodyClamp = new GUIStyle(_body) { clipping = TextClipping.Clip };
            _smallLink = new GUIStyle(EditorStyles.linkLabel) { fontSize = 13, wordWrap = false, richText = false };
            // 换肤时先销毁窗口拥有的纹理。只替换样式引用不会释放旧的 Unity 对象。
            if (_memberTexture)
            {
                DestroyImmediate(_memberTexture);
            }

            if (_memberHoverTexture)
            {
                DestroyImmediate(_memberHoverTexture);
            }

            if (_memberExpandedTexture)
            {
                DestroyImmediate(_memberExpandedTexture);
            }

            if (_detailTexture)
            {
                DestroyImmediate(_detailTexture);
            }

            const int BoxSize = 12;
            const int BoxRadius = 4;
            const int BoxSlice = 4;
            _memberTexture = HelpTexture.RoundedBox(BoxSize, BoxRadius,
                _palette.MemberBg, _palette.MemberBorder, _palette.MemberAccent);
            _memberHoverTexture = HelpTexture.RoundedBox(BoxSize, BoxRadius,
                _palette.MemberHoverBg, _palette.MemberHoverBorder, _palette.MemberHoverAccent);
            _memberExpandedTexture = HelpTexture.RoundedBox(BoxSize, BoxRadius,
                _palette.MemberExpandedBg, _palette.MemberExpandedBorder, _palette.MemberExpandedAccent);
            _memberBox = new GUIStyle
            {
                padding = new RectOffset(12, 12, 8, 10),
                border = new RectOffset(BoxSlice, BoxSlice, BoxSlice, BoxSlice)
            };
            _memberBox.normal.background = _memberTexture;
            _memberBoxHover = new GUIStyle(_memberBox);
            _memberBoxHover.normal.background = _memberHoverTexture;
            _memberBoxExpanded = new GUIStyle(_memberBox);
            _memberBoxExpanded.normal.background = _memberExpandedTexture;
            _detailTexture = HelpTexture.RoundedBox(BoxSize, BoxRadius, _palette.DetailInsetBg, _palette.DetailInsetBorder);
            _memberDetailBox = new GUIStyle
            {
                padding = new RectOffset(14, 12, 11, 12),
                border = new RectOffset(BoxSlice, BoxSlice, BoxSlice, BoxSlice)
            };
            _memberDetailBox.normal.background = _detailTexture;
            _detailHeading = new GUIStyle(_body) { fontSize = 14, fontStyle = FontStyle.Bold, padding = new RectOffset(0, 0, 12, 4) };
            _detailHeading.normal.textColor = dark ? new Color(0.90f, 0.91f, 0.94f) : new Color(0.14f, 0.15f, 0.18f);
            _highlights.Clear();
        }
    }
}
