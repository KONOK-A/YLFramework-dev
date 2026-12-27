using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YLFramework.Testing.EditorFixtures
{
    /// <summary>在实际 Inspector 绘制中记录标记字段，避免仅验证序列化数据存在。</summary>
    public sealed class InspectorFieldProbe : EditorWindow
    {
        public sealed class TrackAttribute : UnityEngine.PropertyAttribute
        {
        }

        [CustomPropertyDrawer(typeof(TrackAttribute))]
        public sealed class TrackDrawer : PropertyDrawer
        {
            public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
            {
                if (Event.current.type == EventType.Repaint)
                {
                    _drawn.Add((property.propertyPath, GUI.enabled));
                }
                EditorGUI.LabelField(position, label);
            }
        }

        private static readonly List<(string Path, bool Enabled)> _drawn = new();
        private UnityEditor.Editor _inspector;
        private bool _painted;

        public static IEnumerator Check(Object target, Type expectedInspector, string path, bool editable)
        {
            var editor = UnityEditor.Editor.CreateEditor(target);
            InspectorFieldProbe host = null;
            try
            {
                string name = target.GetType().Name;
                Assert.That(editor, Is.TypeOf(expectedInspector), name);
                int before = EditorUtility.GetDirtyCount(target);
                host = CreateInstance<InspectorFieldProbe>();
                host._inspector = editor;
                host.ShowUtility();
                host.position = new Rect(80, 80, 360, 780);
                for (int frame = 0; frame < 60 && !host._painted; frame++)
                {
                    host.Repaint();
                    yield return null;
                }
                Assert.That(host._painted, Is.True, name);
                if (path == null)
                {
                    Assert.That(_drawn, Is.Empty, name);
                }
                else
                {
                    Assert.That(_drawn, Is.EqualTo(new[] { (path, editable) }), name);
                }
                Assert.That(EditorUtility.GetDirtyCount(target), Is.EqualTo(before), name);
            }
            finally
            {
                if (host)
                {
                    host.Close();
                }
                _drawn.Clear();
                DestroyImmediate(editor);
            }
        }

        private void OnGUI()
        {
            if (!_inspector)
            {
                return;
            }
            bool repaint = Event.current.type == EventType.Repaint;
            if (repaint)
            {
                _drawn.Clear();
            }
            _inspector.OnInspectorGUI();
            _painted |= repaint;
        }
    }
}
