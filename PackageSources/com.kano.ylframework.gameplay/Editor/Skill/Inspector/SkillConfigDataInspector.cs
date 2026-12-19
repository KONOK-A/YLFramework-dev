using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.Attributes;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Skill;

namespace YLFramework.Editor.Skill
{

    /// <summary>技能条目及派生数据的 Inspector，普通面板只读，专用窗口使用领域绘制器编辑源定义。</summary>
    [CustomEditor(typeof(SkillConfigData), true)]
    public class SkillConfigDataInspector : UnityEditor.Editor
    {

        private static SkillConfigDataInspector _instance;

        /// <summary>供技能配置窗口按需创建并共享的 Inspector，选择缓存由窗口停用时释放。</summary>
        public static SkillConfigDataInspector Instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = CreateInstance<SkillConfigDataInspector>();
                }

                return _instance;
            }
        }

        private SkillConfigData _currentSkillConfigData;
        private SerializedObject _currentSerializedObject;
        private readonly Dictionary<string, SerializedProperty> _fields = new();
        private Action<SerializedProperty, ConfigsWindow> _drawField;
        private readonly List<SerializedProperty> _customFields = new();
        private bool _showBasics = true;
        private bool _showIcon;
        private bool _showParameters = true;
        private bool _showBinding = true;
        private bool _showCustomFields = true;

        private static readonly string[] _basicFields =
        {
            nameof(SkillConfigData.skillName), nameof(SkillConfigData.id), nameof(SkillConfigData.parent),
            nameof(SkillConfigData.icon), nameof(SkillConfigData.description)
        };

        private static readonly string[] _parameterFields =
        {
            nameof(SkillConfigData.cooldownSeconds), nameof(SkillConfigData.duration),
            nameof(SkillConfigData.allowCancellation)
        };

        private static readonly string[] _bindingFields = { nameof(SkillConfigData.skillClassFullName), "m_Script" };

        /// <summary>在普通资产 Inspector 中以禁用状态绘制默认数据。</summary>
        public override void OnInspectorGUI()
        {
            DomainInspectorFields.DrawReadOnly(serializedObject);
        }

        /// <summary>绘制窗口中的技能详情，应用字段修改并更新 ID 选择、配表缓存和需要重载的列表树。</summary>
        internal void OnInspectorGUI(SkillConfigData data, ConfigsWindow window, SkillsConfig skillsConfig)
        {
            BindSelection(data);
            if (!data)
            {
                return;
            }

            _currentSerializedObject.Update();
            if (_fields.TryGetValue(nameof(SkillConfigData.parent), out var parent) && !parent.objectReferenceValue)
            {
                parent.objectReferenceValue = skillsConfig;
            }

            _drawField ??= DrawField;
            DomainInspectorFields.DrawSection(ref _showBasics, "基础信息", _basicFields, _fields, window, _drawField);
            DomainInspectorFields.DrawSection(ref _showParameters, "技能参数", _parameterFields, _fields, window, _drawField);

            if (_fields.TryGetValue(nameof(SkillConfigData.simultaneousSkillIds), out var simultaneousSkills))
            {
                EditorGUILayout.Space(6);
                DrawField(simultaneousSkills, window);
            }

            DomainInspectorFields.DrawSection(ref _showBinding, "脚本绑定", _bindingFields, _fields, window, _drawField);
            if (_customFields.Count != 0 && DomainInspectorFields.DrawSection(ref _showCustomFields, "自定义属性"))
            {
                foreach (var field in _customFields)
                {
                    DrawField(field, window);
                }
            }
        }

        private void DrawField(SerializedProperty property, ConfigsWindow window)
        {
            if (property.name == nameof(SkillConfigData.icon))
            {
                var icon = _currentSkillConfigData.icon;
                if (!DomainInspectorFields.DrawIconHeader(ref _showIcon, "技能图标", icon?.projectName, icon?.iconName))
                {
                    return;
                }
            }

            var drawer = DomainInspectorFields.GetDrawer(property, _attributes, _drawers);
            int previousId = _currentSkillConfigData.id;
            EditorGUI.BeginChangeCheck();
            if (drawer != null)
            {
                drawer.OnPropertyGui(property);
            }
            else
            {
                DrawDefaultField(property);
            }

            if (!EditorGUI.EndChangeCheck())
            {
                return;
            }

            _currentSerializedObject.ApplyModifiedProperties();
            if (_currentSkillConfigData.parent)
            {
                _currentSkillConfigData.parent.ClearCache();
            }

            if (_currentSkillConfigData.id != previousId)
            {
                window.SetSelection(_currentSkillConfigData.id);
            }
            else if (property.name == nameof(SkillConfigData.skillName))
            {
                window.SkillListTree.RefreshName(_currentSkillConfigData.id);
            }
            else if (drawer != null && drawer.ReloadTreeViewOnValueChange && property.name != nameof(SkillConfigData.id))
            {
                window.SkillListTree?.Reload();
            }
        }

        private static void DrawDefaultField(SerializedProperty property)
        {
            if (property.name == nameof(SkillConfigData.description))
            {
                DomainInspectorFields.DrawDescription(property);
                return;
            }
            string label = property.name switch
            {
                nameof(SkillConfigData.skillName) => "技能名称",
                nameof(SkillConfigData.cooldownSeconds) => "冷却时间（秒）",
                nameof(SkillConfigData.duration) => "持续时间（秒）",
                nameof(SkillConfigData.allowCancellation) => "允许主动取消",
                _ => null
            };
            DomainInspectorFields.DrawEntryField(property, label, "定义该技能配表条目字段的脚本。");
        }

        private readonly Dictionary<SerializedProperty, CustomPropertyGui> _attributes = new();
        private Dictionary<string, CustomPropertyGui> _drawers = new();
        /// <summary>为当前技能选择创建新的领域绘制器，避免保留上次选择的字段上下文。</summary>
        private static Dictionary<string, CustomPropertyGui> CreateDrawers() => new()
        {
            [nameof(SkillConfigData.id)] = new CustomSkillConfigDataIdGui(),
            [nameof(SkillConfigData.parent)] = new CustomSkillConfigDataParentGui(),
            [nameof(SkillConfigData.icon)] = new DomainResourceIconGui(),
            [nameof(SkillConfigData.simultaneousSkillIds)] = new CustomSkillConfigDataSkillGui(),
            [nameof(SkillConfigData.skillClassFullName)] = new CustomSkillConfigDataSkillClassGui()
        };

        /// <summary>切换选择时释放旧序列化缓存，并建立新条目的 SerializedObject、属性列表和绘制器。</summary>
        internal void BindSelection(SkillConfigData data)
        {
            if (data && _currentSkillConfigData == data && _currentSerializedObject != null)
            {
                return;
            }

            ReleaseSelection();
            if (!data)
            {
                return;
            }

            _currentSkillConfigData = data;
            _currentSerializedObject = new SerializedObject(data);
            foreach (var property in _currentSerializedObject.GetAllSerializedProperty())
            {
                if (property.GetAttribute<HideInInspector>() != null)
                {
                    property.Dispose();
                    continue;
                }
                _fields.Add(property.name, property);
                if (Array.IndexOf(_basicFields, property.name) < 0 &&
                    Array.IndexOf(_parameterFields, property.name) < 0 &&
                    Array.IndexOf(_bindingFields, property.name) < 0 &&
                    property.name != nameof(SkillConfigData.simultaneousSkillIds))
                {
                    _customFields.Add(property);
                }
            }
            _drawers = CreateDrawers();
        }

        /// <summary>释放当前 SerializedObject，清除选择、属性特性和领域绘制器缓存。</summary>
        internal void ReleaseSelection()
        {
            foreach (var field in _fields.Values)
            {
                field.Dispose();
            }
            _fields.Clear();
            _customFields.Clear();
            _currentSerializedObject?.Dispose();
            _currentSerializedObject = null;
            _currentSkillConfigData = null;
            _attributes.Clear();
            _drawers.Clear();
        }
        /// <summary>Inspector 停用时释放当前序列化选择。</summary>
        private void OnDisable() => ReleaseSelection();
    }
}
