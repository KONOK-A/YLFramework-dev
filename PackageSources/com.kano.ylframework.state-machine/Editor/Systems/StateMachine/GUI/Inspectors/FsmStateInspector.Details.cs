using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    public partial class FsmStateInspector
    {
        private VisualElement _detailRoot;
        private TextField _detailName;
        private Label _stateInfo;
        private Foldout _scripts;
        private Button _addScript;
        private List<(FsmStateScriptInfo Binding, string Guid, string ClassName)> _shownScripts;
        private int _detailVersion;
        private bool _canEditDetails;

        internal void BuildDetails(VisualElement parent, VisualElement heading = null)
        {
            var helper = target as FsmStateInspectorHelper;
            if (!HasState(helper))
            {
                parent.Add(new HelpBox("此状态已移除。", HelpBoxMessageType.Info));
                return;
            }

            bool inline = heading != null;
            if (!inline)
            {
                heading = new VisualElement();
                heading.AddToClassList("yl-card");
                parent.Add(heading);
            }
            var node = helper.node;
            var controller = helper.controller;
            var field = new TextField(inline ? null : "名称") { name = "fsm-state-name" };
            _detailName = field;
            heading.Add(field);
            _stateInfo = new Label { name = "fsm-state-info", enableRichText = false };
            heading.Add(_stateInfo);
            field.RegisterValueChangedCallback(evt =>
            {
                if (field != _detailName || !HasState(helper) || helper.controller != controller ||
                    helper.node != node || !CanEdit(node))
                {
                    return;
                }
                if (_renaming == null)
                {
                    BeginNameEdit(helper, node);
                }
                _nameDraft = evt.newValue;
            });
            field.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (field != _detailName || !string.IsNullOrEmpty(Input.compositionString))
                {
                    return;
                }
                switch (evt.keyCode)
                {
                    case KeyCode.Escape:
                        CancelNameEdit();
                        break;
                    case KeyCode.Return:
                    case KeyCode.KeypadEnter:
                        CommitNameEdit();
                        break;
                    default:
                        return;
                }
                evt.StopImmediatePropagation();
                field.Blur();
            }, TrickleDown.TrickleDown);
            field.RegisterCallback<FocusOutEvent>(_ =>
            {
                if (field == _detailName)
                {
                    CommitNameEdit();
                }
            });

            // 添加入口独立于折叠内容，收起列表后仍可添加。
            _detailRoot = new VisualElement { name = "fsm-state-script-section" };
            parent.Add(_detailRoot);
            _scripts = new Foldout { name = "fsm-state-scripts", value = _showScripts };
            _scripts.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == _scripts)
                {
                    _showScripts = evt.newValue;
                }
            });
            _detailRoot.Add(_scripts);
            var add = new Button
            {
                name = "fsm-state-add-script",
                text = "添加",
                tooltip = "添加状态脚本。脚本类须是带公共无参构造函数的具体 FsmState 类型。"
            };
            YLEditorIcon.Leading(add, "plus");
            _addScript = add;
            _detailRoot.Add(add);
            add.clicked += () =>
            {
                bool MayApply() => this && field == _detailName && add.panel != null && HasState(helper) &&
                    helper.controller == controller && helper.node == node && node.stateScripts != null && CanEdit(node);
                if (MayApply())
                {
                    _scripts.value = true;
                    ShowScriptPicker(add.worldBound, controller, node, MayApply);
                }
            };
            UpdateState(helper, rebuildScripts: true);
        }

        private static bool HasState(FsmStateInspectorHelper helper) =>
            helper && helper.controller && helper.node != null && helper.controller.states?.Contains(helper.node) == true;

        private void SyncNameField()
        {
            if (_detailName != null && target is FsmStateInspectorHelper helper && HasState(helper))
            {
                string label = StateMachineEditorTools.GetStateLabel(helper.node);
                if (_detailName.value != label)
                {
                    _detailName.SetValueWithoutNotify(label);
                }
            }
        }

        internal void RefreshDetails()
        {
            if (_detailName == null)
            {
                return;
            }
            var helper = target as FsmStateInspectorHelper;
            if (!HasState(helper))
            {
                _detailName.RemoveFromHierarchy();
                _stateInfo.RemoveFromHierarchy();
                _detailName = null;
                CancelNameEdit();
                _detailRoot.Clear();
                _detailRoot.style.display = DisplayStyle.Flex;
                _detailRoot.Add(new HelpBox("此状态已移除。", HelpBoxMessageType.Info));
                return;
            }
            if (_renaming != null && !HasNameEditTarget(helper))
            {
                CancelNameEdit();
            }
            bool editabilityChanged = _canEditDetails != CanEdit(helper.node);
            if (editabilityChanged || _detailVersion != EditorUtility.GetDirtyCount(helper.controller))
            {
                UpdateState(helper, rebuildScripts: editabilityChanged || ScriptsChanged(helper.node));
            }
        }

        // 拖动节点也会标脏。按顺序比较绑定身份和可原地修改的字段，保留未变的行及其焦点。
        private bool ScriptsChanged(FsmStateNodeData node)
        {
            var scripts = node.stateScripts;
            if (scripts?.Count != _shownScripts?.Count)
            {
                return true;
            }
            if (scripts == null)
            {
                return false;
            }
            for (int i = 0; i < scripts.Count; i++)
            {
                var binding = scripts[i];
                var shown = _shownScripts[i];
                if (shown.Binding != binding || shown.Guid != binding?.guid || shown.ClassName != binding?.className)
                {
                    return true;
                }
            }
            return false;
        }

        private void UpdateState(FsmStateInspectorHelper helper, bool rebuildScripts)
        {
            var node = helper.node;
            var controller = helper.controller;
            _detailVersion = EditorUtility.GetDirtyCount(controller);
            _canEditDetails = CanEdit(node);
            _detailName.isReadOnly = !_canEditDetails;
            _detailName.EnableInClassList("fsm-readonly", !_canEditDetails);
            _detailName.tooltip = _canEditDetails ? "修改状态名。按 Enter 确认，按 Esc 取消。" : StateMachineEditorTools.GetStateLabel(node);
            if (_renaming == null)
            {
                SyncNameField();
            }
            _stateInfo.tooltip = LayerLabel(node);
            _stateInfo.text = string.IsNullOrEmpty(_detailName.label)
                ? TypeLabel(node)
                : $"{_stateInfo.tooltip}  ·  {TypeLabel(node)}";
            _detailRoot.style.display = node.isBuiltInState ? DisplayStyle.None : DisplayStyle.Flex;
            if (!rebuildScripts || node.isBuiltInState)
            {
                return;
            }

            _scripts.Clear();
            _scripts.text = $"状态脚本  {node.stateScripts?.Count ?? 0}";
            _addScript.style.display = _canEditDetails ? DisplayStyle.Flex : DisplayStyle.None;
            _addScript.SetEnabled(_canEditDetails && node.stateScripts != null);
            if (node.stateScripts == null)
            {
                _shownScripts = null;
                _scripts.Add(new HelpBox("状态脚本列表缺失。", HelpBoxMessageType.Error));
                return;
            }

            _shownScripts = new(node.stateScripts.Count);
            foreach (var binding in node.stateScripts)
            {
                _shownScripts.Add((binding, binding?.guid, binding?.className));
                var script = binding == null ? null : ResolveScript(binding);
                if (!script)
                {
                    string issue = binding == null ? "状态脚本绑定缺失。" :
                        $"状态脚本缺失（{binding.className}，GUID {binding.guid}）。";
                    _scripts.Add(new HelpBox(issue, HelpBoxMessageType.Error));
                    continue;
                }

                var title = ScriptTitle(binding, script, out bool needsRefresh);
                var row = new VisualElement();
                row.AddToClassList("yl-form-row");
                _scripts.Add(row);
                bool IsCurrent() => this && _detailRoot != null && row.panel != null && _scripts.Contains(row) &&
                    HasState(helper) && helper.node == node && helper.controller == controller && script &&
                    !ScriptsChanged(node);
                var label = new Button(() =>
                {
                    if (IsCurrent() && ResolveScript(binding) == script)
                    {
                        EditorGUIUtility.PingObject(script);
                    }
                })
                {
                    name = "fsm-script",
                    text = title.text,
                    tooltip = title.tooltip,
                    enableRichText = false
                };
                label.AddToClassList("fsm-detail-action");
                row.Add(label);
                var more = new Button { name = "fsm-script-menu", tooltip = "脚本操作" };
                more.Add(new YLEditorIcon("ellipsis", 16));
                YLEditorMenu.BindTrigger(more);
                more.SetEnabled(_canEditDetails);
                row.Add(more);
                more.clicked += () => OpenMenu(null);
                row.RegisterCallback<ContextClickEvent>(evt =>
                {
                    OpenMenu(evt.mousePosition);
                    evt.StopPropagation();
                });

                void OpenMenu(Vector2? point)
                {
                    bool MayApply() => IsCurrent() && CanEdit(node);
                    if (!MayApply() || ResolveScript(binding) != script)
                    {
                        return;
                    }
                    var menu = new YLEditorMenu();
                    foreach (var item in ScriptCommands(controller, node, binding, script, needsRefresh, MayApply))
                    {
                        menu.Add(item.Title, () =>
                        {
                            if (MayApply())
                            {
                                item.Run();
                            }
                        }, isDangerous: item.Dangerous);
                    }
                    menu.Open(more, point);
                }
            }
        }
    }
}
