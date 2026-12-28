using UnityEngine;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>编辑整数条件，保留底层浮点目标的实际精度。</summary>
    public class FsmIntConditionInspector : FsmConditionInspector
    {
        /// <summary>常规值显示整数框，非整数目标按原值编辑。</summary>
        /// <param name="rect">比较和目标输入的组合区域。</param>
        /// <param name="condition">待编辑整数条件。</param>
        /// <param name="controller">拥有条件的配置。</param>
        public override void OnGUI(Rect rect, FsmConditionData condition, RuntimeFsmController controller)
        {
            DrawNumber(rect, condition, controller, ParameterType.Int);
        }
    }
}
