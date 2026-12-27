#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Attributes;
using YLFramework.Buff;
using YLFramework.Foundation;


namespace YLFramework.Editor.Buff
{
#if UNITY_6000_2_OR_NEWER
    /// <summary>把效果定义关联到选择器行，并提供 ID、名称与描述的文本匹配。</summary>
    public class SelectEffectDataTreeViewItem : TreeViewItem<int>
#else
    /// <summary>把效果定义关联到选择器行，并提供 ID、名称与描述的文本匹配。</summary>
    public class SelectEffectDataTreeViewItem : TreeViewItem
#endif

    {


        /// <summary>本行可供选择的效果定义资产。</summary>
        public EffectData EffectData;


        /// <summary>以效果 ID 与显示名构造平面数据行。</summary>
        /// <param name="effectData">要关联的有效效果资产，ID 作为行标识。</param>
        public SelectEffectDataTreeViewItem(EffectData effectData) : base(effectData.id, 0, effectData.effectName)
        {
            this.EffectData = effectData;
        }


        /// <summary>按效果 ID 的文本、名称或描述查找匹配项。</summary>
        /// <param name="search">搜索文本，不可为 null。</param>
        /// <returns>ID 包含该文本，或名称、描述忽略大小写包含该文本时返回 true。</returns>
        public bool DoesItemMatchSearch(string search)
        {

            return Matches(EffectData, search);
        }

        internal static bool Matches(EffectData effect, string search) =>
            effect.id.ToString().Contains(search) ||
            (effect.effectName ?? string.Empty).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
            (effect.description ?? string.Empty).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;

    }

#if UNITY_6000_2_OR_NEWER
    /// <summary>按名称、ID 或描述搜索效果，单击后提交选择并关闭弹窗。</summary>
    public class SelectEffectDataListTree : UnityEditor.IMGUI.Controls.TreeView<int>
#else
    /// <summary>按名称、ID 或描述搜索效果，单击后提交选择并关闭弹窗。</summary>
    public class SelectEffectDataListTree : UnityEditor.IMGUI.Controls.TreeView
#endif

    {

        #region 字段

        private SelectEffectPopWindow _editorWindow;

        private SerializedProperty _property;

        private Dictionary<int, GUIContent> _contents = new Dictionary<int, GUIContent>();

        #endregion


        #region 重写方法


        /// <summary>创建效果选择器的默认多列表头状态。</summary>
        internal static MultiColumnHeaderState CreateDefaultMultiColumnHeaderState()
        {
            MultiColumnHeaderState state = new MultiColumnHeaderState(GetColumns());

            return state;
        }
        /// <summary>配置选择器五列的名称、宽度和列头排序标记。</summary>
        private static MultiColumnHeaderState.Column[] GetColumns()
        {
            var retVal = new MultiColumnHeaderState.Column[] {
                new MultiColumnHeaderState.Column(),
                new MultiColumnHeaderState.Column(),
                new MultiColumnHeaderState.Column(),
                new MultiColumnHeaderState.Column(),
                new MultiColumnHeaderState.Column()
            };
            retVal[0].headerContent = new GUIContent("ID", "ID");
            retVal[0].minWidth = 50;
            retVal[0].width = 60;
            retVal[0].maxWidth = 300;
            retVal[0].headerTextAlignment = TextAlignment.Left;
            retVal[0].canSort = true;
            retVal[0].autoResize = true;


            retVal[1].headerContent = new GUIContent("名称", "名称");
            retVal[1].minWidth = 30;
            retVal[1].width = 100;
            retVal[1].maxWidth = 300;
            retVal[1].headerTextAlignment = TextAlignment.Left;
            retVal[1].canSort = true;
            retVal[1].autoResize = true;


            retVal[2].headerContent = new GUIContent("效果分类", "效果的业务分类。");
            retVal[2].minWidth = 30;
            retVal[2].width = 100;
            retVal[2].maxWidth = 300;
            retVal[2].headerTextAlignment = TextAlignment.Left;
            retVal[2].canSort = true;
            retVal[2].autoResize = true;


            retVal[3].headerContent = new GUIContent("效果脚本类型", "将鼠标悬停在类型上可查看 C# 类型全名。");
            retVal[3].minWidth = 30;
            retVal[3].width = 150;
            retVal[3].maxWidth = 1000;
            retVal[3].headerTextAlignment = TextAlignment.Left;
            retVal[3].canSort = false;
            retVal[3].autoResize = true;

            retVal[4].headerContent = new GUIContent("描述", "描述!");
            retVal[4].minWidth = 30;
            retVal[4].width = 100;
            retVal[4].maxWidth = 1000;
            retVal[4].headerTextAlignment = TextAlignment.Left;
            retVal[4].canSort = false;
            retVal[4].autoResize = true;



            return retVal;
        }

#if UNITY_6000_2_OR_NEWER
        /// <summary>仅对效果数据行执行其 ID、名称与描述匹配。</summary>
        /// <param name="item">待筛选的树节点。</param>
        /// <param name="search">非空引用的搜索词。</param>
        /// <returns>仅效果行匹配 ID、名称或描述时为 true。</returns>
        protected override bool DoesItemMatchSearch(TreeViewItem<int> item, string search)
#else
        /// <summary>仅对效果数据行执行其 ID、名称与描述匹配。</summary>
        /// <param name="item">待筛选的树节点。</param>
        /// <param name="search">非空引用的搜索词。</param>
        /// <returns>仅效果行匹配 ID、名称或描述时为 true。</returns>
        protected override bool DoesItemMatchSearch(TreeViewItem item, string search)
#endif

        {
            SelectEffectDataTreeViewItem effect = item as SelectEffectDataTreeViewItem;
            if (effect == null)
            {
                return false;
            }

            return effect.DoesItemMatchSearch(search);
        }

#if UNITY_6000_2_OR_NEWER
        /// <summary>按项目设置的效果列表建立平面树，跳过空引用。</summary>
        /// <returns>以项目设置中的有效效果为子节点的隐藏根。</returns>
        protected override TreeViewItem<int> BuildRoot()
#else
        /// <summary>按项目设置的效果列表建立平面树，跳过空引用。</summary>
        /// <returns>以项目设置中的有效效果为子节点的隐藏根。</returns>
        protected override TreeViewItem BuildRoot()
#endif

        {

#if UNITY_6000_2_OR_NEWER
            TreeViewItem<int> root = new TreeViewItem<int>(-1, -1);
#else
            TreeViewItem root = new TreeViewItem(-1, -1);
#endif

            List<EffectData> effects = BuffSystemSettings.Instance.AllEffectDatas;

            foreach (var item in effects)
            {
                if (item == null)
                {
                    continue;
                }

                root.AddChild(new SelectEffectDataTreeViewItem(item));
            }

            return root;
        }

#if UNITY_6000_2_OR_NEWER
        /// <summary>沿用 TreeView 的行构建与搜索流程。</summary>
        /// <param name="root">已建立的效果树根节点。</param>
        /// <returns>按当前搜索条件和树状态构建的显示行。</returns>
        protected override IList<TreeViewItem<int>> BuildRows(TreeViewItem<int> root)
#else
        /// <summary>沿用 TreeView 的行构建与搜索流程。</summary>
        /// <param name="root">已建立的效果树根节点。</param>
        /// <returns>按当前搜索条件和树状态构建的显示行。</returns>
        protected override IList<TreeViewItem> BuildRows(TreeViewItem root)
#endif

        {
            return base.BuildRows(root);
        }

        /// <summary>单击有效行时写入并保存目标字段，未绑定字段时改由弹窗回调接收选择。</summary>
        /// <param name="id">点击的效果 ID。找不到有效资产时不提交也不关闭。</param>
        protected override void SingleClickedItem(int id)
        {
            base.SingleClickedItem(id);

            SelectEffectDataTreeViewItem item = FindItem(id, rootItem) as SelectEffectDataTreeViewItem;

            if (item == null || !item.EffectData)
            {
                return;
            }

            if (_property != null)
            {
                _property.objectReferenceValue = item.EffectData;
                _property.serializedObject.ApplyModifiedProperties();
                AssetDatabase.SaveAssetIfDirty(_property.serializedObject.targetObject);
            }
            else
            {
                _editorWindow.ApplySelection(item.EffectData);
            }
            _editorWindow.Close();
        }

        /// <summary>绘制该行的所有可见列。只在点击选择时提交引用。</summary>
        /// <param name="args">包含效果行和各可见列绘制范围的上下文。</param>
        protected override void RowGUI(RowGUIArgs args)
        {

            SelectEffectDataTreeViewItem item = args.item as SelectEffectDataTreeViewItem;
            if (item == null)
            {
                return;
            }

            for (int i = 0; i < args.GetNumVisibleColumns(); ++i)
            {
                CellGui(args.GetCellRect(i), item, args.GetColumn(i), ref args);
            }
        }

        /// <summary>按列展示效果 ID、名称、效果分类、效果脚本类型或描述。</summary>
        private void CellGui(Rect cellRect, SelectEffectDataTreeViewItem item, int column, ref RowGUIArgs args)
        {
            if (!_contents.ContainsKey(item.id))
            {
                _contents.Add(item.id, new GUIContent());
            }

            GUIContent content = _contents[item.id];


            switch (column)
            {
                case 0:

                    content.text = item.EffectData.id.ToString();
                    content.tooltip = content.text;

                    GUI.Label(cellRect, content);
                    break;

                case 1:

                    content.text = item.EffectData.effectName;
                    content.tooltip = content.text;

                    GUI.Label(cellRect, content);
                    break;
                case 2:

                    content.text = EffectGroups.CategoryName(item.EffectData.type);
                    content.tooltip = content.text;

                    GUI.Label(cellRect, content);

                    break;

                case 3:

                    var effectType = item.EffectData.GetType();
                    var effectName = effectType.GetCustomAttribute<EffectName>();
                    content.text = string.IsNullOrEmpty(effectName?.Name) ? effectType.FullName : effectName.Name;
                    content.tooltip = effectType.FullName;

                    GUI.Label(cellRect, content);

                    break;

                case 4:

                    content.text = item.EffectData.description?.Replace('\n', ' ');
                    content.tooltip = item.EffectData.description;

                    GUI.Label(cellRect, content);

                    break;

            }

        }


        /// <summary>把选择变化交给 TreeView 基类处理，不在此提交效果引用。</summary>
        /// <param name="selectedIds">当前选中行的 ID 列表。</param>
        protected override void SelectionChanged(IList<int> selectedIds)
        {
            base.SelectionChanged(selectedIds);
        }
#if UNITY_6000_2_OR_NEWER
        /// <summary>限制效果选择器为单选，一次只替换一个字段引用。</summary>
        /// <param name="item">当前点击的行。</param>
        /// <returns>始终返回 false。</returns>
        protected override bool CanMultiSelect(TreeViewItem<int> item)
#else
        /// <summary>限制效果选择器为单选，一次只替换一个字段引用。</summary>
        /// <param name="item">当前点击的行。</param>
        /// <returns>始终返回 false。</returns>
        protected override bool CanMultiSelect(TreeViewItem item)
#endif

        {
            return false;
        }

        #endregion

        #region 方法

#if UNITY_6000_2_OR_NEWER
        /// <summary>绑定选择状态、目标字段、所属弹窗和多列表头。</summary>
        /// <param name="state">弹窗保存的选择和滚动状态。</param>
        /// <param name="property">要写入的效果引用字段。传入 null 时把选择交给弹窗回调。</param>
        /// <param name="editorWindow">接收选择并负责关闭的弹窗。</param>
        /// <param name="multiColumnHeaderState">效果列表的列配置。</param>
        public SelectEffectDataListTree(TreeViewState<int> state, SerializedProperty property,
            SelectEffectPopWindow editorWindow, MultiColumnHeaderState multiColumnHeaderState)
            : base(state, new MultiColumnHeader(multiColumnHeaderState))
#else
        /// <summary>绑定选择状态、目标字段、所属弹窗和多列表头。</summary>
        /// <param name="state">弹窗保存的选择和滚动状态。</param>
        /// <param name="property">要写入的效果引用字段。传入 null 时把选择交给弹窗回调。</param>
        /// <param name="editorWindow">接收选择并负责关闭的弹窗。</param>
        /// <param name="multiColumnHeaderState">效果列表的列配置。</param>
        public SelectEffectDataListTree(TreeViewState state, SerializedProperty property,
            SelectEffectPopWindow editorWindow, MultiColumnHeaderState multiColumnHeaderState)
            : base(state, new MultiColumnHeader(multiColumnHeaderState))
#endif

        {
            showBorder = true;
            showAlternatingRowBackgrounds = true;

            this._property = property;
            this._editorWindow = editorWindow;
        }


        #endregion
    }


    /// <summary>在可搜索、可排序的效果列表中选择一项，写入原字段或交给当前 Buff 的关联命令。</summary>
    public class SelectEffectPopWindow : PopupWindowContent
    {
        private readonly SerializedProperty _property;
        private readonly Action<EffectData> _onSelection;
        private readonly EffectData _currentEffect;
        private readonly BuffConfigData _buff;
        private readonly BuffsConfig _table;
        private readonly bool _canEditAtOpen;
        private readonly EffectData[] _original;
        private readonly List<EffectData> _rows = new();
        private MultiColumnListView _list;
        private Label _empty;
        private string _query;
        private bool _closed;

        /// <summary>借用待写入的效果引用字段，提交成功时保存目标资产。</summary>
        /// <param name="property">调用方持有的效果引用字段，须保持有效直至选择器关闭。</param>
        /// <remarks>
        /// Buff 条目在构造和提交时均须可编辑。有父表时，须在同一张可编辑的表中登记。
        /// 父表或效果引用顺序发生变化时放弃写入。
        /// </remarks>
        public SelectEffectPopWindow(SerializedProperty property)
            : this(property?.serializedObject.targetObject as BuffConfigData)
        {
            _property = property;
            if (property?.propertyType == SerializedPropertyType.ObjectReference && !property.hasMultipleDifferentValues)
            {
                _currentEffect = property.objectReferenceValue as EffectData;
            }
        }

        // 原生 Inspector 在绘制结束后释放属性。只保留目标和顺序，提交时重新获取当前行。
        internal SelectEffectPopWindow(BuffConfigData owner, int index, EditorWindow source) : this(owner)
        {
            _currentEffect = index < 0 ? null : _original[index];
            _onSelection = effect =>
            {
                if (CustomBuffConfigDataEffectsGui.ApplyEffect(owner, index, _original, effect) && source)
                {
                    source.Repaint();
                }
            };
        }

        private SelectEffectPopWindow(BuffConfigData buff)
        {
            _buff = buff;
            if (_buff)
            {
                // 归一化未赋值引用，避免提交前销毁的原父表被当成从未绑定过。
                _table = _buff.parent ? _buff.parent : null;
                _canEditAtOpen = CanEditBuff();
                _original = _buff.effects.ToArray();
            }
        }

        internal SelectEffectPopWindow(Action<EffectData> onSelection, EffectData current = null)
        {
            _onSelection = onSelection;
            _currentEffect = current;
        }

        private bool CanEditBuff()
        {
            if (!DomainRootInspectorGUI.CanEdit(_buff))
            {
                return false;
            }
            if (ReferenceEquals(_table, null))
            {
                return !_buff.parent;
            }
            return DomainRootInspectorGUI.CanEdit(_table) && _buff.parent == _table &&
                _table.buffs?.Contains(_buff) == true;
        }

        internal void ApplySelection(EffectData effect)
        {
            if (_closed || !effect)
            {
                return;
            }
            _closed = true;
            // 借用字段和原生 Inspector 都要复核父表及整列身份，不能仅凭重复引用的槽位判断。
            if (_original != null && (!_canEditAtOpen || !CanEditBuff() || _buff.effects == null ||
                !EntryOrder.Matches(_buff.effects, _original)))
            {
                return;
            }
            if (_property == null)
            {
                _onSelection?.Invoke(effect);
                return;
            }
            var serialized = _property.serializedObject;
            _property.objectReferenceValue = effect;
            if (serialized.ApplyModifiedProperties() && AssetDatabase.Contains(serialized.targetObject))
            {
                AssetDatabase.SaveAssetIfDirty(serialized.targetObject);
            }
        }

        /// <summary>在两版 Unity 都支持的打开回调中挂载原生控件，焦点由弹窗管理。</summary>
        public override void OnOpen()
        {
            base.OnOpen();
            BuildContent(editorWindow.rootVisualElement);
        }

        internal void BuildContent(VisualElement root)
        {
            _query = string.Empty;
            _closed = false;
            _list = new MultiColumnListView
            {
                itemsSource = _rows,
                fixedItemHeight = 26
            };
            _list.AddToClassList("yl-entry-table");
            _list.tooltip = "点击列标题仅对候选排序，不更改配表。";
            _list.columns.stretchMode = Columns.StretchMode.GrowAndFill;
            AddColumn("id", "ID", 56, effect => effect.id.ToString());
            AddColumn("name", "名称", 100, effect => effect.effectName);
            AddColumn("category", "效果分类", 86, effect => EffectGroups.CategoryName(effect.type));
            AddColumn("script", "效果脚本类型", 142, ScriptName);
            AddColumn("description", "描述", 100, effect => effect.description?.Replace('\n', ' '));
#if UNITY_6000_0_OR_NEWER
            _list.sortingMode = ColumnSortingMode.Custom;
#else
            _list.sortingEnabled = true;
#endif
            _list.columnSortingChanged += Refresh;
            YLEditorInteraction.BindColumnLayout(_list, width =>
            {
                _list.columns["category"].visible = width >= 260;
                _list.columns["script"].visible = width >= 360;
                _list.columns["description"].visible = width >= 450;
            });
            _empty = new Label();
            _empty.AddToClassList("yl-empty-copy");
            _empty.style.alignSelf = Align.Center;
            _empty.style.flexGrow = 1;
            _empty.style.unityTextAlign = TextAnchor.MiddleCenter;
            var picker = YLEditorPicker.Add(root, "effect", "搜索效果名称、ID 或描述", _list, query =>
            {
                _query = query;
                Refresh();
            }, Choose, Close);
            if (picker == null)
            {
                return;
            }
            picker.name = "effect-picker";
            picker.Add(_empty);
            Refresh();
        }

        private static string ScriptName(EffectData effect)
        {
            var type = effect.GetType();
            var name = type.GetCustomAttribute<EffectName>()?.Name;
            return string.IsNullOrEmpty(name) ? type.FullName : name;
        }

        private void AddColumn(string key, string title, int width, Func<EffectData, string> text)
        {
            _list.columns.Add(new Column
            {
                name = key,
                title = title,
                width = width,
                minWidth = key == "id" ? 44 : 70,
                stretchable = key == "name" || key == "description",
                sortable = key is "id" or "name" or "category",
                makeCell = () =>
                {
                    var cell = new Label { name = "effect-picker-" + key, enableRichText = false };
                    cell.style.flexGrow = 1;
                    cell.style.minWidth = 0;
                    cell.style.marginLeft = 0;
                    cell.style.marginRight = 0;
                    cell.style.paddingLeft = 7;
                    cell.style.paddingRight = 6;
                    cell.style.unityTextAlign = TextAnchor.MiddleLeft;
                    cell.style.whiteSpace = WhiteSpace.NoWrap;
                    cell.style.overflow = Overflow.Hidden;
                    cell.style.textOverflow = TextOverflow.Ellipsis;
                    if (key == "description")
                    {
                        cell.style.unityTextOverflowPosition = TextOverflowPosition.Middle;
                    }
                    // 使用包含脚本全名和完整描述的行提示，避免原生截断提示覆盖它。
                    cell.displayTooltipWhenElided = false;
                    if (key != "name")
                    {
                        return cell;
                    }
                    cell.style.flexBasis = 0;
                    cell.style.paddingRight = 0;
                    cell.style.unityTextOverflowPosition = TextOverflowPosition.Middle;
                    var row = new VisualElement();
                    row.AddToClassList("yl-form-row");
                    row.style.flexGrow = 1;
                    row.Add(cell);
                    row.Add(YLEditorPicker.CreateCurrentMark("effect-picker-current"));
                    return row;
                },
                unbindCell = (cell, _) => BindCell(cell, null),
                bindCell = (cell, index) => BindCell(cell, _rows[index])
            });

            void BindCell(VisualElement cell, EffectData effect)
            {
                var label = cell as Label;
                if (label == null)
                {
                    label = (Label)cell[0];
                    ((Label)cell[1]).text = effect && effect == _currentEffect ? "✓" : "";
                }
                label.text = effect ? text(effect) : ReferenceEquals(effect, null) ? "" : "引用失效";
                cell.tooltip = !effect ? null : $"{effect.effectName} · ID {effect.id}\n" +
                    $"{EffectGroups.CategoryName(effect.type)} · {effect.GetType().FullName}\n{effect.description}";
            }
        }

        private void Refresh()
        {
            var source = BuffSystemSettings.Instance.RegisteredEffects;
            var selected = _list.selectedItem as EffectData;
            _list.SetSelectionWithoutNotify(Array.Empty<int>());
            _rows.Clear();
            var matches = source.Where(effect => effect && (string.IsNullOrEmpty(_query) ||
                SelectEffectDataTreeViewItem.Matches(effect, _query)));
            var sort = _list.sortedColumns.FirstOrDefault();
            string column = sort?.column?.name ?? sort?.columnName;
            bool ascending = sort?.direction == SortDirection.Ascending;
            _rows.AddRange(column switch
            {
                "id" => ascending ? matches.OrderBy(e => e.id) : matches.OrderByDescending(e => e.id),
                "name" => ascending ? matches.OrderBy(e => e.effectName) : matches.OrderByDescending(e => e.effectName),
                "category" => ascending ? matches.OrderBy(e => e.type) : matches.OrderByDescending(e => e.type),
                _ => matches
            });
            _list.RefreshItems();
            int index = selected ? _rows.IndexOf(selected) : -1;
            if (index >= 0)
            {
                _list.SetSelectionWithoutNotify(new[] { index });
                YLEditorInteraction.RevealSelectedItem(_list);
            }
            _empty.text = source.Count == 0 ? "还没有登记效果，请先在效果配置中创建或登记。" : "没有匹配的效果";
            _list.style.display = _rows.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            _empty.style.display = _rows.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void Choose(int index)
        {
            if (_closed || index < 0 || index >= _rows.Count)
            {
                return;
            }
            var effect = _rows[index];
            if (!BuffSystemSettings.Instance.ContainsEffect(effect))
            {
                Refresh();
                YLEditorFeedback.ShowToast(_list, "效果已失效，请重新选择", YLEditorFeedback.FeedbackKind.Warning);
                return;
            }

            try
            {
                ApplySelection(effect);
            }
            finally
            {
                Close();
            }
        }

        /// <summary>内容已由 UI Toolkit 挂载。保留旧调用方可覆写的绘制入口。</summary>
        /// <param name="rect">弹窗提供的绘制区域。</param>
        public override void OnGUI(Rect rect)
        {
        }

        /// <summary>关闭当前选择器，不再接受后续选择。</summary>
        public void Close()
        {
            _closed = true;
            if (editorWindow)
            {
                editorWindow.Close();
            }
        }

        /// <summary>取消列排序监听，保留调用方拥有的序列化属性。</summary>
        public override void OnClose()
        {
            _closed = true;
            if (_list != null)
            {
                _list.columnSortingChanged -= Refresh;
                _list = null;
            }
            base.OnClose();
        }

        /// <summary>保留显式重绘入口。控件在输入和列排序时更新，无需每帧重绘。</summary>
        public void Update()
        {
            if (editorWindow)
            {
                editorWindow.Repaint();
            }
        }

        /// <summary>为搜索栏和多列效果列表申请固定的弹窗大小。</summary>
        /// <returns>宽 500、高 200 的 GUI 尺寸。</returns>
        public override Vector2 GetWindowSize() => new Vector2(500, 200);
    }
}

#endif
