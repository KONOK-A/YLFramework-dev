using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using YLFramework.Editor.Common;

#if UNITY_6000_2_OR_NEWER
using EntryTree = UnityEditor.IMGUI.Controls.TreeView<int>;
#else
using EntryTree = UnityEditor.IMGUI.Controls.TreeView;
#endif

namespace YLFramework.Editor.Domain
{
    /// <summary>玩法配置窗口共用的 IMGUI 布局。配表、选择、保存及编辑器生命周期仍由各窗口管理。</summary>
    internal sealed class GameplayWindowGUI
    {
        private const float MinListWidth = 224;
        private const float MinDetailWidth = 350;
        private const float DividerWidth = 8;
        private const float ToolbarPadding = 6;
        private const float ToolbarControlHeight = 20;
        private const float ToolbarHeight = ToolbarControlHeight + ToolbarPadding * 2;
        private const float FooterHeight = 22;

        private const float IconWidth = 40;
        private const float IdWidth = 68;

        private SearchField _search;
        private float _dragOffset;
        private GUIStyle _titleStyle;
        private GUIStyle _toolbarBackground;
        private GUIStyle _tablePopup;

        internal bool SearchHasFocus => _search != null && _search.HasFocus();

        /// <summary>原生工具栏有固定高度。只在本窗口按实际矩形绘制，确保底线与控件之间留白。</summary>
        internal Rect DrawToolbarBackground(float width)
        {
            _toolbarBackground ??= new GUIStyle(EditorStyles.toolbar) { fixedHeight = 0 };
            GUI.Box(new Rect(0, 0, width, ToolbarHeight), GUIContent.none, _toolbarBackground);
            return new Rect(8, ToolbarPadding, Mathf.Max(0, width - 16), ToolbarControlHeight);
        }

        internal void DrawTableToolbar<T>(float width, T current, Func<IEnumerable<T>> tables,
            Func<T, string> displayName, Action<T> select, Action create, Action refresh = null, bool canWrite = true,
            string refreshTooltip = null)
            where T : ScriptableObject
        {
            var row = DrawToolbarBackground(width);
            bool compact = width < (refresh == null ? 300 : 350);
            _tablePopup ??= new GUIStyle(EditorStyles.popup) { fixedHeight = 0 };
            GUI.Label(new Rect(row.x, row.y, 34, row.height), "配表", EditorStyles.boldLabel);
            var label = current
                ? new GUIContent(displayName(current), AssetDatabase.GetAssetPath(current))
                : new GUIContent("选择配表");
            float actions = compact ? 0 : 136 + (refresh == null ? 0 : 54);
            var selector = new Rect(row.x + 34, row.y, Mathf.Max(0, row.width - 34 - actions), row.height);
            if (EditorGUI.DropdownButton(selector, label, FocusType.Keyboard, _tablePopup))
            {
                var menu = new GenericMenu();
                if (compact)
                {
                    AddAction(menu, "定位当前配表", current, () => EditorGUIUtility.PingObject(current));
                    AddAction(menu, "新建配表", canWrite, create);
                    if (refresh != null)
                    {
                        AddAction(menu, "刷新", canWrite && current, refresh);
                    }
                    menu.AddSeparator(string.Empty);
                }
                foreach (var table in tables())
                {
                    if (!table)
                    {
                        continue;
                    }
                    var path = AssetDatabase.GetAssetPath(table);
                    var name = displayName(table).Replace('/', '／');
                    menu.AddItem(new GUIContent($"{name}    {path.Replace('/', '／')}"), table == current,
                        () => select(table));
                }
                menu.DropDown(selector);
            }
            if (compact)
            {
                return;
            }

            var locate = new Rect(selector.xMax + 8, row.y, 48, row.height);
            using (new EditorGUI.DisabledScope(!current))
            {
                if (GUI.Button(locate, new GUIContent("定位", "在 Project 中定位当前配表")))
                {
                    EditorGUIUtility.PingObject(current);
                }
            }
            using (new EditorGUI.DisabledScope(!canWrite))
            {
                if (GUI.Button(new Rect(locate.xMax + 6, row.y, 74, row.height), "新建配表"))
                {
                    create();
                }
                if (refresh != null)
                {
                    using (new EditorGUI.DisabledScope(!current))
                    {
                        if (GUI.Button(new Rect(row.xMax - 48, row.y, 48, row.height), new GUIContent("刷新", refreshTooltip)))
                        {
                            refresh();
                        }
                    }
                }
            }
        }

        private static void AddAction(GenericMenu menu, string text, bool enabled, Action action)
        {
            var label = new GUIContent(text);
            if (enabled)
            {
                menu.AddItem(label, false, () => action());
            }
            else
            {
                menu.AddDisabledItem(label);
            }
        }

        internal void DrawBody(EditorWindow window, ref float split, ref bool showDetails, string noun,
            Action<Rect> left, Action<Rect> right, string status)
        {
            float width = window.position.width;
            float height = window.position.height;
            var body = new Rect(0, ToolbarHeight, width, Mathf.Max(0, height - ToolbarHeight - FooterHeight));
            if (width < MinListWidth + DividerWidth + MinDetailWidth)
            {
                int page = GUI.Toolbar(new Rect(6, body.y + 4, width - 12, 22), showDetails ? 1 : 0,
                    new[] { noun + "列表", noun + "详情" });
                if (showDetails != (page == 1))
                {
                    showDetails = page == 1;
                    GUI.FocusControl(null);
                    GUIUtility.ExitGUI();
                }
                body.yMin += 30;
                if (showDetails)
                {
                    right(body);
                }
                else
                {
                    left(body);
                }
            }
            else
            {
                float x = Mathf.Clamp(Mathf.Round(width * split), MinListWidth, width - MinDetailWidth - DividerWidth);
                DrawDivider(window, ref split, new Rect(x, body.y, DividerWidth, body.height));
                left(new Rect(0, body.y, x, body.height));
                right(new Rect(x + DividerWidth, body.y, width - x - DividerWidth, body.height));
            }

            var bar = new Rect(0, height - FooterHeight, width, FooterHeight);
            GUI.Box(bar, GUIContent.none, EditorStyles.toolbar);
            GUI.Label(new Rect(8, bar.y, width - 16, bar.height), new GUIContent(status, status), EditorStyles.miniLabel);
        }

        private void DrawDivider(EditorWindow window, ref float split, Rect rect)
        {
            int control = GUIUtility.GetControlID(FocusType.Passive, rect);
            var evt = Event.current;
            EditorGUIUtility.AddCursorRect(rect, MouseCursor.ResizeHorizontal);
            switch (evt.GetTypeForControl(control))
            {
                case EventType.MouseDown when evt.button == 0 && rect.Contains(evt.mousePosition):
                    GUIUtility.hotControl = control;
                    _dragOffset = evt.mousePosition.x - rect.x;
                    evt.Use();
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == control:
                    float width = window.position.width;
                    split = Mathf.Clamp(evt.mousePosition.x - _dragOffset,
                        MinListWidth, width - MinDetailWidth - DividerWidth) / width;
                    evt.Use();
                    window.Repaint();
                    break;
                case EventType.MouseUp when GUIUtility.hotControl == control:
                    GUIUtility.hotControl = 0;
                    evt.Use();
                    break;
                case EventType.Repaint:
                    var color = GUIUtility.hotControl == control ? GUI.skin.settings.selectionColor : SeparatorColor;
                    EditorGUI.DrawRect(new Rect(rect.center.x, rect.y, 1, rect.height), color);
                    break;
            }
        }

        private static Color SeparatorColor => EditorGUIUtility.isProSkin
            ? new Color(0, 0, 0, 0.45f) : new Color(0, 0, 0, 0.2f);

        internal string DrawSearch(Rect rect, string value, string placeholder)
        {
            _search ??= new SearchField();
            string search = _search.OnGUI(rect, value ?? string.Empty);
            if (string.IsNullOrEmpty(search) && !SearchHasFocus)
            {
                GUI.Label(new Rect(rect.x + 18, rect.y, rect.width - 36, 18),
                    placeholder, EditorStyles.centeredGreyMiniLabel);
            }
            return search;
        }

        /// <summary>普通配表共用搜索、新建和空状态。任务参数有自己的列头，效果分组表自行绘制。</summary>
        internal void DrawEntries(Rect rect, EntryTree tree, string noun, int totalCount, Action<Rect> create,
            bool canCreate = true, string searchHint = null, Action<Rect> drawHeader = null)
        {
            float width = Mathf.Max(0, rect.width - 16);
            var searchRect = new Rect(rect.x + 8, rect.y + 8, width, 20);
            string search = DrawSearch(searchRect, tree.searchString, searchHint ?? $"搜索{noun}名称或 ID");
            if (search != tree.searchString)
            {
                tree.searchString = search;
                if (string.IsNullOrEmpty(search))
                {
                    FrameSelection(tree);
                }
                tree.Repaint();
            }

            string label = noun == "Buff" ? " Buff" : noun;
            string add = "新建" + label;
            var button = new Rect(rect.x + 8, rect.y + 33, width, 24);
            using (new EditorGUI.DisabledScope(!canCreate))
            {
                if (EditorGUI.DropdownButton(button, new GUIContent("＋ " + add), FocusType.Keyboard, EditorStyles.miniPullDown))
                {
                    create(button);
                }
            }

            var header = new Rect(rect.x, rect.y + 65, rect.width, 22);
            if (drawHeader == null)
            {
                DrawListHeader(header, noun + (noun == "Buff" ? " 名称" : "名称"));
            }
            else
            {
                drawHeader(header);
            }

            var list = new Rect(rect.x, header.yMax, rect.width, Mathf.Max(0, rect.yMax - header.yMax));
            tree.OnGUI(list);
            if (totalCount == 0)
            {
                DrawEmpty(list, "配表中还没有" + label, canCreate ? add : null, () => create(button));
            }
            else if (tree.GetRows().Count == 0)
            {
                DrawEmpty(list, "没有匹配的" + label, "清除搜索", () =>
                {
                    tree.searchString = string.Empty;
                    FrameSelection(tree);
                    tree.Repaint();
                });
            }
        }

        private static void FrameSelection(EntryTree tree)
        {
            var selection = tree.GetSelection();
            if (selection.Count == 0)
            {
                return;
            }
            foreach (var row in tree.GetRows())
            {
                if (row.id == selection[0])
                {
                    tree.FrameItem(row.id);
                    return;
                }
            }
        }

        private static void DrawListHeader(Rect rect, string name)
        {
            GUI.Box(rect, GUIContent.none, EditorStyles.toolbar);
            GUI.Label(new Rect(rect.x + 6, rect.y, 30, rect.height), "图标", EditorStyles.miniLabel);
            GUI.Label(new Rect(rect.x + IconWidth, rect.y, IdWidth, rect.height), "ID", EditorStyles.miniLabel);
            float nameX = rect.x + IconWidth + IdWidth;
            GUI.Label(new Rect(nameX, rect.y, rect.xMax - nameX, rect.height), name, EditorStyles.miniLabel);
        }

        internal static GUIContent GetIcon(string project, string address)
        {
            if (string.IsNullOrEmpty(project) && string.IsNullOrEmpty(address))
            {
                return new GUIContent("—", "未设置图标");
            }
            var icon = string.IsNullOrEmpty(project) || string.IsNullOrEmpty(address)
                ? new GUIContent(string.Empty, "请补全图标的 Project ID 和项目内路径。")
                : EditorAssetTool.GetTextureGuiContent(project, address);
            if (!string.IsNullOrEmpty(icon.tooltip))
            {
                icon.image = EditorGUIUtility.IconContent("console.warnicon.sml").image;
            }
            return icon;
        }

        internal static void DrawListRow(Rect row, GUIContent icon, int id, string name, string description,
            bool selected, bool focused)
        {
            var iconRect = new Rect(row.x + 5, row.center.y - 11, 22, 22);
            GUI.Label(iconRect, icon ?? GUIContent.none, icon?.image ? GUIStyle.none : EditorStyles.centeredGreyMiniLabel);
            row.y += (row.height - EditorGUIUtility.singleLineHeight) / 2;
            row.height = EditorGUIUtility.singleLineHeight;
            var idRect = new Rect(row.x + IconWidth, row.y, IdWidth, row.height);
            EntryTree.DefaultGUI.Label(idRect, id.ToString(), selected, focused);
            var nameRect = new Rect(idRect.xMax, row.y, Mathf.Max(0, row.xMax - idRect.xMax - 4), row.height);
            EntryTree.DefaultGUI.Label(nameRect, name, selected, focused);
            GUI.Label(nameRect, new GUIContent(string.Empty, $"{name}  ·  ID {id}\n{description}".TrimEnd()), GUIStyle.none);
        }

        internal void DrawDetail(Rect rect, string title, string identity, UnityEngine.Object target,
            ref Vector2 scroll, Action drawFields)
        {
            var header = new Rect(rect.x + 12, rect.y + 9, rect.width - 24, 24);
            _titleStyle ??= new GUIStyle(EditorStyles.boldLabel) { fontSize = 15, clipping = TextClipping.Clip };
            bool showId = !string.IsNullOrEmpty(identity) && header.width >= 246;
            float reserved = (target ? 80 : 0) + (showId ? 90 : 0);
            var titleRect = new Rect(header.x, header.y, Mathf.Max(0, header.width - reserved), header.height);
            GUI.Label(titleRect, new GUIContent(title, string.IsNullOrEmpty(identity) ? title : $"{title} · {identity}"), _titleStyle);
            if (showId)
            {
                GUI.Label(new Rect(titleRect.xMax + 6, header.y, 92, header.height), identity, EditorStyles.miniLabel);
            }
            if (target && GUI.Button(new Rect(header.xMax - 72, header.y, 72, 22),
                new GUIContent("定位资产", AssetDatabase.GetAssetPath(target))))
            {
                EditorGUIUtility.PingObject(target);
            }
            EditorGUI.DrawRect(new Rect(rect.x, header.yMax + 6, rect.width, 1), SeparatorColor);

            rect.yMin = header.yMax + 12;
            rect.xMin += 8;
            rect.xMax -= 6;
            float labelWidth = EditorGUIUtility.labelWidth;
            GUILayout.BeginArea(rect);
            try
            {
                EditorGUIUtility.labelWidth = Mathf.Clamp(rect.width * 0.35f, 84, 150);
                using var view = new EditorGUILayout.ScrollViewScope(scroll);
                scroll = view.scrollPosition;
                drawFields();
            }
            finally
            {
                EditorGUIUtility.labelWidth = labelWidth;
                GUILayout.EndArea();
            }
        }

        internal static void DrawEmpty(Rect rect, string message, string action = null, Action click = null)
        {
            float y = rect.center.y - (click == null ? 10 : 26);
            GUI.Label(new Rect(rect.x, y, rect.width, 22), message, EditorStyles.centeredGreyMiniLabel);
            if (click != null && GUI.Button(new Rect(rect.center.x - 50, y + 28, 100, 24), action))
            {
                click();
            }
        }
    }
}
