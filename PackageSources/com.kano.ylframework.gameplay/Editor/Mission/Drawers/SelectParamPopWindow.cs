#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

using ParameterRow = UnityEditor.IMGUI.Controls.TreeViewItem;
using ParameterTree = UnityEditor.IMGUI.Controls.TreeView;
using ParameterState = UnityEditor.IMGUI.Controls.TreeViewState;

namespace YLFramework.Editor.Mission
{
    // 数组重排后，原属性路径可能指向另一条件。公开树和弹窗共用同一份目标校验。
    internal sealed class MissionConditionTarget
    {
        internal const string ConditionPathPrefix = "conditions.Array.data[";
        private readonly MissionsConfig _table;
        private readonly MissionsConfig _parent;
        private readonly bool _registered;
        private readonly int _index = -1;
        private readonly MissionCondition _condition;
        private readonly string _name;
        private readonly MissionParameter _parameter;
        private readonly MissionParamType? _type;

        internal MissionConfigData Mission { get; }
        internal bool IsAdding { get; }
        internal string CurrentName => _condition?.paramName;

        internal MissionConditionTarget(MissionsConfig table, MissionConfigData mission, SerializedProperty property)
        {
            _table = table;
            Mission = mission;
            _parent = mission.parent;
            _registered = table && table.missions.Contains(mission);
            IsAdding = property == null;
            if (IsAdding)
            {
                return;
            }
            string path = property.propertyPath;
            if (path.StartsWith(ConditionPathPrefix, StringComparison.Ordinal) &&
                path.EndsWith("]", StringComparison.Ordinal) &&
                int.TryParse(path.Substring(ConditionPathPrefix.Length, path.Length - ConditionPathPrefix.Length - 1),
                    out int index) &&
                index >= 0 && index < mission.conditions.Count)
            {
                _index = index;
                _condition = mission.conditions[index];
                _name = CurrentName;
                _parameter = MissionParameters.Resolve(table, _name);
                _type = _parameter?.type;
            }
        }

        internal bool IsAtOriginalPosition() => Mission && (IsAdding ||
            _condition != null && _index < Mission.conditions.Count && Mission.conditions[_index] == _condition);

        internal bool HasSameOwner() => IsAtOriginalPosition() && _table &&
            ReferenceEquals(Mission.parent, _parent) && (ReferenceEquals(_parent, null) || _parent == _table) &&
            (!_registered || _table.missions.Contains(Mission));

        internal bool HasSameBinding() => IsAdding || CurrentName == _name && _parameter?.type == _type &&
            MissionParameters.Resolve(_table, _name) == _parameter;
    }

    /// <summary>从当前配表选择条件参数，按名称、说明或类型筛选。</summary>
    public class ParamPopupTreeView : ParameterTree
    {
        private readonly MissionsConfig _config;
        private MissionConditionTarget _target;
        private readonly SerializedProperty _condition;
        private readonly Dictionary<int, (MissionParameter Item, string Name, MissionParamType Type)> _rows = new();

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
            if (condition.serializedObject.targetObject is MissionConfigData mission &&
                condition.propertyPath.StartsWith(MissionConditionTarget.ConditionPathPrefix, StringComparison.Ordinal))
            {
                _target = new MissionConditionTarget(controller, mission, condition);
            }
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
                    _rows.Add(i, (parameter, parameter.name, parameter.type));
                    string type = MissionParameterInspector.GetTypeLabel(parameter.type);
                    root.AddChild(new ParameterRow(i, 0, $"{parameter.name} {parameter.description} {type}"));
                }
            }
            return root;
        }

        /// <summary>仅切换参数时修改条件，布尔参数默认比较相等，数值参数默认比较大于。</summary>
        /// <param name="id">建树时的参数列表下标。对应参数已移除或目标失效时跳过。</param>
        /// <remarks>
        /// 任务条件已移动、换绑或脱离原配表时不写回。改绑布尔参数时，将 0 和 1 以外的目标值重置为 0。
        /// </remarks>
        protected override void SingleClickedItem(int id)
        {
            if (!_config || !_rows.TryGetValue(id, out var row) || row.Type != row.Item.type ||
                row.Item != MissionParameters.Resolve(_config, row.Name) || !DomainRootInspectorGUI.CanEdit(_config) ||
                !DomainRootInspectorGUI.CanEdit(_condition.serializedObject.targetObject) ||
                MayApply?.Invoke() == false ||
                _target != null && (!_target.HasSameOwner() || !_target.HasSameBinding()))
            {
                return;
            }

            if (SelectParamPopWindow.Apply(_condition, row.Item))
            {
                if (_target != null)
                {
                    _target = new MissionConditionTarget(_config, _target.Mission, _condition);
                }
                Applied?.Invoke();
            }
        }

        /// <summary>显示参数名和类型，标记目标条件正在使用的名称。</summary>
        /// <param name="args">需要绘制的行和显示范围。</param>
        protected override void RowGUI(RowGUIArgs args)
        {
            if (!_rows.TryGetValue(args.item.id, out var row) || _target?.IsAtOriginalPosition() == false)
            {
                return;
            }

            var parameter = row.Item;
            using var name = _condition.FindPropertyRelative(nameof(MissionCondition.paramName));
            var rect = args.rowRect;
            CenterRectUsingSingleLineHeight(ref rect);
            bool current = MissionParameters.Resolve(_config, name.stringValue) == parameter;
            GUI.Label(new Rect(rect.x + 4, rect.y, 18, rect.height), current ? "✓" : string.Empty);
            var title = new Rect(rect.x + 22, rect.y, Mathf.Max(0, rect.width - 84), rect.height);
            DefaultGUI.Label(title, parameter.name, args.selected, args.focused);
            GUI.Label(title, new GUIContent(string.Empty, $"{parameter.name}\n{parameter.description}".TrimEnd()), GUIStyle.none);
            var type = new Rect(rect.xMax - 60, rect.y, 56, rect.height);
            DefaultGUI.Label(type, MissionParameterInspector.GetTypeLabel(parameter.type), args.selected, args.focused);
        }
    }

    /// <summary>在条件参数菜单中搜索，仅换绑时应用名称与默认比较方式。</summary>
    /// <remarks>改绑布尔参数时，将 0 和 1 以外的目标值重置为 0。取消选择不改写条件。</remarks>
    public class SelectParamPopWindow : PopupWindowContent
    {
        private readonly float _width;
        private readonly MissionsConfig _controller;
        private readonly SerializedObject _owner;
        private readonly SerializedProperty _condition;
        private readonly EditorWindow _sourceWindow;
        private readonly MissionConditionTarget _target;
        private readonly List<(MissionParameter Item, string Name, MissionParamType Type, string Issue)> _visible = new();
        private bool _closed;

        internal Func<bool> MayApply { get; set; }
        internal Action Applied { get; set; }

        /// <summary>为指定条件创建参数选择弹窗，建立独立的序列化对象供后续事件使用。</summary>
        /// <param name="width">弹窗的 GUI 宽度。</param>
        /// <param name="controller">提供候选参数的任务配表。</param>
        /// <param name="condition">任务定义中要编辑的条件数组元素。</param>
        public SelectParamPopWindow(float width, MissionsConfig controller, SerializedProperty condition)
            : this(width, controller, (MissionConfigData)condition.serializedObject.targetObject, condition)
        {
        }

        internal SelectParamPopWindow(float width, MissionsConfig controller, MissionConfigData mission,
            SerializedProperty property = null)
        {
            _width = width;
            _controller = controller;
            _target = new MissionConditionTarget(controller, mission, property);
            if (property != null)
            {
                _owner = new SerializedObject(mission);
                _condition = _owner.FindProperty(property.propertyPath);
            }
            _sourceWindow = EditorWindow.focusedWindow;
        }

        /// <summary>取得参数选择弹窗的大小。</summary>
        /// <returns>创建时指定的宽度和固定的 240 GUI 单位高度。</returns>
        public override Vector2 GetWindowSize() => new Vector2(_width, 240);

        /// <summary>挂载参数列表。键盘和鼠标共用同一校验及提交路径。</summary>
        public override void OnOpen() => BuildContent(editorWindow.rootVisualElement);

        internal void BuildContent(VisualElement root)
        {
            string query = "";
            MissionParameter current = null;
            var list = new ListView
            {
                fixedItemHeight = 26,
                itemsSource = _visible,
                makeItem = () => new Row(),
                bindItem = (element, index) =>
                {
                    var row = _visible[index];
                    ((Row)element).Bind(row.Item, current, query, row.Issue);
                }
            };
            var empty = new Label("没有匹配的参数");
            empty.AddToClassList("yl-empty-copy");
            empty.style.alignSelf = Align.Center;
            empty.style.unityTextAlign = TextAnchor.MiddleCenter;
            var picker = YLEditorPicker.Add(root, "parameter-picker", "搜索名称、说明或类型", list,
                Filter, Choose, Close, index => _visible[index].Issue == null);
            if (picker == null)
            {
                return;
            }
            picker.Add(empty);
            Filter(string.Empty);

            void Filter(string search)
            {
                query = search?.Trim() ?? "";
                _visible.Clear();
                bool showDescription = false;
                if (CanApply())
                {
                    current = MissionParameters.Resolve(_controller, _target.CurrentName);
                    var duplicates = YLEditorPicker.DuplicateNames(_controller.parameters.Select(item => item?.name));
                    foreach (var parameter in _controller.parameters)
                    {
                        if (parameter == null)
                        {
                            continue;
                        }
                        var type = MissionParameterInspector.GetTypeLabel(parameter.type);
                        string label = $"{parameter.name} {parameter.description} {type}";
                        if (query.Length == 0 || label.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            string issue = YLEditorPicker.CandidateIssue(parameter.name,
                                Enum.IsDefined(typeof(MissionParamType), parameter.type), duplicates);
                            _visible.Add((parameter, parameter.name, parameter.type, issue));
                            showDescription |= Row.DescriptionMatch(parameter, query) >= 0;
                        }
                    }
                }
                list.fixedItemHeight = showDescription ? 42 : 26;
                list.RefreshItems();
                list.style.display = _visible.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                empty.text = _visible.Count > 0 ? "请先在参数页修复名称或类型" :
                    query.Length > 0 ? "没有匹配的参数" : "请先在参数页新建参数";
                empty.style.flexGrow = _visible.Count == 0 ? 1 : 0;
                empty.style.display = _visible.Exists(row => row.Issue == null) ? DisplayStyle.None : DisplayStyle.Flex;
            }
        }

        /// <summary>原生弹窗的重绘消息仅在目标失效时关闭弹窗。</summary>
        /// <param name="rect">弹窗的内容区域。</param>
        public override void OnGUI(Rect rect)
        {
            if (!CanApply())
            {
                Close();
            }
        }

        private void Choose(int index)
        {
            if (index < 0 || index >= _visible.Count || !CanApply())
            {
                Close();
                return;
            }
            var (parameter, name, type, _) = _visible[index];
            if (_target.HasSameBinding() && parameter.type == type &&
                MissionParameters.Resolve(_controller, name) == parameter)
            {
                _owner?.Update();
                if (_target.IsAdding)
                {
                    Append(_target.Mission, parameter);
                }
                if (_target.IsAdding || Apply(_condition, parameter))
                {
                    Applied?.Invoke();
                    if (_sourceWindow)
                    {
                        _sourceWindow.Repaint();
                    }
                }
            }
            else if (_sourceWindow)
            {
                _sourceWindow.ShowNotification(new GUIContent("参数已失效，请重新选择。"));
            }
            Close();
        }

        private static CompareType DefaultComparison(MissionParameter parameter) =>
            parameter.type == MissionParamType.Bool ? CompareType.Equals : CompareType.Greater;

        internal static void Append(MissionConfigData mission, MissionParameter parameter)
        {
            Undo.RecordObject(mission, "添加任务条件");
            mission.conditions.Add(new MissionCondition
            {
                paramName = parameter.name,
                compareType = DefaultComparison(parameter)
            });
            EditorUtility.SetDirty(mission);
        }

        internal static bool Apply(SerializedProperty condition, MissionParameter parameter)
        {
            using var name = condition.FindPropertyRelative(nameof(MissionCondition.paramName));
            if (name.stringValue == parameter.name)
            {
                return false;
            }
            using var comparison = condition.FindPropertyRelative(nameof(MissionCondition.compareType));
            name.stringValue = parameter.name;
            comparison.intValue = (int)DefaultComparison(parameter);
            if (parameter.type == MissionParamType.Bool)
            {
                using var target = condition.FindPropertyRelative(nameof(MissionCondition.target));
                if (target.floatValue != 0 && target.floatValue != 1)
                {
                    target.floatValue = 0;
                }
            }
            return condition.serializedObject.ApplyModifiedProperties();
        }

        private bool CanApply() => !_closed && _target.HasSameOwner() &&
            (_target.IsAdding ? MayApply != null : _condition != null) &&
            DomainRootInspectorGUI.CanEdit(_target.Mission) && DomainRootInspectorGUI.CanEdit(_controller) &&
            (MayApply == null || MayApply());

        private void Close()
        {
            if (!_closed && editorWindow)
            {
                editorWindow.Close();
            }
        }

        /// <summary>弹窗关闭时释放独立创建的条件属性和序列化包装。</summary>
        public override void OnClose()
        {
            if (_closed)
            {
                return;
            }
            _closed = true;
            _condition?.Dispose();
            _owner?.Dispose();
            _visible.Clear();
            MayApply = null;
            Applied = null;
        }

        private sealed class Row : VisualElement
        {
            private readonly YLEditorIcon _mark = YLEditorPicker.CreateCurrentMark("parameter-picker-current");
            private readonly Label _title = new() { enableRichText = false };
            private readonly Label _type = new();
            private readonly Label _summary = new() { enableRichText = false };

            internal Row()
            {
                AddToClassList("yl-form-row");
                style.paddingLeft = 6;
                style.paddingRight = 6;
                _title.style.height = 18;
                _title.style.minWidth = 0;
                _title.style.overflow = Overflow.Hidden;
                _title.style.textOverflow = TextOverflow.Ellipsis;
                _title.style.whiteSpace = WhiteSpace.NoWrap;
                _title.style.unityTextOverflowPosition = TextOverflowPosition.Middle;
                _title.displayTooltipWhenElided = false;
                _type.style.flexShrink = 0;
                _type.style.fontSize = 12;
                _type.AddToClassList("yl-muted");
                var body = new VisualElement();
                body.style.flexGrow = 1;
                body.style.minWidth = 0;
                body.style.justifyContent = Justify.Center;
                body.Add(_title);
                _summary.AddToClassList("yl-muted");
                _summary.style.height = 16;
                _summary.style.fontSize = 11;
                _summary.style.overflow = Overflow.Hidden;
                _summary.style.textOverflow = TextOverflow.Ellipsis;
                _summary.style.whiteSpace = WhiteSpace.NoWrap;
                _summary.displayTooltipWhenElided = false;
                body.Add(_summary);
                Add(body);
                Add(_type);
                Add(_mark);
            }

            internal static int DescriptionMatch(MissionParameter parameter, string search)
            {
                return string.IsNullOrEmpty(search) || string.IsNullOrEmpty(parameter.description)
                    ? -1 : parameter.description.IndexOf(search, StringComparison.OrdinalIgnoreCase);
            }

            internal void Bind(MissionParameter parameter, MissionParameter current, string search, string issue)
            {
                int match = DescriptionMatch(parameter, search);
                _summary.style.display = match < 0 ? DisplayStyle.None : DisplayStyle.Flex;
                _summary.text = match < 0 ? "" : match < 5 ? parameter.description : "…" + parameter.description.Substring(match);
                bool isCurrent = ReferenceEquals(parameter, current);
                YLEditorPicker.SetCurrentMark(_mark, isCurrent);
                SetEnabled(issue == null);
                _title.text = string.IsNullOrWhiteSpace(parameter.name) ? "未命名" : parameter.name;
                string type = MissionParameterInspector.GetTypeLabel(parameter.type);
                _type.text = issue == null || issue == type ? type : $"{type} · {issue}";
                tooltip = (isCurrent ? "当前绑定 · " : "") +
                    $"{_title.text} · {_type.text}\n{parameter.description}".TrimEnd();
            }
        }
    }
}

#endif
