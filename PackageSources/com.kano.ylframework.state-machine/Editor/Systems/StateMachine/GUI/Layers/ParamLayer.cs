using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>参数编辑和运行预览。面板只保留当前绑定行和正在编辑的名称。</summary>
    internal sealed class ParamLayer : IDisposable
    {
        private readonly Button _add = new() { name = "fsm-parameter-add", text = "添加参数" };
        private readonly Button _remove = new() { name = "fsm-parameter-remove", text = "删除" };
        private readonly Label _empty = new() { name = "fsm-parameter-empty" };
        private readonly Label _valueHeader = new() { name = "fsm-parameter-value-header", text = "默认值" };
        private readonly HashSet<Row> _visible = new();
        private readonly ListView _parameters = new()
        {
            name = "fsm-parameter-list",
            fixedItemHeight = 38,
            selectionType = SelectionType.Single
        };

        private RuntimeFsmController _controller;
        private YLEditorEntries<FsmParameterData> _entries;
        private bool _canEdit;
        private bool _isRuntime;
        private Row _renaming;
        private string _nameBeforeEdit;
        private List<FsmParameterData> _editedList;

        internal VisualElement Root { get; } = new() { name = "fsm-parameter-panel" };

        internal ParamLayer()
        {
            Root.style.flexGrow = 1;
            Root.style.minHeight = 0;
            var toolbar = new VisualElement { name = "fsm-parameter-toolbar" };
            toolbar.AddToClassList("yl-topbar");
            YLEditorIcon.Dropdown(_add);
            YLEditorMenu.BindTrigger(_add);
            _add.clicked += ShowAddMenu;
            _remove.clicked += RemoveParameter;
            _remove.style.marginLeft = StyleKeyword.Auto;
            toolbar.Add(_add);
            toolbar.Add(_remove);
            Root.Add(toolbar);

            var header = new VisualElement { name = "fsm-parameter-header" };
            AddColumns(header, new Label("参数"), new Label("类型"), _valueHeader);
            _valueHeader.style.unityTextAlign = TextAnchor.MiddleRight;
            Root.Add(header);
            _empty.AddToClassList("yl-empty-copy");
            _empty.style.marginLeft = 10;
            _empty.style.marginTop = 12;
            Root.Add(_empty);
            _parameters.style.flexGrow = 1;
            _parameters.style.minHeight = 0;
            _parameters.makeItem = () => new Row(this);
            _parameters.bindItem = (item, index) =>
            {
                var row = (Row)item;
                _visible.Add(row);
                row.Bind(index);
            };
            _parameters.unbindItem = (item, _) =>
            {
                var row = (Row)item;
                _visible.Remove(row);
                if (_renaming == row)
                {
                    CommitNameEdit();
                }
                row.Unbind();
            };
            _parameters.selectionChanged += _ =>
            {
                if (_renaming != null && _renaming.Index != _parameters.selectedIndex)
                {
                    CommitNameEdit();
                }
                UpdateRemove();
            };
            Root.Add(_parameters);
            Refresh(true);
        }

        private static void AddColumns(VisualElement row, VisualElement name, VisualElement type, VisualElement value)
        {
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingLeft = 6;
            row.style.paddingRight = 6;
            name.style.flexGrow = 1;
            name.style.flexBasis = 0;
            name.style.minWidth = 0;
            type.style.width = 48;
            type.style.flexShrink = 0;
            value.style.width = 76;
            value.style.flexShrink = 0;
            row.Add(name);
            row.Add(type);
            row.Add(value);
        }

        internal void Refresh(bool force)
        {
            var controller = Context.Instance.RuntimeFsmController;
            bool canEdit = controller && !EditorApplication.isPlayingOrWillChangePlaymode;
            bool runtime = FsmEditorWindow.IsRuntimePreview(controller);
            if (!ReferenceEquals(_controller, controller) || canEdit != _canEdit || runtime != _isRuntime ||
                (_entries != null) != (controller && controller.parameters != null))
            {
                CancelNameEdit();
                _entries?.Dispose();
                _entries = null;
                _parameters.ClearSelection();
                _parameters.itemsSource = null;
                _controller = controller;
                _canEdit = canEdit;
                _isRuntime = runtime;
                if (controller && controller.parameters != null)
                {
                    _entries = new YLEditorEntries<FsmParameterData>(_parameters, controller,
                        () => controller.parameters, () => CanEdit(controller) && _renaming == null);
                    _entries.Reordered += UpdateRemove;
                }
                _valueHeader.text = runtime ? "实时值" : "默认值";
                _parameters.Q<ScrollView>().scrollOffset = Vector2.zero;
                force = true;
            }

            if (_entries != null && (force || !_entries.IsCurrent()))
            {
                CancelNameEdit();
                _entries.Refresh();
                force = true;
            }
            if (force)
            {
                bool empty = _entries == null || controller.parameters.Count == 0;
                _empty.text = !controller ? "选择控制器后可查看参数。" :
                    _entries == null ? "当前配置缺少参数列表。" :
                    canEdit ? "暂无参数。点击「添加参数」选择类型。" : "暂无参数";
                _empty.style.display = empty ? DisplayStyle.Flex : DisplayStyle.None;
                _parameters.style.display = empty ? DisplayStyle.None : DisplayStyle.Flex;
                _add.SetEnabled(canEdit && _entries != null);
                _add.tooltip = canEdit ? "按类型添加参数" : "仅可在编辑模式下修改参数定义";
                UpdateRemove();
            }
            foreach (var row in _visible)
            {
                row.Refresh();
            }
        }

        private bool CanEdit(RuntimeFsmController target) => _canEdit && target && target == _controller &&
            target == Context.Instance.RuntimeFsmController && !EditorApplication.isPlayingOrWillChangePlaymode &&
            _entries?.IsCurrent() == true;

        private void ShowAddMenu()
        {
            CommitNameEdit();
            var owner = _controller;
            if (!CanEdit(owner))
            {
                return;
            }
            var menu = new YLEditorMenu();
            foreach (ParameterType type in Enum.GetValues(typeof(ParameterType)))
            {
                menu.Add(type.ToString(), () => AddParameter(owner, type));
            }
            menu.Open(_add);
        }

        private void AddParameter(RuntimeFsmController owner, ParameterType type)
        {
            if (!CanEdit(owner))
            {
                return;
            }
            var created = FsmParameterFactory.CreateParameter(owner, type);
            Refresh(true);
            Select(created);
            // 首次添加时列表刚从空态切回，等待虚拟行完成布局后再将焦点交给名称。
            _parameters.schedule.Execute(() =>
            {
                if (!CanEdit(owner) || Selected != created || _renaming != null)
                {
                    return;
                }
                foreach (var row in _visible)
                {
                    if (row.Parameter == created)
                    {
                        BeginRename(row);
                        return;
                    }
                }
            });
        }

        private void UpdateRemove()
        {
            int index = _parameters.selectedIndex;
            bool selected = CanEdit(_controller) && index >= 0 && index < _controller.parameters.Count &&
                _controller.parameters[index] != null;
            _remove.SetEnabled(selected);
            _remove.tooltip = selected ? "删除选中的参数" :
                _canEdit ? "先选中要删除的参数" : "仅可在编辑模式下修改参数定义";
        }

        private void RemoveParameter()
        {
            CommitNameEdit();
            int index = _parameters.selectedIndex;
            if (!CanEdit(_controller) || index < 0 || index >= _controller.parameters.Count ||
                _controller.parameters[index] == null)
            {
                return;
            }
            int count = _controller.parameters.Count;
            FsmParameterFactory.RemoveParameter(_controller, index);
            if (_controller.parameters.Count != count)
            {
                ClearSelection();
                Refresh(true);
            }
        }

        // YLEditorEntries 的可见项是源槽位，不能直接把 selectedItem 当作参数引用。
        internal FsmParameterData Selected => _parameters.selectedItem is int slot && _entries?.IsCurrent() == true &&
            slot >= 0 && slot < _controller.parameters.Count ? _controller.parameters[slot] : null;

        internal void ShowRelatedLinks(bool visible)
        {
            // 少量参数时让关联过渡紧跟列表，行数多时仍由 ListView 在剩余空间内滚动。
            Root.style.flexGrow = visible ? 0 : 1;
            _parameters.style.flexBasis = visible
                ? new StyleLength(_parameters.fixedItemHeight * _parameters.itemsSource.Count + 2)
                : new StyleLength(StyleKeyword.Auto);
        }

        internal void Select(FsmParameterData parameter)
        {
            int index = _controller ? _controller.parameters?.IndexOf(parameter) ?? -1 : -1;
            if (index >= 0 && _entries?.IsCurrent() == true)
            {
                _parameters.selectedIndex = index;
                _parameters.ScrollToItem(index);
                _parameters.Focus();
            }
        }

        internal void ClearSelection()
        {
            CommitNameEdit();
            _parameters.ClearSelection();
            UpdateRemove();
        }

        private void BeginRename(Row row)
        {
            CommitNameEdit();
            if (row.Parameter == null || !CanEdit(_controller))
            {
                return;
            }
            _parameters.selectedIndex = row.Index;
            _editedList = _controller.parameters;
            _nameBeforeEdit = row.Parameter.name;
            _renaming = row;
            row.EditName(_nameBeforeEdit);
        }

        internal void CommitNameEdit()
        {
            if (_renaming == null)
            {
                return;
            }
            var row = _renaming;
            var parameter = row.Parameter;
            var editedList = _editedList;
            string original = _nameBeforeEdit;
            string draft = row.NameField.value;
            CancelNameEdit();
            // 切换宿主会先改变全局上下文。草稿只可提交给发起编辑时的原控制器与原列表。
            if (_canEdit && _controller && !EditorApplication.isPlayingOrWillChangePlaymode &&
                parameter != null && parameter.name == original && draft != original &&
                ReferenceEquals(_controller.parameters, editedList) && editedList.Contains(parameter))
            {
                FsmParameterFactory.RenameParameter(_controller, parameter, draft);
                row.Refresh();
            }
        }

        internal void CancelNameEdit()
        {
            var row = _renaming;
            _renaming = null;
            _nameBeforeEdit = null;
            _editedList = null;
            row?.EndEdit();
        }

        private void ChangeValue(Row row, float next)
        {
            var parameter = row.Parameter;
            var owner = _controller;
            if (parameter == null || parameter.Value == next || !owner ||
                owner != Context.Instance.RuntimeFsmController || _entries?.IsCurrent() != true ||
                row.Index < 0 || owner.parameters[row.Index] != parameter)
            {
                return;
            }

            if (CanEdit(owner))
            {
                Undo.RecordObject(owner, "修改状态机参数");
                parameter.Value = next;
                owner.Save();
            }
            else
            {
                ChangeLiveValue(owner, parameter, next);
            }
        }

        // 快捷开关与参数表共用克隆校验，值变化只通知所属层，不经宿主广播。
        internal void ChangeLiveValue(RuntimeFsmController owner, FsmParameterData parameter, float next)
        {
            if (_isRuntime && owner && owner == _controller && owner == Context.Instance.RuntimeFsmController &&
                FsmEditorWindow.IsRuntimePreview(owner) && _entries?.IsCurrent() == true &&
                parameter != null && owner.parameters.Contains(parameter) && parameter.Value != next)
            {
                parameter.Value = next;
            }
        }

        public void Dispose()
        {
            CancelNameEdit();
            _entries?.Dispose();
            _entries = null;
            _parameters.itemsSource = null;
            _controller = null;
            _visible.Clear();
        }

        private sealed class Row : VisualElement
        {
            private readonly ParamLayer _layer;
            private readonly FsmGraphIcon _icon = new(FsmGraphIcon.ParameterKind(ParameterType.Float), 15)
            {
                name = "fsm-parameter-icon"
            };
            private readonly Label _name = new() { name = "fsm-parameter-name", enableRichText = false };
            private readonly Label _type = new() { name = "fsm-parameter-type" };
            private readonly VisualElement _value = new();
            private readonly FsmFloatField _float = new() { name = "fsm-parameter-value", isDelayed = true };
            private readonly IntegerField _int = new() { name = "fsm-parameter-value", isDelayed = true };
            private readonly Toggle _toggle = new() { name = "fsm-parameter-value" };
            private readonly Label _idle = new("—")
            {
                name = "fsm-parameter-value",
                tooltip = "在运行预览中点击「触发」置位。"
            };
            private readonly Button _trigger = new() { name = "fsm-parameter-value" };
            private ParameterType? _kind;
            private bool _editingValue;

            internal TextField NameField { get; } = new() { name = "fsm-parameter-rename" };
            internal FsmParameterData Parameter
            {
                get; private set;
            }
            internal int Index { get; private set; } = -1;

            internal Row(ParamLayer layer)
            {
                _layer = layer;
                AddToClassList("fsm-parameter-row");
                _icon.style.marginRight = 5;
                _name.style.flexGrow = 1;
                _name.style.flexBasis = 0;
                _name.style.minWidth = 0;
                NameField.style.flexGrow = 1;
                NameField.style.flexBasis = 0;
                NameField.style.minWidth = 0;
                _name.style.overflow = Overflow.Hidden;
                _name.style.whiteSpace = WhiteSpace.NoWrap;
                _name.style.textOverflow = TextOverflow.Ellipsis;
                YLEditorInteraction.ShowClippedText(_name, _name);
                _name.RegisterCallback<ClickEvent>(evt =>
                {
                    if (evt.button == 0 && evt.clickCount == 2)
                    {
                        layer.BeginRename(this);
                    }
                });
                NameField.RegisterCallback<FocusOutEvent>(_ =>
                {
                    if (layer._renaming == this)
                    {
                        layer.CommitNameEdit();
                    }
                });
                NameField.RegisterCallback<KeyDownEvent>(evt =>
                {
                    if (!string.IsNullOrEmpty(Input.compositionString))
                    {
                        return;
                    }
                    if (evt.keyCode == KeyCode.Escape)
                    {
                        layer.CancelNameEdit();
                    }
                    else if (evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
                    {
                        layer.CommitNameEdit();
                    }
                    else
                    {
                        return;
                    }
                    evt.StopImmediatePropagation();
                    layer._parameters.Focus();
                }, TrickleDown.TrickleDown);
                // ListView 对外报告的是列表焦点。直接跟踪值单元的输入，防止运行层轮询覆盖草稿。
                _value.RegisterCallback<FocusInEvent>(_ => _editingValue = true);
                _value.RegisterCallback<FocusOutEvent>(_ => _editingValue = false);
                _float.RegisterValueChangedCallback(evt => layer.ChangeValue(this, evt.newValue));
                _int.RegisterValueChangedCallback(evt => layer.ChangeValue(this, evt.newValue));
                _toggle.AddToClassList("fsm-parameter-bool");
                _toggle.RegisterValueChangedCallback(evt =>
                {
                    if (_toggle.parent == _value)
                    {
                        layer.ChangeValue(this, evt.newValue ? 1 : 0);
                        Refresh();
                    }
                });
                _idle.AddToClassList("yl-muted");
                _idle.style.unityTextAlign = TextAnchor.MiddleRight;
                _trigger.tooltip = "只改变当前运行层的置位值，不清除已排队的触发。";
                _trigger.clicked += () =>
                {
                    if (Parameter?.parameterType == ParameterType.Trigger && _layer._isRuntime)
                    {
                        layer.ChangeValue(this, Parameter.Value == 1 ? 0 : 1);
                        Refresh();
                    }
                };
                var title = new VisualElement();
                title.style.flexDirection = FlexDirection.Row;
                title.style.alignItems = Align.Center;
                title.Add(_icon);
                title.Add(_name);
                title.Add(NameField);
                EndEdit();
                AddColumns(this, title, _type, _value);
                _type.AddToClassList("yl-muted");
            }

            internal void Bind(int index)
            {
                Index = index;
                Parameter = _layer._controller.parameters[index];
                _value.SetEnabled(_layer._canEdit || _layer._isRuntime);
                _name.tooltip = _layer._canEdit ? "双击重命名" : null;
                Refresh();
            }

            internal void Unbind()
            {
                Parameter = null;
                Index = -1;
                _kind = null;
                _editingValue = false;
                _value.Clear();
            }

            internal void EditName(string original)
            {
                _name.style.display = DisplayStyle.None;
                NameField.SetValueWithoutNotify(original);
                NameField.style.display = DisplayStyle.Flex;
                NameField.Focus();
                NameField.SelectAll();
            }

            internal void EndEdit()
            {
                _name.style.display = DisplayStyle.Flex;
                NameField.style.display = DisplayStyle.None;
            }

            internal void Refresh()
            {
                if (Parameter == null)
                {
                    _icon.style.display = DisplayStyle.None;
                    _name.text = "参数缺失";
                    _type.text = "";
                    _value.Clear();
                    return;
                }
                if (_layer._renaming == this && Parameter.name != _layer._nameBeforeEdit)
                {
                    _layer.CancelNameEdit();
                }
                _name.text = Parameter.name;
                var kind = Parameter.parameterType;
                // 兼容已保存的置位值，保留关闭入口。未置位的 Trigger 不提供默认值开关。
                VisualElement field = kind switch
                {
                    ParameterType.Int => _int,
                    ParameterType.Float => _float,
                    ParameterType.Trigger when _layer._isRuntime => _trigger,
                    ParameterType.Trigger when Parameter.Value == 0 => _idle,
                    ParameterType.Trigger when Parameter.Value != 1 => _float,
                    _ => _toggle
                };
                if (field.parent != _value)
                {
                    _value.Clear();
                    _value.Add(field);
                }
                if (_kind != kind)
                {
                    _kind = kind;
                    _icon.style.display = DisplayStyle.Flex;
                    _icon.SetGlyph(FsmGraphIcon.ParameterKind(kind));
                    _type.text = kind.ToString();
                }

                if (field == _toggle)
                {
                    bool isOn = Parameter.Value == 1;
                    if (_toggle.value != isOn)
                    {
                        _toggle.SetValueWithoutNotify(isOn);
                    }
                    _toggle.label = isOn ? "True" : "False";
                    return;
                }
                if (field == _trigger)
                {
                    bool fired = Parameter.Value == 1;
                    _trigger.text = fired ? "重置" : "触发";
                    _trigger.EnableInClassList("fsm-fired", fired);
                    return;
                }
                // 不在轮询中覆盖用户尚未提交的数字。
                if (_editingValue)
                {
                    return;
                }
                if (field == _float && _float.value != Parameter.Value)
                {
                    _float.SetValueWithoutNotify(Parameter.Value);
                }
                else if (field == _int && _int.value != (int)Parameter.Value)
                {
                    _int.SetValueWithoutNotify((int)Parameter.Value);
                }
            }
        }
    }
}
