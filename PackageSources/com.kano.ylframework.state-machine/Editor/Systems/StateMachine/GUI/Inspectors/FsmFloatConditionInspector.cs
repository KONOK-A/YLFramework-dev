using UnityEngine;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>为浮点条件提供大小比较及浮点输入，原样显示非常规比较。</summary>
    public class FsmFloatConditionInspector : FsmConditionInspector
    {
        /// <summary>编辑浮点条件。非常规比较保留已有目标值，切回常规比较后恢复大小比较选项。</summary>
        /// <param name="rect">比较和目标输入的组合区域。</param>
        /// <param name="condition">待编辑浮点条件。</param>
        /// <param name="controller">拥有条件的配置。</param>
        public override void OnGUI(Rect rect, FsmConditionData condition, RuntimeFsmController controller)
        {
            DrawNumber(rect, condition, controller, ParameterType.Float);
        }
    }
}
