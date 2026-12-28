#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using YLFramework.Attributes;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{
    /// <summary>为原生扩展绘制任务条件，保留失效引用的修复入口。</summary>
    public class CustomMissionConfigDataCompleteConditionGui : CustomPropertyGui
    {
        private static readonly string[] _boolLabels = { "false", "true" };
        private static readonly GUIContent _existingFloatEqualityTooltip = new(string.Empty,
            "已有的 Float 相等和不相等条件仍会执行。新建 Float 条件可选 >、<、>=、<=。");
        private ReorderableList _conditions;
        private MissionConfigData _mission;
        private GUIStyle _popupStyle;
        private GUIStyle _labelStyle;

        /// <summary>绘制可重排的完成条件，按参数类型编辑目标值和比较方式。</summary>
        /// <param name="conditionsProperty">当前任务定义的条件列表。绘制器缓存该列表，切换任务时应更换绘制器。</param>
        public override void OnPropertyGui(SerializedProperty conditionsProperty)
        {
            if (_conditions == null)
            {
                _mission = (MissionConfigData)conditionsProperty.serializedObject.targetObject;
                _conditions = new ReorderableList(conditionsProperty.serializedObject, conditionsProperty)
                {
                    elementHeight = EditorGUIUtility.singleLineHeight * 2 + 8,
                    drawHeaderCallback = rect => GUI.Label(rect, "参数与目标值"),
                    drawElementCallback = DrawRow
                };
            }
            EditorGUI.BeginChangeCheck();
            _conditions.DoLayoutList();
            if (EditorGUI.EndChangeCheck())
            {
                conditionsProperty.serializedObject.ApplyModifiedProperties();
            }
        }

        private void DrawRow(Rect rect, int index, bool active, bool focused)
        {
            if (index < 0 || index >= _conditions.serializedProperty.arraySize)
            {
                return;
            }

            using var condition = _conditions.serializedProperty.GetArrayElementAtIndex(index);
            using var paramName = condition.FindPropertyRelative(nameof(MissionCondition.paramName));
            using var compareType = condition.FindPropertyRelative(nameof(MissionCondition.compareType));
            using var target = condition.FindPropertyRelative(nameof(MissionCondition.target));

            MissionsConfig root = _mission.parent;
            string name = paramName.stringValue;
            bool hasName = !string.IsNullOrEmpty(name);
            var parameter = MissionParameters.Resolve(root, name);
            GUIContent parameterLabel;
            if (parameter != null)
            {
                parameterLabel = new GUIContent(parameter.name, $"{parameter.name}\n{parameter.description}".TrimEnd());
            }
            else if (hasName)
            {
                parameterLabel = new GUIContent($"缺失参数 · {name}", $"当前配表中找不到参数「{name}」。");
            }
            else
            {
                parameterLabel = new GUIContent("选择条件参数", "选择当前配表中的参数。");
            }

            float line = EditorGUIUtility.singleLineHeight;
            var selector = new Rect(rect.x, rect.y + 2, rect.width, line);
            _popupStyle ??= new GUIStyle(EditorStyles.popup) { fixedHeight = 0 };
            using (new EditorGUI.DisabledScope(!root))
            {
                if (EditorGUI.DropdownButton(selector, parameterLabel, FocusType.Keyboard, _popupStyle))
                {
                    PopupWindow.Show(selector, new SelectParamPopWindow(Mathf.Max(240, selector.width), root, condition));
                }
            }

            var value = new Rect(rect.x, selector.yMax + 3, rect.width, line);
            if (parameter == null)
            {
                string message = hasName ? "重新选择有效参数以修复此条件" : "先选择参数，再设置比较方式和目标值";
                _labelStyle ??= new GUIStyle(EditorStyles.miniLabel) { clipping = TextClipping.Clip };
                GUI.Label(value, new GUIContent(message, message), _labelStyle);
                return;
            }

            if (parameter.type == MissionParamType.Bool)
            {
                float previousWidth = EditorGUIUtility.labelWidth;
                try
                {
                    EditorGUIUtility.labelWidth = 45;
                    EditorGUI.BeginChangeCheck();
                    bool valid = MissionParameters.IsBooleanTarget(target.floatValue);
                    var options = valid ? _boolLabels : new[] { "false", "true", $"原值 {target.floatValue:R}（无效）" };
                    int current = valid ? Mathf.RoundToInt(target.floatValue) : 2;
                    int choice = EditorGUI.Popup(value, "目标值", current, options);
                    if (EditorGUI.EndChangeCheck() && choice is 0 or 1)
                    {
                        target.floatValue = choice;
                    }
                }
                finally
                {
                    EditorGUIUtility.labelWidth = previousWidth;
                }
                return;
            }
            float compareWidth = Mathf.Min(116, value.width * 0.48f);
            var comparison = new Rect(value.x, value.y, compareWidth, line);
            DrawComparison(comparison, compareType, parameter.type);
            value.xMin = comparison.xMax + 5;
            float labelWidth = EditorGUIUtility.labelWidth;
            try
            {
                EditorGUIUtility.labelWidth = 45;
                EditorGUI.BeginChangeCheck();
                float valueEntered = parameter.type == MissionParamType.Int
                    ? EditorGUI.IntField(value, "目标值", Mathf.RoundToInt(target.floatValue))
                    : EditorGUI.FloatField(value, "目标值", target.floatValue);
                if (EditorGUI.EndChangeCheck())
                {
                    target.floatValue = valueEntered;
                }
            }
            finally
            {
                EditorGUIUtility.labelWidth = labelWidth;
            }
        }

        private static void DrawComparison(Rect rect, SerializedProperty compareType, MissionParamType type)
        {
            if (type != MissionParamType.Float)
            {
                EditorGUI.PropertyField(rect, compareType, GUIContent.none);
                return;
            }

            // 新的浮点条件只提供大小比较。旧资产仍可能保存相等或不等，保留当前选项，避免仅查看就改写条件。
            var indices = ComparisonChoices(compareType, type, out var options, out int selected,
                out bool showExistingEquality);
            int next = EditorGUI.Popup(rect, selected, options.ToArray());
            if (showExistingEquality)
            {
                GUI.Label(rect, _existingFloatEqualityTooltip, GUIStyle.none);
            }
            if (next >= 0 && next < indices.Count && next != selected)
            {
                compareType.enumValueIndex = indices[next];
            }
        }

        internal static List<int> ComparisonChoices(SerializedProperty compareType, MissionParamType type,
            out List<string> options, out int selected, out bool showExistingEquality)
        {
            var names = compareType.enumNames;
            var labels = compareType.enumDisplayNames;
            var indices = new List<int>();
            options = new List<string>();
            selected = -1;
            showExistingEquality = false;
            for (int i = 0; i < names.Length; i++)
            {
                bool isEquality = type == MissionParamType.Float &&
                    (names[i] == nameof(CompareType.Equals) || names[i] == nameof(CompareType.NotEquals));
                if (isEquality && i != compareType.enumValueIndex)
                {
                    continue;
                }
                if (compareType.enumValueIndex == i)
                {
                    selected = indices.Count;
                    showExistingEquality = isEquality;
                }
                indices.Add(i);
                options.Add(isEquality ? labels[i] + "（已有条件）" : labels[i]);
            }
            return indices;
        }
    }
}

#endif
