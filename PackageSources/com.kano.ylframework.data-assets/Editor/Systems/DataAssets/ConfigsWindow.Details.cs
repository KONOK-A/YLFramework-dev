using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.DataAssets;
using YLFramework.Editor.Common;
using Controller = YLFramework.Editor.DataAssets.ScriptableObjectConfigsController;

namespace YLFramework.Editor.DataAssets
{
    public sealed partial class ConfigsWindow
    {
        private ScriptableObjectData _selected;
        private bool _canEditSelection;
        private UnityEditor.Editor _dataEditor;
        private SerializedObject _entryFields;
        private readonly List<SerializedProperty> _entryDrawers = new();
        private Label _heading;
        private Label _identity;
        private Label _conflict;
        private string _rejectedName;
        private int? _rejectedId;
        private TextField _nameField;
        private IntegerField _idField;
        private Button _preview;
        private int _detailVersion;

        private void UpdateSelection()
        {
            var visible = _entries?.VisibleSelection ?? Array.Empty<int>();
            treeState.selectedIDs.Clear();
            selectedAssets.Clear();
            if (_entries != null)
            {
                foreach (var row in _entries.Selection)
                {
                    treeState.selectedIDs.Add(row + 1);
                    selectedAssets.Add(current.configs[row]);
                }
            }

            int slot = visible.Count == 1 ? visible[0] : -1;
            var entry = slot < 0 ? null : current.configs[slot];
            bool editable = Controller.CanEditEntry(current, entry);
            if (!entry)
            {
                ReleaseDetails();
                var message = AddRegion(_details, "data-empty");
                string prompt = slot >= 0 ? $"第 {slot + 1} 行的条目引用缺失" :
                    visible.Count > 1 ? $"已选 {visible.Count} 项，请单选条目进行编辑" : "请选择要查看的条目";
                message.Add(new Label(prompt) { name = "data-prompt" });
                if (slot >= 0)
                {
                    AddButton(message, "data-show-issue", "查看诊断", OpenDiagnostics);
                }
            }
            else
            {
                bool changed = !ReferenceEquals(entry, _selected) || editable != _canEditSelection;
                int version = EditorUtility.GetDirtyCount(entry);
                if (changed || !editable && _detailVersion != version)
                {
                    ReleaseDetails();
                    _selected = entry;
                    _canEditSelection = editable;
                    BuildDetails(entry);
                }
                else
                {
                    // 另一扇 Inspector 编辑或撤销时，非前台窗口的绑定可能仍持有旧快照。
                    _entryFields?.UpdateIfRequiredOrScript();
                }
                _detailVersion = version;
                UpdateDetails(entry);
            }
            UpdateFooter();
        }

        private void ReleaseDetails()
        {
            if (_details != null)
            {
                _details.Unbind();
                _details.Clear();
                _details.scrollOffset = Vector2.zero;
            }
            _selected = null;
            _heading = null;
            _identity = null;
            _nameField = null;
            _conflict = null;
            _rejectedName = null;
            _rejectedId = null;
            _idField = null;
            _preview = null;
            ReleaseDrawers(_entryDrawers);
            _entryFields?.Dispose();
            _entryFields = null;
            if (_dataEditor)
            {
                DestroyImmediate(_dataEditor);
            }
            _dataEditor = null;
        }

        private static string EntryName(ScriptableObjectData entry) =>
            string.IsNullOrWhiteSpace(entry.configName) ? "（未命名）" : entry.configName;

        private void BuildDetails(ScriptableObjectData entry)
        {
            var header = AddRegion(_details, "data-heading");
            _heading = new Label { name = "data-title", enableRichText = false };
            _heading.AddToClassList("yl-card-title");
            header.Add(_heading);
            _identity = new Label { name = "data-identity" };
            _identity.AddToClassList("yl-muted");
            header.Add(_identity);
            AddButton(header, "data-locate-entry", "定位条目", () => EditorGUIUtility.PingObject(entry))
                .tooltip = AssetDatabase.GetAssetPath(entry);

            // 借用资产不实例化外部 Editor，也不通过 PropertyField 调用其自定义绘制器。
            if (_canEditSelection)
            {
                _dataEditor = UnityEditor.Editor.CreateEditor(entry);
                if (_dataEditor && _dataEditor is not ScriptableObjectDataInspector)
                {
                    _details.Add(new InspectorElement(_dataEditor));
                    return;
                }
            }
            else
            {
                string reason = !_canEditRoot ? "当前配表只读。" :
                    Controller.IsOwned(current, entry) ? "当前条目只读。" : "外部引用 · 只读。可定位原资产，或在列表中解除引用。";
                _details.Add(new HelpBox(reason, HelpBoxMessageType.Info));
            }

            _entryFields = new SerializedObject(entry);
            var basic = AddRegion(_details, "yl-card");
            var fields = new Foldout { text = "基础信息", value = true };
            basic.Add(fields);
            _nameField = new TextField("名称") { name = "data-name", isDelayed = true };
            _idField = new IntegerField("ID") { name = "data-id", isDelayed = true };
            _idField.AddToClassList("yl-form-number");
            AddDataField(fields, _nameField);
            AddDataField(fields, _idField);
            _conflict = YLEditorForm.AddIssue(fields, "data-conflict", warning: true);
            YLEditorForm.SetIssue(_conflict, null);
            _nameField.RegisterValueChangedCallback(evt =>
                Rename(entry, entry.id, evt.newValue, evt.previousValue == (entry.configName ?? string.Empty)));
            _idField.RegisterValueChangedCallback(evt =>
                Rename(entry, evt.newValue, entry.configName, evt.previousValue == entry.id, editingId: true));
            if (entry.parent != current)
            {
                var owner = new Label(entry.parent ? $"所属配表  {TableName(entry.parent)}" : "尚未关联所属配表")
                {
                    enableRichText = false,
                    tooltip = entry.parent ? AssetDatabase.GetAssetPath(entry.parent) : null
                };
                owner.AddToClassList("yl-muted");
                owner.style.whiteSpace = WhiteSpace.Normal;
                fields.Add(owner);
            }
            var icon = new Foldout { text = "图标", value = false };
            fields.Add(icon);
            AddString(icon, "Project ID", "icon.projectName", entry.icon?.projectName);
            AddString(icon, "项目内路径", "icon.iconName", entry.icon?.iconName);
            _preview = AddButton(icon, "data-preview", "", () => EditorGUIUtility.PingObject(_preview.userData as Texture));
            AddString(fields, "描述", nameof(entry.description), entry.description, multiline: true);
            _nameField.SetEnabled(_canEditSelection);
            _idField.SetEnabled(_canEditSelection);

            var custom = new Foldout { text = "自定义属性", value = true };
            using var property = _entryFields.GetIterator();
            bool enter = true;
            while (property.NextVisible(enter))
            {
                enter = false;
                if (!ScriptableObjectDataInspector.IsCustomField(property))
                {
                    continue;
                }
                AddCustomProperty(custom, property, _canEditSelection);
            }
            if (custom.childCount > 0)
            {
                AddRegion(_details, "yl-card").Add(custom);
            }
            if (_canEditSelection)
            {
                _details.Bind(_entryFields);
            }
        }

        private void AddString(VisualElement parent, string label, string path, string value, bool multiline = false)
        {
            var text = new TextField(label) { multiline = multiline, value = value ?? "", name = "data-" + path };
            if (multiline)
            {
                var heading = new Label(label);
                heading.AddToClassList("yl-form-label");
                heading.AddToClassList("yl-form-next");
                parent.Add(heading);
                text.label = null;
                text.AddToClassList("data-description");
            }
            if (_canEditSelection)
            {
                text.bindingPath = path;
            }
            else
            {
                text.isReadOnly = true;
            }
            if (multiline)
            {
                parent.Add(text);
            }
            else
            {
                AddDataField(parent, text);
            }
        }

        private static void AddDataField(VisualElement parent, VisualElement field)
        {
            field.AddToClassList("yl-form-field");
            field.AddToClassList("yl-form-item");
            parent.Add(field);
        }

        private void AddCustomProperty(VisualElement parent, SerializedProperty property, bool editable)
        {
            if (!editable)
            {
                AddReadOnlyField(parent, property);
                return;
            }

            // 枚举器会移到下一个字段。自绘器在本次绑定内借用同一游标，解绑后不能再访问。
            var copy = property.Copy();
            var source = copy.serializedObject;
            bool IsCurrent() => !_isRootChangePending && (ReferenceEquals(source, _rootFields)
                ? Controller.CanEditRoot(current)
                : ReferenceEquals(source, _entryFields) && Controller.CanEditEntry(current, _selected));

            var custom = YLEditorForm.CreateCustomDrawer(copy, IsCurrent, reload =>
            {
                if (source.hasModifiedProperties)
                {
                    source.ApplyModifiedProperties();
                }
                if (reload)
                {
                    RequestRefresh();
                }
            });
            if (custom != null)
            {
                var drawers = ReferenceEquals(source, _rootFields) ? _rootDrawers : _entryDrawers;
                drawers.Add(copy);
                custom.name = "data-custom-" + copy.propertyPath;
                parent.Add(custom);
                return;
            }

            var field = new PropertyField(copy);
            YLEditorForm.StyleProperty(field, property);
            parent.Add(field);
        }

        private static void ReleaseDrawers(List<SerializedProperty> drawers)
        {
            foreach (var property in drawers)
            {
                property.Dispose();
            }
            drawers.Clear();
        }

        private static void AddReadOnlyField(VisualElement parent, SerializedProperty property)
        {
            if (property.hasVisibleChildren && (property.isArray ||
                property.propertyType is SerializedPropertyType.Generic or SerializedPropertyType.ManagedReference))
            {
                // 仅在展开时读取这一层。迭代器在建表后就会释放，不能跨回调保留。
                var source = property.serializedObject;
                string path = property.propertyPath;
                var foldout = new Foldout { text = property.displayName, value = false, tooltip = property.tooltip };
                foldout.RegisterValueChangedCallback(evt =>
                {
                    if (evt.target != foldout || !evt.newValue || foldout.childCount != 0 || foldout.panel == null)
                    {
                        return;
                    }
                    using var child = source.FindProperty(path);
                    if (child == null)
                    {
                        return;
                    }
                    using var end = child.GetEndProperty();
                    bool descend = true;
                    while (child.NextVisible(descend) && !SerializedProperty.EqualContents(child, end))
                    {
                        descend = false;
                        AddReadOnlyField(foldout, child);
                    }
                });
                parent.Add(foldout);
                return;
            }

            VisualElement field = property.propertyType switch
            {
                SerializedPropertyType.ObjectReference => new ObjectField(property.displayName)
                {
                    objectType = typeof(UnityEngine.Object),
                    value = property.objectReferenceValue
                },
                SerializedPropertyType.AnimationCurve => new CurveField(property.displayName) { value = property.animationCurveValue },
                SerializedPropertyType.Gradient => new GradientField(property.displayName) { value = property.gradientValue },
                _ => new TextField(property.displayName) { value = ScriptableObjectDataInspector.ReadOnlyText(property) }
            };
            field.tooltip = property.tooltip;
            field.SetEnabled(false);
            AddDataField(parent, field);
        }

        private void Rename(ScriptableObjectData entry, int id, string displayName, bool fieldUnchanged,
            bool editingId = false)
        {
            if (_selected != entry || !_canEditSelection || !Controller.CanEditEntry(current, entry))
            {
                RequestRefresh();
                return;
            }

            // 只更新本次提交字段的冲突。修改 ID 不代表用户已核对名称，反之亦然。
            if (editingId)
            {
                _rejectedId = fieldUnchanged ? null : id;
            }
            else
            {
                _rejectedName = fieldUnchanged ? null : displayName ?? "";
            }
            UpdateConflict(entry);
            if (fieldUnchanged)
            {
                RunAuthorCommand(() => Controller.RenameData(current, entry, id, displayName), "修改条目名称或 ID 失败");
            }
            else
            {
                RequestRefresh();
            }
            _nameField.SetValueWithoutNotify(entry.configName ?? string.Empty);
            _idField.SetValueWithoutNotify(entry.id);
            if (!MatchesSearch(entry))
            {
                _entries.SetSelection(_entries.VisibleSelection);
                _search.value = string.Empty;
            }
        }

        private void UpdateConflict(ScriptableObjectData entry)
        {
            if (_rejectedName == (entry.configName ?? ""))
            {
                _rejectedName = null;
            }
            if (_rejectedId == entry.id)
            {
                _rejectedId = null;
            }
            string fields = (_rejectedName != null, _rejectedId.HasValue) switch
            {
                (true, true) => "名称和 ID",
                (true, false) => "名称",
                (false, true) => "ID",
                _ => null
            };
            YLEditorForm.SetIssue(_conflict, fields == null ? null : $"其他位置已修改{fields}，请核对后重试");
        }

        private void UpdateDetails(ScriptableObjectData entry)
        {
            _heading.text = EntryName(entry);
            _identity.text = $"ID {entry.id}";
            _heading.tooltip = $"{_heading.text} · {_identity.text}\n{entry.GetType().FullName}";
            if (_nameField == null)
            {
                return;
            }
            UpdateConflict(entry);
            var focus = _details.focusController?.focusedElement as VisualElement;
            if (focus == null || focus != _nameField && !_nameField.Contains(focus))
            {
                _nameField.SetValueWithoutNotify(entry.configName ?? string.Empty);
            }
            if (focus == null || focus != _idField && !_idField.Contains(focus))
            {
                _idField.SetValueWithoutNotify(entry.id);
            }
            var icon = IconInfoDrawer.GetPreview(entry.icon?.projectName, entry.icon?.iconName);
            _preview.userData = icon.image;
            _preview.SetEnabled(icon.image && AssetDatabase.Contains(icon.image));
            _preview.style.backgroundImage = icon.image is Texture2D image ? new StyleBackground(image) : default;
            _preview.text = icon.image ? "" : icon.text;
            _preview.tooltip = icon.tooltip;
        }
    }
}
