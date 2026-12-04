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

        public ParamPopupTreeView(ParameterState state, MissionsConfig controller, SerializedProperty condition) : base(state)
        {
            _config = controller;
            _condition = condition;
            showAlternatingRowBackgrounds = true;
            rowHeight = 22;
        }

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

        public SelectParamPopWindow(float width, MissionsConfig controller, SerializedProperty condition)
        {
            _width = width;
            _controller = controller;
            _mission = (MissionConfigData)condition.serializedObject.targetObject;
            _owner = new SerializedObject(_mission);
            _condition = _owner.FindProperty(condition.propertyPath);
            _sourceWindow = EditorWindow.focusedWindow;
            string path = condition.propertyPath;
            const string prefix = "conditions.Array.data[";
            if (path.StartsWith(prefix, StringComparison.Ordinal) && path.EndsWith("]", StringComparison.Ordinal) &&
                int.TryParse(path.Substring(prefix.Length, path.Length - prefix.Length - 1), out int index) &&
                index >= 0 && index < _mission.conditions.Count)
            {
                _conditionIndex = index;
                _sourceCondition = _mission.conditions[index];
            }
        }

        public override Vector2 GetWindowSize() => new Vector2(_width, 240);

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

        public override void OnClose()
        {
            _condition?.Dispose();
            _owner.Dispose();
        }
    }
}

#endif
