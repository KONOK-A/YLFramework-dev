using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>检查节点配置与脚本绑定，编辑时以所属配置资产记录撤销。</summary>
    [CustomEditor(typeof(FsmStateInspectorHelper))]
    public partial class FsmStateInspector : UnityEditor.Editor
    {
        private const float DetailLabelWidth = 48f;
        private const float ScriptPopupHeight = 300f;
        private const float MinScriptPopupWidth = 220f;
        private const float MaxScriptPopupWidth = 360f;
        private const string NameField = "YL.Fsm.StateName";

        private bool _showScripts = true;
        private bool _isStandalone;
        private RuntimeFsmController _nameEditController;
        private FsmStateNodeData _nameEditTarget;
        private FsmStateNodeData _renaming;
        private string _nameBeforeEdit;
        private string _nameDraft;
        private int _nameControlId;
        private bool _shouldClearNameFocus;
        private EditorWindow _nameEditWindow;

        /// <summary>在 Unity Inspector 中绘制状态详情，使用与图窗口相同的改名及脚本命令。</summary>
        public override void OnInspectorGUI()
        {
            _isStandalone = true;
            DrawInspector();
        }

        /// <summary>以状态图标和「状态」标题代替代理对象的默认 Inspector 标题。</summary>
        protected override void OnHeaderGUI()
        {
            // Unity 会把扩展头部向上收进原生标题的底部留白。
            using var header = new GUILayout.HorizontalScope("In BigTitle");
            var icon = EditorGUIUtility.IconContent("icons/processed/unityeditor/animations/animatorstate icon.asset");
            EditorGUILayout.LabelField(new GUIContent("状态", icon.image), EditorStyles.boldLabel);
        }

        private void DrawInspector()
        {
            var helper = target as FsmStateInspectorHelper;
            if (!helper || !helper.controller || helper.controller.states == null || helper.node == null)
            {
                CancelNameEdit();
                return;
            }

            var node = helper.node;
            if (!helper.controller.states.Contains(node))
            {
                CancelNameEdit();
                EditorGUILayout.HelpBox("此状态已移除。", MessageType.Info);
                return;
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                DrawSettings(helper, node);
            }

            GUILayout.Space(4);
            if (node.stateScripts == null)
            {
                EditorGUILayout.HelpBox("状态脚本列表缺失。", MessageType.Error);
                return;
            }

            _showScripts = EditorGUILayout.Foldout(_showScripts, $"状态脚本（{node.stateScripts.Count}）", true);
            if (_showScripts)
            {
                DrawScripts(helper.controller, node);
            }
        }

        internal void CommitNameEdit()
        {
            if (_renaming == null)
            {
                CancelNameEdit();
                return;
            }

            var helper = target as FsmStateInspectorHelper;
            // 焦点转移、Undo 或切换节点都可能让草稿失去原目标。只向仍属于原配置的同一节点提交。
            bool canCommit = HasNameEditTarget(helper);
            var controller = _nameEditController;
            var node = _renaming;
            var window = _nameEditWindow;
            string before = _nameBeforeEdit;
            string draft = _nameDraft;
            CancelNameEdit();

            if (!canCommit || draft == before || !FsmStateNodeFactory.Rename(controller, node, draft))
            {
                return;
            }

            SyncNameField();
            if (_isStandalone)
            {
                helper.name = StateMachineEditorTools.GetStateLabel(node);
            }

            var graph = helper.grap?.panel != null ? helper.grap : FsmEditorWindow.GetGraphForController(controller);
            if (graph?.panel != null && ReferenceEquals(graph.GetNode(before)?.Data, node))
            {
                graph.RenameState(before, draft);
            }
            else if (graph?.panel != null && node.isDefaultState && controller == Context.Instance.RuntimeFsmController)
            {
                // 锁定的 Inspector 可以在已退回父层时改名，父卡片同时显示默认子项和提示。
                graph.GetNode(node.Parent)?.RefreshLabel();
            }

            if (window)
            {
                window.Repaint();
            }
        }

        internal void CancelNameEdit()
        {
            _nameEditController = null;
            _nameEditTarget = null;
            _renaming = null;
            _nameBeforeEdit = null;
            _nameDraft = null;
            _shouldClearNameFocus = _nameControlId != 0;
            SyncNameField();
            if (_isStandalone)
            {
                EditorApplication.update -= TrackStandaloneNameFocus;
                Undo.undoRedoPerformed -= HandleStandaloneNameUndo;
                _nameEditWindow = null;
            }
        }

        private void OnDisable()
        {
            _detailName = null;
            _detailRoot = null;
            CancelNameEdit();
        }

        private static bool CanEdit(FsmStateNodeData node) =>
            !EditorApplication.isPlayingOrWillChangePlaymode &&
            !node.IsAnyState && !node.IsEntryState && !node.IsUpState;

        private void DrawSettings(FsmStateInspectorHelper helper, FsmStateNodeData node)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("名称", GUILayout.Width(DetailLabelWidth));
                using (new EditorGUI.DisabledScope(!CanEdit(node)))
                {
                    DrawName(EditorGUILayout.GetControlRect(false), helper, node);
                }
            }

            DrawDetail("层级", LayerLabel(node));
            DrawDetail("类型", TypeLabel(node));
        }

        private static string LayerLabel(FsmStateNodeData node) =>
            node.BaseLayer() ? "基础层" : $"基础层 / {node.ParentPath}";

        private static string TypeLabel(FsmStateNodeData node)
        {
            string type = node.isBuiltInState ? "内置节点" : node.isSubStateMachine ? "子状态机" : "普通状态";
            return node.isDefaultState ? type + " · 默认状态" : type;
        }

        private void DrawName(Rect rect, FsmStateInspectorHelper helper, FsmStateNodeData node)
        {
            if (_renaming != null && (!GUI.enabled || !HasNameEditTarget(helper) || !ReferenceEquals(_renaming, node)))
            {
                CancelNameEdit();
            }

            ClearNameFocus();
            var evt = Event.current;
            bool hasFocus = _nameControlId != 0 && GUIUtility.keyboardControl == _nameControlId;
            bool isNameKey = GUI.enabled && hasFocus && evt.type == EventType.KeyDown;
            bool isSubmit = isNameKey && (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter);
            bool clickedOutside = hasFocus && evt.rawType == EventType.MouseDown &&
                !rect.Contains(evt.mousePosition);
            if (isNameKey && evt.keyCode == KeyCode.Escape)
            {
                CancelNameEdit();
                evt.Use();
            }
            else if (isSubmit || clickedOutside || (_renaming != null && !hasFocus))
            {
                CommitNameEdit();
                if (isSubmit)
                {
                    evt.Use();
                }
            }

            ClearNameFocus();
            GUI.SetNextControlName(NameField);
            EditorGUI.BeginChangeCheck();
            // 详情可能在切换选择时立即卸载，草稿要在输入时保留。
            string label = _renaming == null ? StateMachineEditorTools.GetStateLabel(node) : _nameDraft;
            string name = EditorGUI.TextField(rect, label);
            bool nameChanged = EditorGUI.EndChangeCheck();
            if (GUI.GetNameOfFocusedControl() == NameField)
            {
                _nameControlId = GUIUtility.keyboardControl;
                if (GUI.enabled && nameChanged)
                {
                    if (_renaming == null)
                    {
                        BeginNameEdit(helper, node);
                    }

                    _nameDraft = name;
                }
            }
        }

        private void BeginNameEdit(FsmStateInspectorHelper helper, FsmStateNodeData node)
        {
            _nameEditController = helper.controller;
            _nameEditTarget = helper.node;
            _renaming = node;
            _nameBeforeEdit = node.name;
            if (_isStandalone)
            {
                _nameEditWindow = EditorWindow.focusedWindow;
                EditorApplication.update += TrackStandaloneNameFocus;
                Undo.undoRedoPerformed += HandleStandaloneNameUndo;
            }
        }

        private bool HasNameEditTarget(FsmStateInspectorHelper helper) =>
            helper && _nameEditController && helper.controller == _nameEditController &&
            ReferenceEquals(helper.node, _nameEditTarget) && _renaming != null &&
            _nameEditController.states?.Contains(_renaming) == true &&
            _renaming.name == _nameBeforeEdit && CanEdit(_renaming);

        private void TrackStandaloneNameFocus()
        {
            if (EditorWindow.focusedWindow != _nameEditWindow)
            {
                CommitNameEdit();
            }
        }

        private void HandleStandaloneNameUndo()
        {
            if (!HasNameEditTarget(target as FsmStateInspectorHelper))
            {
                CancelNameEdit();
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

        private static void DrawDetail(string label, string value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(label, GUILayout.Width(DetailLabelWidth));
                EditorGUILayout.LabelField(new GUIContent(value, value), EditorStyles.wordWrappedLabel);
            }
        }

        private static void DrawScripts(RuntimeFsmController controller, FsmStateNodeData node)
        {
            using (new EditorGUI.DisabledScope(!CanEdit(node)))
            {
                foreach (var binding in node.stateScripts)
                {
                    if (binding == null)
                    {
                        EditorGUILayout.HelpBox("状态脚本绑定缺失。", MessageType.Error);
                        continue;
                    }

                    var script = ResolveScript(binding);
                    if (!script)
                    {
                        EditorGUILayout.HelpBox(
                            $"状态脚本缺失（{binding.className}，GUID {binding.guid}）。", MessageType.Error);
                        continue;
                    }

                    DrawScript(controller, node, binding, script);
                }

                var rect = EditorGUILayout.GetControlRect(false);
                if (GUI.Button(rect, new GUIContent("添加状态脚本",
                        "脚本类须是带公共无参构造函数的具体 FsmState 类型。")))
                {
                    ShowScriptPicker(rect, controller, node);
                }
            }
        }

        private static MonoScript ResolveScript(FsmStateScriptInfo binding)
        {
            string path = string.IsNullOrEmpty(binding.guid) ? string.Empty : AssetDatabase.GUIDToAssetPath(binding.guid);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<MonoScript>(path);
        }

        private static void ShowScriptPicker(Rect rect, RuntimeFsmController controller, FsmStateNodeData node,
            Func<bool> mayApply = null)
        {
            float width = Mathf.Clamp(rect.width, MinScriptPopupWidth, MaxScriptPopupWidth);
            var size = new Rect(0, 0, width, ScriptPopupHeight);
            PopupWindow.Show(rect, new FsmSelectStateWindow(size, controller, node) { MayApply = mayApply });
        }

        private static GUIContent ScriptTitle(FsmStateScriptInfo binding, MonoScript script, out bool needsRefresh)
        {
            var type = script.GetClass();
            bool isStateScript = StateMachineEditorTools.IsStateType(type);
            needsRefresh = isStateScript && type.FullName != binding.className;
            var title = new GUIContent(type?.Name ?? script.name, type?.FullName ?? binding.className);
            if (!isStateScript)
            {
                title.text += "（类型不可用）";
                title.tooltip = "脚本类须是带公共无参构造函数的具体 FsmState 类型。";
            }
            else if (needsRefresh)
            {
                title.text += "（绑定待刷新）";
                title.tooltip = $"配置绑定为 {binding.className}，脚本类型为 {type.FullName}。";
            }

            return title;
        }

        private static void DrawScript(RuntimeFsmController controller, FsmStateNodeData node,
            FsmStateScriptInfo binding, MonoScript script)
        {
            var title = ScriptTitle(binding, script, out bool needsRefresh);
            using var row = new EditorGUILayout.HorizontalScope(EditorStyles.helpBox);
            float iconWidth = EditorGUIUtility.singleLineHeight;
            GUILayout.Label(EditorGUIUtility.IconContent("d_cs Script Icon"), GUILayout.Width(iconWidth));
            Rect labelRect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
            EditorGUI.LabelField(labelRect, title);

            var menuRect = GUILayoutUtility.GetRect(iconWidth + 6f, EditorGUIUtility.singleLineHeight);
            var menuIcon = EditorGUIUtility.IconContent("d__Menu");
            if (GUI.Button(menuRect, new GUIContent(menuIcon.image, "脚本操作"), EditorStyles.miniButton))
            {
                ShowScriptMenu(menuRect, controller, node, binding, script, needsRefresh);
            }

            var currentEvent = Event.current;
            if (currentEvent.type == EventType.ContextClick && row.rect.Contains(currentEvent.mousePosition) &&
                GUI.enabled)
            {
                ShowScriptMenu(new Rect(currentEvent.mousePosition, Vector2.zero), controller, node, binding,
                    script, needsRefresh);
                currentEvent.Use();
            }

            if (currentEvent.type == EventType.MouseUp && currentEvent.button == 0 &&
                labelRect.Contains(currentEvent.mousePosition))
            {
                EditorGUIUtility.PingObject(script);
                currentEvent.Use();
            }
        }

        private static void ShowScriptMenu(Rect anchor, RuntimeFsmController controller, FsmStateNodeData node,
            FsmStateScriptInfo binding, MonoScript script, bool needsRefresh)
        {
            var menu = new GenericMenu();
            foreach (var item in ScriptCommands(controller, node, binding, script, needsRefresh))
            {
                menu.AddItem(new GUIContent(item.Title), false, item.Run.Invoke);
            }
            menu.DropDown(anchor);
        }

        // 原生 Inspector 和图内详情共用脚本操作，执行时重新核对绑定及归属。
        private static IEnumerable<(string Title, Action Run, bool Dangerous)> ScriptCommands(
            RuntimeFsmController controller, FsmStateNodeData node, FsmStateScriptInfo binding, MonoScript script,
            bool needsRefresh, Func<bool> isCurrent = null)
        {
            bool CanChange() => controller && script && CanEdit(node) && controller.states.Contains(node) &&
                node.stateScripts?.Contains(binding) == true && ResolveScript(binding) == script &&
                (isCurrent == null || isCurrent());

            yield return ("编辑脚本", () =>
            {
                if (script)
                {
                    AssetDatabase.OpenAsset(script);
                }
            }, false);

            if (needsRefresh)
            {
                yield return ("刷新脚本绑定", () =>
                {
                    if (CanChange())
                    {
                        node.RefreshStateScripts(controller);
                    }
                }, false);
            }

            yield return ("移除脚本", () =>
            {
                if (!CanChange() || !EditorUtility.DisplayDialog("移除状态脚本",
                    $"将从「{node.name}」移除「{script.name}」的绑定。", "移除", "取消") || !CanChange())
                {
                    return;
                }
                Undo.RecordObject(controller, "移除状态机状态脚本");
                node.RemoveStateScript(script);
                controller.Save();
            }, true);
        }
    }
}
