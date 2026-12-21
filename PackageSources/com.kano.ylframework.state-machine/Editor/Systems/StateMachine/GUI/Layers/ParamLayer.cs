using System;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>显示配置参数和运行副本的实时值。</summary>
    internal sealed class ParamLayer : GraphLayer
    {
        private const float Spacing = 8;
        private const string NameField = "YL.Fsm.ParameterName";

        private RuntimeFsmController _controller;
        private ReorderableList _parameters;
        private Vector2 _scroll;
        private bool _canEdit;
        private bool _isRuntime;
        private FsmParameterData _renaming;
        private string _nameBeforeEdit;
        private string _nameDraft;
        private int _nameControlId;
        private bool _shouldClearNameFocus;

        public ParamLayer(EditorWindow editorWindow) : base(editorWindow)
        {
        }

        public override void OnGUI(Rect rect)
        {
            base.OnGUI(rect);
            var controller = Context.Instance.RuntimeFsmController;
            bool canEdit = controller && !EditorApplication.isPlayingOrWillChangePlaymode;
            _isRuntime = FsmEditorWindow.IsRuntimePreview(controller);
            if (controller != _controller || _canEdit != canEdit ||
                (controller && !ReferenceEquals(_parameters?.list, controller.parameters)))
            {
                Bind(controller, canEdit);
            }

            ClearNameFocus();
            var evt = Event.current;
            bool clickInPanel = evt.type == EventType.MouseDown && evt.button == 0 &&
                rect.Contains(evt.mousePosition);
            rect.x += Spacing;
            rect.width = Mathf.Max(0, rect.width - Spacing * 2);
            using var area = new GUILayout.AreaScope(rect);
            using var scroll = new EditorGUILayout.ScrollViewScope(_scroll);
            _scroll = scroll.scrollPosition;
            GUILayout.Space(8);

            if (!_controller)
            {
                EditorGUILayout.HelpBox("选择控制器后可查看参数。", MessageType.Info);
                return;
            }

            if (_parameters == null)
            {
                EditorGUILayout.HelpBox("当前配置缺少参数列表。", MessageType.Error);
                return;
            }

            var listRect = GUILayoutUtility.GetRect(0f, _parameters.GetHeight(), GUILayout.ExpandWidth(true));
            if (clickInPanel && evt.type == EventType.MouseDown && !listRect.Contains(evt.mousePosition))
            {
                ClearSelection();
                GUIUtility.keyboardControl = 0;
                EditorGUIUtility.editingTextField = false;
                ClearNameFocus();
                evt.Use();
            }

            _parameters.DoList(listRect);
            int index = _parameters.index;
            if (_renaming != null && (!_parameters.IsSelected(index) || index < 0 || index >= _parameters.list.Count ||
                !ReferenceEquals(_parameters.list[index], _renaming)))
            {
                CommitNameEdit();
                ClearNameFocus();
            }
        }

        internal void ClearSelection()
        {
            CommitNameEdit();
            _parameters?.ClearSelection();
        }

        internal void CommitNameEdit()
        {
            var parameter = _renaming;
            if (parameter == null)
            {
                return;
            }

            var controller = _controller;
            string before = _nameBeforeEdit;
            string draft = _nameDraft;
            CancelNameEdit();

            if (_canEdit && controller && !EditorApplication.isPlayingOrWillChangePlaymode &&
                controller.parameters != null &&
                ReferenceEquals(_parameters?.list, controller.parameters) &&
                controller.parameters.Contains(parameter) && parameter.name == before && draft != before)
            {
                FsmParameterFactory.RenameParameter(controller, parameter, draft);
            }
        }

        internal void CancelNameEdit()
        {
            _renaming = null;
            _nameBeforeEdit = null;
            _nameDraft = null;
            _shouldClearNameFocus = _nameControlId != 0;
        }

        private void Bind(RuntimeFsmController controller, bool canEdit)
        {
            CancelNameEdit();
            _controller = controller;
            _canEdit = canEdit;
            _scroll = Vector2.zero;
            _parameters = null;
            if (!_controller || _controller.parameters == null)
            {
                return;
            }

            _parameters = new ReorderableList(_controller.parameters, typeof(FsmParameterData),
                draggable: canEdit, displayHeader: true, displayAddButton: true, displayRemoveButton: true);
            _parameters.drawHeaderCallback = DrawHeader;
            _parameters.drawElementCallback = DrawParameter;
            _parameters.onCanAddCallback = _ => _canEdit;
            _parameters.onAddDropdownCallback = (anchor, _) => CreateAddMenu(_controller).DropDown(anchor);
            _parameters.onCanRemoveCallback = CanRemoveParameter;
            _parameters.onRemoveCallback = RemoveParameter;
            _parameters.onReorderCallback = _ => _controller.Save();
        }

        private bool CanRemoveParameter(ReorderableList list)
        {
            // Unity 的 index 在没有选中项时会回退到最后一行。
            int index = list.index;
            return _canEdit && _controller && ReferenceEquals(list.list, _controller.parameters) &&
                index >= 0 && index < list.count && list.IsSelected(index);
        }

        private void RemoveParameter(ReorderableList list)
        {
            if (!CanRemoveParameter(list))
            {
                return;
            }

            int count = list.count;
            FsmParameterFactory.RemoveParameter(_controller, list.index);
            if (list.count < count)
            {
                list.ClearSelection();
                GUIUtility.keyboardControl = 0;
                EditorGUIUtility.editingTextField = false;
            }
        }

        private static GenericMenu CreateAddMenu(RuntimeFsmController controller)
        {
            var menu = new GenericMenu();
            foreach (ParameterType type in Enum.GetValues(typeof(ParameterType)))
            {
                menu.AddItem(new GUIContent(type.ToString()), false, () =>
                {
                    if (controller && controller == Context.Instance.RuntimeFsmController &&
                        !EditorApplication.isPlayingOrWillChangePlaymode)
                    {
                        FsmParameterFactory.CreateParameter(controller, type);
                    }
                });
            }

            return menu;
        }

        private void DrawHeader(Rect rect)
        {
            rect.xMin += _canEdit ? 16 : 0;
            GetColumns(rect, out var name, out var type, out var value);
            GUI.Label(name, "名称", EditorStyles.miniLabel);
            GUI.Label(type, "类型", EditorStyles.miniLabel);
            GUI.Label(value, _isRuntime ? "实时值" : "默认值", EditorStyles.miniLabel);
        }

        private void DrawParameter(Rect rect, int index, bool isActive, bool _)
        {
            if (index < 0 || index >= _controller.parameters.Count || _controller.parameters[index] == null)
            {
                return;
            }

            var parameter = _controller.parameters[index];
            rect.height = EditorGUIUtility.singleLineHeight;
            rect.y += 1;
            GetColumns(rect, out var name, out var type, out var value);
            if (_canEdit)
            {
                DrawName(name, parameter, index, isActive);
            }
            else
            {
                GUI.Label(name, StateStyles.FitLabel(parameter.name, EditorStyles.label, name.width));
            }

            GUI.Label(type, parameter.parameterType.ToString(), EditorStyles.miniLabel);

            using var disabled = new EditorGUI.DisabledScope(!_canEdit && !_isRuntime);
            float previous = parameter.Value;
            EditorGUI.BeginChangeCheck();
            float next = DrawValue(value, parameter.parameterType, previous);
            if (EditorGUI.EndChangeCheck() && next != previous)
            {
                if (_canEdit)
                {
                    Undo.RecordObject(_controller, "修改状态机参数");
                }

                // 运行预览只改所选克隆的当前值，触发该层条件检查，不向其他层广播或写回源资产。
                parameter.Value = next;
                if (_canEdit)
                {
                    _controller.Save();
                }
            }
        }

        private void DrawName(Rect rect, FsmParameterData parameter, int index, bool isActive)
        {
            var evt = Event.current;
            if (ReferenceEquals(_renaming, parameter))
            {
                if (!GUI.enabled || parameter.name != _nameBeforeEdit)
                {
                    CancelNameEdit();
                }
                else if (GUIUtility.keyboardControl != _nameControlId ||
                    (evt.rawType == EventType.MouseDown && !rect.Contains(evt.mousePosition)))
                {
                    CommitNameEdit();
                }
                else if (evt.type == EventType.KeyDown)
                {
                    if (evt.keyCode == KeyCode.Escape)
                    {
                        CancelNameEdit();
                        evt.Use();
                    }
                    else if (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter)
                    {
                        CommitNameEdit();
                        evt.Use();
                    }
                }

                ClearNameFocus();
            }

            bool startsRename = GUI.enabled && !ReferenceEquals(_renaming, parameter) &&
                evt.type == EventType.MouseDown && evt.button == 0 && evt.clickCount == 2 &&
                rect.Contains(evt.mousePosition);
            if (startsRename)
            {
                CommitNameEdit();
                ClearNameFocus();
                _parameters.index = index;
                _renaming = parameter;
                _nameBeforeEdit = parameter.name;
                _nameDraft = parameter.name;
            }

            if (!ReferenceEquals(_renaming, parameter))
            {
                string tooltip = parameter.name;
                if (isActive)
                {
                    EditorGUIUtility.AddCursorRect(rect, MouseCursor.Text);
                    tooltip += "\n双击重命名";
                }

                GUI.Label(rect, StateStyles.FitLabel(parameter.name, EditorStyles.label, rect.width, tooltip));
                return;
            }

            GUI.SetNextControlName(NameField);
            // 列表选择可能先移除输入框，草稿要在输入时保留。
            _nameDraft = EditorGUI.TextField(rect, _nameDraft);
            if (GUI.GetNameOfFocusedControl() == NameField)
            {
                _nameControlId = GUIUtility.keyboardControl;
            }
        }

        private void ClearNameFocus()
        {
            if (!_shouldClearNameFocus)
            {
                return;
            }

            if (GUIUtility.keyboardControl == _nameControlId)
            {
                GUI.FocusControl(null);
                EditorGUIUtility.editingTextField = false;
            }

            _nameControlId = 0;
            _shouldClearNameFocus = false;
        }

        private static void GetColumns(Rect rect, out Rect name, out Rect type, out Rect value)
        {
            float valueWidth = Mathf.Clamp(rect.width * 0.27f, 48, 72);
            const float TypeWidth = 44;
            const float Gap = 5;
            name = new Rect(rect.x, rect.y, Mathf.Max(20, rect.width - valueWidth - TypeWidth - Gap * 2), rect.height);
            type = new Rect(name.xMax + Gap, rect.y, TypeWidth, rect.height);
            value = new Rect(type.xMax + Gap, rect.y, valueWidth, rect.height);
        }

        private static float DrawValue(Rect rect, ParameterType type, float value) => type switch
        {
            ParameterType.Float => EditorGUI.FloatField(rect, value),
            ParameterType.Int => EditorGUI.IntField(rect, (int)value),
            ParameterType.Bool => EditorGUI.Toggle(rect, value == 1) ? 1 : 0,
            ParameterType.Trigger => EditorGUI.Toggle(rect, value == 1,
                StateStyles.Named("Radio", EditorStyles.radioButton)) ? 1 : 0,
            _ => value
        };
    }
}
