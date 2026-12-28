using System.Collections.Generic;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>检查过渡及按 OR 组合的条件组，令拖拽重排与其他编辑共用配置资产的撤销记录。</summary>
    [CustomEditor(typeof(FsmTransitionInspectorHelper))]
    public partial class FsmTransitionInspector : UnityEditor.Editor
    {
        private const float MinParameterPopupWidth = 244f;
        private const float StackedRowWidth = 360f;

        private static readonly GUIContent _autoSwitchLabel = new GUIContent(
            "自动切换", "基础组和附加组均无条件时可用。启用后，检查该过渡时直接判定条件满足。");
        private static readonly GUIContent _conditionalSwitchLabel = new GUIContent(
            "按条件切换", "清空所有条件后可启用自动切换。");
        private static readonly GUIContent _conditionsLabel = new GUIContent(
            "条件", "组内使用 AND，须满足同组的全部条件。组间使用 OR，任意非空组满足即可。");
        private static readonly GUIContent _triggerConditionLabel = new GUIContent(nameof(ParameterType.Trigger),
            "SetTrigger 置位后此条件满足。请求切换会消耗此过渡各条件组引用的 Trigger 当前值，排队的触发仍保留。");

        private static readonly Dictionary<ParameterType, FsmConditionInspector> _conditionInspectors =
            new Dictionary<ParameterType, FsmConditionInspector>
            {
                { ParameterType.Bool, new FsmBoolConditionInspector() },
                { ParameterType.Float, new FsmFloatConditionInspector() },
                { ParameterType.Int, new FsmIntConditionInspector() }
            };

        private readonly Dictionary<GroupCondition, ReorderableList> _groupLists =
            new Dictionary<GroupCondition, ReorderableList>();
        private readonly HashSet<string> _parameterNames = new();

        private SerializedObject _controllerObject;
        private FsmTransitionData _boundTransition;
        private ReorderableList _reorderableList;
        private bool _stackConditionRows;
        private bool _showConditions = true;

        private void OnEnable()
        {
            Undo.undoRedoPerformed -= HandleUndoRedo;
            Undo.undoRedoPerformed += HandleUndoRedo;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= HandleUndoRedo;
            _detailRoot = null;
            _endpoints = null;
            ClearLists();
            _controllerObject?.Dispose();
            _controllerObject = null;
        }

        private void HandleUndoRedo()
        {
            var helper = target as FsmTransitionInspectorHelper;
            if (helper && helper.controller)
            {
                helper.controller.ClearCache();
            }

            ClearLists();
            _detailsChanged = true;
            Repaint();
        }

        private void ClearLists()
        {
            _boundTransition = null;
            _reorderableList = null;
            _groupLists.Clear();
        }

        /// <summary>按代理持有的过渡引用绑定配置中的序列化属性。</summary>
        private SerializedProperty BindTransition(FsmTransitionInspectorHelper helper)
        {
            RuntimeFsmController controller = helper ? helper.controller : null;
            if (!controller || helper.transition == null)
            {
                ClearLists();
                _controllerObject?.Dispose();
                _controllerObject = null;
                return null;
            }

            var transition = helper.transition;
            int index = controller.transitions.IndexOf(transition);
            if (index < 0)
            {
                ClearLists();
                return null;
            }

            if (_controllerObject == null || _controllerObject.targetObject != controller)
            {
                ClearLists();
                _controllerObject?.Dispose();
                _controllerObject = new SerializedObject(controller);
            }

            if (!ReferenceEquals(_boundTransition, helper.transition))
            {
                ClearLists();
                _boundTransition = helper.transition;
            }

            _controllerObject.Update();
            return _controllerObject.FindProperty(nameof(RuntimeFsmController.transitions)).GetArrayElementAtIndex(index);
        }

        /// <summary>在 Unity Inspector 中绘制过渡详情，与图窗口共用条件编辑和重排命令。</summary>
        public override void OnInspectorGUI() => DrawInspector(EditorGUIUtility.currentViewWidth);

        /// <summary>以过渡图标和「过渡」标题代替代理对象的默认 Inspector 标题。</summary>
        protected override void OnHeaderGUI()
        {
            // Unity 会把扩展头部向上收进原生标题的底部留白。
            using var header = new GUILayout.HorizontalScope("In BigTitle");
            var icon = EditorGUIUtility.IconContent(
                "icons/processed/unityeditor/animations/animatorstatetransition icon.asset");
            EditorGUILayout.LabelField(new GUIContent("过渡", icon.image), EditorStyles.boldLabel);
        }

        private void DrawInspector(float availableWidth)
        {
            var helper = target as FsmTransitionInspectorHelper;
            var transitionProperty = BindTransition(helper);
            if (transitionProperty == null)
            {
                if (helper && helper.transition != null)
                {
                    EditorGUILayout.HelpBox("此过渡已移除。", MessageType.Info);
                }

                return;
            }

            var controller = helper.controller;
            var transition = helper.transition;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                DrawEndpoints(transition, availableWidth);
            }

            GUILayout.Space(4);
            string error = GetConditionError(controller, transition);
            if (error != null)
            {
                EditorGUILayout.HelpBox(error, MessageType.Error);
                return;
            }
            DrawBody(controller, transition, transitionProperty, availableWidth);
        }

        // 作者编辑中的参数可能重名或缺失。不要让运行时索引在校验中途抛错并留下部分缓存。
        private string GetParameterError(RuntimeFsmController controller)
        {
            _parameterNames.Clear();
            if (controller.parameters == null)
            {
                return "参数列表缺失，请先修复配置。";
            }
            foreach (var parameter in controller.parameters)
            {
                if (string.IsNullOrWhiteSpace(parameter?.name))
                {
                    return "参数列表中存在缺失项或空名称，请先修复配置。";
                }
                if (!_parameterNames.Add(parameter.name))
                {
                    return $"参数名称「{parameter.name}」重复，请先修复配置。";
                }
            }
            return null;
        }

        private static FsmParameterData FindParameter(RuntimeFsmController controller, string name) =>
            string.IsNullOrEmpty(name) ? null : controller.parameters?.Find(parameter => parameter?.name == name);

        internal static bool MissingGroups(FsmTransitionData edge) =>
            edge.conditions == null || edge.groupConditions == null ||
            edge.groupConditions.Exists(group => group?.conditions == null);

        private string GetConditionError(RuntimeFsmController controller, FsmTransitionData edge) =>
            MissingGroups(edge) ? "条件列表缺失，请先修复过渡配置。" : GetParameterError(controller);

        private static bool HasConditions(FsmTransitionData transition) =>
            transition.conditions.Count > 0 ||
            transition.groupConditions.Exists(group => group != null && group.conditions.Count > 0);

        private void DrawBody(RuntimeFsmController controller, FsmTransitionData transition,
            SerializedProperty transitionProperty, float availableWidth)
        {
            bool hasConditions = HasConditions(transition);
            if (!hasConditions)
            {
                DrawAutoSwitch(controller, transition);
                GUILayout.Space(4);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                _showConditions = EditorGUILayout.Foldout(_showConditions, _conditionsLabel, true);
                if (hasConditions)
                {
                    GUILayout.Label(_conditionalSwitchLabel, EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                }
            }

            if (_showConditions)
            {
                _stackConditionRows = availableWidth < StackedRowWidth;
                DrawConditions(controller, transition, transitionProperty);
            }
        }

        private static void DrawAutoSwitch(RuntimeFsmController controller, FsmTransitionData transition)
        {
            using (new EditorGUI.DisabledScope(EditorApplication.isPlaying))
            {
                EditorGUI.BeginChangeCheck();
                bool autoSwitch = EditorGUILayout.ToggleLeft(_autoSwitchLabel, transition.autoSwitch);
                if (EditorGUI.EndChangeCheck() && GUI.enabled)
                {
                    FsmTransitionFactory.SetAutoSwitch(controller, transition, autoSwitch);
                }
            }
        }

        private static void DrawEndpoints(FsmTransitionData transition, float availableWidth)
        {
            string from = transition.fromStateName;
            string to = transition.toStateName;
            string endpoints = $"{from} → {to}";
            var style = EditorStyles.boldLabel;
            var rect = EditorGUILayout.GetControlRect(false);
            if (availableWidth < StackedRowWidth)
            {
                DrawEndpoint(rect, "起点", from, endpoints, style);
                DrawEndpoint(EditorGUILayout.GetControlRect(false), "终点", to, endpoints, style);
                return;
            }

            var label = new GUIContent(endpoints, endpoints);
            if (style.CalcSize(label).x <= rect.width)
            {
                EditorGUI.LabelField(rect, label, style);
                return;
            }

            const float ArrowWidth = 17f;
            var left = new Rect(rect.x, rect.y, Mathf.Max(0, rect.width - ArrowWidth) * 0.5f, rect.height);
            var arrow = new Rect(left.xMax, rect.y, ArrowWidth, rect.height);
            var right = new Rect(arrow.xMax, rect.y, left.width, rect.height);
            EditorGUI.LabelField(left, StateStyles.FitLabel(from, style, left.width, endpoints), style);
            EditorGUI.LabelField(arrow, new GUIContent("→", endpoints), EditorStyles.centeredGreyMiniLabel);
            EditorGUI.LabelField(right, StateStyles.FitLabel(to, style, right.width, endpoints), style);
        }

        private static void DrawEndpoint(Rect rect, string caption, string state, string endpoints, GUIStyle style)
        {
            const float CaptionWidth = 31f;
            var label = new Rect(rect.x, rect.y, Mathf.Min(CaptionWidth, rect.width), rect.height);
            EditorGUI.LabelField(label, new GUIContent(caption, endpoints), EditorStyles.miniLabel);
            rect.xMin = label.xMax;
            EditorGUI.LabelField(rect, StateStyles.FitLabel(state, style, rect.width, endpoints), style);
        }

        private void DrawConditions(RuntimeFsmController controller, FsmTransitionData transition,
            SerializedProperty transitionProperty)
        {
            string transitionPath = transitionProperty.propertyPath;
            bool isPlaying = EditorApplication.isPlaying;
            using (new EditorGUI.DisabledScope(isPlaying))
            {
                var basicProperty = transitionProperty.FindPropertyRelative(nameof(FsmTransitionData.conditions));
                _reorderableList = ResizeConditionsList(_reorderableList, controller, transition, null, basicProperty);
                _reorderableList.draggable = !isPlaying;
                _reorderableList.DoLayoutList();

                // 拖拽重排提交后，当前过渡及其属性句柄都可能被 Unity 替换。
                if (!ReferenceEquals(_boundTransition, transition))
                {
                    return;
                }

                for (int i = 0; i < transition.groupConditions.Count; i++)
                {
                    var group = transition.groupConditions[i];
                    if (group == null)
                    {
                        continue;
                    }

                    // 条件增删会更新 SerializedObject，本轮后续列表使用当前属性句柄。
                    var groupProperty = GetGroupConditionsProperty(_controllerObject.FindProperty(transitionPath), i);
                    var list = GetGroupList(controller, transition, group, groupProperty);
                    list.draggable = !isPlaying;
                    list.DoLayoutList();
                    if (!ReferenceEquals(_boundTransition, transition))
                    {
                        return;
                    }
                }

                if (GUILayout.Button("添加条件组"))
                {
                    FsmConditionFactory.AddGroup(controller, transition);
                }
            }
        }

        /// <summary>取得当前过渡中指定附加组的可重排列表；组已移除时返回 null。</summary>
        /// <param name="condition">当前过渡持有的附加条件组实例，不包含基础组。</param>
        /// <returns>绑定到配置资产序列化属性的列表。组为 null、已移除或过渡失效时返回 null。重排或撤销后应重新获取。</returns>
        public ReorderableList GetReorderableList(GroupCondition condition)
        {
            var helper = target as FsmTransitionInspectorHelper;
            var transitionProperty = BindTransition(helper);
            if (condition == null || transitionProperty == null)
            {
                return null;
            }

            var transition = helper.transition;
            int groupIndex = transition.groupConditions.IndexOf(condition);
            if (groupIndex < 0)
            {
                return null;
            }

            var property = GetGroupConditionsProperty(transitionProperty, groupIndex);
            return GetGroupList(helper.controller, transition, condition, property);
        }

        private static SerializedProperty GetGroupConditionsProperty(SerializedProperty transitionProperty, int index)
        {
            return transitionProperty.FindPropertyRelative(nameof(FsmTransitionData.groupConditions))
                .GetArrayElementAtIndex(index)
                .FindPropertyRelative(nameof(GroupCondition.conditions));
        }

        private ReorderableList GetGroupList(RuntimeFsmController controller, FsmTransitionData transition,
            GroupCondition group, SerializedProperty property)
        {
            _groupLists.TryGetValue(group, out var list);
            list = ResizeConditionsList(list, controller, transition, group, property);
            _groupLists[group] = list;
            return list;
        }

        private ReorderableList ResizeConditionsList(ReorderableList list, RuntimeFsmController controller,
            FsmTransitionData transition, GroupCondition group, SerializedProperty property)
        {
            float lineHeight = EditorGUIUtility.singleLineHeight;
            float height = _stackConditionRows ? 2f * lineHeight + 8f : lineHeight + 4f;
            if (list == null || !Mathf.Approximately(list.elementHeight, height))
            {
                int index = list == null ? -1 : GetSelectedIndex(list, property.arraySize);
                list = CreateConditionsList(controller, transition, group, property);
                list.elementHeight = height;
                if (index >= 0)
                {
                    list.Select(index);
                }
            }

            list.serializedProperty = property;
            return list;
        }

        private ReorderableList CreateConditionsList(RuntimeFsmController controller, FsmTransitionData transition,
            GroupCondition group, SerializedProperty property)
        {
            var list = new ReorderableList(_controllerObject, property,
                draggable: true, displayHeader: true, displayAddButton: true, displayRemoveButton: true)
            {
                headerHeight = EditorGUIUtility.singleLineHeight + 4f,
                drawHeaderCallback = rect => DrawGroupHeader(rect, controller, transition, group),
                drawNoneElementCallback = rect => EditorGUI.LabelField(rect, "暂无条件", EditorStyles.miniLabel),
                drawElementCallback = (rect, index, _, _) =>
                {
                    var conditions = group?.conditions ?? transition.conditions;
                    if (index >= 0 && index < conditions.Count)
                    {
                        DrawCondition(rect, controller, conditions[index]);
                    }
                },
                onAddCallback = item => ChangeConditions(controller, transition, group, item, add: true),
                onCanRemoveCallback = item => CanEdit(controller, transition, group) &&
                    GetSelectedIndex(item, (group?.conditions ?? transition.conditions).Count) >= 0,
                onRemoveCallback = item => ChangeConditions(controller, transition, group, item, add: false),
                onReorderCallback = _ => ApplyReorder(controller, transition, group)
            };

            return list;
        }

        private bool CanEdit(RuntimeFsmController controller, FsmTransitionData transition, GroupCondition group)
        {
            var helper = target as FsmTransitionInspectorHelper;
            return !EditorApplication.isPlayingOrWillChangePlaymode && helper && controller && helper.controller == controller &&
                ReferenceEquals(helper.transition, transition) && transition != null && !MissingGroups(transition) &&
                controller.transitions?.Contains(transition) == true &&
                (group == null || transition.groupConditions.Contains(group));
        }

        private static int GetSelectedIndex(ReorderableList list, int count)
        {
            // Unity 的 index 在没有选中项时会回退到最后一行。
            int index = list.index;
            return index >= 0 && index < count && list.IsSelected(index) ? index : -1;
        }

        private void ChangeConditions(RuntimeFsmController controller, FsmTransitionData transition,
            GroupCondition group, ReorderableList list, bool add)
        {
            if (!CanEdit(controller, transition, group))
            {
                return;
            }

            if (add)
            {
                AddCondition(controller, transition, group);
            }
            else
            {
                int index = GetSelectedIndex(list, (group?.conditions ?? transition.conditions).Count);
                if (index < 0)
                {
                    return;
                }

                RemoveCondition(controller, transition, group, index);
                list.ClearSelection();
                GUIUtility.keyboardControl = 0;
                EditorGUIUtility.editingTextField = false;
            }

            var transitionProperty = BindTransition((FsmTransitionInspectorHelper)target);
            if (transitionProperty == null)
            {
                return;
            }

            list.serializedProperty = group == null
                ? transitionProperty.FindPropertyRelative(nameof(FsmTransitionData.conditions))
                : GetGroupConditionsProperty(transitionProperty, transition.groupConditions.IndexOf(group));
        }

        private static void AddCondition(RuntimeFsmController controller, FsmTransitionData transition, GroupCondition group)
        {
            if (group == null)
            {
                FsmConditionFactory.CreateCondition(controller, transition);
            }
            else
            {
                FsmConditionFactory.AddGroupCondition(controller, group);
            }
        }

        private static void RemoveCondition(RuntimeFsmController controller, FsmTransitionData transition,
            GroupCondition group, int index)
        {
            if (group == null)
            {
                FsmConditionFactory.DeleteCondition(controller, transition, index);
            }
            else
            {
                FsmConditionFactory.RemoveGroupCondition(controller, group, index);
            }
        }

        private void ApplyReorder(RuntimeFsmController controller, FsmTransitionData transition, GroupCondition group)
        {
            if (!CanEdit(controller, transition, group))
            {
                _controllerObject.Update();
                return;
            }

            int index = controller.transitions.IndexOf(transition);
            if (!_controllerObject.ApplyModifiedProperties())
            {
                return;
            }

            // 只有本次条件重排可以用原下标接回 Unity 重新构造的过渡数据。
            var helper = (FsmTransitionInspectorHelper)target;
            if (helper && ReferenceEquals(helper.transition, transition) &&
                index >= 0 && index < controller.transitions.Count &&
                controller.transitions[index] is { } reordered && !ReferenceEquals(reordered, transition) &&
                reordered.fromStateName == transition.fromStateName && reordered.toStateName == transition.toStateName)
            {
                helper.transition = reordered;
            }

            controller.Save();
            controller.ClearCache();
            ClearLists();
            _detailsChanged = true;
            FsmEditorWindow.SyncGraphAfterConditionReorder(controller);
        }

        private void DrawGroupHeader(Rect rect, RuntimeFsmController controller, FsmTransitionData transition,
            GroupCondition group)
        {
            if (group == null)
            {
                EditorGUI.LabelField(rect, "基础组", EditorStyles.boldLabel);
                return;
            }

            float buttonWidth = EditorGUIUtility.singleLineHeight + 4f;
            var buttonRect = new Rect(rect.xMax - buttonWidth, rect.y, buttonWidth, EditorGUIUtility.singleLineHeight);
            rect.xMax = buttonRect.xMin - 4f;
            EditorGUI.LabelField(rect, $"附加组 {transition.groupConditions.IndexOf(group) + 1}", EditorStyles.boldLabel);
            if (GUI.Button(buttonRect, new GUIContent("⋯", "条件组操作"), EditorStyles.miniButton))
            {
                var menu = new GenericMenu();
                menu.AddItem(new GUIContent("移除条件组"), false, () =>
                {
                    if (CanEdit(controller, transition, group))
                    {
                        FsmConditionFactory.RemoveGroup(controller, transition, group);
                        _groupLists.Remove(group);
                    }
                });
                menu.DropDown(buttonRect);
            }
        }

        private static void ShowParameterPicker(Rect rect, FsmConditionData condition, RuntimeFsmController controller,
            System.Func<bool> mayApply, System.Action<FsmParameterData> addSelected = null)
        {
            float width = Mathf.Max(MinParameterPopupWidth, rect.width);
            PopupWindow.Show(rect, new FsmSelectParamWindow(width, condition, controller)
            {
                MayApply = mayApply,
                AddSelected = addSelected
            });
        }

        private void DrawCondition(Rect rect, RuntimeFsmController controller, FsmConditionData condition)
        {
            rect.y += 2f;
            rect.height = EditorGUIUtility.singleLineHeight;
            if (condition == null)
            {
                EditorGUI.LabelField(rect, "条件数据缺失");
                return;
            }

            const float ColumnSpacing = FsmConditionInspector.ColumnSpacing;
            float parameterWidth = (rect.width - ColumnSpacing) * 0.44f;
            var parameterRect = new Rect(rect.x, rect.y, parameterWidth, rect.height);
            Rect valueRect;
            if (_stackConditionRows)
            {
                parameterRect.width = rect.width;
                valueRect = new Rect(rect.x, rect.yMax + 3f, rect.width, rect.height);
            }
            else
            {
                valueRect = new Rect(parameterRect.xMax + ColumnSpacing, rect.y,
                    rect.width - parameterWidth - ColumnSpacing, rect.height);
            }

            string parameterName = condition.parameterName;
            var popupStyle = EditorStyles.popup;
            var parameterLabel = StateStyles.FitLabel(
                string.IsNullOrEmpty(parameterName) ? "选择参数" : parameterName, popupStyle, parameterRect.width - 4f);
            using (new EditorGUI.DisabledScope(controller.parameters.Count == 0))
            {
                if (EditorGUI.DropdownButton(parameterRect, parameterLabel, FocusType.Keyboard, popupStyle))
                {
                    ShowParameterPicker(parameterRect, condition, controller,
                        () => this && controller && GetParameterError(controller) == null);
                }
            }

            var parameter = FindParameter(controller, parameterName);
            if (parameter == null)
            {
                EditorGUI.LabelField(valueRect, string.IsNullOrEmpty(parameterName) ? "尚未选择参数" : "参数已失效",
                    EditorStyles.miniLabel);
            }
            else if (parameter.parameterType == ParameterType.Trigger)
            {
                if (FsmConditionInspector.NeedsRawValue(ParameterType.Trigger, condition))
                {
                    FsmConditionInspector.DrawNumber(valueRect, condition, controller, ParameterType.Trigger);
                }
                else
                {
                    EditorGUI.LabelField(valueRect, _triggerConditionLabel, EditorStyles.miniLabel);
                }
            }
            else if (_conditionInspectors.TryGetValue(parameter.parameterType, out var inspector))
            {
                inspector.OnGUI(valueRect, condition, controller);
            }
            else
            {
                EditorGUI.LabelField(valueRect, "参数类型无效");
            }
        }
    }
}
