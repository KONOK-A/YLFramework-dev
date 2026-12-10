using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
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
    /// <summary>以Buff ID 构建可搜索、重排的平面列表。资产操作仍由配表控制器和归属检查负责。</summary>
    public class BuffListTree : ReorderableTreeView<BuffConfigData>
    {
        private bool _isContextClickItem;

        public BuffsConfig BuffsConfig
        {
            get;
        }
        internal int TotalCount
        {
            get; private set;
        }
        internal int MatchCount => GetRows().Count;
        internal event Action OpenDetails;

        /// <summary>绑定配表及其当前Buff列表，创建后由调用方重载。</summary>
        public BuffListTree(BuffTreeState state, BuffsConfig buffsConfig)
            : base(buffsConfig, () => buffsConfig.buffs, state)
        {
            BuffsConfig = buffsConfig;
            rowHeight = 28;
            showAlternatingRowBackgrounds = true;
        }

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

        protected override bool CanMultiSelect(BuffRow item) => true;

        protected override void DoubleClickedItem(int id)
        {
            SetSelection(new[] { id });
            OpenDetails?.Invoke();
        }

        // 搜索时保留树的原始选择，清空搜索后可回到原位置。详情与菜单只接受当前可见的行。
        internal bool IsVisible(int id) => string.IsNullOrEmpty(searchString)
            ? BuffsConfig.GetBuffData(id)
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
            AddCreationItems(menu, "新建 Buff/");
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
            Type parent;
            try
            {
                parent = BuffsConfig.GetDataType();
            }
            catch (InvalidOperationException error)
            {
                menu.AddDisabledItem(new GUIContent(prefix + error.Message));
                return;
            }

            bool added = false;
            foreach (var type in GetAllBuffTypes(parent))
            {
                if (type.IsAbstract || type.ContainsGenericParameters)
                {
                    continue;
                }

                string label = type == typeof(BuffConfigData) ? "基础配置" : type.FullName;
                added = true;
                menu.AddItem(new GUIContent(prefix + label), false, () =>
                {
                    if (!BuffsConfig)
                    {
                        return;
                    }

                    try
                    {
                        if (!BuffsConfig.GetDataType().IsAssignableFrom(type))
                        {
                            EditorUtility.DisplayDialog("无法新建 Buff", "配表的数据类型已更改，请重新选择 Buff 类型。", "确定");
                            return;
                        }
                    }
                    catch (InvalidOperationException error)
                    {
                        EditorUtility.DisplayDialog("无法新建 Buff", error.Message, "确定");
                        return;
                    }

                    int id = BuffsConfigController.CreateBuffConfigData(type, BuffsConfig);
                    if (id != -1)
                    {
                        SelectAndReveal(new[] { id });
                    }
                });
            }
            if (!added)
            {
                menu.AddDisabledItem(new GUIContent(prefix + "当前配表没有可创建的 Buff 类型"));
            }
        }

        private bool StillInTable(BuffConfigData[] targets) => BuffsConfig && targets.Length > 0 &&
            targets.All(data => data && BuffsConfig.buffs.Contains(data) && BuffsConfig.GetBuffData(data.id) == data);

        internal void Duplicate(BuffConfigData[] targets)
        {
            if (!StillInTable(targets))
            {
                return;
            }

            var ids = new List<int>();
            foreach (var data in targets)
            {
                int id = CopyBuff(data);
                if (id != -1)
                {
                    ids.Add(id);
                }
            }
            SelectAndReveal(ids);
        }

        private int CopyBuff(BuffConfigData data)
        {
            if (!data)
            {
                return -1;
            }

            var copy = UnityEngine.Object.Instantiate(data);
            int newId = BuffsConfigController.CreateBuffConfigData(copy, BuffsConfig);
            if (newId == -1)
            {
                UnityEngine.Object.DestroyImmediate(copy);
                return -1;
            }

            copy.buffName = GetBuffName(DisplayName(data));
            EditorUtility.SetDirty(copy);
            AssetDatabase.SaveAssetIfDirty(copy);
            return newId;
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

        /// <summary>从原名称的数字后缀继续寻找本表内未占用的复制名称。</summary>
        private string GetBuffName(string buffName)
        {

            int count = 1;

            if (Regex.IsMatch(buffName, "\\([0-9]+\\)$"))
            {
                for (int i = buffName.Length - 1; i >= 0; i--)
                {
                    if (buffName[i] == '(')
                    {
                        string c = buffName.Substring(i + 1, buffName.Length - i - 2);
                        count = int.Parse(c);

                        buffName = buffName.Substring(0, i);
                        break;
                    }
                }
            }

            buffName = buffName.TrimEnd();

            string name = string.Empty;

            do
            {
                name = string.Format("{0} ({1})", buffName, count);
                count++;
            } while (IsContainsBuffName(name));

            return name;
        }

        /// <summary>检查当前配表中是否已有相同的 Buff 显示名。</summary>
        private bool IsContainsBuffName(string buffName)
        {

            foreach (var item in BuffsConfig.buffs)
            {
                if (item && item.buffName == buffName)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>返回给定配置基类及扫描到的派生脚本类型，不过滤抽象类型。</summary>
        public static List<Type> GetAllBuffTypes(Type parent)
        {
            List<Type> states = new List<Type>();

            states.Add(parent);

            string[] scripts = AssetDatabase.FindAssets("t:Script");

            foreach (var item in scripts)
            {
                string path = AssetDatabase.GUIDToAssetPath(item);
                MonoScript script = AssetDatabase.LoadAssetAtPath<MonoScript>(path);

                if (script == null)
                {
                    continue;
                }

                Type type = script.GetClass();

                if (type == null)
                {
                    continue;
                }

                if (type.IsSubclassOf(parent))
                {
                    states.Add(type);
                }
            }

            return states;
        }

        protected override int GetItemIndex(int id) => BuffsConfig.buffs.FindIndex(data => data && data.id == id);
    }
}
