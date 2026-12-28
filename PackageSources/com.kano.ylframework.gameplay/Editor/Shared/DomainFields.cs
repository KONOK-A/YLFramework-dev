using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Buff;
using YLFramework.Editor.Buff;
using YLFramework.Editor.Common;
using YLFramework.Editor.Equipment;
using YLFramework.Editor.Mission;
using YLFramework.Editor.Skill;
using YLFramework.Equipment;
using YLFramework.Mission;
using YLFramework.Skill;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Domain
{
    /// <summary>一个窗口当前条目的属性与控件。切换选择时由窗口先解绑，再释放序列化视图。</summary>
    internal sealed partial class DomainFields : IDisposable
    {
        private readonly Object _target;
        private readonly ScriptableObject _owner;
        private ObjectField _parent;
        private YLEditorForm.IconField _icon;
        private readonly SerializedObject _serialized;
        private readonly Action<string, bool> _changed;
        private readonly Dictionary<string, SerializedProperty> _fields = new();
        private readonly HashSet<string> _assigned = new();
        private readonly List<PropertyField> _bindings = new();
        private bool _disposed;

        internal DomainFields(Object target, Action<string, bool> changed, ScriptableObject owner = null)
        {
            _target = target;
            _owner = owner;
            _changed = changed;
            _serialized = new SerializedObject(target);
            foreach (var field in _serialized.GetAllSerializedProperty())
            {
                DomainInspectorFields.TryCollectVisibleField(field, _fields);
            }
        }

        private bool CanEdit => !_disposed && DomainInspectorFields.CanEditEntry(_target, _owner);

        internal Foldout AddSection(VisualElement parent, string title, params string[] fieldNames)
        {
            var section = new Foldout { text = title, value = true };
            section.AddToClassList("yl-form-section");
            section.AddToClassList("yl-card");
            parent.Add(section);
            foreach (string field in fieldNames)
            {
                AddField(section, field);
            }
            return section;
        }

        internal void AddField(VisualElement parent, string fieldName) => AddSpecial(parent, fieldName, AddStandard);

        // 外部声明的特性优先，专有控件借用属性，生命周期不超过这次选择。
        internal void AddSpecial(VisualElement parent, string fieldName, Action<VisualElement, SerializedProperty> add)
        {
            if (!_fields.TryGetValue(fieldName, out var property) || !_assigned.Add(fieldName))
            {
                return;
            }

            var custom = YLEditorForm.CreateCustomDrawer(property, () => !_disposed && _target,
                reload => ApplyCustom(fieldName, reload), () => CanEdit);
            if (custom == null)
            {
                add(parent, property);
                return;
            }
            custom.name = "domain-" + fieldName;
            parent.Add(custom);
        }

        internal Foldout AddCustomFields(VisualElement parent)
        {
            Foldout section = null;
            foreach (var name in _fields.Keys)
            {
                if (!_assigned.Contains(name))
                {
                    section ??= AddSection(parent, "自定义属性");
                    AddSpecial(section, name, AddProperty);
                }
            }
            return section;
        }

        internal void AddCollection(VisualElement parent, string fieldName, string title) =>
            AddSpecial(parent, fieldName, (group, property) => AddProperty(group, property, title));

        private void AddProperty(VisualElement parent, SerializedProperty property) => AddProperty(parent, property, null);

        private void AddProperty(VisualElement parent, SerializedProperty property, string label)
        {
            string path = property.propertyPath;
            var value = property.contentHash;
            var input = new EntryPropertyField(this) { name = "domain-" + path, label = label };
            if (label != null)
            {
                input.AddToClassList("yl-form-section");
                input.AddToClassList("yl-card");
            }
            YLEditorForm.StyleProperty(input, property);
            parent.Add(input);
            input.BindProperty(property);
            _bindings.Add(input);
            input.RegisterValueChangeCallback(_ =>
            {
                var focused = input.focusController?.focusedElement as VisualElement;
                ObserveChange(focused != null && (focused == input || input.Contains(focused)));
            });
            // 自定义 PropertyDrawer 可能下一帧才发变更通知。焦点离开前同步已写入的值，
            // 后续同值通知（包括初次挂载）不再重复执行命令。
            input.RegisterCallback<FocusOutEvent>(_ => ObserveChange(true));

            void ObserveChange(bool localEdit)
            {
                if (_disposed || !_target)
                {
                    return;
                }

                var current = property.contentHash;
                if (value == current)
                {
                    return;
                }
                value = current;
                // 外部同步只更新显示，不能补写 parent 或保存其他窗口尚未提交的改动。
                if (!localEdit || !CanEdit)
                {
                    return;
                }
                if (AssignMissingParent())
                {
                    _serialized.ApplyModifiedProperties();
                }
                Notify(path);
            }
        }

        // Unity 在子控件收到 ChangeEvent<T> 时直接应用绑定，PropertyField 的通知已晚于写入。
        // 只在捕获阶段拦截过期绑定的值变更，输入法、焦点和未绑定控件照常处理。
        private sealed class EntryPropertyField : PropertyField
        {
            private readonly DomainFields _fields;

            internal EntryPropertyField(DomainFields fields)
            {
                _fields = fields;
#if !UNITY_6000_0_OR_NEWER
                // 2022 按事件类别构建传播路径。注册整数回调后其他值类型也会经过 HandleEvent。
                RegisterCallback<ChangeEvent<int>>(CheckBinding, TrickleDown.TrickleDown);
#endif
            }

#if UNITY_6000_0_OR_NEWER
            [EventInterest(typeof(ChangeEvent<int>))]
            protected override void HandleEventTrickleDown(EventBase evt)
            {
                if (evt is IChangeEvent)
                {
                    CheckBinding(evt);
                }
                base.HandleEventTrickleDown(evt);
            }
#else
            [Obsolete("Unity 2022 尚未提供 HandleEventTrickleDown。")]
            public override void HandleEvent(EventBase evt)
            {
                if (evt.propagationPhase == PropagationPhase.TrickleDown && evt is IChangeEvent and not ChangeEvent<int>)
                {
                    CheckBinding(evt);
                }
                base.HandleEvent(evt);
            }
#endif

            private void CheckBinding(EventBase evt)
            {
                if (evt.target is IBindable field && !string.IsNullOrEmpty(field.bindingPath) && !_fields.CanEdit)
                {
                    evt.StopPropagation();
                }
            }
        }

        private void ApplyCustom(string path, bool reload)
        {
            // 业务绘制器也可能在回调内自行应用属性，仍须转发其刷新请求。
            if (_serialized.hasModifiedProperties)
            {
                AssignMissingParent();
                _serialized.ApplyModifiedProperties();
            }
            Notify(path, reload);
        }

        private void AddStandard(VisualElement parent, SerializedProperty property)
        {
            string label = DomainInspectorFields.LabelFor(property) ?? property.displayName;
            switch (property.name)
            {
                case "m_Script":
                case "parent":
                    bool isScript = property.name == "m_Script";
                    var reference = new ObjectField(isScript ? "配置脚本" : label)
                    {
                        name = "domain-" + property.name,
                        objectType = isScript ? typeof(MonoScript) : typeof(ScriptableObject),
                        allowSceneObjects = false,
                        value = property.objectReferenceValue
                    };
                    if (property.name == "parent")
                    {
                        _parent = reference;
                    }
                    reference.SetEnabled(false);
                    if (!isScript && _owner && property.objectReferenceValue == _owner)
                    {
                        // 已有上方选表栏，只在未登记或借用时展示所属表。
                        reference.style.display = DisplayStyle.None;
                    }
                    reference.AddToClassList("yl-form-field");
                    reference.AddToClassList("yl-form-next");
                    parent.Add(reference);
                    return;
                case "id":
                    AddId(parent, property);
                    return;
                case "icon":
                    AddIcon(parent, property);
                    return;
                case nameof(SkillConfigData.skillClassFullName):
                    AddScript(parent, property, nameof(SkillConfigData.skillClassGuid), typeof(SkillBase), "技能", null);
                    return;
                case nameof(BuffConfigData.buffClassFullName):
                    AddScript(parent, property, nameof(BuffConfigData.buffClassGuid), typeof(BuffBase), "Buff", "无");
                    return;
                case nameof(MissionConfigData.missionTypeClassFullName):
                    AddScript(parent, property, nameof(MissionConfigData.missionTypeGuid), typeof(MissionBase), "任务", "清除绑定");
                    return;
                case nameof(EquipmentConfigData.projectName) when _target is EquipmentConfigData:
                    AddAddress(parent, property, null, null);
                    return;
                case nameof(EquipmentConfigData.assetName) when _target is EquipmentConfigData:
                    AddAddress(parent, property, _fields[nameof(EquipmentConfigData.projectName)], typeof(GameObject));
                    return;
                case "description":
                    var description = new TextField { multiline = true, name = "domain-description", tooltip = property.tooltip };
                    description.style.whiteSpace = WhiteSpace.Normal;
                    description.style.minHeight = 48;
                    description.style.flexShrink = 0;
                    description.SetValueWithoutNotify(property.stringValue);
                    description.RegisterValueChangedCallback(evt =>
                        SetString(property, description, evt.previousValue, evt.newValue));
                    var heading = new Label("描述");
                    heading.AddToClassList("yl-form-label");
                    heading.AddToClassList("yl-form-next");
                    parent.Add(heading);
                    parent.Add(description);
                    return;
            }

            string path = property.propertyPath;
            switch (property.propertyType)
            {
                case SerializedPropertyType.String:
                    var text = new TextField(label) { name = "domain-" + path, tooltip = property.tooltip };
                    string displayed = property.stringValue;
                    YLEditorForm.AddField(parent, text, displayed, value =>
                    {
                        SetString(property, text, displayed, value);
                        displayed = text.value;
                    });
                    break;
                case SerializedPropertyType.Float:
                    var number = new FloatField(label) { name = "domain-" + path, tooltip = property.tooltip };
                    number.AddToClassList("yl-form-number");
                    YLEditorForm.AddField(parent, number, property.floatValue, value =>
                    {
                        if (CanEdit)
                        {
                            _serialized.UpdateIfRequiredOrScript();
                            property.floatValue = value;
                            Apply(path);
                        }
                    });
                    break;
                case SerializedPropertyType.Boolean:
                    YLEditorForm.AddField(parent, new Toggle { name = "domain-" + path, text = label, tooltip = property.tooltip },
                        property.boolValue, value =>
                        {
                            if (CanEdit)
                            {
                                _serialized.UpdateIfRequiredOrScript();
                                property.boolValue = value;
                                Apply(path);
                            }
                        });
                    break;
                case SerializedPropertyType.Enum:
                    var labels = property.enumDisplayNames;
                    var choices = new YLEditorMenu.SelectField<int>(label, Enumerable.Range(0, labels.Length).ToList(),
                        property.enumValueIndex, index => index < 0 ? "无效选项" : labels[index])
                    {
                        name = "domain-" + path,
                        tooltip = property.tooltip
                    };
                    YLEditorForm.AddField(parent, choices, property.enumValueIndex, index =>
                    {
                        if (CanEdit)
                        {
                            _serialized.UpdateIfRequiredOrScript();
                            property.enumValueIndex = index;
                            Apply(path);
                        }
                    });
                    break;
                default:
                    AddProperty(parent, property);
                    break;
            }
        }

        private void AddId(VisualElement parent, SerializedProperty property)
        {
            var field = new IntegerField("ID") { isDelayed = true, name = "domain-id", tooltip = "在项目同类配表中保持唯一。" };
            field.AddToClassList("yl-form-number");
            Label error = null;
            int displayed = property.intValue;
            YLEditorForm.AddField(parent, field, displayed, id =>
            {
                if (!CanEdit)
                {
                    return;
                }
                _serialized.UpdateIfRequiredOrScript();
                if (property.intValue != displayed)
                {
                    displayed = property.intValue;
                    field.SetValueWithoutNotify(displayed);
                    YLEditorForm.SetIssue(error, "ID 已被外部修改，已显示新值，请重新输入。");
                    return;
                }
                if (property.intValue == id)
                {
                    return;
                }
                string message = _target switch
                {
                    SkillConfigData => CustomSkillConfigDataIdGui.SetId(property, id, _owner),
                    BuffConfigData => CustomBuffConfigDataIdGui.SetId(property, id, _owner),
                    MissionConfigData => CustomMissionConfigDataIdGui.SetId(property, id, _owner),
                    EquipmentConfigData => CustomEquipmentConfigDataIdGui.SetId(property, id),
                    _ => throw new InvalidOperationException("该条目需要自己的 ID 校验。")
                };
                YLEditorForm.SetIssue(error, message);
                if (message != null)
                {
                    field.SetValueWithoutNotify(property.intValue);
                    return;
                }
                if (_target is EquipmentConfigData)
                {
                    _serialized.ApplyModifiedProperties();
                }
                displayed = id;
                Notify(property.propertyPath, true);
            });
            error = YLEditorForm.AddIssue(parent, "domain-id-error");
            YLEditorForm.SetIssue(error, null);
        }

        private void SetString(SerializedProperty property, TextField field, string previous, string value)
        {
            if (!CanEdit)
            {
                return;
            }
            _serialized.UpdateIfRequiredOrScript();
            // 聚焦期间可能暂缓重建详情。外部已改动同一字段时，先显示新值再接受后续输入。
            if (property.stringValue != previous)
            {
                field.SetValueWithoutNotify(property.stringValue);
                return;
            }
            property.stringValue = value;
            Apply(property.propertyPath);
        }

        private bool AssignMissingParent() =>
            _owner && _target is not EffectData && _fields.TryGetValue("parent", out var parent) &&
            !parent.objectReferenceValue &&
            DomainInspectorFields.EnsureParent(_serialized, _owner);

        private void Apply(string path)
        {
            AssignMissingParent();
            if (_serialized.ApplyModifiedProperties())
            {
                Notify(path);
            }
        }

        private void Notify(string path, bool reload = false)
        {
            if (_owner && _parent != null && !_parent.value)
            {
                _parent.SetValueWithoutNotify(_fields["parent"].objectReferenceValue);
                _parent.style.display = _parent.value == _owner ? DisplayStyle.None : DisplayStyle.Flex;
            }
            if (_target is EquipmentConfigData equipment)
            {
                EquipmentConfigDataInspector.SaveEditedEntry(equipment);
            }
            _changed(path, reload);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _icon?.Release();
            _icon = null;
            foreach (var binding in _bindings)
            {
                binding.Unbind();
            }
            _bindings.Clear();
            foreach (var property in _fields.Values)
            {
                property.Dispose();
            }
            _fields.Clear();
            _serialized.Dispose();
        }
    }
}
