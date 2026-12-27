using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    internal enum FsmGlyph
    {
        State, Nested, Any, Entry, Up, Default, Running, Next, Graph, Fit, Eye, Sidebar, Save, Locate, Inspect, Relation, Back,
        Bool, Int, Float, Trigger, Forward, More
    }

    /// <summary>画布和详情共用的状态图符号。尺寸随控件缩放，颜色由所在行的样式决定。</summary>
    internal sealed class FsmGraphIcon : VisualElement
    {
        private FsmGlyph _glyph;

        internal FsmGraphIcon(FsmGlyph glyph, int size = 16)
        {
            _glyph = glyph;
            pickingMode = PickingMode.Ignore;
            style.width = size;
            style.height = size;
            style.flexShrink = 0;
            generateVisualContent += Paint;
        }

        internal static FsmGlyph Kind(FsmStateNodeData state) =>
            state.IsEntryState ? FsmGlyph.Entry : state.IsAnyState ? FsmGlyph.Any :
            state.IsUpState ? FsmGlyph.Up : state.isSubStateMachine ? FsmGlyph.Nested : FsmGlyph.State;

        internal static FsmGlyph ParameterKind(ParameterType type) => type switch
        {
            ParameterType.Int => FsmGlyph.Int,
            ParameterType.Float => FsmGlyph.Float,
            ParameterType.Trigger => FsmGlyph.Trigger,
            _ => FsmGlyph.Bool
        };

        internal void SetGlyph(FsmGlyph glyph)
        {
            if (_glyph != glyph)
            {
                _glyph = glyph;
                MarkDirtyRepaint();
            }
        }

        private void Paint(MeshGenerationContext context)
        {
            var painter = context.painter2D;
            float scale = contentRect.width / 16f;
            painter.lineCap = LineCap.Round;
            painter.lineJoin = LineJoin.Round;
            painter.lineWidth = 1.45f * scale;
            painter.strokeColor = resolvedStyle.color;
            painter.fillColor = resolvedStyle.color;
            painter.BeginPath();
            switch (_glyph)
            {
                case FsmGlyph.Bool:
                    Move(6, 3.5f);
                    Line(10, 3.5f);
                    painter.BezierCurveTo(Point(16, 3.5f), Point(16, 12.5f), Point(10, 12.5f));
                    Line(6, 12.5f);
                    painter.BezierCurveTo(Point(0, 12.5f), Point(0, 3.5f), Point(6, 3.5f));
                    painter.Stroke();
                    painter.BeginPath();
                    Circle(10, 8, 2);
                    painter.Fill();
                    return;
                case FsmGlyph.Int:
                    Move(6.5f, 2);
                    Line(4.5f, 14);
                    Move(11.5f, 2);
                    Line(9.5f, 14);
                    Move(3, 5.5f);
                    Line(14, 5.5f);
                    Move(2, 10.5f);
                    Line(13, 10.5f);
                    break;
                case FsmGlyph.Float:
                    Move(7, 8);
                    painter.BezierCurveTo(Point(7, 1), Point(14, 1), Point(14, 8));
                    painter.BezierCurveTo(Point(14, 15), Point(7, 15), Point(7, 8));
                    painter.Stroke();
                    painter.BeginPath();
                    Circle(3, 12, 1.2f);
                    painter.Fill();
                    return;
                case FsmGlyph.Trigger:
                    Move(9.5f, 1);
                    Line(2.5f, 9);
                    Line(7, 9);
                    Line(6, 15);
                    Line(13.5f, 6.5f);
                    Line(9, 6.5f);
                    painter.ClosePath();
                    break;
                case FsmGlyph.More:
                    Circle(3, 8, 1.35f);
                    Circle(8, 8, 1.35f);
                    Circle(13, 8, 1.35f);
                    painter.Fill();
                    return;
                case FsmGlyph.Forward:
                    Move(1, 8);
                    Line(14, 8);
                    Move(9, 3);
                    Line(14, 8);
                    Line(9, 13);
                    break;
                case FsmGlyph.Inspect:
                    Move(6, 3);
                    Line(2, 3);
                    Line(2, 14);
                    Line(13, 14);
                    Line(13, 10);
                    Move(8, 8);
                    Line(14, 2);
                    Move(9, 2);
                    Line(14, 2);
                    Line(14, 7);
                    break;
                case FsmGlyph.Relation:
                    Move(2, 14);
                    Line(14, 2);
                    Move(4, 2);
                    Line(14, 2);
                    Line(14, 12);
                    break;
                case FsmGlyph.Back:
                    Move(7, 2);
                    Line(1, 8);
                    Line(7, 14);
                    Move(1, 8);
                    Line(15, 8);
                    break;
                case FsmGlyph.Graph:
                    Box(1, 6, 4, 4);
                    Box(11, 1, 4, 4);
                    Box(11, 11, 4, 4);
                    Move(5, 8);
                    Line(8, 8);
                    Move(11, 3);
                    Line(8, 3);
                    Line(8, 13);
                    Line(11, 13);
                    break;
                case FsmGlyph.Fit:
                    Move(1, 5);
                    Line(1, 1);
                    Line(5, 1);
                    Move(11, 1);
                    Line(15, 1);
                    Line(15, 5);
                    Move(15, 11);
                    Line(15, 15);
                    Line(11, 15);
                    Move(5, 15);
                    Line(1, 15);
                    Line(1, 11);
                    Box(5.5f, 5.5f, 5, 5);
                    break;
                case FsmGlyph.Eye:
                    Move(1, 8);
                    painter.BezierCurveTo(Point(5, 1), Point(11, 1), Point(15, 8));
                    painter.BezierCurveTo(Point(11, 15), Point(5, 15), Point(1, 8));
                    Circle(8, 8, 2);
                    break;
                case FsmGlyph.Sidebar:
                    Box(1.5f, 2, 13, 12);
                    Move(10, 2);
                    Line(10, 14);
                    Move(4.5f, 6);
                    Line(6.5f, 8);
                    Line(4.5f, 10);
                    break;
                case FsmGlyph.Save:
                    Move(1.5f, 1.5f);
                    Line(11, 1.5f);
                    Line(14.5f, 5);
                    Line(14.5f, 14.5f);
                    Line(1.5f, 14.5f);
                    painter.ClosePath();
                    Box(5, 1.5f, 5, 5);
                    Box(4.5f, 9, 7, 5.5f);
                    break;
                case FsmGlyph.Locate:
                    Circle(8, 8, 5);
                    Move(8, 1);
                    Line(8, 4);
                    Move(8, 12);
                    Line(8, 15);
                    Move(1, 8);
                    Line(4, 8);
                    Move(12, 8);
                    Line(15, 8);
                    break;
                case FsmGlyph.State:
                    Circle(8, 8, 6);
                    painter.Stroke();
                    painter.BeginPath();
                    Circle(8, 8, 2.2f);
                    painter.Fill();
                    return;
                case FsmGlyph.Nested:
                    Move(1, 4.5f);
                    Line(8, 1);
                    Line(15, 4.5f);
                    Line(8, 8);
                    painter.ClosePath();
                    Move(1, 8);
                    Line(8, 11.5f);
                    Line(15, 8);
                    Move(1, 11.5f);
                    Line(8, 15);
                    Line(15, 11.5f);
                    break;
                case FsmGlyph.Any:
                    Circle(3, 3, 1.65f);
                    Circle(3, 13, 1.65f);
                    Circle(13, 8, 1.65f);
                    Move(4.6f, 3);
                    painter.BezierCurveTo(Point(7, 3), Point(7, 8), Point(11.4f, 8));
                    Move(4.6f, 13);
                    painter.BezierCurveTo(Point(7, 13), Point(7, 8), Point(11.4f, 8));
                    break;
                case FsmGlyph.Entry:
                    Move(7, 2);
                    Line(14, 2);
                    Line(14, 14);
                    Line(7, 14);
                    Move(1, 8);
                    Line(10, 8);
                    Move(6, 4);
                    Line(10, 8);
                    Line(6, 12);
                    break;
                case FsmGlyph.Up:
                    Move(6, 2);
                    Line(1.5f, 6.5f);
                    Line(6, 11);
                    Move(2, 6.5f);
                    Line(10, 6.5f);
                    painter.BezierCurveTo(Point(13, 6.5f), Point(14, 8), Point(14, 11));
                    Line(14, 14);
                    break;
                case FsmGlyph.Default:
                    Move(8, 1);
                    Line(15, 8);
                    Line(8, 15);
                    Line(1, 8);
                    painter.ClosePath();
                    painter.Fill();
                    return;
                case FsmGlyph.Running:
                    Move(3, 1.5f);
                    Line(14, 8);
                    Line(3, 14.5f);
                    painter.ClosePath();
                    painter.Fill();
                    return;
                case FsmGlyph.Next:
                    Move(5, 2.5f);
                    Line(10.5f, 8);
                    Line(5, 13.5f);
                    break;
            }
            painter.Stroke();

            Vector2 Point(float x, float y) => new Vector2(x, y) * scale;
            void Move(float x, float y) => painter.MoveTo(Point(x, y));
            void Line(float x, float y) => painter.LineTo(Point(x, y));

            void Box(float x, float y, float width, float height)
            {
                Move(x, y);
                Line(x + width, y);
                Line(x + width, y + height);
                Line(x, y + height);
                painter.ClosePath();
            }

            void Circle(float x, float y, float radius)
            {
                Move(x + radius, y);
                painter.Arc(Point(x, y), radius * scale, 0, 360);
            }
        }
    }
}
