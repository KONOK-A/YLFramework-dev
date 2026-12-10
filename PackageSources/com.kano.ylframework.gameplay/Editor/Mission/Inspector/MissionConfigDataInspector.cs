using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using YLFramework.Attributes;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{
    /// <summary>普通资产面板只读，任务窗口按分组编辑同一套序列化字段。</summary>
    [CustomEditor(typeof(MissionConfigData))]
    public class MissionConfigDataInspector : UnityEditor.Editor
    {
        private static readonly string[] _baseFields =
        {
            nameof(MissionConfigData.missionName), nameof(MissionConfigData.id), nameof(MissionConfigData.parent),
            nameof(MissionConfigData.icon), nameof(MissionConfigData.description), nameof(MissionConfigData.resetParamOnCompleted),
            nameof(MissionConfigData.conditions), nameof(MissionConfigData.rewards),
            nameof(MissionConfigData.missionTypeClassFullName), "m_Script"
        };

        private static MissionConfigDataInspector _instance;
        private MissionConfigData _currentMissionConfigData;
        private SerializedObject _missionConfigSerializedObject;
        private readonly Dictionary<string, SerializedProperty> _fields = new();
        private readonly List<SerializedProperty> _customFields = new();
        private readonly Dictionary<SerializedProperty, CustomPropertyGui> _attributes = new();
        private Dictionary<string, CustomPropertyGui> _drawers = new();
        private ReorderableList _rewards;
        private bool _showBasics = true;
        private bool _showIcon;
        private bool _showConditions = true;
        private bool _showRewards;
        private bool _showBinding = true;
        private bool _showCustom = true;

        /// <summary>供任务配置窗口复用的按需创建 Inspector 实例，选择缓存需由窗口释放。</summary>
        public static MissionConfigDataInspector Instance
        {
            get
            {
                if (!_instance)
                {
                    _instance = CreateInstance<MissionConfigDataInspector>();
                }

                return _instance;
            }
        }

        public override void OnInspectorGUI() => DomainInspectorFields.DrawReadOnly(serializedObject);

        internal void OnInspectorGUI(MissionConfigData data, ConfigsWindow window, MissionsConfig missionsConfig)
        {
            BindSelection(data);
            if (!data)
            {
                return;
            }

            _missionConfigSerializedObject.Update();
            if (_fields.TryGetValue(nameof(MissionConfigData.parent), out var parent) && !parent.objectReferenceValue)
            {
                parent.objectReferenceValue = missionsConfig;
            }

            if (DrawSection(ref _showBasics, "基础信息"))
            {
                DrawField(nameof(MissionConfigData.missionName), window);
                DrawField(nameof(MissionConfigData.id), window);
                DrawField(nameof(MissionConfigData.parent), window);
                DrawField(nameof(MissionConfigData.icon), window);
                DrawField(nameof(MissionConfigData.description), window);
            }

            var conditions = _fields[nameof(MissionConfigData.conditions)];
            if (DrawSection(ref _showConditions, $"完成条件（{conditions.arraySize}）"))
            {
                DrawField(nameof(MissionConfigData.resetParamOnCompleted), window);
                DrawField(nameof(MissionConfigData.conditions), window);
            }

            var rewards = _fields[nameof(MissionConfigData.rewards)];
            if (DrawSection(ref _showRewards, $"任务奖励（{rewards.arraySize}）"))
            {
                DrawField(nameof(MissionConfigData.rewards), window);
            }

            if (DrawSection(ref _showBinding, "脚本绑定"))
            {
                DrawField(nameof(MissionConfigData.missionTypeClassFullName), window);
                DrawField("m_Script", window);
            }

            if (_customFields.Count > 0 && DrawSection(ref _showCustom, "自定义属性"))
            {
                foreach (var field in _customFields)
                {
                    DrawField(field.name, window);
                }
            }
        }

        private static bool DrawSection(ref bool expanded, string title)
        {
            EditorGUILayout.Space(6);
            expanded = EditorGUILayout.BeginFoldoutHeaderGroup(expanded, title);
            EditorGUILayout.EndFoldoutHeaderGroup();
            return expanded;
        }

        private void DrawField(string name, ConfigsWindow window)
        {
            if (!_fields.TryGetValue(name, out var field))
            {
                return;
            }
            if (name == nameof(MissionConfigData.icon))
            {
                var icon = _currentMissionConfigData.icon;
                string address = string.IsNullOrEmpty(icon?.iconName) ? "未设置" : $"{icon.projectName}/{icon.iconName}";
                using (new EditorGUI.IndentLevelScope())
                {
                    _showIcon = EditorGUILayout.Foldout(_showIcon, new GUIContent($"任务图标    {address}", address), true);
                }
                if (!_showIcon)
                {
                    return;
                }
            }

            if (!_attributes.TryGetValue(field, out var drawer))
            {
                drawer = field.GetAttribute<CustomPropertyGui>();
                if (drawer == null)
                {
                    _drawers.TryGetValue(name, out drawer);
                }
                _attributes.Add(field, drawer);
            }

            int previousId = _currentMissionConfigData.id;
            EditorGUI.BeginChangeCheck();
            if (drawer != null)
            {
                if (drawer is CustomMissionConfigDataCompleteConditionGui conditionDrawer)
                {
                    conditionDrawer.Window = window;
                }
                drawer.OnPropertyGui(field);
            }
            else
            {
                DrawDefaultField(field);
            }

            if (!EditorGUI.EndChangeCheck())
            {
                return;
            }
            _missionConfigSerializedObject.ApplyModifiedProperties();
            if (_currentMissionConfigData.parent)
            {
                _currentMissionConfigData.parent.ClearCache();
            }
            if (_currentMissionConfigData.id != previousId)
            {
                window.SetSelection(_currentMissionConfigData.id);
            }
            else if (name == nameof(MissionConfigData.missionName) || name == nameof(MissionConfigData.description))
            {
                window.MissionListTree.RefreshSearch(previousId);
            }
            else if (drawer != null && drawer.ReloadTreeViewOnValueChange && name != nameof(MissionConfigData.id))
            {
                window.MissionListTree.Reload();
            }
        }

        private void DrawDefaultField(SerializedProperty field)
        {
            switch (field.name)
            {
                case nameof(MissionConfigData.missionName):
                    DrawName(field);
                    break;
                case nameof(MissionConfigData.description):
                    DomainInspectorFields.DrawDescription(field);
                    break;
                case nameof(MissionConfigData.resetParamOnCompleted):
                    var rect = EditorGUILayout.GetControlRect();
                    using (var scope = new EditorGUI.PropertyScope(rect, new GUIContent("完成后重置参数", field.tooltip), field))
                    {
                        field.boolValue = EditorGUI.Toggle(rect, scope.content, field.boolValue);
                    }
                    break;
                case nameof(MissionConfigData.rewards):
                    DrawRewards(field);
                    break;
                case "m_Script":
                    using (new EditorGUI.DisabledScope(true))
                    {
                        EditorGUILayout.PropertyField(field, new GUIContent("配置脚本"));
                    }
                    break;
                default:
                    DomainInspectorFields.Draw(field, true);
                    break;
            }
        }

        private static void DrawName(SerializedProperty field)
        {
            var rect = EditorGUILayout.GetControlRect();
            using var scope = new EditorGUI.PropertyScope(rect, new GUIContent("任务名称", field.tooltip), field);
            field.stringValue = EditorGUI.TextField(rect, scope.content, field.stringValue);
        }


        private void DrawRewards(SerializedProperty field)
        {
            if (_rewards == null)
            {
                _rewards = new ReorderableList(_missionConfigSerializedObject, field, true, true, true, true)
                {
                    drawHeaderCallback = rect => GUI.Label(rect, "物品 ID 与数量"),
                    drawElementCallback = DrawReward
                };
            }
            _rewards.DoLayoutList();
        }

        private void DrawReward(Rect rect, int index, bool active, bool focused)
        {
            if (index < 0 || index >= _rewards.serializedProperty.arraySize)
            {
                return;
            }
            using var reward = _rewards.serializedProperty.GetArrayElementAtIndex(index);
            using var id = reward.FindPropertyRelative(nameof(RewardInfo.id));
            using var count = reward.FindPropertyRelative(nameof(RewardInfo.count));
            float width = Mathf.Max(0, (rect.width - 8) / 2);
            rect.height = EditorGUIUtility.singleLineHeight;
            var left = new Rect(rect.x, rect.y + 1, width, rect.height);
            var right = new Rect(left.xMax + 8, left.y, width, rect.height);
            float previousLabelWidth = EditorGUIUtility.labelWidth;
            try
            {
                EditorGUIUtility.labelWidth = 48;
                EditorGUI.PropertyField(left, id, new GUIContent("物品 ID"));
                EditorGUI.PropertyField(right, count, new GUIContent("数量"));
            }
            finally
            {
                EditorGUIUtility.labelWidth = previousLabelWidth;
            }
        }

        private static Dictionary<string, CustomPropertyGui> CreateDrawers() => new()
        {
            [nameof(MissionConfigData.id)] = new CustomMissionConfigDataIdGui(),
            [nameof(MissionConfigData.parent)] = new CustomMissionConfigDataParentGui(),
            [nameof(MissionConfigData.icon)] = new DomainResourceIconGui(),
            [nameof(MissionConfigData.conditions)] = new CustomMissionConfigDataCompleteConditionGui(),
            [nameof(MissionConfigData.missionTypeClassFullName)] = new CustomMissionConfigDataClassGui()
        };

        internal void BindSelection(MissionConfigData data)
        {
            if (_currentMissionConfigData == data && _missionConfigSerializedObject != null)
            {
                return;
            }

            ReleaseSelection();
            if (!data)
            {
                return;
            }

            _currentMissionConfigData = data;
            _missionConfigSerializedObject = new SerializedObject(data);
            foreach (var field in _missionConfigSerializedObject.GetAllSerializedProperty())
            {
                if (field.GetAttribute<HideInInspector>() != null)
                {
                    field.Dispose();
                    continue;
                }
                _fields.Add(field.name, field);
                if (Array.IndexOf(_baseFields, field.name) < 0)
                {
                    _customFields.Add(field);
                }
            }
            _drawers = CreateDrawers();
        }

        internal void ReleaseSelection()
        {
            _rewards = null;
            foreach (var field in _fields.Values)
            {
                field.Dispose();
            }
            _fields.Clear();
            _customFields.Clear();
            _attributes.Clear();
            _drawers.Clear();
            _missionConfigSerializedObject?.Dispose();
            _missionConfigSerializedObject = null;
            _currentMissionConfigData = null;
        }

        private void OnDisable() => ReleaseSelection();
    }
}
