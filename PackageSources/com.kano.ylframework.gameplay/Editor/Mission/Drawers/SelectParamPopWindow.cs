#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using YLFramework.Mission;

using ParameterRow = UnityEditor.IMGUI.Controls.TreeViewItem;
using ParameterTree = UnityEditor.IMGUI.Controls.TreeView;
using ParameterState = UnityEditor.IMGUI.Controls.TreeViewState;

namespace YLFramework.Editor.Mission
{
    /// <summary>从当前配表选择条件参数，按名称、说明或类型筛选。</summary>
    public class ParamPopupTreeView : ParameterTree
    {
        private readonly MissionsConfig _config;
        private readonly SerializedProperty _condition;
        private readonly Dictionary<int, MissionParameter> _rows = new();

        internal event Action Applied;
        internal Func<bool> MayApply { get; set; }

        /// <summary>创建条件参数选择树，单击有效行时应用到目标条件。</summary>
        /// <param name="state">参数列表的滚动和选择状态。</param>
        /// <param name="controller">提供候选参数的任务配表。</param>
        /// <param name="condition">供树读写的条件元素，调用方须保持其有效。</param>
        public ParamPopupTreeView(ParameterState state, MissionsConfig controller, SerializedProperty condition) : base(state)
        {
            _config = controller;
            _condition = condition;
            showAlternatingRowBackgrounds = true;
            rowHeight = 22;
        }

        /// <summary>按源参数列表的位置建立搜索行。</summary>
        /// <returns>包含所有非空参数行的隐藏根节点。</returns>
        protected override ParameterRow BuildRoot()
        {
            _rows.Clear();
            var root = new ParameterRow(-1, -1);
            if (_config)
            {
                for (int i = 0; i < _config.parameters.Count; i++)
                {
                    var parameter = _config.parameters[i];
                    if (parameter == null)
                    {
                        continue;
                    }
                    _rows.Add(i, parameter);
                    string type = MissionParameterInspector.GetTypeLabel(parameter.type);
                    root.AddChild(new ParameterRow(i, 0, $"{parameter.name} {parameter.description} {type}"));
                }
            }
            return root;
        }

        /// <summary>将参数名称写入条件，布尔参数默认比较相等，数值参数默认比较大于。</summary>
        /// <param name="id">建树时的参数列表下标。对应参数已移除或目标失效时跳过。</param>
        protected override void SingleClickedItem(int id)
        {
            if (!_config || !_rows.TryGetValue(id, out var parameter) || !_config.parameters.Contains(parameter) ||
                (MayApply != null && !MayApply()))
            {
                return;
            }

            using var name = _condition.FindPropertyRelative(nameof(MissionCondition.paramName));
            using var comparison = _condition.FindPropertyRelative(nameof(MissionCondition.compareType));
            name.stringValue = parameter.name;
            string defaultComparison = parameter.type == MissionParamType.Bool
                ? nameof(CompareType.Equals) : nameof(CompareType.Greater);
            int index = Array.IndexOf(comparison.enumNames, defaultComparison);
            if (index >= 0)
            {
                comparison.enumValueIndex = index;
            }
            _condition.serializedObject.ApplyModifiedProperties();
            Applied?.Invoke();
        }

        /// <summary>显示参数名和类型，标记目标条件正在使用的名称。</summary>
        /// <param name="args">需要绘制的行和显示范围。</param>
        protected override void RowGUI(RowGUIArgs args)
        {
            if (!_rows.TryGetValue(args.item.id, out var parameter))
            {
                return;
            }

            using var name = _condition.FindPropertyRelative(nameof(MissionCondition.paramName));
            var rect = args.rowRect;
            CenterRectUsingSingleLineHeight(ref rect);
            GUI.Label(new Rect(rect.x + 4, rect.y, 18, rect.height), parameter.name == name.stringValue ? "✓" : string.Empty);
            var title = new Rect(rect.x + 22, rect.y, Mathf.Max(0, rect.width - 84), rect.height);
            DefaultGUI.Label(title, parameter.name, args.selected, args.focused);
            GUI.Label(title, new GUIContent(string.Empty, $"{parameter.name}\n{parameter.description}".TrimEnd()), GUIStyle.none);
            var type = new Rect(rect.xMax - 60, rect.y, 56, rect.height);
            DefaultGUI.Label(type, MissionParameterInspector.GetTypeLabel(parameter.type), args.selected, args.focused);
        }
    }

    /// <summary>在条件参数菜单中搜索，选中后应用名称与默认比较方式。</summary>
    public class SelectParamPopWindow : PopupWindowContent
    {
        private readonly float _width;
        private readonly MissionsConfig _controller;
        private readonly SerializedObject _owner;
        private readonly SerializedProperty _condition;
        private readonly EditorWindow _sourceWindow;
        private readonly MissionConfigData _mission;
        private readonly MissionCondition _sourceCondition;
        private readonly int _conditionIndex = -1;
        private SearchField _searchField;
        private ParamPopupTreeView _paramTree;

        /// <summary>为指定条件创建参数选择弹窗，建立独立的序列化对象供后续事件使用。</summary>
        /// <param name="width">弹窗的 GUI 宽度。</param>
        /// <param name="controller">提供候选参数的任务配表。</param>
        /// <param name="condition">任务定义中要编辑的条件数组元素。</param>
        public SelectParamPopWindow(float width, MissionsConfig controller, SerializedProperty condition)
        {
            _width = width;
            _controller = controller;
            _mission = (MissionConfigData)condition.serializedObject.targetObject;
            _owner = new SerializedObject(_mission);
            _condition = _owner.FindProperty(condition.propertyPath);
            _sourceWindow = EditorWindow.focusedWindow;
            // 数组重排后同一路径可能指向另一条条件。记下原对象，绘制和提交前都要核对。
            string path = condition.propertyPath;
            const string ConditionPathPrefix = "conditions.Array.data[";
            if (path.StartsWith(ConditionPathPrefix, StringComparison.Ordinal) &&
                path.EndsWith("]", StringComparison.Ordinal) &&
                int.TryParse(path.Substring(ConditionPathPrefix.Length,
                    path.Length - ConditionPathPrefix.Length - 1), out int index) &&
                index >= 0 && index < _mission.conditions.Count)
            {
                _conditionIndex = index;
                _sourceCondition = _mission.conditions[index];
            }
        }

        /// <summary>取得参数选择弹窗的大小。</summary>
        /// <returns>创建时指定的宽度和固定的 240 GUI 单位高度。</returns>
        public override Vector2 GetWindowSize() => new Vector2(_width, 240);

        /// <summary>绘制搜索和选择树。原条件失效或在列表中被替换时关闭弹窗。</summary>
        /// <param name="rect">弹窗的内容区域。</param>
        public override void OnGUI(Rect rect)
        {
            if (!CanApply())
            {
                editorWindow.Close();
                return;
            }

            _owner.UpdateIfRequiredOrScript();
            if (_paramTree == null)
            {
                _paramTree = new ParamPopupTreeView(new ParameterState(), _controller, _condition) { MayApply = CanApply };
                _paramTree.Applied += Complete;
                _paramTree.Reload();
            }
            _searchField ??= new SearchField();
            var searchRect = new Rect(rect.x + 8, rect.y + 8, rect.width - 16, 20);
            string search = _searchField.OnGUI(searchRect, _paramTree.searchString);
            _paramTree.searchString = search;
            if (string.IsNullOrEmpty(search) && !_searchField.HasFocus())
            {
                GUI.Label(new Rect(searchRect.x + 18, searchRect.y, searchRect.width - 36, 18),
                    "搜索参数名称或说明", EditorStyles.centeredGreyMiniLabel);
            }

            var list = new Rect(rect.x + 4, rect.y + 35, rect.width - 8, Mathf.Max(0, rect.height - 39));
            _paramTree.OnGUI(list);
            if (_paramTree.GetRows().Count == 0)
            {
                GUI.Label(list, "没有匹配的参数", EditorStyles.centeredGreyMiniLabel);
            }
        }

        private void Complete()
        {
            if (_sourceWindow)
            {
                _sourceWindow.Repaint();
            }
            editorWindow.Close();
            GUIUtility.ExitGUI();
        }

        private bool CanApply()
        {
            return _mission && _controller && _condition != null && _conditionIndex >= 0 &&
                _conditionIndex < _mission.conditions.Count &&
                ReferenceEquals(_mission.conditions[_conditionIndex], _sourceCondition) &&
                (!_mission.parent || _mission.parent == _controller);
        }

        /// <summary>弹窗关闭时释放独立创建的条件属性和序列化包装。</summary>
        public override void OnClose()
        {
            _condition?.Dispose();
            _owner.Dispose();
        }
    }
}

#endif
