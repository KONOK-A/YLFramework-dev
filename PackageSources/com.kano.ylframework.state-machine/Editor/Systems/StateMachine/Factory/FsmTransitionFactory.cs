using UnityEngine;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>记录配置 Undo 并维护过渡；创建和删除立即保存，自动切换开关只标脏。</summary>
    internal class FsmTransitionFactory
    {
        /// <summary>修改无条件自动切换标记，值不变时不记录 Undo。</summary>
        /// <param name="controller">拥有过渡的配置。</param>
        /// <param name="transition">目标过渡定义。</param>
        /// <param name="value">新的自动切换标记。</param>
        public static void SetAutoSwitch(RuntimeFsmController controller, FsmTransitionData transition, bool value)
        {
            if (transition.autoSwitch == value)
            {
                return;
            }

            UnityEditor.Undo.RecordObject(controller, "修改状态机自动切换");
            transition.autoSwitch = value;
            controller.Save();
        }

        internal enum TargetIssue
        {
            None, Missing, InvalidNodes, BuiltIn, Same, Duplicate
        }

        internal static TargetIssue CheckTarget(RuntimeFsmController controller, string source, string target) =>
            CheckTarget(controller, source, target, out _);

        private static TargetIssue CheckTarget(RuntimeFsmController controller, string source, string target,
            out FsmStateNodeData to)
        {
            to = null;
            if (!controller || controller.states == null || controller.transitions == null ||
                string.IsNullOrEmpty(source) || string.IsNullOrEmpty(target))
            {
                return TargetIssue.Missing;
            }

            // 旧配置可能有重名或空节点。直接核对端点，不在预览时建立可能只填了一半的运行时索引。
            bool foundSource = false;
            foreach (var state in controller.states)
            {
                if (string.IsNullOrEmpty(state?.name))
                {
                    return TargetIssue.InvalidNodes;
                }
                if (state.name == source)
                {
                    if (foundSource)
                    {
                        return TargetIssue.InvalidNodes;
                    }
                    foundSource = true;
                }
                if (state.name == target)
                {
                    if (to != null)
                    {
                        return TargetIssue.InvalidNodes;
                    }
                    to = state;
                }
            }
            if (!foundSource || to == null)
            {
                return TargetIssue.Missing;
            }
            if (to.IsAnyState || to.IsEntryState || to.IsUpState)
            {
                return TargetIssue.BuiltIn;
            }
            if (source == target)
            {
                return TargetIssue.Same;
            }
            foreach (var item in controller.transitions)
            {
                if (item != null && item.fromStateName == source && item.toStateName == target)
                {
                    return TargetIssue.Duplicate;
                }
            }
            return TargetIssue.None;
        }

        /// <summary>创建端点唯一的非自环过渡，拒绝空节点、内置目标及重复边。父层兼容性由画布和配置验证检查。</summary>
        /// <param name="controller">接收过渡的配置。</param>
        /// <param name="fromStateName">来源节点名称。</param>
        /// <param name="toStateName">普通目标节点名称。</param>
        public static void CreateTransition(RuntimeFsmController controller, string fromStateName, string toStateName)
        {

            var issue = CheckTarget(controller, fromStateName, toStateName, out var target);
            if (issue != TargetIssue.None)
            {
                if (issue == TargetIssue.BuiltIn)
                {
                    string message = $"状态:{target.DisplayName}不能添加过渡!";
                    Debug.LogWarning(message);
                    FsmEditorWindow.ShowNotification(message);
                }
                else if (issue == TargetIssue.Duplicate)
                {
                    string message = $"过渡 {fromStateName} -> {toStateName} 已经存在,请勿重复添加!";
                    Debug.LogError(message);
                    FsmEditorWindow.ShowNotification(message);
                }
                return;
            }

            FsmTransitionData transition = new FsmTransitionData();
            UnityEditor.Undo.RecordObject(controller, "创建状态机过渡");
            transition.fromStateName = fromStateName;
            transition.toStateName = toStateName;
            controller.AddTransition(transition);
            UnityEditor.EditorUtility.SetDirty(controller);
            UnityEditor.AssetDatabase.SaveAssetIfDirty(controller);

        }

        /// <summary>记录 Undo 后移除过渡，清理查询缓存并保存配置资产。</summary>
        /// <param name="controller">拥有过渡的配置。</param>
        /// <param name="transition">要移除的过渡定义。</param>
        public static void DeleteTransition(RuntimeFsmController controller, FsmTransitionData transition)
        {
            UnityEditor.Undo.RecordObject(controller, "删除状态机过渡");
            controller.RemoveTransition(transition);
            UnityEditor.EditorUtility.SetDirty(controller);
            UnityEditor.AssetDatabase.SaveAssetIfDirty(controller);
        }

    }

}
