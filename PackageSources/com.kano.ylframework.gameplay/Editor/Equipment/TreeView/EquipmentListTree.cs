using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Equipment;
#if UNITY_6000_2_OR_NEWER
using TreeViewState = UnityEditor.IMGUI.Controls.TreeViewState<int>;
using TreeViewItem = UnityEditor.IMGUI.Controls.TreeViewItem<int>;
#endif

namespace YLFramework.Editor.Equipment
{
    /// <summary>展示装备定义并映射树行与真实列表槽位，提供创建、复制、删除和重排入口。</summary>
    /// <remarks>拖拽重排沿用基类的 Undo 与标脏流程，不在本树中立即保存配表文件。</remarks>
    public sealed class EquipmentListTree : ReorderableTreeView<EquipmentConfigData>
    {
        /// <summary>此树维护的共享配表资产。</summary>
        public EquipmentsConfig EquipmentsConfig
        {
            get;
        }
        private readonly Dictionary<int, int> _indices = new();
        private readonly Dictionary<int, EquipmentConfigData> _targets = new();
        private int[] _rowIds = Array.Empty<int>();
        private EquipmentRowState[] _rows = Array.Empty<EquipmentRowState>();

        private bool CanWrite => !EditorApplication.isPlayingOrWillChangePlaymode && EquipmentsConfig;

        /// <summary>绑定配表当前列表并建立初始行；窗口停用或切表时须 Dispose 以解除基类订阅。</summary>
        /// <param name="state">由调用窗口保存的树状态，供重建时恢复选择和滚动位置。</param>
        /// <param name="root">提供装备条目并接收重排结果的源配表。</param>
        public EquipmentListTree(TreeViewState state, EquipmentsConfig root) : base(root, () => root.Equipments, state)
        {
            EquipmentsConfig = root;
            rowHeight = 28;
            showAlternatingRowBackgrounds = true;
            Reload();
        }

        /// <summary>按每个列表槽位建立树行，同时缓存其索引、定义引用与显示数据。</summary>
        /// <param name="root">接收所有槽位行的隐藏根节点。</param>
        /// <param name="datas">当前装备列表，空槽和重复引用各建一行。</param>
        protected override void OnBuildRoot(TreeViewItem root, IList<EquipmentConfigData> datas)
        {
            _indices.Clear();
            _targets.Clear();
            _rowIds = new int[datas.Count];
            _rows = new EquipmentRowState[datas.Count];
            // 行标识不用可编辑的业务 ID；空槽或重复引用另分配保留值，使这些槽位仍能独立显示和重排。
            var reservedRowIds = new HashSet<int>(datas.Where(data => data).Select(data => data.GetInstanceID()));
            var fallbackRowId = int.MinValue;
            for (var i = 0; i < datas.Count; i++)
            {
                var data = datas[i];
                var rowId = data ? data.GetInstanceID() : 0;
                if (rowId == 0 || _indices.ContainsKey(rowId))
                {
                    while (reservedRowIds.Contains(fallbackRowId) || _indices.ContainsKey(fallbackRowId))
                    {
                        fallbackRowId++;
                    }

                    rowId = fallbackRowId++;
                }
                _indices[rowId] = i;
                _targets[rowId] = data;
                _rowIds[i] = rowId;
                _rows[i] = new EquipmentRowState(data);
                root.AddChild(new TreeViewItem(rowId, 0, data ? data.id + "  " + data.equipmentName : "（缺失）"));
            }
        }
        /// <summary>刷新条目名称、标识和存活状态后绘制装备树。</summary>
        /// <param name="rect">装备列表的显示区域。</param>
        public override void OnGUI(Rect rect)
        {
            if (EquipmentsConfig)
            {
                RefreshRows();
            }
            base.OnGUI(rect);
        }

        // 定义可以原地改名，引用不变时也要更新行名和搜索投影。
        internal void RefreshRows()
        {
            var datas = EquipmentsConfig.Equipments;
            var changed = datas.Count != _rowIds.Length;
            for (var i = 0; !changed && i < datas.Count; i++)
            {
                changed = !_rows[i].Matches(datas[i]);
            }

            if (changed)
            {
                Reload();
            }
        }
        /// <summary>将树行标识映射回原始装备列表。</summary>
        /// <param name="id">建树时分配的行标识，与可编辑的装备业务 ID 无关。</param>
        /// <returns>所属槽位的零基下标，未知行返回 -1。</returns>
        protected override int GetItemIndex(int id) => _indices.TryGetValue(id, out var index) ? index : -1;
        /// <summary>绘制装备图标、显示文本和描述提示，失效条目沿用基类行展示。</summary>
        /// <param name="args">当前行的节点、选择状态与绘制范围。</param>
        protected override void RowGUI(RowGUIArgs args)
        {
            _targets.TryGetValue(args.item.id, out var data);
            if (!data)
            {
                base.RowGUI(args);
                return;
            }
            GameplayWindowGUI.DrawListRow(args.rowRect, GameplayWindowGUI.GetIcon(data.icon?.projectName, data.icon?.iconName),
                data.id, DisplayName(data), data.description, args.selected, args.focused);
        }

        internal static string DisplayName(EquipmentConfigData data) =>
            string.IsNullOrWhiteSpace(data.equipmentName) ? "（未命名装备）" : data.equipmentName;

        internal IEnumerable<int> GetVisibleSelection() =>
            GameplayWindowGUI.VisibleSelection(this, _indices.ContainsKey);

        internal EquipmentConfigData GetDefinition(int rowId) =>
            _targets.TryGetValue(rowId, out var data) ? data : null;

        /// <summary>将双击行设为唯一选择。</summary>
        /// <param name="id">双击的树行标识。</param>
        protected override void DoubleClickedItem(int id)
        {
            SetSelection(new[] { id });
        }

        /// <summary>检查当前选择和行映射能否用于装备重排。</summary>
        /// <param name="args">起拖节点和选中的行标识。</param>
        /// <returns>配表有效、未播放或切换模式且通过基类拖动校验时为 true。</returns>
        protected override bool CanStartDrag(CanStartDragArgs args) => CanWrite && base.CanStartDrag(args);
        /// <summary>放下前再次校验编辑状态，防止拖动中进入播放模式后修改配表。</summary>
        /// <param name="args">目标位置、目标父节点和是否实际提交移动。</param>
        /// <returns>有效移动为 Move，播放中、来源不符或快照过期时为 Rejected。</returns>
        protected override DragAndDropVisualMode HandleDragAndDrop(DragAndDropArgs args) =>
            CanWrite ? base.HandleDragAndDrop(args) : DragAndDropVisualMode.Rejected;
        /// <summary>先使配表查询缓存失效，再沿用基类的树重建流程。</summary>
        protected override void RefreshDatas()
        {
            EquipmentsConfig.ClearCache();
            base.RefreshDatas();
        }
        /// <summary>实际重排结束后使配表 ID 查询缓存失效。</summary>
        protected override void OnDragEnd() => EquipmentsConfig.ClearCache();

        /// <summary>在空白区显示定义创建菜单。</summary>
        protected override void ContextClicked()
        {
            var menu = new GenericMenu();
            AddCreationItems(menu, "新建装备/");
            menu.ShowAsContext();
        }

        /// <summary>打开右击行或包含它的可见选择菜单。可写时提供复制和删除，单项可定位资产。</summary>
        /// <param name="id">右击的树行标识。</param>
        protected override void ContextClickedItem(int id)
        {
            var menu = new GenericMenu();
            var rowIds = GetVisibleSelection().ToArray();
            if (!rowIds.Contains(id))
            {
                rowIds = new[] { id };
            }
            var targets = rowIds.Select(GetDefinition).Where(data => data).ToArray();
            AddCreationItems(menu, "新建装备/");
            if (targets.Length != 0)
            {
                menu.AddSeparator("");
                if (CanWrite)
                {
                    menu.AddItem(new GUIContent("创建副本"), false, () => RunMutation(() => Duplicate(targets)));
                    menu.AddItem(new GUIContent("删除…"), false,
                        () => RunMutation(() => ConfirmDelete(targets, EditorUtility.DisplayDialog)));
                }
                if (targets.Length == 1)
                {
                    menu.AddItem(new GUIContent("定位装备资产"), false, () => EditorGUIUtility.PingObject(targets[0]));
                }
            }
            menu.ShowAsContext();
        }

        private void AddCreationItems(GenericMenu menu, string prefix)
        {
            if (!CanWrite)
            {
                menu.AddDisabledItem(new GUIContent("运行期间仅供查看"));
                return;
            }

            Type parent;
            try
            {
                parent = EquipmentsConfig.GetDataType();
            }
            catch (InvalidOperationException error)
            {
                menu.AddDisabledItem(new GUIContent(error.Message.Replace('/', '／')));
                return;
            }

            foreach (var type in GetAllEquipmentConfigTypes(parent))
            {
                var selectedType = type;
                string label = selectedType == typeof(EquipmentConfigData) ? "基础配置" : selectedType.FullName;
                menu.AddItem(new GUIContent(prefix + label), false, () => RunMutation(() =>
                {
                    var businessId = EquipmentsConfigController.CreateEquipmentConfigData(
                        selectedType, EquipmentsConfig);
                    SelectAndReveal(new[] { businessId });
                }));
            }
        }

        private void RunMutation(Action action)
        {
            if (!CanWrite)
            {
                return;
            }

            try
            {
                action();
            }
            catch (Exception error) when (error is not ExitGUIException)
            {
                Reload();
                EditorUtility.DisplayDialog("无法完成装备操作", error.Message, "关闭");
            }
        }

        private bool StillInTable(EquipmentConfigData[] targets) => CanWrite && targets.Length > 0 &&
            targets.All(data => data && EquipmentsConfig.Equipments.Contains(data));

        private void Duplicate(EquipmentConfigData[] targets)
        {
            if (!StillInTable(targets))
            {
                return;
            }
            var copiedBusinessIds = new List<int>();
            foreach (var data in targets)
            {
                copiedBusinessIds.Add(EquipmentsConfigController.CopyEquipmentConfigData(data, EquipmentsConfig));
            }
            SelectAndReveal(copiedBusinessIds);
        }

        internal void ConfirmDelete(EquipmentConfigData[] targets, Func<string, string, string, string, bool> confirm)
        {
            if (!StillInTable(targets))
            {
                return;
            }
            if (!ConfirmRemoval(EquipmentsConfig, targets, confirm) || !StillInTable(targets))
            {
                return;
            }
            foreach (var data in targets)
            {
                if (data)
                {
                    EquipmentsConfigController.DeleteEquipmentConfigData(data, EquipmentsConfig);
                }
            }
            Reload();
            SetSelection(Array.Empty<int>());
        }

        internal static bool ConfirmRemoval(EquipmentsConfig table, EquipmentConfigData[] targets,
            Func<string, string, string, string, bool> confirm)
        {
            string names = string.Join("\n", targets.Take(8).Select(data => $"• {DisplayName(data)}（ID {data.id}）"));
            if (targets.Length > 8)
            {
                names += $"\n另有 {targets.Length - 8} 项";
            }
            string message = $"从「{table.name}」移除以下 {targets.Length} 项装备？\n\n{names}\n\n" +
                "配表内的子资产和受管目录内的独占文件会被删除。外部资产只解除引用。文件删除后若路径被占用，撤销无法恢复原文件。";
            return confirm("删除装备", message, "删除", "取消");
        }

        private void SelectAndReveal(IList<int> businessIds)
        {
            searchString = string.Empty;
            Reload();
            var selectedBusinessIds = new HashSet<int>(businessIds);
            var rowIds = GetRows()
                .Where(row => _targets[row.id] && selectedBusinessIds.Contains(_targets[row.id].id))
                .Select(row => row.id)
                .ToArray();
            SetSelection(rowIds, TreeViewSelectionOptions.RevealAndFrame);
        }
        /// <summary>取得符合指定配置基类的非抽象、非开放泛型类型，去重后按类型全名排序。</summary>
        /// <param name="parent">配表要求的装备配置基类。</param>
        /// <returns>符合限制的具体配置类型新列表，基类自身可实例化时也包含在内。</returns>
        public static List<Type> GetAllEquipmentConfigTypes(Type parent) =>
            TypeCache.GetTypesDerivedFrom<EquipmentConfigData>().Append(parent)
                .Where(type => DomainTypeRules.IsConcrete(parent, type))
                .Distinct().OrderBy(type => type.FullName).ToList();
        /// <summary>按业务 ID 选择首个匹配槽位，未找到时清空选择。</summary>
        /// <param name="id">装备定义的业务 ID，不是树行标识。</param>
        public void SelectEquipment(int id)
        {
            RefreshRows();
            var index = EquipmentsConfig.Equipments.FindIndex(d => d && d.id == id);
            SetSelection(index < 0 ? Array.Empty<int>() : new[] { _rowIds[index] }, TreeViewSelectionOptions.RevealAndFrame);
        }
        /// <summary>首个所选行中仍有效且仍被配表引用的定义；没有这样的首行时返回 null。</summary>
        public EquipmentConfigData Selected =>
            GetSelection().Count != 0 &&
            _targets.TryGetValue(GetSelection()[0], out var data) &&
            data && EquipmentsConfig.Equipments.Any(item => ReferenceEquals(item, data))
                ? data : null;
    }

    // 原生扩展树与配置窗口都要识别同一对象的原地更改，包括已销毁的 Unity 引用。
    internal readonly struct EquipmentRowState
    {
        private readonly EquipmentConfigData _entry;
        private readonly int _id;
        private readonly bool _isAlive;
        private readonly string _name;
        private readonly string _description;
        private readonly string _project;
        private readonly string _icon;
        private readonly EquipmentType _type;

        internal EquipmentRowState(EquipmentConfigData entry)
        {
            _entry = entry;
            _isAlive = entry;
            _id = entry ? entry.id : 0;
            _name = entry ? entry.equipmentName : null;
            _description = entry ? entry.description : null;
            _project = entry ? entry.icon?.projectName : null;
            _icon = entry ? entry.icon?.iconName : null;
            _type = entry ? entry.equipmentType : default;
        }

        internal bool Matches(EquipmentConfigData entry) =>
            ReferenceEquals(entry, _entry) && _isAlive == (bool)entry &&
            (!entry || (_id == entry.id && _name == entry.equipmentName && _description == entry.description &&
                _project == entry.icon?.projectName && _icon == entry.icon?.iconName && _type == entry.equipmentType));
    }
}
