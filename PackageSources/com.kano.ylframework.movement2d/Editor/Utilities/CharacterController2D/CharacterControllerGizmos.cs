using System.Reflection;
using UnityEditor;
using UnityEngine;
using YLFramework.Character2D;

namespace YLFramework.Editor.Character2D
{
    /// <summary>读取控制器已有的状态，不调用可能改写接触标记的 IsGrounded getter。</summary>
    internal static class CharacterControllerDiagnostics
    {
        private const BindingFlags FieldFlags = BindingFlags.NonPublic | BindingFlags.Instance;

        private static readonly FieldInfo _grounded = typeof(CharacterController2D).GetField("_isGrounded", FieldFlags);
        private static readonly FieldInfo _speedVertical =
            typeof(CharacterController2D).GetField("SpeedVertical", FieldFlags);
        private static readonly FieldInfo _checkCount = typeof(CharacterController2D).GetField("CheckCount", FieldFlags);

        internal static bool IsGrounded(CharacterController2D motor) =>
            motor && _speedVertical?.GetValue(motor) is float speed && !(speed > 0)
            && _grounded?.GetValue(motor) is true;

        internal static int? ReadCheckCount(CharacterController2D motor) =>
            motor && _checkCount?.GetValue(motor) is int count ? count : (int?)null;
    }

    /// <summary>在 Scene 视图中绘制角色运行时已有的接触角度和法线。</summary>
    internal static class CharacterControllerGizmos
    {
        private static readonly Color _groundColor = new Color(0.20f, 0.79f, 0.69f);
        private static readonly Color _wallColor = new Color(1.00f, 0.59f, 0.27f);
        private static readonly Color _topColor = new Color(0.40f, 0.67f, 1.00f);

        [DrawGizmo(GizmoType.Selected | GizmoType.NonSelected)]
        private static void Draw(CharacterController2D motor, GizmoType gizmoType)
        {
            if (!motor || !EditorApplication.isPlaying || !motor.ShowDebugLine)
            {
                return;
            }

            if (CharacterControllerDiagnostics.IsGrounded(motor))
            {
                DrawHit(motor.GroundInfo, Vector2.up, _groundColor, "地面");
            }

            if (motor.IsTouchingWall)
            {
                var hit = motor.WallInfo;
                DrawHit(hit, hit.normal.x > 0 ? Vector2.right : Vector2.left, _wallColor, "墙面");
            }

            if (motor.IsTouchingCeiling)
            {
                DrawHit(motor.TopInfo, Vector2.down, _topColor, "头顶");
            }
        }

        internal static void DrawLegend()
        {
            using var legend = new EditorGUILayout.HorizontalScope();
            DrawLegendItem(_groundColor, "地面");
            DrawLegendItem(_wallColor, "墙面");
            DrawLegendItem(_topColor, "头顶");
        }

        private static void DrawLegendItem(Color color, string label)
        {
            var row = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
            var swatch = new Rect(row.x, row.center.y - 2, 10, 4);
            EditorGUI.DrawRect(swatch, color);
            row.xMin += 15;
            EditorGUI.LabelField(row, label);
        }

        private static void DrawHit(RaycastHit2D hit, Vector2 direction, Color color, string label)
        {
            if (hit.normal == Vector2.zero)
            {
                return;
            }

            using var scope = new Handles.DrawingScope(color, Matrix4x4.identity);
            Vector2 tip = hit.point + hit.normal * (HandleUtility.GetHandleSize(hit.point) * 0.25f);
            Handles.DrawLine(hit.point, tip, 2f);
            MovementSceneLabel.Draw(tip, $"{label} {Vector2.Angle(hit.normal, direction):0.#}°");
        }
    }
}
