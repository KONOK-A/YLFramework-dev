using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.Attributes;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Buff;

namespace YLFramework.Editor.Buff
{

    /// <summary>Buff 条目及派生数据的 Inspector，普通面板只读，专用窗口使用领域绘制器编辑源定义。</summary>
    [CustomEditor(typeof(BuffConfigData), true)]
    public class BuffConfigDataInspector : UnityEditor.Editor
    {

        private static BuffConfigDataInspector _instance;

        /// <summary>供 Buff 配置窗口按需创建并共享的 Inspector，选择缓存由窗口停用时释放。</summary>
        public static BuffConfigDataInspector Instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = CreateInstance<BuffConfigDataInspector>();
                }

                return _instance;
            }
        }

        private BuffConfigData _currentBuffConfigData;
        private SerializedObject _currentSerializedObject;
        private readonly Dictionary<string, SerializedProperty> _fields = new();
        private Action<SerializedProperty, BuffConfigsWindow> _drawField;
        private readonly List<SerializedProperty> _customFields = new();
        private bool _showBasics = true;
        private bool _showIcon;
        private bool _showParameters = true;
        private bool _showBinding = true;
        private bool _showCustomFields = true;

        private static readonly string[] _basicFields =
        {
            nameof(BuffConfigData.buffName), nameof(BuffConfigData.id), nameof(BuffConfigData.parent),
            nameof(BuffConfigData.icon), nameof(BuffConfigData.description)
        };

        private static readonly string[] _parameterFields =
        {
            nameof(BuffConfigData.duration), nameof(BuffConfigData.mode)
        };

        private static readonly string[] _bindingFields = { nameof(BuffConfigData.buffClassFullName), "m_Script" };

        /// <summary>在普通资产 Inspector 中以禁用状态绘制默认数据。</summary>
        public override void OnInspectorGUI()
        {
            DomainInspectorFields.DrawReadOnly(serializedObject);
        }

        /// <summary>绘制窗口中的 Buff 详情，应用字段修改并更新 ID 选择、配表缓存和需要重载的列表树。</summary>
        internal void OnInspectorGUI(BuffConfigsWindow window, int id)
        {
            var buffsConfig = window.CurrentBuffConfig;
            var data = buffsConfig.GetBuffData(id);
            BindSelection(data);
            if (!data)
            {
                return;
            }

            _currentSerializedObject.Update();
            if (_fields.TryGetValue(nameof(BuffConfigData.parent), out var parent) && !parent.objectReferenceValue)
            {
                parent.objectReferenceValue = buffsConfig;
            }

            _drawField ??= DrawField;
            DomainInspectorFields.DrawSection(ref _showBasics, "基础信息", _basicFields, _fields, window, _drawField);
            DomainInspectorFields.DrawSection(ref _showParameters, "Buff 参数", _parameterFields, _fields, window, _drawField);

            if (_fields.TryGetValue(nameof(BuffConfigData.effects), out var effects))
            {
                EditorGUILayout.Space(6);
                DrawField(effects, window);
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

        private void DrawField(SerializedProperty property, BuffConfigsWindow window)
        {
            if (property.name == nameof(BuffConfigData.icon))
            {
                var icon = _currentBuffConfigData.icon;
                if (!DomainInspectorFields.DrawIconHeader(ref _showIcon, "Buff图标", icon?.projectName, icon?.iconName))
                {
                    return;
                }
            }

            var drawer = DomainInspectorFields.GetDrawer(property, _attributes, _drawers);
            int previousId = _currentBuffConfigData.id;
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
            if (_currentBuffConfigData.parent)
            {
                _currentBuffConfigData.parent.ClearCache();
            }

            if (_currentBuffConfigData.id != previousId)
            {
                window.SetSelection(_currentBuffConfigData.id);
            }
            else if (property.name == nameof(BuffConfigData.buffName))
            {
                window.BuffListTree.RefreshName(_currentBuffConfigData.id);
            }
            else if (drawer != null && drawer.ReloadTreeViewOnValueChange && property.name != nameof(BuffConfigData.id))
            {
                window.BuffListTree?.Reload();
            }
        }

        private static void DrawDefaultField(SerializedProperty property)
        {
            if (property.name == nameof(BuffConfigData.description))
            {
                DomainInspectorFields.DrawDescription(property);
                return;
            }
            string label = property.name switch
            {
                nameof(BuffConfigData.buffName) => "Buff 名称",
                nameof(BuffConfigData.duration) => "持续时间（秒）",
                nameof(BuffConfigData.mode) => "同 ID Buff 处理",
                _ => null
            };
            DomainInspectorFields.DrawEntryField(property, label, "定义该Buff配表条目字段的脚本。");
        }

        private readonly Dictionary<SerializedProperty, CustomPropertyGui> _attributes = new();
        private Dictionary<string, CustomPropertyGui> _drawers = new();
        /// <summary>为当前Buff选择创建新的领域绘制器，避免保留上次选择的字段上下文。</summary>
        private static Dictionary<string, CustomPropertyGui> CreateDrawers() => new()
        {
            [nameof(BuffConfigData.id)] = new CustomBuffConfigDataIdGui(),
            [nameof(BuffConfigData.parent)] = new CustomBuffConfigDataParentGui(),
            [nameof(BuffConfigData.icon)] = new DomainResourceIconGui(),
            [nameof(BuffConfigData.effects)] = new CustomBuffConfigDataEffectsGui(),
            [nameof(BuffConfigData.buffClassFullName)] = new CustomBuffConfigDataClassGui()
        };

        /// <summary>切换选择时释放旧序列化缓存，并建立新条目的 SerializedObject、属性列表和绘制器。</summary>
        internal void BindSelection(BuffConfigData data)
        {
            if (data && _currentBuffConfigData == data && _currentSerializedObject != null)
            {
                return;
            }

            ReleaseSelection();
            if (!data)
            {
                return;
            }

            _currentBuffConfigData = data;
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
                    property.name != nameof(BuffConfigData.effects))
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
            _currentBuffConfigData = null;
            _attributes.Clear();
            _drawers.Clear();
        }
        /// <summary>Inspector 停用时释放当前序列化选择。</summary>
        private void OnDisable() => ReleaseSelection();
    }
}
