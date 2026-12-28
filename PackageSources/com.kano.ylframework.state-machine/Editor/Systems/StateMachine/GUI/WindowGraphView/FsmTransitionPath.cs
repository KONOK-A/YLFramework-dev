using UnityEngine;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    /// <summary>一条可见过渡的局部坐标。绘制、方向标、运行进度和点击都使用这条折线的弧长。</summary>
    internal sealed class FsmTransitionPath
    {
        private const int Steps = 24;
        internal readonly Vector3[] Points = new Vector3[Steps + 1];
        private readonly float[] _distances = new float[Steps + 1];
        private Rect _from;
        private Rect _to;
        private bool _paired;
        private bool _loop;
        private float _zoom;

        internal string Caption;
        internal UnityEngine.UIElements.Label CaptionLabel;
        internal Rect CaptionBounds;
        internal FsmTransitionData CaptionFor;
        internal (int Dirty, int BaseCount, int GroupCount) Version;

        internal bool Crosses(Rect rect)
        {
            for (int i = 1; i <= Steps; i++)
            {
                if (Crosses(rect, Points[i - 1], Points[i]))
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool Crosses(Rect rect, Vector2 start, Vector2 end)
        {
            if (Mathf.Max(start.x, end.x) < rect.xMin || Mathf.Min(start.x, end.x) > rect.xMax ||
                Mathf.Max(start.y, end.y) < rect.yMin || Mathf.Min(start.y, end.y) > rect.yMax)
            {
                return false;
            }
            var normal = Vector2.Perpendicular(end - start);
            float extent = (Mathf.Abs(normal.x) * rect.width + Mathf.Abs(normal.y) * rect.height) * .5f;
            return Mathf.Abs(Vector2.Dot(normal, rect.center - start)) <= extent;
        }

        internal FsmTransitionData Edge;
        internal float Length
        {
            get; private set;
        }
        internal Vector2 Center
        {
            get; private set;
        }
        internal Vector2 Tangent
        {
            get; private set;
        }
        internal Rect Bounds
        {
            get; private set;
        }
        internal float Radius
        {
            get; private set;
        }

        internal void Build(Rect from, Rect to, float zoom, bool paired, bool loop)
        {
            if (from == _from && to == _to && zoom == _zoom && paired == _paired && loop == _loop)
            {
                return;
            }
            _from = from;
            _to = to;
            _zoom = zoom;
            _paired = paired;
            _loop = loop;
            Length = 0;
            CaptionBounds = Rect.zero;
            if (from.width <= 0 || to.width <= 0 || (!loop && from.center == to.center))
            {
                return;
            }

            Radius = Mathf.Clamp(10 * zoom, 7, 11);
            if (loop)
            {
                var bottom = new Vector2(from.center.x, from.yMax);
                float x = Mathf.Min(from.width * .3f, 24 * zoom);
                var start = bottom + Vector2.right * x;
                var end = bottom - Vector2.right * x;
                float height = Mathf.Max(22, zoom * 32);
                Sample(start, start + new Vector2(16, height), end + new Vector2(-16, height), end);
                return;
            }

            var delta = to.center - from.center;
            float gapX = Mathf.Abs(delta.x) - (from.width + to.width) * .5f;
            float gapY = Mathf.Abs(delta.y) - (from.height + to.height) * .5f;
            if (!paired && gapX > Radius * 2 && gapY > Radius * 2)
            {
                // 斜向跨行从侧边出发，垂直接入目标，避免切过标题和近角。
                var start = new Vector2(delta.x > 0 ? from.xMax : from.xMin, from.center.y);
                var end = new Vector2(to.center.x, delta.y > 0 ? to.yMin : to.yMax);
                var control = start + (end - start) * .64f;
                Sample(start, new Vector2(control.x, start.y),
                    new Vector2(end.x, Mathf.Lerp(start.y, end.y, .42f)), end);
                return;
            }

            // 贴边的卡片仍沿分离轴绕行，避免把两张横向错位的上下卡片当成左右卡片。
            bool vertical = gapY >= 0 && (gapX < 0 || Mathf.Abs(delta.y) > Mathf.Abs(delta.x) * .9f);
            bool overlap = gapX < 0 && gapY < 0;
            if (overlap)
            {
                // 已有重叠时沿实际位移选轴。同排不能取零纵距的符号，否则两方向会绕到同一侧。
                vertical = Mathf.Abs(delta.y) > Mathf.Abs(delta.x);
            }
            var axis = vertical ? new Vector2(0, Mathf.Sign(delta.y)) : new Vector2(Mathf.Sign(delta.x), 0);
            var normal = new Vector2(-axis.y, -axis.x);
            float gap = vertical ? gapY : gapX;
            var along = vertical ? Vector2.up : Vector2.right;
            var across = vertical ? Vector2.right : Vector2.up;
            float sourceExtent = Vector2.Dot(along, from.size) * .5f;
            float targetExtent = Vector2.Dot(along, to.size) * .5f;
            float sourceSide = Vector2.Dot(across, from.size) * .5f;
            float targetSide = Vector2.Dot(across, to.size) * .5f;
            if (gap < Radius * 2 + 3)
            {
                // 窄缝外绕，两侧分别留出一条可点击的路径。圆标在最小缩放时仍与节点分开。
                Radius = Mathf.Clamp(zoom * 9, 4, Radius);
                float port = overlap ? -.8f : .35f;
                var start = from.center + normal * sourceSide + axis * (sourceExtent * port);
                var end = to.center + normal * targetSide - axis * (targetExtent * port);
                // 两控制点退到同一外侧。错位越大，半弧长处越靠近突出的卡片，额外留出转弯空间。
                float shift = Vector2.Dot(end - start, normal);
                float lift = (Radius + 3) / .75f + Mathf.Abs(shift) * .8f;
                Sample(start, start + normal * (lift + Mathf.Max(0, shift)),
                    end + normal * (lift + Mathf.Max(0, -shift)), end);
                return;
            }

            float separation = paired ? Mathf.Min(18 * zoom, Mathf.Min(sourceSide, targetSide) * .58f) : 0;
            var p = from.center + axis * sourceExtent + normal * separation;
            var q = to.center - axis * targetExtent + normal * separation;
            var lead = axis * (.42f * gap);
            // 三次曲线中点只保留控制点偏移的 3/4。远景按圆标实际半径留出两条方向线的间隔。
            float minBend = (Radius + 1 - separation) / .75f;
            var bend = paired ? normal * Mathf.Max(minBend, Mathf.Min(16 * zoom, gap * .14f)) : Vector2.zero;
            Sample(p, p + lead + bend, q - lead + bend, q);
        }

        private void Sample(Vector2 start, Vector2 a, Vector2 b, Vector2 end)
        {
            var min = start;
            var max = start;
            Points[0] = start;
            for (int i = 1; i <= Steps; i++)
            {
                float t = (float)i / Steps;
                float u = 1 - t;
                Vector2 p = u * u * u * start + 3 * u * u * t * a + 3 * u * t * t * b + t * t * t * end;
                Points[i] = p;
                Length += Vector2.Distance(Points[i - 1], p);
                _distances[i] = Length;
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            Bounds = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            Center = AtDistance(Length * .5f, out int segment);
            Tangent = (Points[segment] - Points[segment - 1]).normalized;
        }

        internal Vector2 AtDistance(float distance, out int segment)
        {
            segment = 1;
            while (segment < Steps && distance > _distances[segment])
            {
                segment++;
            }
            float t = Mathf.InverseLerp(_distances[segment - 1], _distances[segment], distance);
            return Vector2.Lerp(Points[segment - 1], Points[segment], t);
        }

        internal float Distance(Vector2 point, float limit)
        {
            if (Length <= 0 || point.x < Bounds.xMin - limit || point.x > Bounds.xMax + limit ||
                point.y < Bounds.yMin - limit || point.y > Bounds.yMax + limit)
            {
                return float.PositiveInfinity;
            }

            float best = float.PositiveInfinity;
            for (int i = 1; i <= Steps; i++)
            {
                var a = (Vector2)Points[i - 1];
                var v = (Vector2)Points[i] - a;
                float t = v.sqrMagnitude > 0 ? Mathf.Clamp01(Vector2.Dot(point - a, v) / v.sqrMagnitude) : 0;
                best = Mathf.Min(best, (point - (a + v * t)).sqrMagnitude);
            }
            return Mathf.Sqrt(best);
        }
    }
}
