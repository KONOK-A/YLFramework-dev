using System.Reflection;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>提供图绘制所需的元素局部变换矩阵，隔离不同 Unity 版本的变换读取方式。</summary>
    public static class VisualElementExtension
    {
        /// <summary>取得元素的局部平移、旋转和缩放矩阵。Unity 6.2 起按已解析样式重建，旧版直接读取元素变换。</summary>
        /// <param name="visualElement">待查询的非空元素。</param>
        /// <returns>元素自身的局部变换，不包含祖先变换。</returns>
        public static Matrix4x4 Matrix(this VisualElement visualElement)
        {
#if UNITY_6000_2_OR_NEWER
            Vector3 scale = visualElement.resolvedStyle.scale.value;
            if (visualElement.panel != null)
            {
                var isFlatProperty = visualElement.panel.GetType().GetProperty("isFlat");
                if ((bool)isFlatProperty.GetValue(visualElement.panel))
                {
                    scale.z = 1f;
                }
            }

            var axisField = visualElement.resolvedStyle.rotate.GetType()
                .GetField("m_Axis", BindingFlags.Instance | BindingFlags.NonPublic);
            var axis = (Vector3)axisField.GetValue(visualElement.resolvedStyle.rotate);
            var rotation = Quaternion.AngleAxis(visualElement.resolvedStyle.rotate.angle.ToDegrees(), axis);
            return Matrix4x4.TRS(visualElement.resolvedStyle.translate, rotation, scale);
#else
            return visualElement.transform.matrix;
#endif
        }
    }
}
