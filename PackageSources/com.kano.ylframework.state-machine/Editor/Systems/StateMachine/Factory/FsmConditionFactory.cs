using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{

    /// <summary>条件与条件组的作者操作入口，将 Undo 记录归到所属配置而非普通数据对象。</summary>
    internal class FsmConditionFactory
    {
        /// <summary>记录配置 Undo 并修改条件目标值，变化后标脏。</summary>
        /// <param name="controller">拥有条件的配置。</param>
        /// <param name="condition">待修改条件。</param>
        /// <param name="value">新的目标值。</param>
        /// <param name="refreshDetails">由详情行自身提交时传入 false，保留该行控件和焦点。</param>
        public static void SetTargetValue(RuntimeFsmController controller, FsmConditionData condition,
            float value, bool refreshDetails = true)
        {
            if (condition.targetValue == value)
            {
                return;
            }

            UnityEditor.Undo.RecordObject(controller, "修改状态机条件值");
            condition.targetValue = value;
            controller.Save();
            FsmEditorWindow.RefreshConditionBinding(condition, refreshDetails);
        }

        /// <summary>记录配置 Undo 并修改比较方式，变化后标脏。</summary>
        /// <param name="controller">拥有条件的配置。</param>
        /// <param name="condition">待修改条件。</param>
        /// <param name="value">新的比较关系。</param>
        /// <param name="refreshDetails">由详情行自身提交时传入 false，保留该行控件和焦点。</param>
        public static void SetComparison(RuntimeFsmController controller, FsmConditionData condition,
            CompareType value, bool refreshDetails = true)
        {
            if (condition.compareType == value)
            {
                return;
            }

            UnityEditor.Undo.RecordObject(controller, "修改状态机条件比较方式");
            condition.compareType = value;
            controller.Save();
            FsmEditorWindow.RefreshConditionBinding(condition, refreshDetails);
        }

        internal static void BindParameter(FsmConditionData condition, FsmParameterData parameter)
        {
            condition.parameterName = parameter.name;
            condition.compareType = parameter.parameterType is ParameterType.Bool or ParameterType.Trigger
                ? CompareType.Equal : CompareType.Greater;
            if (parameter.parameterType == ParameterType.Trigger)
            {
                condition.targetValue = 1;
            }
            else if (parameter.parameterType == ParameterType.Bool)
            {
                // 保留已有真值，避免沿用无法与布尔值匹配的数值目标。
                condition.targetValue = condition.targetValue == 1 ? 1 : 0;
            }
            FsmEditorWindow.RefreshConditionBinding(condition);
        }

        internal static void AddSelected(RuntimeFsmController controller, FsmTransitionData transition,
            GroupCondition group, FsmParameterData parameter, bool newGroup)
        {
            var condition = new FsmConditionData();
            BindParameter(condition, parameter);
            if (newGroup)
            {
                // 首个条件随新组一次挂接，取消选择不产生空组，撤销也只需一次。
                AppendGroup(controller, transition, new GroupCondition { conditions = { condition } });
            }
            else if (group != null)
            {
                AppendCondition(controller, group, condition);
            }
            else
            {
                AppendCondition(controller, transition, condition);
            }
        }

        /// <summary>向过渡追加一个空的 OR 条件组，记录 Undo 并标脏。</summary>
        /// <param name="controller">拥有过渡的配置。</param>
        /// <param name="transition">接收条件组的过渡。</param>
        /// <returns>新追加的条件组。</returns>
        public static GroupCondition AddGroup(RuntimeFsmController controller, FsmTransitionData transition)
        {
            var group = new GroupCondition();
            AppendGroup(controller, transition, group);
            return group;
        }

        private static void AppendGroup(RuntimeFsmController controller, FsmTransitionData transition, GroupCondition group)
        {
            UnityEditor.Undo.RecordObject(controller, "添加状态机条件组");
            transition.groupConditions.Add(group);
            controller.Save();
        }

        /// <summary>从过渡移除指定附加条件组，记录 Undo 并标脏。</summary>
        /// <param name="controller">拥有过渡的配置。</param>
        /// <param name="transition">待修改的过渡。</param>
        /// <param name="group">要移除的条件组。</param>
        public static void RemoveGroup(RuntimeFsmController controller, FsmTransitionData transition, GroupCondition group)
        {
            UnityEditor.Undo.RecordObject(controller, "移除状态机条件组");
            transition.groupConditions.Remove(group);
            controller.Save();
        }

        /// <summary>向附加组追加默认条件，记录配置 Undo 并标脏。</summary>
        /// <param name="controller">提供参数默认选择并拥有该组的配置。</param>
        /// <param name="group">接收条件的附加组。</param>
        public static void AddGroupCondition(RuntimeFsmController controller, GroupCondition group)
        {
            AppendCondition(controller, group, CreateCondition(controller));
        }

        private static void AppendCondition(RuntimeFsmController controller, GroupCondition group,
            FsmConditionData condition)
        {
            UnityEditor.Undo.RecordObject(controller, "向状态机条件组添加条件");
            group.conditions.Add(condition);
            controller.Save();
        }

        /// <summary>按组内下标移除条件，记录 Undo 并标脏；下标无效时不处理。</summary>
        /// <param name="controller">拥有条件组的配置。</param>
        /// <param name="group">待修改的附加组。</param>
        /// <param name="index">组内条件下标。</param>
        public static void RemoveGroupCondition(RuntimeFsmController controller, GroupCondition group, int index)
        {
            if (index < 0 || index >= group.conditions.Count)
            {
                return;
            }

            UnityEditor.Undo.RecordObject(controller, "从状态机条件组移除条件");
            group.conditions.RemoveAt(index);
            controller.Save();
        }

        /// <summary>仅创建未挂接的条件数据，优先引用首个参数并按其类型选择初始比较方式。</summary>
        /// <param name="controller">提供参数列表的配置。</param>
        /// <returns>目标值为零的新条件；没有参数时名称为空，需继续配置后才能通过验证。</returns>
        public static FsmConditionData CreateCondition(RuntimeFsmController controller)
        {
            var parameter = controller.parameters.Count > 0 ? controller.parameters[0] : null;
            // 原生 Inspector 的默认条件沿用历史目标 0，显式选择参数时才使用 Trigger == 1。
            return new FsmConditionData
            {
                parameterName = parameter?.name ?? string.Empty,
                compareType = parameter?.parameterType == ParameterType.Bool ? CompareType.Equal : CompareType.Greater
            };
        }

        /// <summary>向过渡基础组追加默认条件，记录 Undo 并立即保存配置资产。</summary>
        /// <param name="controller">拥有过渡并提供参数的配置。</param>
        /// <param name="transition">接收基础条件的过渡。</param>
        public static void CreateCondition(RuntimeFsmController controller, FsmTransitionData transition)
        {
            AppendCondition(controller, transition, CreateCondition(controller));
        }

        private static void AppendCondition(RuntimeFsmController controller, FsmTransitionData transition,
            FsmConditionData condition)
        {
            UnityEditor.Undo.RecordObject(controller, "创建状态机条件");
            transition.conditions.Add(condition);
            StateMachineEditorTools.MarkDirty(controller);
            UnityEditor.AssetDatabase.SaveAssetIfDirty(controller);
        }

        /// <summary>按基础组下标移除条件，记录 Undo 并立即保存；下标无效时不处理。</summary>
        /// <param name="controller">拥有过渡的配置。</param>
        /// <param name="transition">待修改的过渡。</param>
        /// <param name="index">基础条件组中的下标。</param>
        public static void DeleteCondition(RuntimeFsmController controller, FsmTransitionData transition, int index)
        {
            if (index < 0 || index >= transition.conditions.Count)
            {
                return;
            }

            UnityEditor.Undo.RecordObject(controller, "删除状态机条件");
            transition.conditions.RemoveAt(index);
            StateMachineEditorTools.MarkDirty(controller);
            UnityEditor.AssetDatabase.SaveAssetIfDirty(controller);
        }

    }

}
