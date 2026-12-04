using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using YLFramework.Character2D;

namespace YLFramework.Editor.Character2D
{
    /// <summary>编辑角色控制器的检测、重力与事件配置，并展示控制器已有的接触和移动诊断。</summary>
    [CustomEditor(typeof(CharacterController2D))]
    public class CharacterController2DInspector : UnityEditor.Editor
    {

        private SerializedProperty _autoRotation = null;
        private SerializedProperty _showDebugLine = null;
        private SerializedProperty _maxJumpCount = null;
        private SerializedProperty _isCheckGround = null;
        private SerializedProperty _isCheckWall = null;
        private SerializedProperty _isCheckTop = null;
        private SerializedProperty _gravityScale = null;
        private SerializedProperty _maxFallingVelocity = null;
        private SerializedProperty _groundAngle = null;
        private SerializedProperty _wallAngle = null;
        private SerializedProperty _topAngle = null;
        private SerializedProperty _onGroundValueChange = null;
        private SerializedProperty _onTouchWallValueChange = null;
        private SerializedProperty _onTopValueChange = null;
        private SerializedProperty _onVelocityValueChange = null;
        private SerializedProperty _onJumpCountValueChange = null;


        private CharacterController2D _character;

        private bool _showEvents = true;

        private FieldInfo _checkCountInfo = null;

        private static void DrawField(SerializedProperty property, string label) =>
            EditorGUILayout.PropertyField(property, new GUIContent(label, property.tooltip));

        /// <summary>为当前控制器缓存序列化属性及诊断计数字段的反射入口。</summary>
        private void OnEnable()
        {
            _autoRotation = serializedObject.FindProperty("autoRotation");
            _showDebugLine = serializedObject.FindProperty("showDebugLine");
            _maxJumpCount = serializedObject.FindProperty("maxJumpCount");
            _isCheckGround = serializedObject.FindProperty("isCheckGround");
            _isCheckWall = serializedObject.FindProperty("isCheckWall");
            _isCheckTop = serializedObject.FindProperty("isCheckTop");
            _gravityScale = serializedObject.FindProperty("gravityScale");
            _maxFallingVelocity = serializedObject.FindProperty("maxFallingVelocity");
            _groundAngle = serializedObject.FindProperty("groundAngle");
            _wallAngle = serializedObject.FindProperty("wallAngle");
            _topAngle = serializedObject.FindProperty("topAngle");
            _onGroundValueChange = serializedObject.FindProperty("onGroundValueChange");
            _onTouchWallValueChange = serializedObject.FindProperty("onTouchWallValueChange");
            _onTopValueChange = serializedObject.FindProperty("onTopValueChange");
            _onVelocityValueChange = serializedObject.FindProperty("onVelocityValueChange");
            _onJumpCountValueChange = serializedObject.FindProperty("onJumpCountValueChange");

            _character = target as CharacterController2D;


            _checkCountInfo = _character.GetType().GetField("CheckCount", BindingFlags.NonPublic | BindingFlags.Instance);
        }

        /// <summary>提示碰撞体和 Layer 配置问题，按检测开关绘制配置并应用序列化修改，再显示诊断。</summary>
        public override void OnInspectorGUI()
        {

            serializedObject.Update();

            var colliders = new List<Collider2D>();
            _character.Rigidbody.GetAttachedColliders(colliders);
            if (!colliders.Exists(c => c && !c.isTrigger && (c is BoxCollider2D || c is CircleCollider2D || c is CapsuleCollider2D)))
            {
                EditorGUILayout.HelpBox("Rigidbody2D 缺少非触发器的 BoxCollider2D、CircleCollider2D 或 CapsuleCollider2D。运行时添加后需调用 RefreshColliders()。", MessageType.Error);
            }

            if (string.IsNullOrEmpty(LayerMask.LayerToName(_character.gameObject.layer)))
            {
                EditorGUILayout.HelpBox("当前对象使用未命名的层。请检查对象所在的层与 Physics2D 碰撞矩阵。", MessageType.Warning);
            }

            DrawField(_autoRotation, "随地面旋转");
            DrawField(_showDebugLine, "绘制调试线");
            DrawField(_maxJumpCount, "最大跳跃次数");
            DrawField(_isCheckGround, "检测地面");
            if (_isCheckGround.boolValue)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Space(15);
                GUILayout.BeginVertical();

                DrawField(_gravityScale, "重力倍率");
                DrawField(_groundAngle, "最大地面坡度");
                DrawField(_maxFallingVelocity, "最大下落速度");
                DrawField(_onGroundValueChange, "地面状态变化时");

                GUILayout.EndVertical();

                GUILayout.EndHorizontal();
            }



            DrawField(_isCheckWall, "检测墙面");
            if (_isCheckWall.boolValue)
            {


                GUILayout.BeginHorizontal();
                GUILayout.Space(15);
                GUILayout.BeginVertical();

                DrawField(_wallAngle, "墙面允许偏角");
                DrawField(_onTouchWallValueChange, "墙面接触变化时");

                GUILayout.EndVertical();

                GUILayout.EndHorizontal();

            }


            DrawField(_isCheckTop, "检测头顶");
            if (_isCheckTop.boolValue)
            {

                GUILayout.BeginHorizontal();
                GUILayout.Space(15);
                GUILayout.BeginVertical();

                DrawField(_topAngle, "头顶接触允许偏角");
                DrawField(_onTopValueChange, "头顶接触变化时");

                GUILayout.EndVertical();

                GUILayout.EndHorizontal();

            }

            DrawField(_onVelocityValueChange, "速度变化时");
            DrawField(_onJumpCountValueChange, "跳跃次数变化时");

            serializedObject.ApplyModifiedProperties();

            DrawResult(ref _showEvents);
        }



        /// <summary>只读显示控制器当前接触状态、速度、跳跃次数及射线计数，不触发新的检测。</summary>
        /// <param name="resultFoldout">由调用方保存并接收本次变化的折叠状态。</param>
        public void DrawResult(ref bool resultFoldout)
        {
            resultFoldout = EditorGUILayout.Foldout(resultFoldout, "运行状态");
            if (resultFoldout)
            {
                var oldColor = GUI.color;
                GUI.color = Color.gray;


                EditorGUILayout.LabelField("已着地", _character.IsGrounded ? "是" : "否");
                EditorGUILayout.LabelField("接触墙面", _character.IsTouchingWall ? "是" : "否");
                EditorGUILayout.LabelField("接触头顶", _character.IsTouchingCeiling ? "是" : "否");
                EditorGUILayout.LabelField("速度", _character.Velocity.ToString());

                EditorGUILayout.LabelField("当前跳跃次数", _character.CurrentJumpCount.ToString());


                int checkCount = (int)_checkCountInfo.GetValue(_character);
                EditorGUILayout.LabelField("每秒射线检测次数", checkCount.ToString());
                GUI.color = oldColor;
            }
        }



    }

}
