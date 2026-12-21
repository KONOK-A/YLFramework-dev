using UnityEditor;
using UnityEngine;


namespace YLFramework.Editor.Common
{

    /// <summary>补充 Scene 视图的二维轮廓绘制，不创建或修改场景对象。</summary>
    public static class HandlesExtensions
    {
        /// <summary>沿用当前 Handles 的矩阵与颜色，在 Scene 视图的局部 XY 平面绘制胶囊轮廓。</summary>
        /// <param name="center">当前绘制坐标系中的中心点。</param>
        /// <param name="size">轮廓的宽和高。先取绝对值，主轴短于直径时按圆形绘制。</param>
        /// <param name="dir">决定哪条轴是主轴，另一轴的长度作为直径。</param>
        /// <remarks>竖向轮廓的直线端点未全部应用中心偏移。绘制偏移轮廓时可将平移放入 Handles.matrix 并传入零中心。</remarks>
        public static void DrawCapsule2D(Vector3 center, Vector2 size, CapsuleDirection2D dir)
        {
            // 两端半圆合计占用一个直径，主轴剩余的长度才是中间两段直线的长度。
            size.Set(Mathf.Abs(size.x), Mathf.Abs(size.y));

            if (dir == CapsuleDirection2D.Vertical)
            {
                if (size.y < size.x)
                {
                    size.Set(size.x, size.x);
                }

                Handles.DrawWireArc(new Vector3(0, (size.y - size.x) / 2) + center, -Vector3.forward, Vector3.left, 180, size.x / 2);

                Handles.DrawLine(new Vector3(-size.x / 2, -(size.y - size.x) / 2) + center, new Vector3(-size.x / 2, (size.y - size.x) / 2));
                Handles.DrawLine(new Vector3(size.x / 2, -(size.y - size.x) / 2) + center, new Vector3(size.x / 2, (size.y - size.x) / 2));

                Handles.DrawWireArc(new Vector3(0, -(size.y - size.x) / 2) + center, Vector3.forward, Vector3.left, 180, size.x / 2);
            }
            else
            {
                if (size.x < size.y)
                {
                    size.Set(size.y, size.y);
                }

                Handles.DrawWireArc(new Vector3(-(size.x - size.y) / 2, 0) + center, -Vector3.forward, Vector3.down, 180, size.y / 2);

                Handles.DrawLine(new Vector3(-(size.x - size.y) / 2, -size.y / 2) + center, center + new Vector3((size.x - size.y) / 2, -size.y / 2));
                Handles.DrawLine(new Vector3(-(size.x - size.y) / 2, size.y / 2) + center, center + new Vector3((size.x - size.y) / 2, size.y / 2));

                Handles.DrawWireArc(new Vector3((size.x - size.y) / 2, 0) + center, Vector3.forward, Vector3.down, 180, size.y / 2);
            }
        }

    }
}
