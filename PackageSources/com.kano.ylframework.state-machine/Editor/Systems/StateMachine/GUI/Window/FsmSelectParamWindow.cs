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
    /// <summary>为单个过渡条件选择配置参数的可搜索弹窗。</summary>
    public class FsmSelectParamWindow : PopupWindowContent
    {
        private readonly float _width;
        private readonly FsmConditionData _condition;
        private readonly RuntimeFsmController _controller;
        private readonly List<(FsmParameterData Parameter, string Name, ParameterType Type, string Issue)> _rows = new();
        private bool _closed;

        internal Func<bool> MayApply
        {
            private get; set;
        }

        internal Action<FsmParameterData> AddSelected
        {
            private get; set;
        }

        /// <summary>绑定待修改条件与参数来源配置。</summary>
        /// <param name="width">弹窗宽度。</param>
        /// <param name="condition">待选择参数的条件。</param>
        /// <param name="controller">提供参数列表并承载 Undo 的配置。</param>
        public FsmSelectParamWindow(float width, FsmConditionData condition, RuntimeFsmController controller)
        {
            _width = width;
            _condition = condition;
            _controller = controller;
        }

        /// <summary>使用指定宽度及固定高度布局参数弹窗。</summary>
        /// <returns>弹窗尺寸。</returns>
        public override Vector2 GetWindowSize() => new Vector2(_width, 240);

        /// <summary>打开时建立搜索和候选列表，按名称和参数类型过滤。</summary>
        public override void OnOpen()
        {
            base.OnOpen();
            BuildContent(editorWindow.rootVisualElement);
        }

        internal void BuildContent(VisualElement root)
        {
            _closed = false;
            var source = EditorWindow.focusedWindow;
            string original = _condition?.parameterName;
            FsmParameterData current = null;
            var list = new ListView
            {
                itemsSource = _rows,
                fixedItemHeight = 32,
                makeItem = () => new CandidateRow(),
                bindItem = (item, index) =>
                {
                    var row = _rows[index];
                    ((CandidateRow)item).Bind(row.Name, row.Type, row.Parameter == current, row.Issue);
                }
            };
            var empty = new Label("没有匹配的参数");
            empty.AddToClassList("yl-empty-copy");
            empty.style.alignSelf = Align.Center;
            var issue = new Label { name = "fsm-param-issue" };
            issue.AddToClassList("yl-warning");
            issue.style.whiteSpace = WhiteSpace.Normal;
            string query = "";
            var picker = YLEditorPicker.Add(root, "fsm-param-picker", "搜索参数名或类型", list,
                Filter, Choose, Close, index => _rows[index].Issue == null);
            if (picker == null)
            {
                return;
            }
            picker.Add(empty);
            picker.Add(issue);
            Filter("");

            void Filter(string text)
            {
                query = text?.Trim() ?? "";
                YLEditorForm.SetIssue(issue, null);
                _rows.Clear();
                current = StateMachineEditorTools.UniqueParameter(_controller, _condition?.parameterName);
                if (_controller && _controller.parameters != null)
                {
                    var duplicates = YLEditorPicker.DuplicateNames(_controller.parameters.Select(item => item?.name));
                    foreach (var parameter in _controller.parameters)
                    {
                        if (parameter == null)
                        {
                            continue;
                        }
                        if (query.Length == 0 ||
                            parameter.name?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            MatchesType(parameter.parameterType, query))
                        {
                            string reason = YLEditorPicker.CandidateIssue(parameter.name,
                                Enum.IsDefined(typeof(ParameterType), parameter.parameterType), duplicates);
                            _rows.Add((parameter, parameter.name, parameter.parameterType, reason));
                        }
                    }
                }
                list.RefreshItems();
                bool hasMatches = _rows.Count > 0;
                list.style.display = hasMatches ? DisplayStyle.Flex : DisplayStyle.None;
                empty.text = hasMatches ? "请先在参数页修复名称或类型" :
                    query.Length > 0 ? "没有匹配的参数" : "请先在参数页新建参数";
                empty.style.display = _rows.Exists(row => row.Issue == null) ? DisplayStyle.None : DisplayStyle.Flex;
            }

            void Choose(int index)
            {
                if (_closed)
                {
                    return;
                }
                if (!CanApply(original))
                {
                    Close();
                    if (source)
                    {
                        source.ShowNotification(new GUIContent("条件已变化，请重新选择。"));
                    }
                    return;
                }
                if (index >= 0 && index < _rows.Count)
                {
                    var selected = _rows[index];
                    if (selected.Parameter.parameterType == selected.Type &&
                        StateMachineEditorTools.UniqueParameter(_controller, selected.Name) == selected.Parameter)
                    {
                        if (_condition == null)
                        {
                            AddSelected(selected.Parameter);
                        }
                        else
                        {
                            Assign(_controller, _condition, selected.Parameter);
                        }
                        Close();
                        return;
                    }
                }
                list.SetSelectionWithoutNotify(Array.Empty<int>());
                Filter(query);
                YLEditorForm.SetIssue(issue, "参数已变化，请重新核对。");
            }
        }

        private bool CanApply(string original)
        {
            if (!_controller || EditorApplication.isPlayingOrWillChangePlaymode || MayApply?.Invoke() == false)
            {
                return false;
            }
            // 新增前还没有可校验的条件，由调用方核对目标过渡与条件组。
            if (_condition == null)
            {
                return AddSelected != null && MayApply != null;
            }
            return _condition.parameterName == original && OwnsCondition(_controller, _condition);
        }

        private static bool MatchesType(ParameterType type, string search)
        {
            string words = type switch
            {
                ParameterType.Bool => "Bool 布尔 真假",
                ParameterType.Int => "Int 整数 整型",
                ParameterType.Float => "Float 浮点 小数",
                ParameterType.Trigger => "Trigger 触发器",
                _ => type.ToString()
            };
            return words.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private sealed class CandidateRow : VisualElement
        {
            private readonly FsmGraphIcon _icon = new(FsmGlyph.Bool, 15);
            private readonly Label _name = new() { name = "fsm-candidate-name", enableRichText = false };
            private readonly Label _type = new() { name = "fsm-candidate-type" };
            private readonly YLEditorIcon _current = YLEditorPicker.CreateCurrentMark("fsm-candidate-current");

            internal CandidateRow()
            {
                style.flexDirection = FlexDirection.Row;
                style.alignItems = Align.Center;
                style.paddingLeft = 8;
                style.paddingRight = 6;
                _icon.AddToClassList("yl-muted");
                _name.style.flexGrow = 1;
                _name.style.minWidth = 0;
                _name.style.marginLeft = 6;
                _name.style.overflow = Overflow.Hidden;
                _name.style.whiteSpace = WhiteSpace.NoWrap;
                _name.style.textOverflow = TextOverflow.Ellipsis;
                _name.style.unityTextOverflowPosition = TextOverflowPosition.Middle;
                _type.AddToClassList("yl-muted");
                _type.style.fontSize = 12;
                _type.style.flexShrink = 0;
                _name.displayTooltipWhenElided = false;
                Add(_icon);
                Add(_name);
                Add(_type);
                Add(_current);
            }

            internal void Bind(string parameterName, ParameterType type, bool isCurrent, string issue)
            {
                SetEnabled(issue == null);
                _icon.visible = Enum.IsDefined(typeof(ParameterType), type);
                _icon.SetGlyph(FsmGraphIcon.ParameterKind(type));
                _name.text = string.IsNullOrWhiteSpace(parameterName) ? "未命名" : parameterName;
                _type.text = issue == null ? type.ToString() : $"{type} · {issue}";
                YLEditorPicker.SetCurrentMark(_current, isCurrent);
                tooltip = (isCurrent ? "当前绑定 · " : "") + $"{_name.text} · {_type.text}";
            }
        }

        private static bool OwnsCondition(RuntimeFsmController controller, FsmConditionData condition) =>
            controller && !EditorApplication.isPlayingOrWillChangePlaymode &&
            controller.transitions?.Exists(transition => transition != null &&
                (transition.conditions?.Contains(condition) == true ||
                    transition.groupConditions?.Exists(group => group?.conditions?.Contains(condition) == true) == true)) == true;

        // 旧公开树也要按实时列表核对名称、引用和归属，不信任可能过期的名称缓存。
        internal static void Assign(RuntimeFsmController controller, FsmConditionData condition,
            string name, FsmParameterData expected = null)
        {
            if (condition == null || !OwnsCondition(controller, condition))
            {
                return;
            }
            var selected = StateMachineEditorTools.UniqueParameter(controller, name);
            if (selected != null && (expected == null || selected == expected))
            {
                Assign(controller, condition, selected);
            }
        }

        private static void Assign(RuntimeFsmController controller, FsmConditionData condition, FsmParameterData parameter)
        {
            if (parameter.name == condition.parameterName)
            {
                return;
            }

            Undo.RecordObject(controller, "修改状态机条件参数");
            FsmConditionFactory.BindParameter(condition, parameter);
            controller.Save();
        }

        private void Close()
        {
            _closed = true;
            if (editorWindow)
            {
                editorWindow.Close();
            }
        }

        /// <summary>关闭时停止接受本次候选提交，保留调用方拥有的配置和条件。</summary>
        public override void OnClose()
        {
            _closed = true;
            _rows.Clear();
            base.OnClose();
        }

        /// <summary>内容通过 UI Toolkit 挂载，保留已有派生类的绘制入口。</summary>
        /// <param name="rect">宿主提供的内容区域。</param>
        public override void OnGUI(Rect rect)
        {
        }
    }
}
