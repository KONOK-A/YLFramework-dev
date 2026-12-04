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

        public SkillsConfig SkillsConfig
        {
            get;
        }
        internal int TotalCount
        {
            get; private set;
        }
        internal int MatchCount => GetRows().Count;
        internal event Action OpenDetails;

        /// <summary>绑定配表及其当前技能列表，创建后由调用方重载。</summary>
        public SkillListTree(SkillTreeState state, SkillsConfig skillsConfig)
            : base(skillsConfig, () => skillsConfig.skills, state)
        {
            SkillsConfig = skillsConfig;
            rowHeight = 28;
            showAlternatingRowBackgrounds = true;
        }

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

        protected override bool CanMultiSelect(SkillRow item) => true;

        protected override void DoubleClickedItem(int id)
        {
            SetSelection(new[] { id });
            OpenDetails?.Invoke();
        }

        // 搜索时保留树的原始选择，清空搜索后可回到原位置。详情与菜单只接受当前可见的行。
        internal bool IsVisible(int id) => string.IsNullOrEmpty(searchString)
            ? SkillsConfig.GetSkillConfigData(id)
            : GetRows().Any(row => row.id == id);

        internal IEnumerable<int> VisibleSelection()
        {
            var selected = GetSelection();
            if (selected.Count <= 1 || string.IsNullOrEmpty(searchString))
            {
                return selected.Where(IsVisible);
            }

            // 筛选后全选时，只扫描一次结果列表。
            var visible = new HashSet<int>(GetRows().Select(row => row.id));
            return selected.Where(visible.Contains);
        }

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
                OpenDetails?.Invoke();
            }
        }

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
            Type parent;
            try
            {
                parent = SkillsConfig.GetDataType();
            }
            catch (InvalidOperationException error)
            {
                menu.AddDisabledItem(new GUIContent(prefix + error.Message));
                return;
            }

            foreach (var type in ScriptBindController.GetAllSkillConfigDataTypes(parent))
            {
                if (type.IsAbstract || type.ContainsGenericParameters)
                {
                    continue;
                }

                string label = type == typeof(SkillConfigData) ? "基础配置" : type.FullName;
                menu.AddItem(new GUIContent(prefix + label), false, () =>
                {
                    if (!SkillsConfig)
                    {
                        return;
                    }

                    try
                    {
                        if (!SkillsConfig.GetDataType().IsAssignableFrom(type))
                        {
                            EditorUtility.DisplayDialog("无法新建技能", "配表的数据类型已更改，请重新选择技能类型。", "确定");
                            return;
                        }
                    }
                    catch (InvalidOperationException error)
                    {
                        EditorUtility.DisplayDialog("无法新建技能", error.Message, "确定");
                        return;
                    }

                    int id = SkillsConfigController.CreateSkillConfigData(type, SkillsConfig);
                    if (id != -1)
                    {
                        SelectAndReveal(new[] { id });
                    }
                });
            }
        }

        private bool StillInTable(SkillConfigData[] targets) => SkillsConfig && targets.Length > 0 &&
            targets.All(data => data && SkillsConfig.skills.Contains(data) && SkillsConfig.GetSkillConfigData(data.id) == data);

        internal void Duplicate(SkillConfigData[] targets)
        {
            if (!StillInTable(targets))
            {
                return;
            }

            var ids = new List<int>();
            foreach (var data in targets)
            {
                int id = CopySkill(data.id);
                if (id != -1)
                {
                    ids.Add(id);
                }
            }
            SelectAndReveal(ids);
        }

        private int CopySkill(int id)
        {
            var data = SkillsConfig.GetSkillConfigData(id);
            if (!data)
            {
                return -1;
            }

            var copy = UnityEngine.Object.Instantiate(data);
            int newId = SkillsConfigController.CreateSkillConfigData(copy, SkillsConfig);
            if (newId == -1)
            {
                UnityEngine.Object.DestroyImmediate(copy);
                return -1;
            }

            copy.skillName = SkillsConfigController.GetCopyName(data.skillName ?? string.Empty, SkillsConfig);
            EditorUtility.SetDirty(copy);
            AssetDatabase.SaveAssetIfDirty(copy);
            return newId;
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

        protected override int GetItemIndex(int id) => SkillsConfig.skills.FindIndex(data => data && data.id == id);
    }
}
