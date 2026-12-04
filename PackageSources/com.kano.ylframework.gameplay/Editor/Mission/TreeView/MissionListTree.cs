using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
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

        internal event Action OpenDetails;
        internal int TotalCount
        {
            get; private set;
        }
        internal int MatchCount => GetRows().Count;

        /// <summary>当前树绑定的源任务配表。</summary>
        public MissionsConfig MissionsConfig => _missionsConfig;
        /// <summary>将任务行 ID 映射到当前序列化列表槽位，供基类重排使用。</summary>
        protected override int GetItemIndex(int id) => _missionsConfig.missions.FindIndex(data => data && data.id == id);

        /// <summary>绑定配表及其当前任务列表，设置行高；创建后由调用方 Reload。</summary>
#if UNITY_6000_2_OR_NEWER
        public MissionListTree(TreeViewState<int> state, MissionsConfig missionsConfig) : base(missionsConfig, () => missionsConfig.missions, state)
#else
        public MissionListTree(TreeViewState state, MissionsConfig missionsConfig) : base(missionsConfig, () => missionsConfig.missions, state)
#endif

        {
            this._missionsConfig = missionsConfig;
            showAlternatingRowBackgrounds = true;
            rowHeight = 28;
        }

        /// <summary>跳过空条目，以任务 ID 建立平面行，并将名称、ID 与说明用于搜索。</summary>
#if UNITY_6000_2_OR_NEWER
        protected override void OnBuildRoot(TreeViewItem<int> root, IList<MissionConfigData> datas)
#else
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

        internal int[] VisibleSelection()
        {
            var selected = GetSelection();
            if (selected.Count == 0)
            {
                return Array.Empty<int>();
            }
            if (string.IsNullOrEmpty(searchString))
            {
                return selected.Where(id => _missionsConfig.GetMissionConfigData(id)).ToArray();
            }
            if (selected.Count == 1)
            {
                return GetRows().Any(row => row.id == selected[0]) ? new[] { selected[0] } : Array.Empty<int>();
            }

            var visible = new HashSet<int>(GetRows().Select(row => row.id));
            return selected.Where(visible.Contains).ToArray();
        }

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
                OpenDetails?.Invoke();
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

        protected override void DoubleClickedItem(int id)
        {
            SetSelection(new[] { id });
            OpenDetails?.Invoke();
        }

        /// <summary>允许选择多个任务行以执行批量菜单操作。</summary>
#if UNITY_6000_2_OR_NEWER
        protected override bool CanMultiSelect(TreeViewItem<int> item)
#else
        protected override bool CanMultiSelect(TreeViewItem item)
#endif

        {
            return true;
        }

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
            Type parent;
            try
            {
                parent = _missionsConfig.GetDataType();
            }
            catch (InvalidOperationException error)
            {
                menu.AddDisabledItem(new GUIContent(error.Message));
                return;
            }

            foreach (var type in GetAllMissionTypes(parent))
            {
                if (type.IsAbstract || type.ContainsGenericParameters)
                {
                    continue;
                }
                var name = type == typeof(MissionConfigData) ? "基础配置" : type.FullName;
                menu.AddItem(new GUIContent(prefix + name), false, () => CreateMission(type));
            }
        }

        private void CreateMission(Type type)
        {
            if (!_missionsConfig)
            {
                return;
            }

            try
            {
                if (!_missionsConfig.GetDataType().IsAssignableFrom(type))
                {
                    throw new InvalidOperationException("配表的数据类型已变更，请重新选择任务类型。");
                }
                int id = MissionsConfigController.CreateMissionConfigData(type, _missionsConfig);
                if (id != -1)
                {
                    AssetDatabase.SaveAssetIfDirty(_missionsConfig);
                    AssetDatabase.SaveAssetIfDirty(_missionsConfig.GetMissionConfigData(id));
                    SelectAndReveal(new[] { id });
                }
            }
            catch (InvalidOperationException error)
            {
                EditorUtility.DisplayDialog("无法新建任务", error.Message, "确定");
            }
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

            SelectAndReveal(targets.Select(CopyMission).Where(id => id != -1).ToArray());
            AssetDatabase.SaveAssetIfDirty(_missionsConfig);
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

        /// <summary>解析全部剪贴板身份后，按粘贴时的源内容逐个创建副本，保存配表并重载选择。</summary>
        /// <remarks>先校验对象身份不等于创建过程原子化；后续复制失败时不会撤销已创建的副本。</remarks>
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
            var selected = new List<int>();
            foreach (var source in sources)
            {
                int id = CopyMission(source);
                if (id != -1)
                {
                    selected.Add(id);
                }
            }

            _missionsConfig.ClearCache();
            AssetDatabase.SaveAssetIfDirty(_missionsConfig);
            SelectAndReveal(selected);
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

        /// <summary>复制任务数据，分配新 ID 与当前配表归属，再生成不重名的显示名称并标脏。</summary>
        private int CopyMission(MissionConfigData buff)
        {
            MissionConfigData data = GameObject.Instantiate(buff);
            int id = MissionsConfigController.CreateMissionConfigData(data, _missionsConfig);
            if (id == -1)
            {
                UnityEngine.Object.DestroyImmediate(data);
                return id;
            }
            data.missionName = GetMissionName(buff.missionName ?? string.Empty);
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssetIfDirty(data);
            return id;
        }

        /// <summary>保留未占用名称，否则递增括号内数字后缀直至名称可用。</summary>
        private string GetMissionName(string missionName)
        {

            if (!IsContainsMissionName(missionName))
            {
                return missionName;
            }

            int count = 1;

            if (Regex.IsMatch(missionName, "\\([0-9]+\\)$"))
            {
                for (int i = missionName.Length - 1; i >= 0; i--)
                {
                    if (missionName[i] == '(')
                    {
                        string c = missionName.Substring(i + 1, missionName.Length - i - 2);
                        count = int.Parse(c);

                        missionName = missionName.Substring(0, i);
                        break;
                    }
                }
            }

            missionName = missionName.TrimEnd();

            string name = string.Empty;

            do
            {
                name = string.Format("{0} ({1})", missionName, count);
                count++;
            } while (IsContainsMissionName(name));

            return name;
        }

        /// <summary>按名称相等比较检查当前配表中的任务是否已经使用该名称。</summary>
        private bool IsContainsMissionName(string missionName)
        {
            MissionsConfig config = _missionsConfig;
            foreach (var item in config.missions)
            {
                if (item && item.missionName == missionName)
                {
                    return true;
                }
            }

            return false;
        }


        /// <summary>返回指定数据基类及脚本扫描到的派生类型，不过滤抽象类或保证运行任务类型有效。</summary>
        public static List<Type> GetAllMissionTypes(Type parent)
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

    }
}
