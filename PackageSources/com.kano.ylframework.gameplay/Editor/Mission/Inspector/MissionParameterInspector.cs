using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{
    /// <summary>编辑当前配表中的参数，运行值仅从已登记的运行快照读取。</summary>
    public class MissionParameterInspector
    {
        private static SerializedObject _serializedObject;
        private static SerializedProperty _customData;
        private static MissionsConfig _currentMissionConfig;
        private static MissionParameter _currentParameter;
        private static int _currentIndex;
        private static ReorderableList _customList;
        private static bool _showConfiguration = true;
        private static bool _showCustom;

        internal static string GetLimitLabel(MissionParamType type) =>
            type == MissionParamType.Bool ? "仅允许从假变为真" : "仅允许增大值";

        internal static string GetTypeLabel(MissionParamType type) => type switch
        {
            MissionParamType.Float => nameof(MissionParamType.Float),
            MissionParamType.Int => nameof(MissionParamType.Int),
            MissionParamType.Bool => nameof(MissionParamType.Bool),
            _ => "无效类型"
        };

        /// <summary>编辑源参数和自定义数据。运行期间额外显示已登记副本的值，改名由列表同步任务条件。</summary>
        /// <param name="missionsConfig">当前参数所属的源配表。</param>
        /// <param name="missionParameter">选中的参数定义。为空或不在表中时不绘制。</param>
        /// <param name="paramListTree">同一配表的参数树，用于查询运行值并处理改名和搜索刷新。</param>
        /// <remarks>若改名会恢复其他任务条件的缺失引用，本入口不写入，请在「任务配置」的「参数」页确认。</remarks>
        public static void OnInspectorGUI(MissionsConfig missionsConfig, MissionParameter missionParameter, ParamListTree paramListTree)
        {
            if (!missionsConfig || missionParameter == null)
            {
                return;
            }
            int index = missionsConfig.parameters.IndexOf(missionParameter);
            if (index < 0)
            {
                return;
            }
            if (_currentMissionConfig != missionsConfig || _currentIndex != index ||
                !ReferenceEquals(_currentParameter, missionParameter))
            {
                ReleaseSelection();
                _currentMissionConfig = missionsConfig;
                _currentParameter = missionParameter;
                _currentIndex = index;
                _serializedObject = new SerializedObject(missionsConfig);
            }

            _serializedObject.UpdateIfRequiredOrScript();
            using var parameters = _serializedObject.FindProperty(nameof(MissionsConfig.parameters));
            using var parameter = parameters.GetArrayElementAtIndex(index);
            if (Application.isPlaying)
            {
                if (Event.current.type == EventType.Layout)
                {
                    paramListTree.RefreshRuntimeValues();
                }
                string value = paramListTree.GetRuntimeValue(missionParameter) ?? "当前运行配表中未登记此参数";
                EditorGUILayout.LabelField("运行值", value);
            }

            _showConfiguration = EditorGUILayout.BeginFoldoutHeaderGroup(_showConfiguration, "参数设置");
            EditorGUILayout.EndFoldoutHeaderGroup();
            if (_showConfiguration)
            {
                using var name = parameter.FindPropertyRelative(nameof(MissionParameter.name));
                string previous = name.stringValue;
                string next = EditorGUILayout.DelayedTextField("名称", previous);
                if (next != previous)
                {
                    paramListTree.RenameParam(previous, next);
                    _serializedObject.Update();
                }
                using var type = parameter.FindPropertyRelative(nameof(MissionParameter.type));
                using var onlyInProgress = parameter.FindPropertyRelative(nameof(MissionParameter.onlySetInProgress));
                using var onlyLarger = parameter.FindPropertyRelative(nameof(MissionParameter.onlySetLarger));
                using var description = parameter.FindPropertyRelative(nameof(MissionParameter.description));
                bool updateSearch = DomainInspectorFields.DrawDescription(description);
                var names = type.enumDisplayNames;
                var typeRect = EditorGUILayout.GetControlRect();
                using (var scope = new EditorGUI.PropertyScope(typeRect, new GUIContent("类型", type.tooltip), type))
                {
                    var input = EditorGUI.PrefixLabel(typeRect, scope.content);
                    int value = EditorGUI.Popup(input, type.enumValueIndex, names);
                    if (value != type.enumValueIndex && DomainRootInspectorGUI.CanEdit(missionsConfig))
                    {
                        var nextType = System.Enum.Parse<MissionParamType>(type.enumNames[value]);
                        var review = new MissionParameters.ParameterChange(
                            missionsConfig, missionParameter, index, nextType);
                        if ((review.Impact == null || EditorUtility.DisplayDialog(
                                "修改参数类型", review.Impact, "仅改类型", "取消")) && review.IsCurrent())
                        {
                            type.enumValueIndex = value;
                        }
                    }
                }
                DrawToggle(onlyInProgress, "仅在任务执行中设置");
                DrawToggle(onlyLarger, GetLimitLabel((MissionParamType)type.intValue));
                if (updateSearch)
                {
                    _serializedObject.ApplyModifiedProperties();
                    paramListTree.Reload();
                    paramListTree.TrySelectParameter(missionParameter.name);
                }
            }

            EditorGUILayout.Space(6);
            _customData ??= parameter.FindPropertyRelative("customData");
            _showCustom = EditorGUILayout.BeginFoldoutHeaderGroup(_showCustom, $"自定义数据（{_customData.arraySize}）");
            EditorGUILayout.EndFoldoutHeaderGroup();
            if (_showCustom)
            {
                _customList ??= new ReorderableList(_serializedObject, _customData,
                    draggable: true, displayHeader: false, displayAddButton: true, displayRemoveButton: true)
                {
                    headerHeight = 0,
                    drawElementCallback = DrawCustomEntry
                };
                _customList.DoLayoutList();
            }
            _serializedObject.ApplyModifiedProperties();
        }


        private static void DrawToggle(SerializedProperty field, string label)
        {
            var rect = EditorGUILayout.GetControlRect();
            using var scope = new EditorGUI.PropertyScope(rect, new GUIContent(label, field.tooltip), field);
            field.boolValue = EditorGUI.Toggle(rect, scope.content, field.boolValue);
        }

        private static void DrawCustomEntry(Rect rect, int index, bool active, bool focused)
        {
            if (index < 0 || index >= _customList.serializedProperty.arraySize)
            {
                return;
            }
            using var item = _customList.serializedProperty.GetArrayElementAtIndex(index);
            rect.y += 1;
            rect.height = EditorGUIUtility.singleLineHeight;
            EditorGUI.PropertyField(rect, item, new GUIContent($"条目 {index + 1}"));
        }

        internal static void ReleaseSelection()
        {
            _customList = null;
            _customData?.Dispose();
            _customData = null;
            _serializedObject?.Dispose();
            _serializedObject = null;
            _currentMissionConfig = null;
            _currentParameter = null;
            _currentIndex = -1;
        }
    }
}
