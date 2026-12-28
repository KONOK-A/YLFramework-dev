using UnityEditor;
using UnityEngine;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>编辑布尔条件，常规比较显示真假菜单，非常规比较显示实际运算符和数值。</summary>
    public class FsmBoolConditionInspector : FsmConditionInspector
    {
        /// <summary>常规值通过真假菜单写入零或一，其他比较符和目标按原值编辑。</summary>
        /// <param name="rect">菜单按钮区域。</param>
        /// <param name="condition">待编辑布尔条件。</param>
        /// <param name="controller">拥有条件的配置。</param>
        public override void OnGUI(Rect rect, FsmConditionData condition, RuntimeFsmController controller)
        {
            if (NeedsRawValue(ParameterType.Bool, condition))
            {
                DrawNumber(rect, condition, controller, ParameterType.Bool);
                return;
            }

            const string TrueLabel = "true";
            const string FalseLabel = "false";
            string text = condition.targetValue == 1 ? TrueLabel : FalseLabel;
            if (EditorGUI.DropdownButton(rect, new GUIContent(text), FocusType.Keyboard))
            {
                var menu = new GenericMenu();

                menu.AddItem(new GUIContent(TrueLabel), condition.targetValue == 1, () =>
                {
                    FsmConditionFactory.SetTargetValue(controller, condition, 1);
                });

                menu.AddItem(new GUIContent(FalseLabel), condition.targetValue == 0, () =>
                {
                    FsmConditionFactory.SetTargetValue(controller, condition, 0);
                });

                menu.ShowAsContext();
            }
        }
    }
}
