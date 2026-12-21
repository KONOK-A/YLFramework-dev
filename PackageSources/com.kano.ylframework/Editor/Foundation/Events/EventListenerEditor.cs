using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Events;

namespace YLFramework.Editor.Foundation
{
    /// <summary>按消息类型组织 UnityEvent 回调与物理过滤设置。</summary>
    [CustomEditor(typeof(EventListener), true)]
    [CanEditMultipleObjects]
    public sealed class EventListenerEditor : UnityEditor.Editor
    {
        private const string ExpandedKey = "YLFramework.EventListenerEditor.Expanded";
        private const string TabKey = "YLFramework.EventListenerEditor.Tab";
        private const string LayerMaskPath = "physicsLayerMask";
        private static readonly string[] _tabs = { "指针", "碰撞", "触发" };
        private static readonly GUIContent _callbacks = new GUIContent("事件回调", "通过 UnityEvent 配置回调。");
        private static readonly GUIContent _pointer = new GUIContent("指针与拖拽",
            "来自 Unity EventSystem，参数为 PointerEventData。");
        private static readonly (string Name, GUIContent Label)[][] _eventFields =
        {
            new[]
            {
                ("pointerEnter", new GUIContent("指针进入")), ("pointerExit", new GUIContent("指针离开")),
                ("pointerClick", new GUIContent("指针点击")), ("pointerDown", new GUIContent("指针按下")),
                ("pointerUp", new GUIContent("指针抬起")), ("beginDrag", new GUIContent("开始拖拽")),
                ("drag", new GUIContent("拖拽中")), ("endDrag", new GUIContent("结束拖拽"))
            },
            new[]
            {
                ("collisionEnter", new GUIContent(ListenerInspectorFields.CollisionEnter)),
                ("collisionStay", new GUIContent(ListenerInspectorFields.CollisionStay)),
                ("collisionExit", new GUIContent(ListenerInspectorFields.CollisionExit)),
                ("collisionEnter2D", new GUIContent(ListenerInspectorFields.CollisionEnter)),
                ("collisionStay2D", new GUIContent(ListenerInspectorFields.CollisionStay)),
                ("collisionExit2D", new GUIContent(ListenerInspectorFields.CollisionExit))
            },
            new[]
            {
                ("triggerEnter", new GUIContent(ListenerInspectorFields.TriggerEnter)),
                ("triggerStay", new GUIContent(ListenerInspectorFields.TriggerStay)),
                ("triggerExit", new GUIContent(ListenerInspectorFields.TriggerExit)),
                ("triggerEnter2D", new GUIContent(ListenerInspectorFields.TriggerEnter)),
                ("triggerStay2D", new GUIContent(ListenerInspectorFields.TriggerStay)),
                ("triggerExit2D", new GUIContent(ListenerInspectorFields.TriggerExit))
            }
        };
        private static readonly HashSet<string> _eventPropertyPaths = new HashSet<string>(
            _eventFields.SelectMany(group => group).Select(entry => entry.Name));
        private bool _isExpanded;
        private int _tab;

        /// <summary>从 Editor 会话状态恢复折叠和页签选择，不将界面状态写入组件或资源。</summary>
        private void OnEnable()
        {
            _isExpanded = SessionState.GetBool(ExpandedKey, true);
            _tab = Mathf.Clamp(SessionState.GetInt(TabKey, 0), 0, _tabs.Length - 1);
        }

        /// <summary>按页签编辑回调和物理过滤，并显示派生组件的其他可见字段。绘制结束后统一应用序列化修改。</summary>
        /// <remarks>折叠状态和当前页签在编辑器会话内共享，不写入组件。</remarks>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            using (var filter = serializedObject.FindProperty(LayerMaskPath))
            {
                ListenerInspectorFields.DrawPhysicalFilter(filter);
            }
            EditorGUILayout.Space(6);
            bool expanded = EditorGUILayout.Foldout(_isExpanded, _callbacks, true);
            if (expanded != _isExpanded)
            {
                _isExpanded = expanded;
                SessionState.SetBool(ExpandedKey, _isExpanded);
            }
            if (_isExpanded)
            {
                int tab = GUILayout.Toolbar(_tab, _tabs, GUILayout.Height(22));
                if (tab != _tab)
                {
                    _tab = tab;
                    SessionState.SetInt(TabKey, _tab);
                }
                DrawCallbacks();
            }
            foreach (var property in AdditionalProperties())
            {
                using (property)
                {
                    EditorGUILayout.PropertyField(property, true);
                }
            }
            serializedObject.ApplyModifiedProperties();
        }

        private void DrawCallbacks()
        {
            const int PointerTab = 0;
            const int First2DField = 3;
            var fields = _eventFields[_tab];
            if (_tab == PointerTab)
            {
                EditorGUILayout.Space(3);
                EditorGUILayout.LabelField(_pointer, EditorStyles.boldLabel);
            }

            for (int i = 0; i < fields.Length; i++)
            {
                if (_tab != PointerTab && (i == 0 || i == First2DField))
                {
                    ListenerInspectorFields.DrawDimension(is2D: i == First2DField);
                }
                using var field = serializedObject.FindProperty(fields[i].Name);
                EditorGUILayout.PropertyField(field, fields[i].Label, true);
            }
        }

        /// <summary>枚举主面板之外的顶层可见属性，包括派生组件的序列化字段。</summary>
        /// <returns>独立的属性副本；调用方负责在绘制后释放每个副本，内部遍历器由本方法释放。</returns>
        private IEnumerable<SerializedProperty> AdditionalProperties()
        {
            using (var iterator = serializedObject.GetIterator())
            {
                if (!iterator.NextVisible(true))
                {
                    yield break;
                }

                do
                {
                    if (iterator.propertyPath != "m_Script" && iterator.propertyPath != LayerMaskPath &&
                        !_eventPropertyPaths.Contains(iterator.propertyPath))
                    {
                        yield return iterator.Copy();
                    }
                } while (iterator.NextVisible(false));
            }
        }
    }
}
