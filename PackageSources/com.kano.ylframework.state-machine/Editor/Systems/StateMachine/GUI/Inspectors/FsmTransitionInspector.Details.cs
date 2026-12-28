using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    public partial class FsmTransitionInspector
    {
        private VisualElement _detailRoot;
        private FsmEditorWindow _detailWindow;
        private readonly List<(FsmConditionData Item, Label Value)> _readouts = new();
        private FsmTransitionData _displayed;
        private (int Dirty, int BaseCount, int GroupCount) _detailVersion;
        private bool _canEditDetails;
        private bool _detailsChanged;

        private VisualElement _endpoints;

        internal void BuildDetails(VisualElement parent, FsmEditorWindow window = null, VisualElement endpoints = null)
        {
            _endpoints = endpoints;
            _detailWindow = window;
            _detailRoot = parent;
            _detailsChanged = true;
            RefreshDetails();
        }

        internal void RefreshDetails()
        {
            if (_detailRoot == null)
            {
                return;
            }

            var helper = target as FsmTransitionInspectorHelper;
            var controller = helper ? helper.controller : null;
            var edge = controller ? helper.transition : null;
            if (edge != null && !controller.transitions.Contains(edge))
            {
                edge = null;
            }

            var version = FsmTransitionBackground.ConditionRevision(edge, controller ? EditorUtility.GetDirtyCount(controller) : 0);
            bool canEdit = edge != null && CanEdit(controller, edge, null);
            if (!_detailsChanged && edge == _displayed && _detailVersion == version && _canEditDetails == canEdit)
            {
                RefreshReadouts(controller);
                return;
            }

            _detailsChanged = false;
            _displayed = edge;
            _detailVersion = version;
            _canEditDetails = canEdit;
            _endpoints?.Clear();
            _detailRoot.Clear();
            _readouts.Clear();
            if (edge == null)
            {
                _detailRoot.Add(new HelpBox("此过渡已移除。", HelpBoxMessageType.Info));
                return;
            }

            if (_endpoints != null)
            {
                AddEndpoint(_endpoints, controller, edge, from: true);
                _endpoints.Add(new FsmGraphIcon(FsmGlyph.Forward, 14));
                AddEndpoint(_endpoints, controller, edge, from: false);
            }

            string error = GetConditionError(controller, edge);
            if (error != null)
            {
                _detailRoot.Add(new HelpBox(error, HelpBoxMessageType.Error));
                return;
            }

            var section = new VisualElement { name = "fsm-edge-conditions" };
            _detailRoot.Add(section);
            var heading = new VisualElement { name = "fsm-conditions-heading" };
            heading.Add(new Label("切换条件") { tooltip = _conditionsLabel.tooltip });
            section.Add(heading);
            bool live = FsmEditorWindow.IsRuntimePreview(controller);
            if (!HasConditions(edge))
            {
                var automatic = new Toggle
                {
                    name = "fsm-transition-auto",
                    text = _autoSwitchLabel.text,
                    tooltip = _autoSwitchLabel.tooltip,
                    value = edge.autoSwitch
                };
                automatic.SetEnabled(canEdit);
                section.Add(automatic);
                automatic.RegisterValueChangedCallback(evt =>
                {
                    if (IsCurrent(automatic, controller, edge) && !HasConditions(edge))
                    {
                        FsmTransitionFactory.SetAutoSwitch(controller, edge, evt.newValue);
                        _detailVersion.Dirty = EditorUtility.GetDirtyCount(controller);
                    }
                });
            }

            if (live)
            {
                AddReadouts(section, controller, edge);
                RefreshReadouts(controller);
            }
            else
            {
                AddConditionGroups(section, heading, controller, edge);
            }
        }

        private void AddConditionGroups(VisualElement section, VisualElement heading,
            RuntimeFsmController controller, FsmTransitionData edge)
        {
            // 与运行时一致，空组不算一条备选路线。空的基础组仍可在没有任何条件时接收第一项。
            var groups = edge.groupConditions.Where(group => group.conditions.Count > 0).ToList();
            if (edge.conditions.Count > 0 || groups.Count == 0)
            {
                groups.Insert(0, null);
            }

            bool multiple = groups.Count > 1;
            bool canAdd = _canEditDetails && controller.parameters.Count > 0;
            if (_canEditDetails && !canAdd && _detailWindow)
            {
                var create = new Button { name = "fsm-create-parameter", text = "添加参数", tooltip = "先在参数页创建参数" };
                YLEditorIcon.Leading(create, "plus");
                create.clicked += () =>
                {
                    if (CanNavigate(create, controller, edge))
                    {
                        _detailWindow.SelectParameter(controller);
                    }
                };
                heading.Add(create);
            }
            if (canAdd)
            {
                var add = AddButton(heading, groups[0], multiple);
                if (!multiple && HasConditions(edge))
                {
                    add.AddToClassList("fsm-split-add");
                    var more = new Button { name = "fsm-add-options", tooltip = "添加条件组 · 组间为 OR" };
                    var arrow = new YLEditorIcon("chevron-right", 12);
                    arrow.AddToClassList("yl-icon-down");
                    more.Add(arrow);
                    YLEditorMenu.BindTrigger(more);
                    more.clicked += () =>
                    {
                        var menu = new YLEditorMenu();
                        menu.Add("添加条件组", () => Pick(more, null, true), shortcut: "OR");
                        menu.Open(more);
                    };
                    heading.Add(more);
                }
            }

            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                if (i != 0)
                {
                    AddOr(section);
                }
                if ((group?.conditions ?? edge.conditions).Count > 0)
                {
                    AddGroup(section, controller, edge, group, multiple);
                }
                if (multiple && canAdd)
                {
                    AddButton(section, group, false);
                }
            }

            Button AddButton(VisualElement parent, GroupCondition group, bool newGroup)
            {
                var add = new Button
                {
                    name = newGroup ? "fsm-add-group" : "fsm-add-condition",
                    text = newGroup ? "条件组" : "条件",
                    tooltip = newGroup ? "添加条件组 · 组间为 OR" :
                        HasConditions(edge) ? "添加一条同时满足的条件 · AND" : "选择参数，添加条件"
                };
                YLEditorIcon.Leading(add, "plus");
                add.clicked += () => Pick(add, group, newGroup);
                parent.Add(add);
                return add;
            }

            void Pick(Button anchor, GroupCondition group, bool newGroup)
            {
                bool Current() => IsCurrent(anchor, controller, edge, group);
                if (!Current())
                {
                    return;
                }
                ShowParameterPicker(anchor.worldBound, null, controller, Current, parameter =>
                {
                    FsmConditionFactory.AddSelected(controller, edge, group, parameter, newGroup);
                    RebuildConditions();
                });
            }
        }

        private void RebuildConditions()
        {
            _detailsChanged = true;
            RefreshDetails();
        }

        private static void AddOr(VisualElement parent)
        {
            var line = new VisualElement { name = "fsm-or", tooltip = "满足任意一组即可切换" };
            line.Add(new VisualElement());
            line.Add(new Label("OR"));
            line.Add(new VisualElement());
            parent.Add(line);
        }

        internal static bool? MatchesCurrent(FsmParameterData data, FsmConditionData condition)
        {
            if (data == null || condition == null || float.IsNaN(condition.targetValue) ||
                float.IsInfinity(condition.targetValue))
            {
                return null;
            }
            return FsmCondition.GetCompare(condition.compareType)?.Matches(data, condition.targetValue);
        }

        private void AddReadouts(VisualElement section, RuntimeFsmController controller, FsmTransitionData edge)
        {
            AddItems(null);
            foreach (var group in edge.groupConditions)
            {
                AddItems(group);
            }

            void AddItems(GroupCondition group)
            {
                var items = group?.conditions ?? edge.conditions;
                if (items.Count > 0 && _readouts.Count > 0)
                {
                    AddOr(section);
                }
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    var data = StateMachineEditorTools.UniqueParameter(controller, item?.parameterName);
                    if (data == null)
                    {
                        section.Add(new HelpBox("条件参数缺失，无法显示实时值。", HelpBoxMessageType.Warning));
                        continue;
                    }

                    var row = new Button { name = "fsm-jump-parameter" };
                    int index = i;
                    row.clicked += () => JumpToParameter(row, controller, edge, group, item, index, data);
                    row.AddToClassList("fsm-link");
                    row.Add(new YLEditorIcon("eye"));
                    var expression = FsmConditionInspector.ComparisonText(item, data.parameterType);
                    var title = new Label(i > 0 ? "AND   " + expression : expression) { enableRichText = false };
                    title.AddToClassList("fsm-link-title");
                    row.tooltip = expression + "\n在参数页查看";
                    row.Add(title);
                    row.Add(new FsmGraphIcon(FsmGlyph.Next, 12));
                    section.Add(row);

                    var line = new VisualElement();
                    line.AddToClassList("fsm-readout");
                    line.Add(new Label("实时值") { tooltip = "显示当前值与此项的比较结果，不代表已执行过渡。" });
                    var result = new Label { name = "fsm-live-value" };
                    line.Add(result);
                    section.Add(line);
                    _readouts.Add((item, result));
                }
            }
        }

        private void RefreshReadouts(RuntimeFsmController controller)
        {
            foreach (var (item, result) in _readouts)
            {
                var data = StateMachineEditorTools.UniqueParameter(controller, item.parameterName);
                bool? matches = MatchesCurrent(data, item);
                result.EnableInClassList("fsm-met", matches == true);
                if (matches == null)
                {
                    result.text = "无法判断";
                    continue;
                }

                string current = data.parameterType == ParameterType.Bool && data.Value is 0 or 1
                    ? data.Value == 1 ? "True" : "False" : data.Value.ToString("R");
                result.text = current + (matches.Value ? " · 满足" : " · 不满足");
            }
        }

        // 导航也可能在下一次详情刷新前触发。只核对当前画布与选中边，允许只读配置和运行克隆。
        private bool CanNavigate(Button source, RuntimeFsmController owner, FsmTransitionData edge)
        {
            var graph = FsmEditorWindow.GetGraphForController(owner);
            return this && _detailWindow && source.panel != null &&
                (_detailRoot?.Contains(source) == true || _endpoints?.Contains(source) == true) &&
                owner && owner.transitions != null && graph != null && graph.Window == _detailWindow &&
                graph.Transition.Selection == edge && graph.IsTransitionVisible(edge);
        }

        private void AddEndpoint(VisualElement parent, RuntimeFsmController owner, FsmTransitionData edge, bool from)
        {
            string name = from ? edge.fromStateName : edge.toStateName;
            string caption = from ? "起点" : "终点";
            string role = from ? "from" : "to";
            var state = owner.states?.Find(node => node != null && node.name == name);
            var button = new Button { name = "fsm-jump-" + role };
            button.AddToClassList("fsm-endpoint");
            string title = state == null ? name : StateMachineEditorTools.GetStateLabel(state);
            button.tooltip = "选择" + caption + " " + title;
            var label = new Label(title) { name = "fsm-" + role, enableRichText = false, pickingMode = PickingMode.Ignore };
            label.AddToClassList("fsm-link-title");
            button.Add(label);
            button.SetEnabled(_detailWindow && state != null);
            button.clicked += () =>
            {
                if (state != null && CanNavigate(button, owner, edge) && (from ? edge.fromStateName : edge.toStateName) == name &&
                    owner.states?.Contains(state) == true && state.name == name)
                {
                    _detailWindow.SelectState(state);
                }
            };
            parent.Add(button);
        }

        private bool IsCurrent(VisualElement source, RuntimeFsmController controller,
            FsmTransitionData edge, GroupCondition group = null) =>
            this && _detailRoot != null && _detailRoot.Contains(source) && CanEdit(controller, edge, group) &&
            GetParameterError(controller) == null;

        private static bool IsConditionAt(FsmTransitionData edge, GroupCondition group, FsmConditionData item, int index)
        {
            var conditions = group == null ? edge.conditions : group.conditions;
            return conditions != null && index < conditions.Count && ReferenceEquals(conditions[index], item);
        }

        private void JumpToParameter(Button source, RuntimeFsmController owner, FsmTransitionData edge,
            GroupCondition group, FsmConditionData item, int index, FsmParameterData data)
        {
            if (CanNavigate(source, owner, edge) && (group == null || edge.groupConditions?.Contains(group) == true) &&
                IsConditionAt(edge, group, item, index) &&
                StateMachineEditorTools.UniqueParameter(owner, item.parameterName) == data)
            {
                _detailWindow.SelectParameter(owner, data);
            }
        }

        private void AddGroup(VisualElement parent, RuntimeFsmController controller,
            FsmTransitionData edge, GroupCondition group, bool multiple)
        {
            var conditions = group?.conditions ?? edge.conditions;
            // UI 拖动只修改副本。确认时重新定位过渡和条件组，避免前面的边已被删除后写错属性。
            var original = conditions.ToArray();
            var list = new ListView
            {
                name = "fsm-conditions",
                selectionType = SelectionType.Single,
                reorderMode = ListViewReorderMode.Animated,
                reorderable = _canEditDetails && original.Length > 1,
                makeItem = () => new VisualElement(),
                unbindItem = (cell, _) => cell.Clear()
            };
            list.style.flexShrink = 0;
            SetConditionHeight(list, conditions, controller);
            YLEditorInteraction.BindCollection(list);
            list.bindItem = (cell, index) =>
            {
                cell.Clear();
                cell.AddToClassList("fsm-condition");
                var item = (FsmConditionData)list.itemsSource[index];
                BuildCondition(cell, list, controller, edge, group, item, index, multiple);
            };
            list.itemsSource = original.ToList();
            list.itemIndexChanged += (from, to) =>
            {
                _detailsChanged = true;
                if (from == to || !IsCurrent(list, controller, edge, group) ||
                    !EntryOrder.Matches(group?.conditions ?? edge.conditions, original))
                {
                    return;
                }

                using var property = BindTransition((FsmTransitionInspectorHelper)target);
                if (property == null)
                {
                    return;
                }
                using var rows = group == null ? property.FindPropertyRelative(nameof(FsmTransitionData.conditions)) :
                    GetGroupConditionsProperty(property, edge.groupConditions.IndexOf(group));
                if (rows.MoveArrayElement(from, to))
                {
                    ApplyReorder(controller, edge, group);
                }
            };
            parent.Add(list);
        }

        internal void RefreshConditionBinding(RuntimeFsmController owner, FsmConditionData condition)
        {
            if (_detailRoot == null)
            {
                return;
            }
            foreach (var list in _detailRoot.Query<ListView>("fsm-conditions").ToList())
            {
                if (list.itemsSource is not List<FsmConditionData> items)
                {
                    continue;
                }
                int index = items.IndexOf(condition);
                if (index >= 0)
                {
                    SetConditionHeight(list, items, owner);
                    list.RefreshItem(index);
                }
            }
        }

        private void BuildCondition(VisualElement cell, ListView list, RuntimeFsmController controller,
            FsmTransitionData edge, GroupCondition group, FsmConditionData item, int index, bool multiple)
        {
            var row = new VisualElement();
            row.AddToClassList("fsm-rule");
            cell.Add(row);
            bool sortable = list.itemsSource.Count > 1;
            if (sortable || multiple)
            {
                var grip = new Label(index > 0 ? "AND" : "") { name = "fsm-and", tooltip = _conditionsLabel.tooltip };
                if (list.reorderable)
                {
                    grip.tooltip = "同组条件需同时满足 · 拖动排序";
                    grip.AddToClassList("fsm-grip");
                    grip.pickingMode = PickingMode.Ignore;
                }
                row.Add(grip);
            }

            var parameter = new Button
            {
                name = "fsm-condition-parameter",
                text = string.IsNullOrEmpty(item?.parameterName) ? "选择参数" : item.parameterName,
                tooltip = item?.parameterName,
                enableRichText = false
            };
            YLEditorIcon.Dropdown(parameter);
            parameter.SetEnabled(_canEditDetails && item != null && controller.parameters.Count != 0);
            row.Add(parameter);
            var data = FindParameter(controller, item?.parameterName);
            bool Current() => IsCurrent(row, controller, edge, group) && IsConditionAt(edge, group, item, index);
            parameter.clicked += () =>
            {
                if (Current())
                {
                    ShowParameterPicker(parameter.worldBound, item, controller, Current);
                }
            };

            if (data == null)
            {
                var message = new Label(item == null ? "条件数据缺失" :
                    string.IsNullOrEmpty(item.parameterName) ? "未选择参数" : "参数已失效");
                message.AddToClassList("yl-warning");
                row.Add(message);
            }
            else
            {
                BuildConditionValue(row, parameter, controller, item, data, Current, RestoreTypedRow);
            }

            var more = new Button { name = "fsm-condition-more", tooltip = "查看参数与更多操作" };
            more.Add(new YLEditorIcon("ellipsis", 16));
            YLEditorMenu.BindTrigger(more);
            more.SetEnabled(_canEditDetails || data != null && _detailWindow);
            more.clicked += () =>
            {
                var menu = new YLEditorMenu();
                if (_detailWindow && data != null)
                {
                    menu.Add("查看参数", () => JumpToParameter(more, controller, edge, group, item, index, data));
                }
                if (_canEditDetails)
                {
                    if (sortable)
                    {
                        menu.Add("上移", () => Move(index - 1), index == 0 ? "已在组首" : null);
                        menu.Add("下移", () => Move(index + 1), index == list.itemsSource.Count - 1 ? "已在组尾" : null);
                    }
                    if (sortable || _detailWindow && data != null)
                    {
                        menu.AddSeparator();
                    }
                    menu.Add("删除条件", () => Remove(false), isDangerous: true);
                    if (multiple && sortable)
                    {
                        menu.Add("删除此条件组", () => Remove(true), isDangerous: true);
                    }
                }
                menu.Open(more);
            };
            row.Add(more);

            // 菜单关闭与延迟数值提交都可能转移焦点。只重绑原行，不能抢走已转给其他字段的输入。
            void RestoreTypedRow(bool focusValue)
            {
                SetConditionHeight(list, group?.conditions ?? edge.conditions, controller);
                list.RefreshItem(index);
                if (focusValue && list.GetRootElementForIndex(index) is { } updated)
                {
                    var field = updated.Q("fsm-condition-value") ?? updated.Q(className: "fsm-active") ??
                        updated.Q("fsm-condition-parameter");
                    field?.Focus();
                }
            }

            void Move(int to)
            {
                if (Current())
                {
                    list.viewController.Move(index, to);
                }
            }

            void Remove(bool wholeGroup)
            {
                if (!Current())
                {
                    return;
                }
                if (group != null && (wholeGroup || group.conditions.Count == 1))
                {
                    FsmConditionFactory.RemoveGroup(controller, edge, group);
                }
                else if (wholeGroup)
                {
                    Undo.RecordObject(controller, "移除状态机基础条件组");
                    edge.conditions.Clear();
                    controller.Save();
                }
                else
                {
                    RemoveCondition(controller, edge, group, index);
                }
                RebuildConditions();
            }
        }

        private static void SetConditionHeight(ListView list, List<FsmConditionData> conditions,
            RuntimeFsmController controller)
        {
            int height = 38;
            foreach (var item in conditions)
            {
                var data = FindParameter(controller, item?.parameterName);
                if (data != null && FsmConditionInspector.NeedsRawValue(data.parameterType, item))
                {
                    height = 58;
                    break;
                }
            }
            if (list.fixedItemHeight != height)
            {
                list.fixedItemHeight = height;
            }
            list.style.height = Math.Min(8, conditions.Count) * height;
        }

        private void BuildConditionValue(VisualElement cell, Button parameter, RuntimeFsmController controller,
            FsmConditionData item, FsmParameterData data, Func<bool> isCurrent, Action<bool> restoreTypedRow)
        {
            var type = data.parameterType;
            Label stored = null;
            bool CanWrite() => isCurrent() && data.parameterType == type &&
                FindParameter(controller, item.parameterName) == data;

            void SetValue(float value)
            {
                if (CanWrite())
                {
                    FsmConditionFactory.SetTargetValue(controller, item, value, refreshDetails: false);
                    Changed();
                }
            }

            bool raw = FsmConditionInspector.NeedsRawValue(type, item);
            if (raw)
            {
                stored = new Label { name = "fsm-current-comparison", enableRichText = false };
                stored.AddToClassList("yl-muted");
                cell.parent.Add(stored);
            }
            RefreshComparison();

            void RefreshComparison()
            {
                string expression = FsmConditionInspector.ComparisonText(item, type);
                parameter.tooltip = _canEditDetails ? $"{expression}\n{type} · 更换参数" : expression;
                if (stored != null)
                {
                    stored.tooltip = stored.text = expression;
                }
            }

            var values = new VisualElement();
            values.AddToClassList("fsm-target");
            values.SetEnabled(_canEditDetails);
            cell.Add(values);
            bool focused = false;
            if (raw)
            {
                values.RegisterCallback<FocusInEvent>(_ => focused = true);
                values.RegisterCallback<FocusOutEvent>(_ => focused = false);
            }

            void Changed()
            {
                RefreshComparison();
                _detailVersion.Dirty = EditorUtility.GetDirtyCount(controller);
                if (raw && !FsmConditionInspector.NeedsRawValue(type, item))
                {
                    cell.schedule.Execute(() =>
                    {
                        if (CanWrite() && !FsmConditionInspector.NeedsRawValue(type, item))
                        {
                            restoreTypedRow(focused);
                        }
                    });
                }
            }

            switch (raw ? ParameterType.Float : type)
            {
                case ParameterType.Bool:
                    var yes = new Button { name = "fsm-condition-true", text = "True", tooltip = "目标为真" };
                    var no = new Button { name = "fsm-condition-false", text = "False", tooltip = "目标为假" };
                    values.Add(yes);
                    values.Add(no);
                    SelectTarget(item.targetValue == 1);
                    yes.clicked += () => SetBool(true);
                    no.clicked += () => SetBool(false);
                    break;

                    void SetBool(bool value)
                    {
                        SetValue(value ? 1 : 0);
                        SelectTarget(item.targetValue == 1);
                    }

                    void SelectTarget(bool value)
                    {
                        yes.EnableInClassList("fsm-active", value);
                        no.EnableInClassList("fsm-active", !value);
                    }
                case ParameterType.Int:
                case ParameterType.Float:
                    var comparisons = new YLEditorMenu.SelectField<CompareType>(null,
                        FsmConditionInspector.Comparisons(raw ? ParameterType.Int : type), item.compareType,
                        FsmConditionInspector.GetComparisonLabel)
                    {
                        name = "fsm-condition-compare",
                        tooltip = "更换比较符"
                    };
                    values.Add(comparisons);
                    comparisons.RegisterValueChangedCallback(evt =>
                    {
                        if (CanWrite())
                        {
                            FsmConditionFactory.SetComparison(controller, item, evt.newValue, refreshDetails: false);
                            Changed();
                        }
                    });
                    if (!raw && type == ParameterType.Int)
                    {
                        var number = new IntegerField { name = "fsm-condition-value", isDelayed = true, tooltip = "目标值 · Enter 确认" };
                        YLEditorForm.AddField(values, number, (int)item.targetValue, value => SetValue(value));
                    }
                    else
                    {
                        FloatField number = type == ParameterType.Float ? new FsmFloatField() : new FloatField();
                        number.name = "fsm-condition-value";
                        number.tooltip = "目标值 · Enter 确认";
                        number.isDelayed = true;
                        YLEditorForm.AddField(values, number, item.targetValue, SetValue);
                    }
                    break;
                case ParameterType.Trigger:
                    values.tooltip = _triggerConditionLabel.tooltip;
                    values.Add(new FsmGraphIcon(FsmGlyph.Trigger, 15));
                    values.Add(new Label(_triggerConditionLabel.text));
                    break;
                default:
                    values.Add(new Label("参数类型无效"));
                    break;
            }
        }
    }
}
