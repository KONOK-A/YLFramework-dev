using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Core
{
    internal sealed class UIBindingWindow : EditorWindow
    {
        private const string Bind = "/YLFramework/自动绑定组件";
        private const string Check = "/YLFramework/检查 UI 引用";

        private GameObject _root;
        private MonoBehaviour _target;
        private Transform _itemRoot;
        private Transform _excluded;
        private YLEditorForm _form;
        private UIBindingPreview _preview;
        private Button _apply;
        private Label _notice;
        private Label _location;
        private VisualElement _rows;

        [MenuItem("GameObject" + Bind, true)]
        [MenuItem("GameObject" + Check, true)]
        private static bool CanUseHierarchy() => Selection.gameObjects.Length == 1 && !EditorUtility.IsPersistent(Selection.activeGameObject);

        [MenuItem("Assets" + Bind, true)]
        [MenuItem("Assets" + Check, true)]
        private static bool CanUsePrefab() => Selection.objects.Length == 1 &&
            Selection.activeObject is GameObject root && PrefabUtility.IsPartOfPrefabAsset(root);

        [MenuItem("GameObject" + Bind, false, 20)]
        [MenuItem("Assets" + Bind, false, 20)]
        [MenuItem("CONTEXT/MonoBehaviour" + Bind)]
        private static void OpenBinding(MenuCommand command)
        {
            var script = command.context as MonoBehaviour;
            var root = script ? script.gameObject : command.context as GameObject ?? Selection.activeObject as GameObject;
            if (root)
            {
                Open(root, script);
            }
        }

        [MenuItem("GameObject" + Check, false, 22)]
        [MenuItem("Assets" + Check, false, 22)]
        [MenuItem("CONTEXT/MonoBehaviour" + Check)]
        private static void CheckReferences(MenuCommand command)
        {
            var root = command.context is Component component
                ? component.gameObject
                : command.context as GameObject ?? Selection.activeObject as GameObject;
            if (root)
            {
                UIPanelAssetValidator.ValidateReferences(root, log: true);
            }
        }

        internal static UIBindingWindow Open(GameObject root, MonoBehaviour target = null)
        {
            var window = CreateInstance<UIBindingWindow>();
            window._root = root;
            window._target = target;
            window.titleContent = new GUIContent("自动绑定组件");
            window.minSize = new Vector2(390, 300);
            window.position = new Rect(window.position.position, new Vector2(540, 520));
            window.ShowUtility();
            return window;
        }

        private void OnDisable()
        {
            rootVisualElement.UnregisterCallback<KeyDownEvent>(HandleKey);
            rootVisualElement.Clear();
            _preview = null;
            _location = null;
            _form = null;
        }

        private void CreateGUI()
        {
            var content = rootVisualElement;
            content.Clear();
            if (!YLEditorTheme.Apply(content))
            {
                return;
            }

            content.UnregisterCallback<KeyDownEvent>(HandleKey);
            content.RegisterCallback<KeyDownEvent>(HandleKey);
            _form = new YLEditorForm(content, "绑定目标",
                "目标固定为打开时的对象，包含未激活节点。独立 View 和 Item 只保留根组件。更改范围会重新扫描。" +
                "展开字段可选择本地对象，只写入已勾选的字段。已有单项引用和集合细调请使用 Inspector。", "绑定预览");
            _form.SetFailure(null, null);
            YLEditorForm.AdaptToWidth(_form.Fields);
            AddTargetFields();
            _notice = YLEditorForm.AddIssue(_form.Preview, "binding-notice", warning: true);
            _rows = new VisualElement();
            _form.Preview.Add(_rows);
            _form.PreviewHeading.Add(new Button(() => Refresh()) { text = "重新扫描", name = "binding-refresh" });
            _form.Actions.Add(new Button(Close) { text = "取消", tooltip = "Esc" });
            _apply = new Button(Apply)
            {
                name = "binding-apply",
                text = "应用绑定",
                tooltip = "Ctrl + Enter / ⌘ + Enter"
            };
            _apply.AddToClassList("yl-primary");
            _form.Actions.Add(_apply);
            Refresh();
        }

        private void AddTargetFields()
        {
            if (!_root)
            {
                return;
            }

            var scripts = _root.GetComponents<MonoBehaviour>()
                .Where(script => script && (script == _target || script.GetType().Assembly != typeof(UnityEngine.UI.Button).Assembly))
                .ToArray();
            if (!_target && scripts.Length == 1)
            {
                _target = scripts[0];
            }

            var names = new List<string> { "请选择目标脚本" };
            names.AddRange(UIComponentScanner.DescribeChoices(scripts, script => UIComponentScanner.Describe(_root, script)));
            var selector = new DropdownField("组件", names, Array.IndexOf(scripts, _target) + 1) { name = "binding-target" };
            YLEditorForm.AddField(_form.Fields, selector, selector.value, _ =>
            {
                _target = selector.index > 0 ? scripts[selector.index - 1] : null;
                Refresh();
            });
            selector.SetEnabled(scripts.Length != 0);
            var scope = new Foldout { name = "binding-scope", text = "扫描范围", value = _itemRoot || _excluded };
            scope.AddToClassList("yl-form-item");
            _form.Fields.Add(scope);
            _location = AddText(scope, string.Empty, "yl-muted");
            _location.name = "binding-location";
            AddBoundary(scope, "Item 根", _itemRoot, value => _itemRoot = value);
            AddBoundary(scope, "跳过子树", _excluded, value => _excluded = value);
        }

        private void AddBoundary(VisualElement parent, string label, Transform initial, Action<Transform> set)
        {
            var field = new ObjectField(label)
            {
                objectType = typeof(Transform),
                allowSceneObjects = !EditorUtility.IsPersistent(_root)
            };
            var accepted = initial;
            YLEditorForm.AddField<Object>(parent, field, initial, value =>
            {
                var node = value as Transform;
                if (node && (!_root || node == _root.transform || !node.IsChildOf(_root.transform)))
                {
                    // 不重建预览，以保留已排除的子树和手选项。
                    field.SetValueWithoutNotify(accepted);
                    YLEditorForm.SetIssue(_notice, "请选择目标下的子节点。已保留原扫描范围。");
                    return;
                }
                accepted = node;
                set(node);
                Refresh();
            });
        }

        private void Refresh(string applyError = null)
        {
            _rows.Clear();
            _preview = null;
            string notice = applyError;
            if (!_root || !_target || _target.gameObject != _root)
            {
                notice ??= _root && _root.GetComponents<MonoBehaviour>().Any(component => component &&
                    component.GetType().Assembly != typeof(UnityEngine.UI.Button).Assembly)
                    ? "请选择要绑定的脚本。"
                    : "目标上没有可绑定的脚本，请先挂载业务组件。";
            }
            else if (!UIBindingWriter.CanEdit(_root, out string reason))
            {
                notice = reason;
            }
            else
            {
                _preview = new UIBindingPreview(_target, _itemRoot, _excluded);
                if (applyError != null)
                {
                    // 提交失败后保留最新候选，避免连续确认时改写用户原本排除的字段。
                    foreach (var field in _preview.Fields)
                    {
                        field.IsSelected = false;
                    }
                    notice = $"{applyError} 已刷新候选，请重新勾选要写入的字段。";
                }
                AddRows();
            }
            if (_location != null)
            {
                _location.text = _preview?.Location ?? string.Empty;
                _location.style.display = _preview == null ? DisplayStyle.None : DisplayStyle.Flex;
            }
            YLEditorForm.SetIssue(_notice, notice);
            if (notice != null)
            {
                _form.Scroll.scrollOffset = Vector2.zero;
            }
            UpdateStatus();
        }

        private void AddRows()
        {
            var fields = _preview.Fields;
            if (fields.Count == 0)
            {
                AddText(_rows, "没有可绑定的本地引用字段。", "yl-muted");
                return;
            }

            var unmatched = new Foldout { name = "binding-unmatched", value = false };
            var kept = new Foldout { name = "binding-kept", value = false };
            foreach (var field in fields)
            {
                if (field.IsLocked || (!field.IsCollection && field.Current[0]))
                {
                    string value = field.IsCollection ? $"{field.Current.Length} 项" :
                        field.Current[0] ? field.Current[0].name : "引用已失效";
                    AddText(kept, $"{field.Name}    {value}", "yl-muted");
                    continue;
                }

                if (field.Candidates.Length == 0)
                {
                    AddText(unmatched, $"{field.Name}    未填 · 没有本地 {field.Type.Name}", "yl-muted");
                    continue;
                }

                AddChoice(field);
            }

            AddGroup(unmatched, "未匹配");
            AddGroup(kept, "保留原引用");

            void AddGroup(Foldout group, string caption)
            {
                if (group.childCount > 0)
                {
                    group.text = $"{caption}  ·  {group.childCount} 项";
                    group.AddToClassList("yl-form-item");
                    _rows.Add(group);
                }
            }
        }

        private void AddChoice(UIBindingField field)
        {
            var toggle = new Toggle { name = "bind-" + field.Name, value = field.IsSelected, tooltip = "写入此字段" };
            toggle.SetEnabled(field.HasChange);
            var details = new Foldout
            {
                name = (field.IsCollection ? "collect-" : "details-") + field.Name,
                text = field.Name,
                value = false
            };
            var summary = YLEditorForm.AddChoice(_rows, toggle, details);
            summary.name = "summary-" + field.Name;
            UpdateSummary(field, summary);

            toggle.RegisterValueChangedCallback(change =>
            {
                field.IsSelected = change.newValue;
                UpdateSummary(field, summary);
                UpdateStatus();
            });

            // 只在第一次展开时创建选择控件。折叠保留草稿，重扫才丢弃旧候选。
            details.RegisterValueChangedCallback(change =>
            {
                if (change.target != details || !change.newValue || details.childCount != 0)
                {
                    return;
                }
                if (field.IsCollection)
                {
                    AddCollection(details, field, toggle, summary);
                }
                else
                {
                    AddPicker(details, field, toggle, summary);
                }
            });
        }

        private static void UpdateSummary(UIBindingField field, Label summary)
        {
            if (!field.IsCollection)
            {
                var selected = field.Proposed.FirstOrDefault();
                summary.text = selected ? selected.name : $"{field.Candidates.Length} 个候选";
                summary.parent.tooltip = selected ? field.Paths[Array.IndexOf(field.Candidates, selected)] : "展开选择本地对象";
            }
            else if (field.Proposed.Length == 0)
            {
                summary.text = field.Current.Length > 0 ? $"当前 {field.Current.Length} 项" : $"{field.Candidates.Length} 个候选";
            }
            else
            {
                summary.text = field.IsSelected ? $"替换为 {field.Proposed.Length} 项" : $"已选 {field.Proposed.Length} 项";
            }
            summary.EnableInClassList("yl-warning", field.IsCollection && field.IsSelected && field.Current.Length > 0);
        }

        private void AddPicker(Foldout details, UIBindingField field, Toggle toggle, Label summary)
        {
            var row = new VisualElement();
            row.AddToClassList("yl-form-row");
            details.Add(row);
            var picker = new ObjectField
            {
                name = "pick-" + field.Name,
                objectType = field.Type,
                allowSceneObjects = !EditorUtility.IsPersistent(_root)
            };
            var list = new List<string> { "从本地选择" };
            list.AddRange(field.Paths);
            var choices = new DropdownField(list, 0) { name = "options-" + field.Name };
            choices.style.marginLeft = 4;
            var hint = AddText(details, string.Empty, "yl-muted");
            hint.name = "path-" + field.Name;
            YLEditorForm.AddField(row, picker, field.Proposed.FirstOrDefault(), Choose);
            YLEditorForm.AddField(row, choices, list[0], _ =>
                Choose(choices.index > 0 ? field.Candidates[choices.index - 1] : null));
            ShowCandidate(field.Proposed.FirstOrDefault());

            void Choose(Object value)
            {
                bool invalid = value && !field.Candidates.Contains(value);
                if (invalid)
                {
                    value = null;
                }
                field.Proposed = value ? new[] { value } : Array.Empty<Object>();
                field.IsSelected = field.HasChange;
                toggle.SetValueWithoutNotify(field.IsSelected);
                toggle.SetEnabled(field.HasChange);
                UpdateSummary(field, summary);
                UpdateStatus();
                ShowCandidate(value);
                if (invalid)
                {
                    hint.text = "超出扫描范围，请从右侧列表选择本地对象。";
                    hint.tooltip = hint.text;
                }
            }

            void ShowCandidate(Object value)
            {
                picker.SetValueWithoutNotify(value);
                choices.SetValueWithoutNotify(list[0]);
                hint.EnableInClassList("yl-warning", !value);
                hint.text = value ? field.Paths[Array.IndexOf(field.Candidates, value)] :
                    $"{field.Type.Name}  ·  拖入本地对象，或从右侧列表选择。";
                hint.tooltip = hint.text;
            }
        }

        private void AddCollection(Foldout foldout, UIBindingField field, Toggle toggle, Label summary)
        {
            var selected = new HashSet<Object>();
            var count = AddText(foldout, string.Empty, field.Current.Length > 0 ? "yl-warning" : "yl-muted");
            var all = new Toggle("全选") { name = "all-" + field.Name };
            foldout.Add(all);
            var entries = new List<Toggle>();
            for (int i = 0; i < field.Candidates.Length; i++)
            {
                var candidate = field.Candidates[i];
                var option = new Toggle { text = field.Paths[i], tooltip = field.Paths[i] };
                var path = option.Q<Label>();
                path.enableRichText = false;
                path.style.whiteSpace = WhiteSpace.Normal;
                path.style.minWidth = 0;
                entries.Add(option);
                foldout.Add(option);
                option.RegisterValueChangedCallback(change =>
                {
                    if (change.newValue)
                    {
                        selected.Add(candidate);
                    }
                    else
                    {
                        selected.Remove(candidate);
                    }
                    UpdateSelection();
                });
            }
            all.RegisterValueChangedCallback(change =>
            {
                selected.Clear();
                if (change.newValue)
                {
                    selected.UnionWith(field.Candidates);
                }
                foreach (var entry in entries)
                {
                    entry.SetValueWithoutNotify(change.newValue);
                }
                UpdateSelection();
            });
            UpdateSelection();

            void UpdateSelection()
            {
                field.Collect(selected);
                all.SetValueWithoutNotify(selected.Count == entries.Count);
                count.text = $"{field.Type.Name}  ·  已选 {selected.Count} / {entries.Count} 项。" +
                    $"勾选写入时，按层级顺序替换原有 {field.Current.Length} 项。";
                UpdateSummary(field, summary);
                toggle.SetEnabled(field.HasChange);
                toggle.SetValueWithoutNotify(field.IsSelected);
                UpdateStatus();
            }
        }

        private static Label AddText(VisualElement parent, string text, string style)
        {
            var label = new Label(text) { enableRichText = false, tooltip = text };
            label.AddToClassList(style);
            label.style.whiteSpace = WhiteSpace.Normal;
            label.style.minWidth = 0;
            parent.Add(label);
            return label;
        }

        private void UpdateStatus()
        {
            int count = _preview?.Fields.Count(field => field.IsSelected && field.HasChange) ?? 0;
            _form.Status.text = count == 0 ? "暂无待写入的引用" : $"本次写入 {count} 个字段";
            _apply.SetEnabled(count > 0);
        }

        private void HandleKey(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape)
            {
                evt.StopPropagation();
                Close();
            }
            else if (evt.actionKey && (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter))
            {
                evt.StopPropagation();
                Apply();
            }
        }

        private void Apply()
        {
            if (!_apply.enabledInHierarchy || _preview == null)
            {
                return;
            }

            try
            {
                UIBindingWriter.Apply(_preview);
                Close();
            }
            catch (InvalidOperationException exception)
            {
                Refresh(applyError: exception.Message);
            }
        }
    }
}
