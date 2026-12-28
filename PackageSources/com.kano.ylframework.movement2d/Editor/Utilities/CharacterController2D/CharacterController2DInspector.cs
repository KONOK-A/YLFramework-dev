using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using YLFramework.Character2D;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.Character2D
{
    /// <summary>编辑角色的移动、接触检测和事件配置，并显示已有的运行状态。</summary>
    [CustomEditor(typeof(CharacterController2D), true, isFallback = true)]
    public class CharacterController2DInspector : UnityEditor.Editor
    {
        private List<SerializedProperty> _extraFields;
        private bool _showExtraFields = true;
        private readonly List<Collider2D> _colliders = new List<Collider2D>();
        private UnityEventDrawer _eventDrawer;
        private SerializedProperty _onGroundValueChange;
        private SerializedProperty _onTouchWallValueChange;
        private SerializedProperty _onTopValueChange;
        private SerializedProperty _onVelocityValueChange;
        private SerializedProperty _onJumpCountValueChange;
        private bool _showMovement = true;
        private bool _showDetection = true;
        private bool _showEvents;
        private bool _showRuntime;

        private void OnEnable()
        {
            _extraFields = MovementInspectorFields.Collect(serializedObject, typeof(CharacterController2D));
            _eventDrawer = new UnityEventDrawer();
            _onGroundValueChange = serializedObject.FindProperty("onGroundValueChange");
            _onTouchWallValueChange = serializedObject.FindProperty("onTouchWallValueChange");
            _onTopValueChange = serializedObject.FindProperty("onTopValueChange");
            _onVelocityValueChange = serializedObject.FindProperty("onVelocityValueChange");
            _onJumpCountValueChange = serializedObject.FindProperty("onJumpCountValueChange");
        }

        private void OnDisable()
        {
            MovementInspectorFields.Release(_extraFields);
            _eventDrawer = null;
            _onGroundValueChange?.Dispose();
            _onTouchWallValueChange?.Dispose();
            _onTopValueChange?.Dispose();
            _onVelocityValueChange?.Dispose();
            _onJumpCountValueChange?.Dispose();
        }

        /// <summary>请求持续刷新播放中的角色状态面板。</summary>
        /// <returns>处于播放模式且已展开运行状态时返回 true。</returns>
        public override bool RequiresConstantRepaint() => EditorApplication.isPlaying && _showRuntime;

        /// <summary>绘制运动和检测配置、事件及播放状态。播放期间关闭地面检测时立即归还刚体重力。</summary>
        public override void OnInspectorGUI()
        {
            if (!(target is CharacterController2D motor) || !motor)
            {
                return;
            }

            serializedObject.Update();
            bool checkedGround = motor.ChecksGround;
            DrawSetup(motor);

            _showMovement = EditorGUILayout.Foldout(_showMovement, "移动与跳跃", true);
            if (_showMovement)
            {
                DrawField("autoRotation", "随地面旋转");
                DrawField("maxJumpCount", "最大跳跃次数");
                DrawField("gravityScale", "重力倍率");
                DrawField("maxFallingVelocity", "最大下落速度");
            }

            EditorGUILayout.Space();
            _showDetection = EditorGUILayout.Foldout(_showDetection, "接触检测", true);
            if (_showDetection)
            {
                DrawDetector("isCheckGround", "检测地面", "groundAngle", "最大地面坡度");
                DrawDetector("isCheckWall", "检测墙面", "wallAngle", "墙面允许偏角");
                DrawDetector("isCheckTop", "检测头顶", "topAngle", "头顶允许偏角");
                DrawDebugToggle();
            }

            EditorGUILayout.Space();
            _showEvents = EditorGUILayout.Foldout(_showEvents, "事件", true);
            if (_showEvents)
            {
                MovementInspectorEvents.Draw(_eventDrawer, _onGroundValueChange, "地面状态变化时");
                MovementInspectorEvents.Draw(_eventDrawer, _onTouchWallValueChange, "墙面接触变化时");
                MovementInspectorEvents.Draw(_eventDrawer, _onTopValueChange, "头顶接触变化时");
                MovementInspectorEvents.Draw(_eventDrawer, _onVelocityValueChange, "速度变化时");
                MovementInspectorEvents.Draw(_eventDrawer, _onJumpCountValueChange, "跳跃次数变化时");
            }

            MovementInspectorFields.Draw(_extraFields, ref _showExtraFields);
            if (serializedObject.ApplyModifiedProperties())
            {
                // 序列化字段绕过了属性的清理逻辑。收回控制权时不能等下个物理步才恢复重力。
                if (Application.IsPlaying(motor) && checkedGround && !motor.ChecksGround)
                {
                    motor.ChecksGround = false;
                }
                SceneView.RepaintAll();
            }

            if (EditorApplication.isPlaying)
            {
                EditorGUILayout.Space();
                DrawResult(ref _showRuntime);
            }
        }

        private void DrawSetup(CharacterController2D motor)
        {
            if (!motor.TryGetComponent<Rigidbody2D>(out var body))
            {
                EditorGUILayout.HelpBox("请在角色对象上添加 Rigidbody2D。", MessageType.Error);
            }
            else if (!HasUsableCollider(body, _colliders))
            {
                EditorGUILayout.HelpBox(
                    "请为此 Rigidbody2D 配置已启用、在激活层级内且未勾选 Is Trigger 的 Box、Circle 或 Capsule Collider2D。"
                    + "运行时调整后调用 RefreshColliders()。", MessageType.Warning);
            }

            if (string.IsNullOrEmpty(LayerMask.LayerToName(motor.gameObject.layer)))
            {
                EditorGUILayout.HelpBox("当前对象使用未命名的层。请检查对象所在的层与 Physics2D 碰撞矩阵。", MessageType.Warning);
            }
        }

        internal static bool HasUsableCollider(Rigidbody2D body, List<Collider2D> colliders)
        {
            if (!body)
            {
                return false;
            }

            colliders.Clear();
            body.GetAttachedColliders(colliders);
            foreach (var collider in colliders)
            {
                if (collider && collider.enabled && collider.gameObject.activeInHierarchy && !collider.isTrigger
                    && (collider is BoxCollider2D || collider is CircleCollider2D || collider is CapsuleCollider2D))
                {
                    return true;
                }
            }

            return false;
        }

        private void DrawDetector(string toggleName, string toggleLabel, string angleName, string angleLabel)
        {
            using var toggle = serializedObject.FindProperty(toggleName);
            EditorGUILayout.PropertyField(toggle, new GUIContent(toggleLabel, toggle.tooltip));
            if (toggle.boolValue)
            {
                using var indent = new EditorGUI.IndentLevelScope();
                DrawField(angleName, angleLabel);
            }
        }

        private void DrawDebugToggle()
        {
            using var property = serializedObject.FindProperty("showDebugLine");
            var row = EditorGUILayout.GetControlRect();
            var label = new GUIContent("运行时显示接触法线与角度", "showDebugLine · " + property.tooltip);
            using var propertyScope = new EditorGUI.PropertyScope(row, label, property);
            using var changed = new EditorGUI.ChangeCheckScope();
            bool show = EditorGUI.ToggleLeft(row, propertyScope.content, property.boolValue);
            if (changed.changed)
            {
                property.boolValue = show;
            }

            if (show)
            {
                CharacterControllerGizmos.DrawLegend();
            }
        }

        private void DrawField(string name, string label)
        {
            using var property = serializedObject.FindProperty(name);
            EditorGUILayout.PropertyField(property, new GUIContent(label, property.tooltip), true);
        }

        /// <summary>在播放模式下显示已有的接触、速度、跳跃次数及检测计数。</summary>
        /// <param name="resultFoldout">由调用方保存并接收本次变化的折叠状态。</param>
        public void DrawResult(ref bool resultFoldout)
        {
            if (!EditorApplication.isPlaying || !(target is CharacterController2D motor) || !motor)
            {
                return;
            }

            resultFoldout = EditorGUILayout.Foldout(resultFoldout, "运行状态", true);
            if (!resultFoldout)
            {
                return;
            }

            EditorGUILayout.LabelField("已着地", CharacterControllerDiagnostics.IsGrounded(motor) ? "是" : "否");
            EditorGUILayout.LabelField("接触墙面", motor.IsTouchingWall ? "是" : "否");
            EditorGUILayout.LabelField("接触头顶", motor.IsTouchingCeiling ? "是" : "否");
            EditorGUILayout.LabelField("速度", motor.Velocity.ToString());
            EditorGUILayout.LabelField("当前跳跃次数", motor.CurrentJumpCount.ToString());
            EditorGUILayout.LabelField(
                new GUIContent("当前窗口检测次数", "CheckCount · 统计窗口随游戏时间整数秒推进，数值为当前窗口累计次数。"),
                new GUIContent(CharacterControllerDiagnostics.ReadCheckCount(motor)?.ToString() ?? "不可用"));
        }
    }
}

namespace YLFramework.Editor
{
    internal static class MovementInspectorFields
    {
        // 可见性和顺序由 Unity 决定。只在创建面板时核对派生层声明，避免重复绘制基类事件和运行缓存。
        internal static List<SerializedProperty> Collect(SerializedObject data, Type component)
        {
            var type = data.targetObject.GetType();
            if (type == component)
            {
                return null;
            }

            var fields = data.GetAllSerializedProperty();
            fields.RemoveAll(property =>
            {
                const BindingFlags Flags = BindingFlags.Instance | BindingFlags.DeclaredOnly |
                    BindingFlags.Public | BindingFlags.NonPublic;
                for (var current = type; current != component; current = current.BaseType)
                {
                    if (current.GetField(property.name, Flags) != null)
                    {
                        return false;
                    }
                }
                property.Dispose();
                return true;
            });
            return fields;
        }

        internal static void Draw(List<SerializedProperty> fields, ref bool expanded)
        {
            if (fields == null || fields.Count == 0)
            {
                return;
            }

            EditorGUILayout.Space();
            expanded = EditorGUILayout.Foldout(expanded, "扩展字段", true);
            if (expanded)
            {
                foreach (var field in fields)
                {
                    EditorGUILayout.PropertyField(field, true);
                }
            }
        }

        internal static void Release(List<SerializedProperty> fields)
        {
            if (fields != null)
            {
                foreach (var field in fields)
                {
                    field.Dispose();
                }
            }
        }
    }

    internal static class MovementInspectorEvents
    {
        internal static void Draw(UnityEventDrawer drawer, SerializedProperty property, string label, string tooltip = null)
        {
            var content = new GUIContent(label, tooltip ?? property.name);
            var rect = EditorGUILayout.GetControlRect(false, drawer.GetPropertyHeight(property, content));
            using var scope = new EditorGUI.PropertyScope(rect, content, property);
            // 原生 UnityEvent 处理绑定和参数；直接绘制可省略字段上的旧 Header。
            drawer.OnGUI(rect, property, scope.content);
            var header = new Rect(rect.x, rect.y, rect.width, EditorGUIUtility.singleLineHeight);
            GUI.Label(header, new GUIContent(string.Empty, content.tooltip));
        }
    }
}
