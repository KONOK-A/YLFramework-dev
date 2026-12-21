using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Skill;

#if UNITY_6000_2_OR_NEWER
using SkillRow = UnityEditor.IMGUI.Controls.TreeViewItem<int>;
using SkillTreeState = UnityEditor.IMGUI.Controls.TreeViewState<int>;
#else
using SkillRow = UnityEditor.IMGUI.Controls.TreeViewItem;
using SkillTreeState = UnityEditor.IMGUI.Controls.TreeViewState;
#endif

namespace YLFramework.Editor.Skill
{
    /// <summary>以技能 ID 构建可搜索、重排的平面列表。资产操作仍由配表控制器和归属检查负责。</summary>
    public class SkillListTree : ReorderableTreeView<SkillConfigData>
    {
        private bool _isContextClickItem;

        /// <summary>此树读写的技能配表，条目顺序来自它的技能列表。</summary>
        public SkillsConfig SkillsConfig
        {
            get;
        }
        internal int TotalCount
        {
            get; private set;
        }
        internal int MatchCount => GetRows().Count;
        internal event Action DetailsRequested;

        /// <summary>绑定配表及其当前技能列表，创建后由调用方重载。</summary>
        /// <param name="state">由调用窗口保存的树状态，供重建时恢复选择和滚动位置。</param>
        /// <param name="skillsConfig">提供技能定义和重排目标的配表。</param>
        public SkillListTree(SkillTreeState state, SkillsConfig skillsConfig)
            : base(skillsConfig, () => skillsConfig.skills, state)
        {
            SkillsConfig = skillsConfig;
            rowHeight = 28;
            showAlternatingRowBackgrounds = true;
        }

        /// <summary>清除旧的技能索引，按表内顺序建立可按名称和 ID 搜索的行。</summary>
        /// <param name="root">接收技能行的隐藏根节点。</param>
        /// <param name="datas">当前配表的技能列表，跳过失效引用。</param>
        protected override void OnBuildRoot(SkillRow root, IList<SkillConfigData> datas)
        {
            SkillsConfig.ClearCache();
            TotalCount = 0;
            foreach (var item in datas)
            {
                if (!item)
                {
                    continue;
                }

                root.AddChild(new SkillRow(item.id, 0, $"{item.skillName} {item.id}"));
                TotalCount++;
            }
        }

        /// <summary>按技能 ID 查找并绘制图标、名称和说明。</summary>
        /// <param name="args">包含行 ID、显示区域与选中状态的绘制上下文。</param>
        protected override void RowGUI(RowGUIArgs args)
        {
            var data = SkillsConfig.GetSkillConfigData(args.item.id);
            if (!data)
            {
                return;
            }

            var icon = GameplayWindowGUI.GetIcon(data.icon?.projectName, data.icon?.iconName);
            string title = string.IsNullOrWhiteSpace(data.skillName) ? "（未命名技能）" : data.skillName;
            GameplayWindowGUI.DrawListRow(args.rowRect, icon, data.id, title, data.description, args.selected, args.focused);
        }

        /// <summary>允许在列表中同时选择多行。</summary>
        /// <param name="item">当前参与选择的行。</param>
        /// <returns>始终返回 true。</returns>
        protected override bool CanMultiSelect(SkillRow item) => true;

        /// <summary>将双击行设为唯一选择并请求窗口显示详情。</summary>
        /// <param name="id">双击行的技能 ID。</param>
        protected override void DoubleClickedItem(int id)
        {
            SetSelection(new[] { id });
            DetailsRequested?.Invoke();
        }

        // 搜索时保留树的原始选择，清空搜索后可回到原位置。详情与菜单只接受当前可见的行。
        internal bool IsVisible(int id) => string.IsNullOrEmpty(searchString)
            ? SkillsConfig.GetSkillConfigData(id)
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

        /// <summary>在列表空白处右击时显示创建菜单，已由条目处理的右击不会再次弹窗。</summary>
        protected override void ContextClicked()
        {
            if (_isContextClickItem)
            {
                _isContextClickItem = false;
                return;
            }

            var menu = new GenericMenu();
            AddCreationItems(menu, "新建技能/");
            menu.ShowAsContext();
        }

        /// <summary>为点击的技能或包含它的可见选择打开复制、定位和删除菜单。</summary>
        /// <param name="id">右击行的技能 ID。仅单选时提供定位操作。</param>
        protected override void ContextClickedItem(int id)
        {
            _isContextClickItem = true;
            var ids = VisibleSelection().ToArray();
            if (!ids.Contains(id))
            {
                ids = new[] { id };
            }

            // 菜单可能在下一次编辑器事件才执行，避免把操作转移到新选择或复用同一 ID 的另一项。
            var targets = ids.Select(SkillsConfig.GetSkillConfigData).ToArray();
            var menu = new GenericMenu();
            AddCreationItems(menu, "新建技能/");
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("创建副本"), false, () => Duplicate(targets));
            if (targets.Length == 1)
            {
                menu.AddItem(new GUIContent("定位技能资产"), false, () => EditorGUIUtility.PingObject(targets[0]));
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
            DomainScriptField.AddCreationItems(menu, prefix, () => SkillsConfig.GetDataType(),
                typeof(SkillConfigData), typeof(SkillBase), (type, script) =>
                {
                    if (SkillsConfig)
                    {
                        int id = SkillsConfigController.Create(type, SkillsConfig, script);
                        SelectAndReveal(new[] { id });
                    }
                });
        }

        private bool StillInTable(SkillConfigData[] targets) => SkillsConfig && targets.Length > 0 &&
            targets.All(data => data && SkillsConfig.skills.Contains(data) && SkillsConfig.GetSkillConfigData(data.id) == data);

        internal void Duplicate(SkillConfigData[] targets)
        {
            if (!StillInTable(targets))
            {
                return;
            }

            SelectAndReveal(SkillsConfigController.Copy(SkillsConfig, targets));
        }

        internal void ConfirmDelete(SkillConfigData[] targets, Func<string, string, string, string, bool> confirm)
        {
            if (!StillInTable(targets))
            {
                return;
            }

            var names = string.Join("\n", targets.Take(8).Select(data => $"• {data.skillName}（ID {data.id}）"));
            if (targets.Length > 8)
            {
                names += $"\n另有 {targets.Length - 8} 项";
            }
            string message = $"从「{SkillsConfig.name}」移除以下 {targets.Length} 项技能？\n\n{names}\n\n" +
                "配表内的子资产和受管目录下的独占技能文件会被删除，外部资产仅解除引用。删除文件无法撤销，其他引用可能失效。";
            if (!confirm("删除技能", message, "删除", "取消") || !StillInTable(targets))
            {
                return;
            }

            foreach (var data in targets)
            {
                DeleteSkill(data.id);
            }
            SetSelection(Array.Empty<int>());
        }

        private void DeleteSkill(int id)
        {
            var data = SkillsConfig.GetSkillConfigData(id);
            if (!data)
            {
                return;
            }

            DomainAssetOwnership.DeleteEntry(SkillsConfig, SkillsConfig.skills, data, SkillsConfigController.GetSkillConfigDataPath(SkillsConfig));
            Reload();
        }

        /// <summary>重排时将技能 ID 映射回原始列表的位置。</summary>
        /// <param name="id">拖动涉及的技能 ID。</param>
        /// <returns>首个有效匹配项的零基索引，未找到时为 -1。</returns>
        protected override int GetItemIndex(int id) => SkillsConfig.skills.FindIndex(data => data && data.id == id);
    }
}
