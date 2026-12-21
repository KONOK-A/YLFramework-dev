using System;
using System.Collections.Generic;

namespace YLFramework.StateMachine
{
    /// <summary>只读检查节点层级、默认状态、参数及过渡引用，不修复数据或构造状态脚本。</summary>
    internal static class FsmConfigurationValidator
    {
        /// <summary>按节点、参数、过渡顺序检查配置结构，返回首个诊断。</summary>
        /// <param name="states">包含内置节点的完整节点列表。</param>
        /// <param name="parameters">参数定义及默认值。</param>
        /// <param name="transitions">过渡及其所有条件组。</param>
        /// <returns>首个错误描述；结构有效时返回 null，脚本类型另行验证。</returns>
        public static string Validate(IList<FsmStateNodeData> states, IList<FsmParameterData> parameters,
            IList<FsmTransitionData> transitions)
        {
            if (states == null || parameters == null || transitions == null)
            {
                return "状态、参数或过渡列表为空引用（states/parameters/transitions）。";
            }

            if (states.Count == 0)
            {
                return "状态列表中没有默认状态。";
            }

            var names = new Dictionary<string, FsmStateNodeData>(StringComparer.Ordinal);
            var defaults = new HashSet<string>(StringComparer.Ordinal);
            foreach (var state in states)
            {
                if (state == null || string.IsNullOrWhiteSpace(state.name))
                {
                    return "状态列表中存在缺失节点或空名称。";
                }

                if (names.ContainsKey(state.name))
                {
                    return $"状态名称「{state.name}」重复。";
                }

                names.Add(state.name, state);
                if (state.stateScripts == null)
                {
                    return $"状态「{state.name}」的脚本列表为空引用（stateScripts）。";
                }

                if (!state.isDefaultState)
                {
                    continue;
                }

                if (!defaults.Add(state.Parent))
                {
                    return $"状态「{state.name}」与父层「{state.Parent}」中的另一默认状态重复。";
                }
            }
            foreach (var state in states)
            {
                if (state.parents != null)
                {
                    var visited = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < state.parents.Count; i++)
                    {
                        string parent = state.parents[i];
                        if (string.IsNullOrEmpty(parent) ||
                            parent == state.name ||
                            !visited.Add(parent) ||
                            !names.TryGetValue(parent, out var node) ||
                            !node.isSubStateMachine)
                        {
                            return $"状态「{state.name}」的父层 parents[{i}]「{parent}」缺失、存在循环引用或并非子状态机。";
                        }

                        var prefix = state.parents.GetRange(0, i);
                        if (!node.CompareParent(prefix))
                        {
                            return $"状态「{state.name}」的父层 parents[{i}]「{parent}」所属层级不一致。";
                        }
                    }
                }
                if (!state.isBuiltInState && !defaults.Contains(state.Parent))
                {
                    return $"状态「{state.name}」所属的父层「{state.Parent}」没有默认状态。";
                }
            }
            if (!defaults.Contains(string.Empty))
            {
                return "状态列表中没有基础层默认状态。";
            }

            var parameterNames = new Dictionary<string, FsmParameterData>(StringComparer.Ordinal);
            foreach (var parameter in parameters)
            {
                if (parameter == null || string.IsNullOrWhiteSpace(parameter.name))
                {
                    return "参数列表中存在缺失项或空名称。";
                }

                if (parameterNames.ContainsKey(parameter.name))
                {
                    return $"参数名称「{parameter.name}」重复。";
                }

                if (!Enum.IsDefined(typeof(ParameterType), parameter.parameterType) ||
                    float.IsNaN(parameter.Value) || float.IsInfinity(parameter.Value))
                {
                    return $"参数「{parameter.name}」的类型或值无效。";
                }

                parameterNames.Add(parameter.name, parameter);
            }
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var transition in transitions)
            {
                if (transition == null)
                {
                    return "过渡列表中存在缺失项。";
                }

                if (transition.fromStateName == null || !names.TryGetValue(transition.fromStateName, out var from))
                {
                    return $"过渡「{transition.Key}」的来源状态缺失（fromStateName）。";
                }

                if (transition.toStateName == null || !names.TryGetValue(transition.toStateName, out var to))
                {
                    return $"过渡「{transition.Key}」的目标状态缺失（toStateName）。";
                }

                if (!from.CompareParent(to))
                {
                    return $"过渡「{transition.Key}」的来源和目标所属父层不兼容。";
                }

                if (!keys.Add(transition.Key))
                {
                    return $"过渡「{transition.Key}」重复。";
                }

                string error = ValidateConditions(transition.conditions, transition.Key, parameterNames);
                if (error != null)
                {
                    return error;
                }

                if (transition.groupConditions == null)
                {
                    return $"过渡「{transition.Key}」的条件组列表为空引用（group_conditions）。";
                }

                foreach (var group in transition.groupConditions)
                {
                    if (group == null)
                    {
                        return $"过渡「{transition.Key}」包含缺失的条件组。";
                    }

                    error = ValidateConditions(group.conditions, transition.Key, parameterNames);
                    if (error != null)
                    {
                        return error;
                    }
                }
            }
            return null;
        }

        /// <summary>检查一组条件的参数引用、比较类型和有限目标值，保留所属过渡标识用于诊断。</summary>
        private static string ValidateConditions(IList<FsmConditionData> conditions, string transition,
            Dictionary<string, FsmParameterData> parameters)
        {
            if (conditions == null)
            {
                return $"过渡「{transition}」的条件列表为空引用（conditions）。";
            }

            foreach (var condition in conditions)
            {
                if (condition == null || condition.parameterName == null ||
                    !parameters.ContainsKey(condition.parameterName))
                {
                    return $"过渡「{transition}」存在缺失的条件或引用参数「{condition?.parameterName}」。";
                }

                if (!Enum.IsDefined(typeof(CompareType), condition.compareType) ||
                    float.IsNaN(condition.targetValue) || float.IsInfinity(condition.targetValue))
                {
                    return $"过渡「{transition}」对参数「{condition.parameterName}」的比较方式或目标值无效。";
                }
            }
            return null;
        }
    }
}
