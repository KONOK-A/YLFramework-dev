using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Buff;

#if UNITY_6000_2_OR_NEWER
using BuffRow = UnityEditor.IMGUI.Controls.TreeViewItem<int>;
using BuffTreeState = UnityEditor.IMGUI.Controls.TreeViewState<int>;
#else
using BuffRow = UnityEditor.IMGUI.Controls.TreeViewItem;
using BuffTreeState = UnityEditor.IMGUI.Controls.TreeViewState;
#endif

namespace YLFramework.Editor.Buff
{
    /// <summary>按 Buff ID 建立可搜索和重排的定义列表。资产操作由配表控制器和归属检查负责。</summary>
    public class BuffListTree : ReorderableTreeView<BuffConfigData>
    {
        private bool _isContextClickItem;

        /// <summary>本列表读写的 Buff 配表。</summary>
        public BuffsConfig BuffsConfig
        {
            get;
        }
        internal int TotalCount
        {
            get; private set;
        }
        internal int MatchCount => GetRows().Count;
        internal event Action DetailsRequested;

        /// <summary>绑定 Buff 配表，创建后由调用方重载。</summary>
        /// <param name="state">由调用窗口保存的树状态，供重建时恢复选择和滚动位置。</param>
        /// <param name="buffsConfig">提供条目和重排目标的配表。</param>
        public BuffListTree(BuffTreeState state, BuffsConfig buffsConfig)
            : base(buffsConfig, () => buffsConfig.buffs, state)
        {
            BuffsConfig = buffsConfig;
            rowHeight = 28;
            showAlternatingRowBackgrounds = true;
        }

        /// <summary>清除旧索引，为有效 Buff 建立可按名称和 ID 检索的行。</summary>
        /// <param name="root">接收条目的隐藏根节点。</param>
        /// <param name="datas">源配表中的 Buff 列表，跳过失效引用。</param>
        protected override void OnBuildRoot(BuffRow root, IList<BuffConfigData> datas)
        {
            BuffsConfig.ClearCache();
            TotalCount = 0;
            foreach (var item in datas)
            {
                if (!item)
                {
                    continue;
                }

                root.AddChild(new BuffRow(item.id, 0, $"{item.buffName} {item.id}"));
                TotalCount++;
            }
        }

        /// <summary>按 Buff ID 查找并绘制图标、名称和说明。</summary>
        /// <param name="args">行 ID、绘制范围和选中状态。</param>
        protected override void RowGUI(RowGUIArgs args)
        {
            var data = BuffsConfig.GetBuffData(args.item.id);
            if (!data)
            {
                return;
            }

            var icon = GameplayWindowGUI.GetIcon(data.icon?.projectName, data.icon?.iconName);
            GameplayWindowGUI.DrawListRow(args.rowRect, icon, data.id, DisplayName(data), data.description,
                args.selected, args.focused);
        }

        private static string DisplayName(BuffConfigData data) =>
            string.IsNullOrWhiteSpace(data.buffName) ? "（未命名 Buff）" : data.buffName;

        /// <summary>允许在列表中同时选择多行。</summary>
        /// <param name="item">当前参与选择的行。</param>
        /// <returns>始终返回 true。</returns>
        protected override bool CanMultiSelect(BuffRow item) => true;

        /// <summary>选中双击行并请求打开 Buff 详情。</summary>
        /// <param name="id">双击的 Buff ID。</param>
        protected override void DoubleClickedItem(int id)
        {
            SetSelection(new[] { id });
            DetailsRequested?.Invoke();
        }

        // 搜索时保留树的原始选择，清空搜索后可回到原位置。详情与菜单只接受当前可见的行。
        internal bool IsVisible(int id) => string.IsNullOrEmpty(searchString)
            ? BuffsConfig.GetBuffData(id)
            : GetRows().Any(row => row.id == id);

        internal IEnumerable<int> VisibleSelection() => GameplayWindowGUI.VisibleSelection(this, IsVisible);

        internal void RefreshName(int id)
        {
            Reload();
            // 改名可能使正在编辑的行不再匹配搜索词。保留输入焦点和选择，让用户能继续输入。
            if (!string.IsNullOrEmpty(searchString) && !IsVisible(id))
            {
                searchString = string.Empty;
                FrameItem(id);
            }
        }

        internal void SelectAndReveal(IList<int> ids)
        {
            searchString = string.Empty;
            Reload();
            SetSelection(ids, TreeViewSelectionOptions.RevealAndFrame);
            if (ids.Count == 1)
            {
                DetailsRequested?.Invoke();
            }
        }

        /// <summary>在列表空白处右击时打开创建菜单，条目已处理的右击会跳过。</summary>
        protected override void ContextClicked()
        {
            if (_isContextClickItem)
            {
                _isContextClickItem = false;
                return;
            }

            var menu = new GenericMenu();
            AddCreationItems(menu, "新建 Buff/");
            menu.ShowAsContext();
        }

        /// <summary>为右击条目或包含它的可见选择提供创建副本和删除操作。</summary>
        /// <param name="id">右击行的 Buff ID。仅单选时提供资产定位。</param>
        protected override void ContextClickedItem(int id)
        {
            _isContextClickItem = true;
            var ids = VisibleSelection().ToArray();
            if (!ids.Contains(id))
            {
                ids = new[] { id };
            }

            // 菜单可能在下一次编辑器事件才执行，避免把操作转移到新选择或复用同一 ID 的另一项。
            var targets = ids.Select(BuffsConfig.GetBuffData).ToArray();
            var menu = new GenericMenu();
            AddCreationItems(menu, "新建 Buff/");
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("创建副本"), false, () => Duplicate(targets));
            if (targets.Length == 1)
            {
                menu.AddItem(new GUIContent("定位 Buff 资产"), false, () => EditorGUIUtility.PingObject(targets[0]));
            }
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("删除…"), false, () => ConfirmDelete(targets, EditorUtility.DisplayDialog));
            menu.ShowAsContext();
        }

        internal void ShowCreateMenu(Rect button)
        {
            var menu = new GenericMenu();
            AddCreationItems(menu, string.Empty);
            menu.DropDown(button);
        }

        private void AddCreationItems(GenericMenu menu, string prefix)
        {
            DomainScriptField.AddCreationItems(menu, prefix, () => BuffsConfig.GetDataType(),
                typeof(BuffConfigData), typeof(BuffBase), (type, script) =>
                {
                    if (BuffsConfig)
                    {
                        int id = BuffsConfigController.Create(type, BuffsConfig, script);
                        SelectAndReveal(new[] { id });
                    }
                });
        }

        private bool StillInTable(BuffConfigData[] targets) => BuffsConfig && targets.Length > 0 &&
            targets.All(data => data && BuffsConfig.buffs.Contains(data) && BuffsConfig.GetBuffData(data.id) == data);

        internal void Duplicate(BuffConfigData[] targets)
        {
            if (!StillInTable(targets))
            {
                return;
            }

            SelectAndReveal(BuffsConfigController.Copy(BuffsConfig, targets));
        }

        internal void ConfirmDelete(BuffConfigData[] targets, Func<string, string, string, string, bool> confirm)
        {
            if (!StillInTable(targets))
            {
                return;
            }

            var names = string.Join("\n", targets.Take(8).Select(data => $"• {DisplayName(data)}（ID {data.id}）"));
            if (targets.Length > 8)
            {
                names += $"\n另有 {targets.Length - 8} 项";
            }
            string message = $"从「{BuffsConfig.name}」移除以下 {targets.Length} 项 Buff？\n\n{names}\n\n" +
                "配表内的子资产和受管目录下的独占Buff文件会被删除，外部资产仅解除引用。删除文件无法撤销，其他引用可能失效。";
            if (!confirm("删除 Buff", message, "删除", "取消") || !StillInTable(targets))
            {
                return;
            }

            foreach (var data in targets)
            {
                DeleteBuff(data.id);
            }
            SetSelection(Array.Empty<int>());
        }

        private void DeleteBuff(int id)
        {
            var data = BuffsConfig.GetBuffData(id);
            if (!data)
            {
                return;
            }

            DomainAssetOwnership.DeleteEntry(BuffsConfig, BuffsConfig.buffs, data, BuffsConfigController.GetBuffConfigDataPath(BuffsConfig));
            Reload();
        }

        /// <summary>返回给定配置基类及扫描到的派生脚本类型，不过滤抽象类型。</summary>
        /// <param name="parent">作为筛选起点的 Buff 配置基类。</param>
        /// <returns>首项为传入基类，其后是扫描到的子类。</returns>
        public static List<Type> GetAllBuffTypes(Type parent)
        {
            var types = YLFramework.Editor.Domain.DomainScriptIndex.DerivedTypes(parent);
            types.Insert(0, parent);
            return types;
        }

        /// <summary>将 Buff ID 转成原列表中的位置，供拖动重排。</summary>
        /// <param name="id">要定位的 Buff ID。</param>
        /// <returns>首个有效匹配项的零基索引，不存在时为 -1。</returns>
        protected override int GetItemIndex(int id) => BuffsConfig.buffs.FindIndex(data => data && data.id == id);
    }
}
