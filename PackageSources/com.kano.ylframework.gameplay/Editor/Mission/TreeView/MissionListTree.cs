using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{

    /// <summary>按任务 ID 构建可搜索、重排的平面列表，并提供条目创建、复制、粘贴与删除菜单。</summary>
    /// <remarks>列表重排的 Undo 由基类记录，窗口负责释放树的订阅；资产创建和文件删除不因此获得统一 Undo。</remarks>
    public class MissionListTree : ReorderableTreeView<MissionConfigData>
    {
        private const string MissionCopyFlag = "YLFramework.Mission.Objects.v1:";

        private MissionsConfig _missionsConfig;

        private bool _isContextClickItem;

        internal event Action DetailsRequested;
        internal int TotalCount
        {
            get; private set;
        }
        internal int MatchCount => GetRows().Count;

        /// <summary>当前树绑定的源任务配表。</summary>
        public MissionsConfig MissionsConfig => _missionsConfig;
        /// <summary>将任务行 ID 映射到当前序列化列表槽位，供基类重排使用。</summary>
        /// <param name="id">任务 ID。</param>
        /// <returns>首个匹配的有效条目下标，未找到时返回 -1。</returns>
        protected override int GetItemIndex(int id) => _missionsConfig.missions.FindIndex(data => data && data.id == id);

#if UNITY_6000_2_OR_NEWER
        /// <summary>绑定任务配表并设置行高，创建后由调用方 Reload。</summary>
        /// <param name="state">由调用窗口保存的树状态，供重建时恢复选择和滚动位置。</param>
        /// <param name="missionsConfig">提供待编辑任务的源配表。</param>
        public MissionListTree(TreeViewState<int> state, MissionsConfig missionsConfig) : base(missionsConfig, () => missionsConfig.missions, state)
#else
        /// <summary>绑定任务配表并设置行高，创建后由调用方 Reload。</summary>
        /// <param name="state">由调用窗口保存的树状态，供重建时恢复选择和滚动位置。</param>
        /// <param name="missionsConfig">提供待编辑任务的源配表。</param>
        public MissionListTree(TreeViewState state, MissionsConfig missionsConfig) : base(missionsConfig, () => missionsConfig.missions, state)
#endif

        {
            this._missionsConfig = missionsConfig;
            showAlternatingRowBackgrounds = true;
            rowHeight = 28;
        }

#if UNITY_6000_2_OR_NEWER
        /// <summary>以任务 ID 建立平面行，将名称、ID 与说明用于搜索。</summary>
        /// <param name="root">接收任务行的隐藏根节点。</param>
        /// <param name="datas">待展示的任务定义列表，跳过失效引用。</param>
        protected override void OnBuildRoot(TreeViewItem<int> root, IList<MissionConfigData> datas)
#else
        /// <summary>以任务 ID 建立平面行，将名称、ID 与说明用于搜索。</summary>
        /// <param name="root">接收任务行的隐藏根节点。</param>
        /// <param name="datas">待展示的任务定义列表，跳过失效引用。</param>
        protected override void OnBuildRoot(TreeViewItem root, IList<MissionConfigData> datas)
#endif

        {
            _missionsConfig.ClearCache();
            TotalCount = 0;
            for (int i = 0; i < datas.Count; i++)
            {
                MissionConfigData info = datas[i];
                if (info == null)
                {
                    continue;
                }
#if UNITY_6000_2_OR_NEWER
                TreeViewItem<int> child = new TreeViewItem<int>(info.id, 0, $"{info.missionName} {info.id} {info.description}");
#else
                TreeViewItem child = new TreeViewItem(info.id, 0, $"{info.missionName} {info.id} {info.description}");
#endif

                root.AddChild(child);
                TotalCount++;
            }
        }

        /// <summary>按任务 ID 定位并绘制当前行，跳过已失效的任务。</summary>
        /// <param name="args">当前行的节点、选中状态及绘制区域。</param>
        protected override void RowGUI(RowGUIArgs args)
        {
            var mission = _missionsConfig.GetMissionConfigData(args.item.id);
            if (mission)
            {
                var icon = GameplayWindowGUI.GetIcon(mission.icon?.projectName, mission.icon?.iconName);
                string name = string.IsNullOrWhiteSpace(mission.missionName) ? "（未命名任务）" : mission.missionName;
                GameplayWindowGUI.DrawListRow(args.rowRect, icon, mission.id, name, mission.description,
                    args.selected, args.focused);
            }
        }

        internal int[] VisibleSelection() =>
            GameplayWindowGUI.VisibleSelection(this, id => _missionsConfig.GetMissionConfigData(id)).ToArray();

        internal void SelectAndReveal(IList<int> ids)
        {
            Reload();
            if (!string.IsNullOrEmpty(searchString) && ids.Any(id => !GetRows().Any(row => row.id == id)))
            {
                searchString = string.Empty;
            }
            SetSelection(ids, TreeViewSelectionOptions.RevealAndFrame);
            if (ids.Count == 1)
            {
                DetailsRequested?.Invoke();
            }
        }

        internal void RefreshSearch(int id)
        {
            Reload();
            if (!string.IsNullOrEmpty(searchString) && !GetRows().Any(row => row.id == id))
            {
                searchString = string.Empty;
                FrameItem(id);
            }
        }

        /// <summary>选中双击的任务并请求展示详情。</summary>
        /// <param name="id">双击行的任务 ID。</param>
        protected override void DoubleClickedItem(int id)
        {
            SetSelection(new[] { id });
            DetailsRequested?.Invoke();
        }

#if UNITY_6000_2_OR_NEWER
        /// <summary>允许在列表中同时选择多行。</summary>
        /// <param name="item">当前参与选择的行。</param>
        /// <returns>始终返回 true。</returns>
        protected override bool CanMultiSelect(TreeViewItem<int> item)
#else
        /// <summary>允许在列表中同时选择多行。</summary>
        /// <param name="item">当前参与选择的行。</param>
        /// <returns>始终返回 true。</returns>
        protected override bool CanMultiSelect(TreeViewItem item)
#endif

        {
            return true;
        }

        /// <summary>为列表空白处提供新建和粘贴菜单，已处理的行右击不会重复显示。</summary>
        protected override void ContextClicked()
        {
            if (_isContextClickItem)
            {
                _isContextClickItem = false;
                return;
            }

            var menu = new GenericMenu();
            AddCreationItems(menu, "新建任务/");
            menu.AddSeparator(string.Empty);
            AddPasteItem(menu);
            menu.ShowAsContext();
        }

        /// <summary>为右击的任务或包含它的可见选择提供复制、粘贴与删除菜单。</summary>
        /// <param name="id">右击行的任务 ID。</param>
        protected override void ContextClickedItem(int id)
        {
            _isContextClickItem = true;
            var ids = VisibleSelection();
            var targets = (ids.Contains(id) ? ids : new[] { id }).Select(_missionsConfig.GetMissionConfigData).ToArray();
            var menu = new GenericMenu();
            AddCreationItems(menu, "新建任务/");
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("创建副本"), false, () => Duplicate(targets));
            menu.AddItem(new GUIContent("复制"), false, () => CopyToClipboard(targets));
            AddPasteItem(menu);
            if (targets.Length == 1)
            {
                menu.AddItem(new GUIContent("定位任务资产"), false, () => EditorGUIUtility.PingObject(targets[0]));
            }
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("删除…"), false, () => ConfirmDelete(targets, EditorUtility.DisplayDialog));
            menu.ShowAsContext();
        }

        internal void ShowCreateMenu(Rect rect)
        {
            var menu = new GenericMenu();
            AddCreationItems(menu, string.Empty);
            menu.DropDown(rect);
        }

        private void AddPasteItem(GenericMenu menu)
        {
            if (GUIUtility.systemCopyBuffer.StartsWith(MissionCopyFlag, StringComparison.Ordinal))
            {
                menu.AddItem(new GUIContent("粘贴"), false, PasteSelection);
            }
            else
            {
                menu.AddDisabledItem(new GUIContent("粘贴"));
            }
        }

        private void AddCreationItems(GenericMenu menu, string prefix)
        {
            DomainScriptField.AddCreationItems(menu, prefix, () => _missionsConfig.GetDataType(),
                typeof(MissionConfigData), typeof(MissionBase), (type, script) =>
                {
                    if (_missionsConfig)
                    {
                        int id = MissionsConfigController.Create(type, _missionsConfig, script);
                        SelectAndReveal(new[] { id });
                    }
                });
        }

        private bool StillInTable(MissionConfigData[] targets) => _missionsConfig && targets.Length > 0 &&
            targets.All(data => data && _missionsConfig.missions.Contains(data) &&
                _missionsConfig.GetMissionConfigData(data.id) == data);

        private void Duplicate(MissionConfigData[] targets)
        {
            if (!StillInTable(targets))
            {
                return;
            }

            SelectAndReveal(MissionsConfigController.Copy(_missionsConfig, targets));
        }

        internal void ConfirmDelete(MissionConfigData[] targets, Func<string, string, string, string, bool> confirm)
        {
            if (!StillInTable(targets))
            {
                return;
            }

            string names = string.Join("\n", targets.Take(8).Select(data => $"• {data.missionName}（ID {data.id}）"));
            if (targets.Length > 8)
            {
                names += $"\n另有 {targets.Length - 8} 项";
            }
            string message = $"从「{_missionsConfig.name}」移除以下 {targets.Length} 项任务？\n\n{names}\n\n" +
                "配表内的子资产和受管目录下的独占任务文件会被删除，外部资产仅解除引用。删除文件无法撤销。";
            if (!confirm("删除任务", message, "删除", "取消") || !StillInTable(targets))
            {
                return;
            }

            foreach (var data in targets)
            {
                DeleteMission(data.id);
            }
            SetSelection(Array.Empty<int>());
        }

        /// <summary>把已保存的选中资产身份写入剪贴板，不在复制时序列化任务内容。</summary>
        private void CopySelection() => CopyToClipboard(VisibleSelection().Select(_missionsConfig.GetMissionConfigData));

        private static void CopyToClipboard(IEnumerable<MissionConfigData> targets)
        {
            var objects = new List<string>();
            foreach (var data in targets)
            {
                if (data && AssetDatabase.Contains(data))
                {
                    objects.Add(GlobalObjectId.GetGlobalObjectIdSlow(data).ToString());
                }
            }
            GUIUtility.systemCopyBuffer = MissionCopyFlag + JsonConvert.SerializeObject(objects);
        }

        /// <summary>校验全部剪贴板身份，按粘贴时的源内容创建副本并定位。</summary>
        private void PasteSelection()
        {
            var text = GUIUtility.systemCopyBuffer;
            if (!text.StartsWith(MissionCopyFlag, StringComparison.Ordinal))
            {
                return;
            }

            var identities = JsonConvert.DeserializeObject<List<string>>(text.Substring(MissionCopyFlag.Length), new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None })
                ?? throw new InvalidOperationException("任务剪贴板没有对象身份列表。");
            var sources = new List<MissionConfigData>();
            foreach (var identity in identities)
            {
                if (!GlobalObjectId.TryParse(identity, out var id) || !(GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) is MissionConfigData data))
                {
                    throw new InvalidOperationException("任务剪贴板对象已失效: " + identity);
                }

                sources.Add(data);
            }
            SelectAndReveal(MissionsConfigController.Copy(_missionsConfig, sources));
        }

        /// <summary>经资产所有权边界移除任务条目，清理配表缓存并重载列表。</summary>
        private void DeleteMission(int id)
        {
            if (_missionsConfig == null)
            {
                return;
            }

            MissionConfigData data = _missionsConfig.GetMissionConfigData(id);
            if (data == null)
            {
                return;
            }

            YLFramework.Editor.Domain.DomainAssetOwnership.DeleteEntry(_missionsConfig, _missionsConfig.missions, data, MissionAuthoring.GeneratedDirectory(_missionsConfig));
            _missionsConfig.ClearCache();
            Reload();
        }

        /// <summary>返回指定数据基类及脚本扫描到的派生类型，不过滤抽象类或保证运行任务类型有效。</summary>
        /// <param name="parent">作为扫描起点的任务配置类型。</param>
        /// <returns>首项为给定基类，随后是脚本索引中的派生类型。</returns>
        public static List<Type> GetAllMissionTypes(Type parent)
        {
            var types = YLFramework.Editor.Domain.DomainScriptIndex.DerivedTypes(parent);
            types.Insert(0, parent);
            return types;
        }

    }
}
