#if UNITY_EDITOR || DEVELOPMENT_BUILD
using UnityEngine;

namespace YLFramework.Diagnostics
{
    internal readonly struct DebuggerLayout
    {
        internal readonly float Scale;
        internal readonly Rect Safe;

        internal DebuggerLayout(int width, int height, Rect safeArea)
        {
            if (safeArea.width <= 0 || safeArea.height <= 0)
            {
                safeArea = new Rect(0, 0, width, height);
            }
            // Screen.safeArea 从左下角计量，IMGUI 从左上角计量。
            float fit = Mathf.Min(safeArea.width / 464f, safeArea.height / 444f);
            float shortEdge = Mathf.Min(safeArea.width, safeArea.height);
            bool phone = width < height || width > height * 2 || Application.isMobilePlatform;
            float preferred = phone ? shortEdge / 520f : Mathf.Clamp(shortEdge / 900f, 1, 2);
            Scale = Mathf.Max(0.1f, Mathf.Min(fit, preferred));
            Safe = new Rect(safeArea.x / Scale, (height - safeArea.yMax) / Scale,
                safeArea.width / Scale, safeArea.height / Scale);
        }

        internal static bool UseSinglePane(float width) => width < 760;

        internal static Rect ShareButton(float windowWidth) => new Rect(windowWidth - 130, 46, 114, 30);

        internal static Rect PageTab(float windowWidth, int index, int count)
        {
            float step = Mathf.Min(100, (ShareButton(windowWidth).x - 16) / count);
            return new Rect(10 + index * step, 42, step - 2, 38);
        }

        internal static (Rect list, Rect detail) LogPanes(Rect bounds, bool showDetail)
        {
            if (!showDetail)
            {
                return (bounds, default);
            }
            if (UseSinglePane(bounds.width))
            {
                return (default, bounds);
            }
            var list = bounds;
            list.width = Mathf.Floor(bounds.width * 0.55f);
            bounds.xMin = list.xMax + 8;
            return (list, bounds);
        }

        internal Rect Place(Vector2? position)
        {
            var size = new Vector2(Mathf.Min(1120, Safe.width - 24), Mathf.Min(752, Safe.height - 24));
            Vector2 origin = position ?? Safe.center - size * 0.5f;
            origin.x = Mathf.Clamp(origin.x, Safe.xMin, Safe.xMax - size.x);
            origin.y = Mathf.Clamp(origin.y, Safe.yMin, Safe.yMax - size.y);
            return new Rect(origin, size);
        }
    }
}
#endif
