using System;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Equipment;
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

            var icon = new Foldout { name = "domain-icon", text = "图标", value = false };
            var caption = icon.Q<Label>();
            if (caption != null)
            {
                caption.style.minWidth = 0;
                caption.style.overflow = Overflow.Hidden;
                caption.style.textOverflow = TextOverflow.Ellipsis;
                caption.enableRichText = false;
            }
            icon.AddToClassList("yl-form-next");
            parent.Add(icon);
            var preview = new Image { pickingMode = PickingMode.Ignore };
            preview.style.flexGrow = 1;
            preview.style.minWidth = 0;
            preview.style.minHeight = 0;
            var locate = new Button(() => EditorGUIUtility.PingObject(preview.image));
            locate.style.width = 48;
            locate.style.height = 48;
            locate.style.alignSelf = Align.FlexStart;
            locate.Add(preview);
            AddAddress(icon, project, null, null, Refresh);
            AddAddress(icon, path, project, typeof(Object), Refresh);
            icon.Add(locate);
            icon.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == icon && evt.newValue)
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
                bool assigned = !string.IsNullOrEmpty(project.stringValue) && !string.IsNullOrEmpty(path.stringValue);
                string address = assigned ? $"{project.stringValue}/{path.stringValue}" : "未设置";
                icon.text = "图标    " + address;
                icon.tooltip = address;
                locate.style.display = assigned ? DisplayStyle.Flex : DisplayStyle.None;
                if (assigned && icon.value)
                {
                    var content = EditorAssetTool.GetTextureGuiContent(project.stringValue, path.stringValue);
                    preview.image = content.image;
                    locate.tooltip = content.tooltip;
                }
            }
        }

        private void AddAddress(VisualElement parent, SerializedProperty property, SerializedProperty project,
            Type assetType, Action refresh = null)
        {
            bool prefabField = _target is EquipmentConfigData && property.depth == 0;
            bool isProject = project == null;
            string label = isProject ? "Project ID" : "项目内路径";
            var row = AddRow(parent);
            var field = new TextField(label) { name = "domain-" + property.propertyPath, isDelayed = true };
            field.AddToClassList("yl-form-field");
            field.SetValueWithoutNotify(property.stringValue);
            Label error = null;
            field.RegisterValueChangedCallback(evt =>
            {
                if (CanChange())
                {
                    YLEditorForm.SetIssue(error, null);
                    SetString(property, field, evt.previousValue, evt.newValue);
                    refresh?.Invoke();
                }
            });
            row.Add(field);
            var button = new Button { text = "选择", tooltip = "选择" + label };
            YLEditorMenu.BindTrigger(button);
            row.Add(button);
            error = YLEditorForm.AddIssue(parent, field.name + "-error");
            YLEditorForm.SetIssue(error, null);
            bool CanChange() => CanEdit &&
                (!prefabField || ((EquipmentConfigData)_target).equipmentType == EquipmentType.Asset);

            button.clicked += () =>
            {
                if (!CanChange())
                {
                    return;
                }
                _serialized.UpdateIfRequiredOrScript();
                string original = property.stringValue;
                string projectId = project?.stringValue;
                var menu = new YLEditorMenu();
                try
                {
                    var settings = AddressableAssetSettingsDefaultObject.Settings;
                    var choices = isProject ? EquipmentAuthoring.GetProjects(settings).ToArray()
                        : EquipmentAuthoring.GetAddresses(settings, projectId, assetType);
                    foreach (string choice in choices)
                    {
                        menu.Add(choice, () => Choose(choice), isChecked: choice == original);
                    }
                    if (choices.Length == 0)
                    {
                        menu.Add("暂无可选项", null, isProject ? "没有可选的 Project ID。" : "该项目下没有匹配的资源。");
                    }
                    YLEditorForm.SetIssue(error, null);
                    menu.Open(button);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    YLEditorForm.SetIssue(error, ex.Message);
                }

                void Choose(string value)
                {
                    if (!CanChange())
                    {
                        return;
                    }
                    _serialized.UpdateIfRequiredOrScript();
                    if (original != property.stringValue || projectId != project?.stringValue)
                    {
                        field.SetValueWithoutNotify(property.stringValue);
                        refresh?.Invoke();
                        return;
                    }
                    field.value = value;
                }
            };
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
