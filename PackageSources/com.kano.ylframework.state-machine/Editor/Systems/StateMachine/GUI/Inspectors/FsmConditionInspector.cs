using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>过渡条件的绘制基类，统一原生 Inspector 和窗口详情对比较符、目标值的解释。</summary>
    public class FsmConditionInspector
    {
        internal const float ColumnSpacing = 4f;

        private static readonly List<CompareType> _integerComparisons = new()
        {
            CompareType.Greater, CompareType.Less, CompareType.Equal, CompareType.NotEqual
        };

        private static readonly List<CompareType> _floatComparisons = new() { CompareType.Greater, CompareType.Less };

        internal static List<CompareType> Comparisons(ParameterType type) =>
            type == ParameterType.Float ? _floatComparisons : _integerComparisons;

        // 旧资产可以使用非常规比较。详情和 Inspector 必须能无损表达同一个目标。
        internal static bool NeedsRawValue(ParameterType type, FsmConditionData item) => type switch
        {
            ParameterType.Bool => item.compareType != CompareType.Equal || item.targetValue is not (0 or 1),
            ParameterType.Trigger => item.compareType != CompareType.Equal || item.targetValue != 1,
            ParameterType.Int => item.targetValue != (int)item.targetValue,
            ParameterType.Float => !Comparisons(type).Contains(item.compareType),
            _ => false
        };

        internal static void DrawNumber(Rect rect, FsmConditionData condition, RuntimeFsmController controller,
            ParameterType type)
        {
            bool raw = NeedsRawValue(type, condition);
            float width = (rect.width - ColumnSpacing) * 0.5f;
            var operation = new Rect(rect.x, rect.y, width, rect.height);
            var target = new Rect(operation.xMax + ColumnSpacing, rect.y, width, rect.height);
            var label = new GUIContent(GetComparisonLabel(condition.compareType), ComparisonText(condition, type));
            if (EditorGUI.DropdownButton(operation, label, FocusType.Keyboard))
            {
                var menu = new GenericMenu();
                foreach (var comparison in Comparisons(raw ? ParameterType.Int : type))
                {
                    menu.AddItem(new GUIContent(GetComparisonLabel(comparison)), condition.compareType == comparison,
                        () => FsmConditionFactory.SetComparison(controller, condition, comparison));
                }
                menu.ShowAsContext();
            }

            EditorGUI.BeginChangeCheck();
            float value;
            if (raw)
            {
                // 只在完成编辑后才切回整数或布尔控件，避免键入小数时被首位数字截断。
                value = EditorGUI.DelayedFloatField(target, condition.targetValue);
            }
            else if (type == ParameterType.Int)
            {
                value = EditorGUI.IntField(target, (int)condition.targetValue);
            }
            else
            {
                value = EditorGUI.FloatField(target, condition.targetValue);
            }
            if (EditorGUI.EndChangeCheck() && GUI.enabled)
            {
                FsmConditionFactory.SetTargetValue(controller, condition, value);
            }
        }

        // 只简写按常规含义存储的 Bool 和 Trigger。旧配置的其他比较按原符号与数值显示。
        internal static string ComparisonText(FsmConditionData item, ParameterType type, bool compact = false)
        {
            if (item.compareType == CompareType.Equal)
            {
                if (type == ParameterType.Bool && item.targetValue is 0 or 1)
                {
                    bool expected = item.targetValue == 1;
                    if (compact)
                    {
                        return expected ? item.parameterName : "!" + item.parameterName;
                    }
                    return item.parameterName + (expected ? " == true" : " == false");
                }
                if (type == ParameterType.Trigger && item.targetValue == 1)
                {
                    return compact ? item.parameterName : item.parameterName + " (Trigger)";
                }
            }
            string target = item.targetValue.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            return $"{item.parameterName} {GetComparisonLabel(item.compareType)} " +
                (type == ParameterType.Float ? FsmFloatField.WithDecimal(target) : target);
        }

        internal static string GetComparisonLabel(CompareType comparison) => comparison switch
        {
            CompareType.Greater => ">",
            CompareType.Less => "<",
            CompareType.Equal => "==",
            CompareType.NotEqual => "!=",
            _ => "无效比较方式"
        };

        /// <summary>绘制参数类型对应的比较与目标值，基类不绘制也不修改数据。</summary>
        /// <param name="rect">可用的条件值绘制区域。</param>
        /// <param name="condtion">待编辑条件。</param>
        /// <param name="controller">拥有条件的配置，供具体策略记录 Undo。</param>
        public virtual void OnGUI(Rect rect, FsmConditionData condtion, RuntimeFsmController controller)
        {

        }
    }

    // 让 5.0 和 5 的类型可见。保留 Unity 的有效位数和科学计数法，避免截断小数。
    internal sealed class FsmFloatField : FloatField
    {
        protected override string ValueToString(float value) => WithDecimal(base.ValueToString(value));

        internal static string WithDecimal(string text) =>
            text.Length > 0 && char.IsDigit(text[text.Length - 1]) &&
            !text.Contains('.') && !text.Contains('E') && !text.Contains('e') ? text + ".0" : text;
    }
}
