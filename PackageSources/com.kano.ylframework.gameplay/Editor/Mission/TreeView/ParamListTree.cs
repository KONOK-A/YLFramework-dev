using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{

#if UNITY_6000_2_OR_NEWER
    /// <summary>保存参数对象引用，以参数名称哈希作为行 ID 的平面树节点。</summary>
    public class ParamTreeViewItem : TreeViewItem<int>
#else
    /// <summary>保存参数对象引用，以参数名称哈希作为行 ID 的平面树节点。</summary>
    public class ParamTreeViewItem : TreeViewItem
#endif

    {

        /// <summary>该行对应的配表参数对象，不是参数配置的副本。</summary>
        public MissionParameter MissionParameter;

        /// <summary>绑定参数引用，以名称和描述构建用于搜索的行文本。</summary>
        /// <param name="missionParameter">源配表中的参数对象，名称须能计算哈希。</param>
        public ParamTreeViewItem(MissionParameter missionParameter) :
            base(MissionManager.StringToHash(missionParameter.name), 0, $"{missionParameter.name} {missionParameter.description}")
        {
            this.MissionParameter = missionParameter;
        }
    }

    /// <summary>任务参数平面列表，提供重排、复制、创建、删除及同步条件引用的改名。</summary>
    /// <remarks>重排由基类维护 Undo；参数改名显式记录配表与引用条目的 Undo，其他菜单操作不共享这一保证。</remarks>
    public class ParamListTree : ReorderableTreeView<MissionParameter>
    {

        internal const string ParameterCopyFlag = "YLFramework.MissionSystem.CopyParamter";

        private MissionsConfig _missionsConfig;

        private bool _isContextClickItem;

        private const float TypeWidth = 54;
        private const float ValueWidth = 64;
        private readonly MissionParameters _parameters;

        /// <summary>当前列表绑定的源任务配表。</summary>
        public MissionsConfig MissionsConfig => _missionsConfig;
        /// <summary>将名称哈希行 ID 映射回当前参数列表索引，供重排使用。</summary>
        /// <param name="id">参数名称的哈希。</param>
        /// <returns>首个匹配的参数下标，未找到时返回 -1。</returns>
        protected override int GetItemIndex(int id) => _missionsConfig.parameters.FindIndex(data => data != null && MissionManager.StringToHash(data.name) == id);

#if UNITY_6000_2_OR_NEWER
        /// <summary>绑定参数列表，创建后由调用方重载。</summary>
        /// <param name="state">由调用窗口保存的树状态，供重建时恢复选择和滚动位置。</param>
        /// <param name="missionsConfig">提供参数定义并接收重排结果的任务配表。</param>
        public ParamListTree(TreeViewState<int> state, MissionsConfig missionsConfig) : base(missionsConfig, () => missionsConfig.parameters, state)
#else
        /// <summary>绑定参数列表，创建后由调用方重载。</summary>
        /// <param name="state">由调用窗口保存的树状态，供重建时恢复选择和滚动位置。</param>
        /// <param name="missionsConfig">提供参数定义并接收重排结果的任务配表。</param>
        public ParamListTree(TreeViewState state, MissionsConfig missionsConfig) : base(missionsConfig, () => missionsConfig.parameters, state)
#endif

        {
            _missionsConfig = missionsConfig;
            _parameters = new MissionParameters(missionsConfig);
            showAlternatingRowBackgrounds = true;
            rowHeight = 28;
        }

#if UNITY_6000_2_OR_NEWER
        /// <summary>按参数列表顺序建立保存源引用的行，并使配表索引失效。</summary>
        /// <param name="root">接收参数行的隐藏根节点。</param>
        /// <param name="datas">当前配表的参数定义列表，跳过空项。</param>
        protected override void OnBuildRoot(TreeViewItem<int> root, IList<MissionParameter> datas)
#else
        /// <summary>按参数列表顺序建立保存源引用的行，并使配表索引失效。</summary>
        /// <param name="root">接收参数行的隐藏根节点。</param>
        /// <param name="datas">当前配表的参数定义列表，跳过空项。</param>
        protected override void OnBuildRoot(TreeViewItem root, IList<MissionParameter> datas)
#endif

        {
            _missionsConfig.ClearCache();

            for (int i = 0; i < datas.Count; i++)
            {
                MissionParameter param = datas[i];
                if (param == null)
                {
                    continue;
                }

                ParamTreeViewItem child = new ParamTreeViewItem(param);
                root.AddChild(child);

            }
        }

        /// <summary>显示参数名称和类型。播放期间附加匹配的运行值，未找到时显示占位符。</summary>
        /// <param name="args">当前参数行的选择状态和绘制区域。</param>
        protected override void RowGUI(RowGUIArgs args)
        {
            var parameter = GetMissionParameter(args.item.id);
            if (parameter == null || args.isRenaming)
            {
                return;
            }

            var rect = args.rowRect;
            CenterRectUsingSingleLineHeight(ref rect);
            float labelWidth = Mathf.Max(0, rect.width - TypeWidth - (Application.isPlaying ? ValueWidth : 0));
            var label = new Rect(rect.x + 8, rect.y, Mathf.Max(0, labelWidth - 12), rect.height);
            DefaultGUI.Label(label, parameter.name, args.selected, args.focused);
            GUI.Label(label, new GUIContent(string.Empty, $"{parameter.name}\n{parameter.description}".TrimEnd()), GUIStyle.none);
            var type = new Rect(rect.x + labelWidth, rect.y, TypeWidth, rect.height);
            DefaultGUI.Label(type, MissionParameterInspector.GetTypeLabel(parameter.type), args.selected, args.focused);
            if (Application.isPlaying)
            {
                var value = new Rect(rect.xMax - ValueWidth, rect.y, ValueWidth, rect.height);
                DefaultGUI.Label(value, GetRuntimeValue(parameter) ?? "—", args.selected, args.focused);
            }
        }

        internal void RefreshRuntimeValues() => _parameters.RefreshRuntimeValues();

        internal string GetRuntimeValue(MissionParameter parameter) => _parameters.GetRuntimeValue(parameter);

        internal int[] VisibleSelection() => GameplayWindowGUI.VisibleSelection(this).ToArray();

        internal bool TrySelectParameter(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }
            int id = MissionManager.StringToHash(name);
            if (GetMissionParameter(id)?.name != name)
            {
                return false;
            }
            if (!string.IsNullOrEmpty(searchString) && !GetRows().Any(row => row.id == id))
            {
                searchString = string.Empty;
            }
            SetSelection(new[] { id }, TreeViewSelectionOptions.RevealAndFrame);
            return true;
        }

        private void RevealNewParameters(IList<int> ids)
        {
            searchString = string.Empty;
            Reload();
            SetSelection(ids, TreeViewSelectionOptions.RevealAndFrame);
        }

        /// <summary>将双击参数设为唯一选择。</summary>
        /// <param name="id">参数名哈希，作为行标识。</param>
        protected override void DoubleClickedItem(int id)
        {
            SetSelection(new[] { id });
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

        /// <summary>在列表空白处提供按类型新建参数和粘贴的菜单。</summary>
        protected override void ContextClicked()
        {
            if (_isContextClickItem)
            {
                _isContextClickItem = false;
                return;
            }

            var menu = new GenericMenu();
            AddCreationItems(menu, "新建参数/");
            AddPasteItem(menu);
            menu.ShowAsContext();
        }

        /// <summary>为右击行或包含它的可见选择提供参数复制、粘贴与删除菜单。</summary>
        /// <param name="id">右击行的参数名称哈希。</param>
        protected override void ContextClickedItem(int id)
        {
            _isContextClickItem = true;
            var ids = VisibleSelection();
            var targets = (ids.Contains(id) ? ids : new[] { id }).Select(GetMissionParameter)
                .Where(parameter => parameter != null).ToArray();
            var menu = new GenericMenu();
            AddCreationItems(menu, "新建参数/");
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("创建副本"), false, () => Duplicate(targets));
            menu.AddItem(new GUIContent("复制"), false, () =>
            {
                if (StillInTable(targets))
                {
                    MissionParameters.Copy(targets);
                }
            });
            AddPasteItem(menu);
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("删除…"), false, () => ConfirmDelete(targets, EditorUtility.DisplayDialog));
            menu.ShowAsContext();
        }

        private void AddCreationItems(GenericMenu menu, string prefix)
        {
            foreach (var type in new[] { MissionParamType.Int, MissionParamType.Float, MissionParamType.Bool })
            {
                string label = MissionParameterInspector.GetTypeLabel(type);
                menu.AddItem(new GUIContent(prefix + label), false, () => CreateMissionParam(type));
            }
        }

        private void AddPasteItem(GenericMenu menu)
        {
            if (GUIUtility.systemCopyBuffer.StartsWith(ParameterCopyFlag, StringComparison.Ordinal))
            {
                menu.AddItem(new GUIContent("粘贴"), false, Paste);
            }
            else
            {
                menu.AddDisabledItem(new GUIContent("粘贴"));
            }
        }

        private void Paste()
        {
            var parameters = MissionParameters.ReadClipboard();
            if (!DomainRootInspectorGUI.CanEdit(_missionsConfig) || parameters == null)
            {
                return;
            }
            // 剪贴板中的 JSON 可能带有运行值。逐项复制配置，避免把当时的进度带入新参数。
            SetSelection(Array.Empty<int>());
            foreach (var parameter in parameters)
            {
                CopyMissionParam(parameter);
            }
            AssetDatabase.SaveAssetIfDirty(_missionsConfig);
        }

        private bool StillInTable(MissionParameter[] targets) => _missionsConfig && targets.Length > 0 &&
            targets.All(_missionsConfig.parameters.Contains);

        private void Duplicate(MissionParameter[] targets)
        {
            if (!DomainRootInspectorGUI.CanEdit(_missionsConfig) || !StillInTable(targets))
            {
                return;
            }

            SetSelection(Array.Empty<int>());
            foreach (var target in targets)
            {
                CopyMissionParam(target);
            }
            AssetDatabase.SaveAssetIfDirty(_missionsConfig);
        }

        internal void ConfirmDelete(MissionParameter[] targets, Func<string, string, string, string, bool> confirm)
        {
            if (_parameters.ConfirmDelete(targets, confirm,
                () => DomainRootInspectorGUI.CanEdit(_missionsConfig) && StillInTable(targets)))
            {
                Reload();
                SetSelection(Array.Empty<int>());
            }
        }

        /// <summary>创建零值参数并分配名称，追加到配表后标脏、保存、清缓存和选中新行。</summary>
        private void CreateMissionParam(MissionParamType type)
        {
            if (!_missionsConfig)
            {
                return;
            }
            var data = _parameters.Create(type);
            if (data != null)
            {
                RevealNewParameters(new[] { MissionManager.StringToHash(data.name) });
            }
        }

        /// <summary>仅复制参数配置与自定义数据，以不重名名称追加并标脏配表，不复制运行值与订阅。</summary>
        private void CopyMissionParam(MissionParameter source)
        {
            var data = _parameters.Duplicate(source);
            var selected = GetSelection().Append(MissionManager.StringToHash(data.name)).ToArray();
            searchString = string.Empty;
            Reload();
            SetSelection(selected, TreeViewSelectionOptions.RevealAndFrame);

        }

        /// <summary>将参数及当前配表中匹配的条件引用一起改名，记录同组 Undo 并保存受影响资产。</summary>
        /// <param name="originalName">要修改的现有参数名，未找到或同名定义不唯一时无操作。</param>
        /// <param name="newName">同一配表中未占用的非空白名称。</param>
        /// <remarks>
        /// 仅修改唯一可定位的定义，不迁移运行参数。拒绝空白或已占用的新名称。
        /// 新名称会恢复同名的缺失条件时不写入，须在「任务配置」的「参数」页核对影响后确认。
        /// </remarks>
        public void RenameParam(string originalName, string newName)
        {
            var param = MissionParameters.FindDefinition(_missionsConfig, originalName);
            if (param == null || originalName == newName)
            {
                return;
            }
            if (!_parameters.Rename(param, newName))
            {
                if (_missionsConfig.parameters.Any(item => item != null && item.name == newName))
                {
                    EditorWindow.focusedWindow?.ShowNotification(new GUIContent($"参数名称「{newName}」已被占用。"));
                }
                else if (MissionParameters.FindReferences(_missionsConfig, newName).Any())
                {
                    EditorWindow.focusedWindow?.ShowNotification(
                        new GUIContent("新名称会恢复缺失引用，请在「任务配置」的「参数」页确认改名。"));
                }
                return;
            }
            Reload();
            TrySelectParameter(newName);
        }

        /// <summary>通过已构建行的 ID 取得参数对象，未找到对应参数行时返回 null。</summary>
        /// <param name="itemId">建立行时计算的参数名哈希。</param>
        /// <returns>当前行关联的源参数，找不到该行时为 null。</returns>
        public MissionParameter GetMissionParameter(int itemId)
        {
            ParamTreeViewItem paramTreeViewItem = FindItem(itemId, rootItem) as ParamTreeViewItem;
            if (paramTreeViewItem == null)
            {
                return null;
            }

            return paramTreeViewItem.MissionParameter;
        }

    }

}
