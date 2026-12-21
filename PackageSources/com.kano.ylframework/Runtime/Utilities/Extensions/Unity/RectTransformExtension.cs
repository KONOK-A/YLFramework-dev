using UnityEngine;

namespace YLFramework.Extensions
{
    /// <summary>
    /// 以 anchoredPosition 链式修改 RectTransform 相对于锚点参考点的位置，而非世界坐标。
    /// </summary>
    public static class RectTransformExtension
    {
        /// <summary>修改轴心相对锚点参考点的纵向偏移，保留横向偏移。</summary>
        /// <param name="selfRectTrans">待调整的 UI 变换。</param>
        /// <param name="anchoredPositionY">新的纵向偏移，使用父矩形的局部单位。</param>
        /// <returns>原 RectTransform。</returns>
        public static RectTransform AnchoredPositionY(this RectTransform selfRectTrans, float anchoredPositionY)
        {
            var anchorPos = selfRectTrans.anchoredPosition;
            anchorPos.y = anchoredPositionY;
            selfRectTrans.anchoredPosition = anchorPos;
            return selfRectTrans;
        }
    }
}
