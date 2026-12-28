using System.Collections.Generic;
using System.Text;
using UnityEngine;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>维护参数定义及所有条件组中的名称引用，修改前记录配置 Undo，完成后标脏。</summary>
    internal class FsmParameterFactory
    {
        /// <summary>生成未占用的参数名称，并向配置追加指定类型、初值为零的参数。</summary>
        /// <param name="controller">接收参数的配置。</param>
        /// <param name="type">参数语义类型。</param>
        /// <returns>追加的参数，供编辑器定位并开始改名。</returns>
        public static FsmParameterData CreateParameter(RuntimeFsmController controller, ParameterType type)
        {
            UnityEditor.Undo.RecordObject(controller, "创建状态机参数");

            FsmParameterData parameter = new FsmParameterData();
            parameter.name = GetDefaultName(controller, type);
            parameter.parameterType = type;
            parameter.value = 0;

            controller.AddParameters(parameter);
            return parameter;
        }

        /// <summary>以参数类型为默认前缀，递增序号直到名称未被配置占用。</summary>
        private static string GetDefaultName(RuntimeFsmController controller, ParameterType type)
        {
            string prefix = $"New {type}";
            string candidate = prefix;

            int suffix = 1;
            while (controller.parameters.Exists(item => item?.name == candidate))
            {
                candidate = prefix + suffix;
                suffix++;
            }

            return candidate;
        }

        /// <summary>非运行期移除参数；存在条件引用时经用户确认一并删除这些条件，不删除过渡本身。</summary>
        /// <param name="controller">拥有参数及条件引用的配置。</param>
        /// <param name="index">参数列表中的下标。</param>
        public static void RemoveParameter(RuntimeFsmController controller, int index)
        {
            if (Application.isPlaying)
            {
                return;
            }

            if (controller == null || index < 0 || index >= controller.parameters.Count)
            {
                return;
            }

            var parameter = controller.parameters[index];
            var referencingTransitions = new List<FsmTransitionData>();

            // 基础组和附加组都按参数名关联，删除时必须一并收集，避免残留失效条件。
            foreach (var transition in controller.transitions)
            {
                foreach (var condition in transition.conditions)
                {
                    if (condition.parameterName != null && condition.parameterName.Equals(parameter.name))
                    {
                        referencingTransitions.Add(transition);
                        break;
                    }
                }
                foreach (var group in transition.groupConditions)
                {
                    foreach (var condition in group.conditions)
                    {
                        if (condition.parameterName == parameter.name &&
                            !referencingTransitions.Contains(transition))
                        {
                            referencingTransitions.Add(transition);
                        }
                    }
                }
            }

            if (referencingTransitions.Count == 0)
            {
                UnityEditor.Undo.RecordObject(controller, "删除状态机参数");
                controller.RemoveParameters(parameter);
            }
            else
            {
                var content = new StringBuilder();
                content.Append("删除参数「").Append(parameter.name).AppendLine("」？");
                content.AppendLine("以下过渡中引用该参数的条件也会删除，过渡本身保留。");

                foreach (var transition in referencingTransitions)
                {
                    content.Append(transition.fromStateName).Append(" → ").AppendLine(transition.toStateName);
                }

                if (UnityEditor.EditorUtility.DisplayDialog("删除参数", content.ToString(), "删除参数和条件", "取消"))
                {
                    UnityEditor.Undo.RecordObject(controller, "删除状态机参数及相关条件");
                    controller.RemoveParameters(parameter);

                    foreach (var transition in referencingTransitions)
                    {
                        foreach (var group in transition.groupConditions)
                        {
                            group.conditions.RemoveAll(condition => condition.parameterName == parameter.name);
                        }

                        for (int i = transition.conditions.Count - 1; i >= 0; i--)
                        {
                            var condition = transition.conditions[i];
                            if (condition.parameterName != null && condition.parameterName.Equals(parameter.name))
                            {
                                transition.conditions.RemoveAt(i);
                            }
                        }
                    }
                    controller.Save();
                }
            }
        }

        /// <summary>校验新名称后同步基础组、附加组中的所有引用，再清理参数索引并标脏。</summary>
        /// <param name="controller">拥有参数和过渡的配置。</param>
        /// <param name="parameter">待重命名参数。</param>
        /// <param name="newName">配置内尚未使用的非空名称。</param>
        public static void RenameParameter(RuntimeFsmController controller, FsmParameterData parameter, string newName)
        {
            if (string.IsNullOrWhiteSpace(newName))
            {
                FsmEditorWindow.ShowNotification("参数名称不能为空!");
                Debug.LogError("参数名称不能为空!");
                return;
            }
            if (controller.parameters.Exists(item => item?.name == newName))
            {
                FsmEditorWindow.ShowNotification("参数名称已经存在!");
                Debug.LogError("参数名称已经存在!");
                return;
            }

            UnityEditor.Undo.RecordObject(controller, "重命名状态机参数");
            if (controller.parameters.Exists(item => item != null && item != parameter && item.name == parameter.name))
            {
                // 修复重名旧配置时无法从名称判断引用归属，不把所有同名条件转到刚改名的参数。
                FsmEditorWindow.ShowNotification("原参数名重复，已有条件仍保留原名，请核对绑定。");
            }
            else
            {
                RenameReferences(controller, parameter.name, newName);
            }

            parameter.name = newName;
            controller.ClearCache();
            controller.Save();
        }

        private static void RenameReferences(RuntimeFsmController controller, string original, string newName)
        {
            foreach (var transition in controller.transitions)
            {
                foreach (var condition in transition.conditions)
                {
                    if (condition != null && condition.parameterName == original)
                    {
                        condition.parameterName = newName;
                    }
                }

                foreach (var group in transition.groupConditions)
                {
                    foreach (var condition in group.conditions)
                    {
                        if (condition != null && condition.parameterName == original)
                        {
                            condition.parameterName = newName;
                        }
                    }
                }
            }
        }
    }
}
