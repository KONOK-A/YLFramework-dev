using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Resource;
using YLFramework.Equipment;
using YLFramework.Foundation;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Domain
{
    internal sealed partial class DomainFields
    {
        private void AddScript(VisualElement parent, SerializedProperty property, string guidPath, Type baseType,
            string label, string clearLabel)
        {
            var row = AddRow(parent);
            var select = new Button { name = "domain-" + property.name, enableRichText = false };
            select.style.flexGrow = 1;
            select.style.flexShrink = 1;
            select.style.minWidth = 0;
            select.style.overflow = Overflow.Hidden;
            select.style.textOverflow = TextOverflow.Ellipsis;
            select.AddToClassList("gameplay-script-choice");
            YLEditorMenu.BindTrigger(select);
            row.Add(select);
            var open = new Button(() => DomainRootInspectorGUI.OpenAsset(Resolve())) { text = "打开" };
            var locate = new Button(() => DomainRootInspectorGUI.SelectAsset(Resolve())) { text = "定位", tooltip = "在 Project 中定位脚本" };
            row.Add(open);
            row.Add(locate);
            var warning = YLEditorForm.AddIssue(parent, "domain-script-warning", warning: true);
            Refresh();

            string Resolve()
            {
                if (_disposed || !_target)
                {
                    return null;
                }
                _serialized.UpdateIfRequiredOrScript();
                using var guid = _serialized.FindProperty(guidPath);
                return new DomainScriptIndex(baseType, DomainScriptIndex.Scripts)
                    .Resolve(guid.stringValue, property.stringValue).Guid;
            }

            void Refresh()
            {
                string fullName = property.stringValue;
                bool empty = string.IsNullOrEmpty(fullName);
                Type type = empty ? null : AssemblyTool.GetType(fullName);
                bool canBind = DomainTypeRules.CanBind(baseType, type);
                select.text = type?.Name ?? (empty ? $"选择{label}脚本" : "脚本未找到");
                select.tooltip = empty ? $"选择可实例化的 {baseType.Name} 脚本。" : fullName;
                open.SetEnabled(canBind);
                locate.SetEnabled(canBind);
                YLEditorForm.SetIssue(warning, empty || canBind ? null : $"当前{label}脚本无法解析或实例化，请重新选择。");
            }

            select.clicked += () =>
            {
                if (!CanEdit)
                {
                    return;
                }
                _serialized.UpdateIfRequiredOrScript();
                using var guid = _serialized.FindProperty(guidPath);
                string previousName = property.stringValue;
                string previousGuid = guid.stringValue;
                var menu = new YLEditorMenu();
                if (clearLabel != null)
                {
                    menu.Add(clearLabel, () => Bind("", ""), isChecked: string.IsNullOrEmpty(previousName));
                    menu.AddSeparator();
                }
                bool hasOptions = false;
                foreach (var group in DomainScriptField.Candidates(baseType))
                {
                    hasOptions = true;
                    var entry = group.First();
                    menu.Add(group.Key, () => Bind(entry.Guid, group.Key),
                        group.Count() > 1 ? "类型全名重复" : null, isChecked: previousName == group.Key);
                }
                if (!hasOptions)
                {
                    menu.Add($"没有可实例化的 {baseType.Name} 脚本", null, "请检查脚本类型和可见性。");
                }
                menu.Open(select);

                void Bind(string selectedGuid, string selectedType)
                {
                    if (!CanEdit)
                    {
                        return;
                    }
                    _serialized.UpdateIfRequiredOrScript();
                    using var currentGuid = _serialized.FindProperty(guidPath);
                    if (currentGuid.stringValue != previousGuid || property.stringValue != previousName)
                    {
                        Refresh();
                        return;
                    }
                    if (DomainScriptField.TryBind(_target, property.propertyPath, guidPath, baseType,
                        selectedGuid, selectedType, _owner))
                    {
                        _serialized.Update();
                        Refresh();
                        Notify(property.propertyPath);
                    }
                }
            };
        }

        private void AddIcon(VisualElement parent, SerializedProperty property)
        {
            var project = property.FindPropertyRelative("projectName");
            var path = property.FindPropertyRelative("iconName");
            _fields.Add(project.propertyPath, project);
            _fields.Add(path.propertyPath, path);
            _assigned.Add(project.propertyPath);
            _assigned.Add(path.propertyPath);

            _icon = new YLEditorForm.IconField("domain-preview") { name = "domain-icon" };
            _icon.AddToClassList("yl-form-next");
            parent.Add(_icon);
            AddAddress(_icon.Inputs, project, null, null, Refresh);
            AddAddress(_icon.Inputs, path, project, typeof(Object), Refresh);
            _icon.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == _icon && evt.newValue)
                {
                    Refresh();
                }
            });
            Refresh();

            void Refresh()
            {
                if (_disposed || !_target)
                {
                    return;
                }
                // 收起时只读地址。首次展开才解析，已知的异常在再次收起时仍可见。
                string projectId = project.stringValue;
                string address = path.stringValue;
                var preview = _icon.value ? EditorAssetTool.GetIconPreview(projectId, address) : default;
                _icon?.Bind(projectId, address, preview);
            }
        }

        private void AddAddress(VisualElement parent, SerializedProperty property, SerializedProperty project,
            Type assetType, Action refresh = null)
        {
            bool prefabField = _target is EquipmentConfigData && property.depth == 0;
            bool isProject = project == null;
            string label = isProject ? "Project ID" : "项目内路径";
            var field = new TextField(label) { name = "domain-" + property.propertyPath, isDelayed = true };
            field.SetValueWithoutNotify(property.stringValue);
            ResourceAddressField.AddPicker(parent, field, assetType, CanChange, Read, refresh);
            var conflict = prefabField ? YLEditorForm.AddIssue(parent, field.name + "-error") : null;
            if (conflict != null)
            {
                YLEditorForm.SetIssue(conflict, null);
            }
            field.RegisterValueChangedCallback(evt =>
            {
                if (!CanChange())
                {
                    // 失焦提交前可能已切换装备来源，或条目已被解除登记。
                    if (!_disposed && _target)
                    {
                        _serialized.UpdateIfRequiredOrScript();
                        field.SetValueWithoutNotify(property.stringValue);
                    }
                    return;
                }
                if (conflict != null)
                {
                    YLEditorForm.SetIssue(conflict, null);
                }
                SetString(property, field, evt.previousValue, evt.newValue);
                refresh?.Invoke();
            });

            bool CanChange() => CanEdit &&
                (!prefabField || ((EquipmentConfigData)_target).equipmentType == EquipmentType.Asset);

            (string Project, string Value) Read()
            {
                _serialized.UpdateIfRequiredOrScript();
                return (project?.stringValue, property.stringValue);
            }
        }

        private static VisualElement AddRow(VisualElement parent)
        {
            var row = new VisualElement();
            row.AddToClassList("yl-form-row");
            row.AddToClassList("yl-form-next");
            parent.Add(row);
            return row;
        }
    }
}
