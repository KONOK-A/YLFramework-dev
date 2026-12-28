using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using YLFramework.Buff;
using static YLFramework.Editor.Buff.EffectAuthoring;
using static YLFramework.Editor.Buff.EffectGroups;

#if UNITY_6000_2_OR_NEWER
using EffectTree = UnityEditor.IMGUI.Controls.TreeView<int>;
using EffectNode = UnityEditor.IMGUI.Controls.TreeViewItem<int>;
using EffectTreeState = UnityEditor.IMGUI.Controls.TreeViewState<int>;
#else
using EffectTree = UnityEditor.IMGUI.Controls.TreeView;
using EffectNode = UnityEditor.IMGUI.Controls.TreeViewItem;
using EffectTreeState = UnityEditor.IMGUI.Controls.TreeViewState;
#endif

namespace YLFramework.Editor.Buff
{
    /// <summary>效果定义行，关联资产及其脚本类型分组。</summary>
    public class EffectTreeViewItem : EffectNode
    {
        /// <summary>此行绑定的共享效果定义。</summary>
        public EffectData EffectData;
        /// <summary>此效果在项目设置中所属的脚本类型分组。</summary>
        public GroupEffectData GroupEffectData;

        /// <summary>创建以效果 ID 标识的叶子行，不复制效果资产。</summary>
        /// <param name="groupEffectData">用于组内重排的分组。</param>
        /// <param name="data">提供行标识和显示名的有效效果定义。</param>
        /// <param name="depth">树节点层级。分组为 0，其直接子行为 1。</param>
        public EffectTreeViewItem(GroupEffectData groupEffectData, EffectData data, int depth)
            : base(data.id, depth, data.effectName)
        {
            EffectData = data;
            GroupEffectData = groupEffectData;
        }
    }

    /// <summary>按脚本类型分组展示效果，并保留列排序、组内拖拽及原生多选。</summary>
    public class EffectListTree : EffectTree
    {
        private const string EffectDraggedDataKey = "YLFramework.Buff.EffectList.DraggedItemId";
        private const float DescriptionColumnWidthThreshold = 400;

        private readonly EffectGroups _groups = new();
        private readonly Dictionary<int, EffectTreeViewItem> _visibleEffects = new Dictionary<int, EffectTreeViewItem>();
        private string _query = string.Empty;
        private int? _category;
        private bool _isContextClickItem;
        private bool? _isCompact;
        private float _lastWidth;
        private int[] _expandedBeforeFilter;
        private GUIStyle _classificationPopup;

        internal bool IsFiltered => !string.IsNullOrWhiteSpace(_query) || _category.HasValue;
        internal int TotalCount => _groups.ById.Count;
        internal int MatchCount => _visibleEffects.Count;

        /// <summary>创建使用当前状态和列头的效果树。</summary>
        /// <param name="state">由调用窗口保存的树状态，供重建时恢复选择和滚动位置。</param>
        /// <param name="multiColumnHeaderState">决定列宽、可见列和排序的表头状态。</param>
        /// <remarks>创建时订阅排序变化。宿主窗口释放列表时应调用 <see cref="Dispose"/>。</remarks>
        public EffectListTree(EffectTreeState state, MultiColumnHeaderState multiColumnHeaderState)
            : base(state, new MultiColumnHeader(multiColumnHeaderState))
        {
            rowHeight = 28;
            showAlternatingRowBackgrounds = true;
            multiColumnHeader.sortingChanged += SortChanged;
        }

        internal static MultiColumnHeaderState CreateDefaultMultiColumnHeaderState() => new MultiColumnHeaderState(new[]
        {
            Column("名称", 148, 88, true),
            Column("ID", 58, 44, true),
            Column("效果分类", 88, 66, true),
            Column("描述", 126, 84, false)
        });

        private static MultiColumnHeaderState.Column Column(string name, float width, float minWidth, bool canSort) =>
            new MultiColumnHeaderState.Column
            {
                headerContent = new GUIContent(name),
                width = width,
                minWidth = minWidth,
                maxWidth = 1000,
                headerTextAlignment = TextAlignment.Left,
                canSort = canSort,
                autoResize = true
            };

        /// <summary>宽栏展示描述列，窄栏优先保留名称、ID 和分类。</summary>
        /// <param name="rect">效果树的显示区域。宽度决定可见的列。</param>
        public override void OnGUI(Rect rect)
        {
            bool compact = rect.width < DescriptionColumnWidthThreshold;
            if (_isCompact != compact)
            {
                _isCompact = compact;
                multiColumnHeader.state.visibleColumns = compact ? new[] { 0, 1, 2 } : new[] { 0, 1, 2, 3 };
                _lastWidth = 0;
            }

            base.OnGUI(rect);
            if (Event.current.type == EventType.Repaint && _lastWidth != rect.width)
            {
                _lastWidth = rect.width;
                multiColumnHeader.ResizeToFit();
                Repaint();
            }
        }

        internal void SetFilters(string query, int? category)
        {
            query ??= string.Empty;
            if (_query == query && _category == category)
            {
                return;
            }

            bool wasFiltered = IsFiltered;
            if (!wasFiltered)
            {
                _expandedBeforeFilter = state.expandedIDs.ToArray();
            }
            _query = query;
            _category = category;
            Reload();
            if (IsFiltered)
            {
                // 只改变筛选视图的展开状态，保留使用者原先保存的分组展开状态。
                foreach (var node in rootItem.children)
                {
                    SetExpanded(node.id, true);
                }
            }
            else if (wasFiltered)
            {
                CollapseAll();
                foreach (int id in _expandedBeforeFilter)
                {
                    SetExpanded(id, true);
                }
                _expandedBeforeFilter = null;
            }
            Repaint();
        }

        internal void ClearFilters()
        {
            SetFilters(string.Empty, null);
            var selected = GetSelection();
            if (selected.Count > 0 && GetVisibleEffectData(selected[0]))
            {
                FrameItem(selected[0]);
            }
        }

        /// <summary>重建效果树和 ID 查询索引。</summary>
        /// <returns>根据当前筛选条件生成的隐藏根节点。</returns>
        protected override EffectNode BuildRoot() => CreateView();

        /// <summary>按项目设置重建全表索引和筛选视图，重复 ID 仅保留首次遇到的有效定义。</summary>
        /// <returns>只包含有匹配项的分组及匹配效果行的根节点。</returns>
        public EffectNode CreateView()
        {
            var root = new EffectNode(0, -1) { children = new List<EffectNode>() };
            _groups.Refresh(_query, _category);
            _visibleEffects.Clear();
            foreach (var group in _groups.Visible)
            {
                var header = new EffectNode(group.Id, 0, group.Title);
                foreach (var effect in group.Effects)
                {
                    var item = new EffectTreeViewItem(group.Source, effect, 1);
                    header.AddChild(item);
                    _visibleEffects.Add(effect.id, item);
                }
                root.AddChild(header);
            }
            return root;
        }

        internal bool SelectEffect(EffectData effect)
        {
            if (!effect || GetVisibleEffectData(effect.id) != effect)
            {
                return false;
            }

            SetSelection(new[] { effect.id }, TreeViewSelectionOptions.RevealAndFrame);
            return true;
        }

        /// <summary>只允许对效果行多选。</summary>
        /// <param name="item">要加入选择的节点。</param>
        /// <returns>效果行返回 true，分组节点返回 false。</returns>
        protected override bool CanMultiSelect(EffectNode item) => item is EffectTreeViewItem;

        /// <summary>双击可见效果时设为唯一选择，分组不触发编辑。</summary>
        /// <param name="id">双击行的节点 ID。</param>
        protected override void DoubleClickedItem(int id)
        {
            if (GetVisibleEffectData(id))
            {
                SetSelection(new[] { id });
            }
        }

        /// <summary>按 ID 查询整张效果表，查询结果不受编辑器筛选影响。</summary>
        /// <param name="id">要查找的效果 ID。</param>
        /// <returns>上次构建视图时收录的效果定义，未收录时为 null。</returns>
        public EffectData GetEffectData(int id) => _groups.ById.TryGetValue(id, out var effect) ? effect : null;

        internal EffectData GetVisibleEffectData(int id) =>
            _visibleEffects.TryGetValue(id, out var item) ? item.EffectData : null;

        /// <summary>绘制类型分组标题或效果的可见列，可在分类列修改可写资产的业务分类。</summary>
        /// <param name="args">当前树节点、单元格范围和列信息。</param>
        protected override void RowGUI(RowGUIArgs args)
        {
            for (int i = 0; i < args.GetNumVisibleColumns(); i++)
            {
                var cell = args.GetCellRect(i);
                CenterRectUsingSingleLineHeight(ref cell);
                int column = args.GetColumn(i);
                if (!(args.item is EffectTreeViewItem item))
                {
                    if (column == 0)
                    {
                        cell.xMin += GetContentIndent(args.item);
                        DrawLabel(cell, args.item.displayName, args.item.displayName, ref args);
                    }
                    continue;
                }

                var effect = item.EffectData;
                if (!effect)
                {
                    continue;
                }

                switch (column)
                {
                    case 0:
                        cell.xMin += GetContentIndent(item);
                        string name = string.IsNullOrWhiteSpace(effect.effectName) ? effect.name : effect.effectName;
                        DrawLabel(cell, name, name, ref args);
                        break;
                    case 1:
                        DrawLabel(cell, effect.id.ToString(), null, ref args);
                        break;
                    case 2:
                        _classificationPopup ??= new GUIStyle(EditorStyles.miniPullDown) { fixedHeight = 0 };
                        string category = CategoryName(effect.type);
                        using (new EditorGUI.DisabledScope(!CanEditAsset(effect)))
                        {
                            if (EditorGUI.DropdownButton(cell, new GUIContent(category, category), FocusType.Passive,
                                _classificationPopup))
                            {
                                ShowCategoryMenu(cell, effect, Reload);
                            }
                        }
                        break;
                    case 3:
                        if (!string.IsNullOrEmpty(effect.description))
                        {
                            DrawLabel(cell, effect.description.Replace('\r', ' ').Replace('\n', ' '),
                                effect.description, ref args);
                        }
                        break;
                }
            }
        }

        private static void DrawLabel(Rect rect, string text, string tooltip, ref RowGUIArgs args)
        {
            if (rect.width <= 0)
            {
                return;
            }

            DefaultGUI.Label(rect, text, args.selected, args.focused);
            if (!string.IsNullOrEmpty(tooltip))
            {
                GUI.Label(rect, new GUIContent(string.Empty, tooltip), GUIStyle.none);
            }
        }

        internal static void ShowCategoryMenu(Rect rect, EffectData effect, Action onChanged)
        {
            var menu = new GenericMenu();
            var owner = EditorWindow.focusedWindow;
            int original = effect.type;
            AddCategory(0);
            foreach (var item in BuffSystemSettings.Instance.AllEffectType.Where(item => item != null && item.type != 0))
            {
                AddCategory(item.type);
            }

            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("编辑效果分类"), false, BuffSettingsProvider.Open);
            menu.DropDown(rect);

            void AddCategory(int id)
            {
                string caption = CategoryName(id);
                menu.AddItem(new GUIContent(caption.Replace('/', '／')), original == id, () =>
                {
                    if (!effect || effect.type != original)
                    {
                        return;
                    }
                    try
                    {
                        SetCategory(effect, id, onChanged, caption);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        if (owner)
                        {
                            owner.ShowNotification(new GUIContent(error.Message));
                        }
                        else
                        {
                            Debug.LogWarning(error.Message);
                        }
                    }
                });
            }
        }

        /// <summary>处理列表空白处的右击，避免重复弹出条目菜单。</summary>
        protected override void ContextClicked()
        {
            if (_isContextClickItem)
            {
                _isContextClickItem = false;
                return;
            }

            var menu = new GenericMenu();
            AddCreationItems(menu, "新建效果/");
            menu.ShowAsContext();
        }

        /// <summary>按右击的节点与当前可见选择提供创建、复制和删除等可用操作。</summary>
        /// <param name="id">右击行的节点 ID。</param>
        protected override void ContextClickedItem(int id)
        {
            _isContextClickItem = true;
            var menu = new GenericMenu();
            AddCreationItems(menu, "新建效果/");
            var effect = GetVisibleEffectData(id);
            if (effect)
            {
                var targets = GetSelection().Select(GetVisibleEffectData).Where(data => data).ToArray();
                if (!targets.Contains(effect))
                {
                    targets = new[] { effect };
                }

                menu.AddSeparator(string.Empty);
                menu.AddItem(new GUIContent("创建副本"), false, () => CopyEffects(targets));
                if (targets.Length == 1)
                {
                    menu.AddItem(new GUIContent("定位效果资产"), false, () => EditorGUIUtility.PingObject(effect));
                }

                if (targets.All(CanDeleteFile))
                {
                    menu.AddItem(new GUIContent("删除…"), false, () => ConfirmDelete(targets, EditorUtility.DisplayDialog));
                }
                else
                {
                    menu.AddDisabledItem(new GUIContent("删除…（仅支持项目中的独立效果资产）"));
                }
            }

            menu.ShowAsContext();
        }

        private void AddCreationItems(GenericMenu menu, string prefix)
        {
            foreach (var (caption, type) in CreationOptions())
            {
                menu.AddItem(new GUIContent(prefix + caption), false, () => SelectChanges(new[] { Create(type) }));
            }
        }

        private void CopyEffects(EffectData[] effects)
        {
            var copies = EffectAuthoring.Copy(effects, IsVisible);
            if (copies.Count > 0)
            {
                SelectChanges(copies);
            }
        }

        private bool IsVisible(EffectData effect) => effect && GetVisibleEffectData(effect.id) == effect;

        private void SelectChanges(IReadOnlyList<EffectData> effects)
        {
            ClearFilters();
            Reload();
            SetSelection(effects.Select(effect => effect.id).ToArray(), TreeViewSelectionOptions.RevealAndFrame);
        }

        internal void ConfirmDelete(EffectData[] targets, Func<string, string, string, string, bool> confirm)
        {
            if (EffectAuthoring.ConfirmDelete(targets, IsVisible, confirm))
            {
                Reload();
                SetSelection(Array.Empty<int>());
            }
        }

        /// <summary>扫描 EffectData 的派生脚本类型。</summary>
        /// <returns>扫描到的派生类型新列表，不含 EffectData 本身，可能包含抽象类型。</returns>
        public static List<Type> GetAllBuffTypes() =>
            EffectAuthoring.DerivedTypes();

        private void SortChanged(MultiColumnHeader header)
        {
            int column = header.sortedColumnIndex;
            if (column >= 0)
            {
                SortEffects(column, header.IsSortedAscending(column));
            }
        }

        internal void SortEffects(int column, bool ascending)
        {
            if (column < 0 || column > 2)
            {
                return;
            }

            var searchRows = hasSearch ? new HashSet<EffectData>(GetRows().OfType<EffectTreeViewItem>()
                .Select(row => row.EffectData)) : null;
            EffectAuthoring.SortEffects(column, ascending, effect => (!IsFiltered && !hasSearch) ||
                (IsVisible(effect) && (searchRows == null || searchRows.Contains(effect))));
            Reload();
        }

        private sealed class EffectDrag
        {
            internal EffectListTree Owner;
            internal EffectNode Parent;
            internal GroupEffectData Group;
            internal int[] Indices;
            internal EffectData[] Snapshot;
        }

        /// <summary>检查当前选择能否在一个完整可见的脚本分组内重排。</summary>
        /// <param name="args">拖动起始行和参与拖动的节点 ID。</param>
        /// <returns>未启用筛选或搜索，且从已选效果发起、所有目标都在同一完整组内时返回 true。</returns>
        protected override bool CanStartDrag(CanStartDragArgs args)
        {
            if (IsFiltered || hasSearch || !(args.draggedItem is EffectTreeViewItem first) || !GetSelection().Contains(first.id))
            {
                return false;
            }

            // 重复 ID 或失效引用也会压缩显示行，不能将其显示索引用于实际资产顺序。
            return first.parent.children.Count == first.GroupEffectData.effectDatas.Count &&
                args.draggedItemIDs != null && args.draggedItemIDs.All(id =>
                    _visibleEffects.TryGetValue(id, out var item) && ReferenceEquals(item.GroupEffectData, first.GroupEffectData));
        }

        /// <summary>记录源分组、原始索引和组内顺序，供放下时核对。</summary>
        /// <param name="args">树视图本次准备拖动的行 ID。</param>
        protected override void SetupDragAndDrop(SetupDragAndDropArgs args)
        {
            var items = args.draggedItemIDs.Select(id =>
                _visibleEffects.TryGetValue(id, out var item) ? item : null).ToArray();
            if (IsFiltered || hasSearch || items.Length == 0 || items.Any(item => item == null))
            {
                return;
            }

            var first = items[0];
            var group = first.GroupEffectData;
            if (first.parent.children.Count != group.effectDatas.Count ||
                items.Any(item => !ReferenceEquals(item.GroupEffectData, group)))
            {
                return;
            }

            var indices = items.Select(item => group.effectDatas.IndexOf(item.EffectData)).Distinct().OrderBy(index => index).ToArray();
            if (indices.Any(index => index < 0))
            {
                return;
            }

            DragAndDrop.PrepareStartDrag();
            DragAndDrop.SetGenericData(EffectDraggedDataKey, new EffectDrag
            {
                Owner = this,
                Parent = first.parent,
                Group = group,
                Indices = indices,
                Snapshot = group.effectDatas.ToArray()
            });
            DragAndDrop.StartDrag("调整 Buff 效果顺序");
        }

        /// <summary>只接受同一棵树中原分组内的移动。预览通过后，在实际放下时才提交排序。</summary>
        /// <param name="args">目标分组、插入槽位和本次是否实际放下。</param>
        /// <returns>允许放置时为 Move。筛选中、来源或目标不符、位置越界或分组顺序已变化时为 Rejected。</returns>
        protected override DragAndDropVisualMode HandleDragAndDrop(DragAndDropArgs args)
        {
            if (IsFiltered || hasSearch || !(DragAndDrop.GetGenericData(EffectDraggedDataKey) is EffectDrag drag) ||
                !ReferenceEquals(drag.Owner, this) || args.parentItem != drag.Parent ||
                args.insertAtIndex < 0 || args.insertAtIndex > drag.Snapshot.Length ||
                !drag.Group.effectDatas.SequenceEqual(drag.Snapshot))
            {
                return DragAndDropVisualMode.Rejected;
            }

            if (!args.performDrop)
            {
                return DragAndDropVisualMode.Move;
            }

            MoveEffects(drag.Group, drag.Indices, args.insertAtIndex);
            ClearDrag();
            return DragAndDropVisualMode.Move;
        }

        // 拖拽入口已按快照校验分组、目标槽位及升序源索引。
        internal void MoveEffects(GroupEffectData group, int[] indices, int insertAtIndex)
        {
            EffectAuthoring.MoveEffects(group, indices, insertAtIndex);
            Reload();
        }

        private void ClearDrag()
        {
            if (DragAndDrop.GetGenericData(EffectDraggedDataKey) is EffectDrag drag && ReferenceEquals(drag.Owner, this))
            {
                DragAndDrop.SetGenericData(EffectDraggedDataKey, null);
            }
        }

        /// <summary>释放列排序订阅和本树拥有的拖拽载荷。</summary>
        public void Dispose()
        {
            multiColumnHeader.sortingChanged -= SortChanged;
            ClearDrag();
        }
    }
}
