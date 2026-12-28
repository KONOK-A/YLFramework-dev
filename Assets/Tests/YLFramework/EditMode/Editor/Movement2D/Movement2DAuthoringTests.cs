using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using YLFramework.Character2D;
using YLFramework.Editor.Character2D;
using YLFramework.Editor.Platform2D;
using YLFramework.Platform2D;
using YLFramework.Testing.EditorFixtures;
using Object = UnityEngine.Object;

namespace YLFramework.Tests
{
    [Category("YL.Module.Movement2D")]
    public class Movement2DAuthoringTests
    {
        private const BindingFlags InternalStatic = BindingFlags.NonPublic | BindingFlags.Static;
        private const BindingFlags InternalInstance = BindingFlags.NonPublic | BindingFlags.Instance;

        public sealed class ExtendedPlatform : MoveablePlatform2D
        {
            [InspectorFieldProbe.Track, HideInInspector] public int hidden = 1;
            [InspectorFieldProbe.Track] public Vector2 offset = Vector2.one;
        }

        public sealed class ExtendedMotor : CharacterController2D
        {
            [InspectorFieldProbe.Track] public float sprintSpeed = 6;
        }

        public sealed class ExtendedCatcher : PlatformCatcher2D
        {
            [InspectorFieldProbe.Track] public LayerMask passengers;
        }

        [UnityTest]
        public IEnumerator DerivedMovementInspectorsSeparateVisibleExtensionFields()
        {
            yield return Check(typeof(ExtendedPlatform), typeof(MoveableInspector), nameof(ExtendedPlatform.offset));
            yield return Check(typeof(ExtendedMotor), typeof(CharacterController2DInspector), nameof(ExtendedMotor.sprintSpeed));
            yield return Check(typeof(ExtendedCatcher), typeof(PlatformCatcher2DInspector), nameof(ExtendedCatcher.passengers));
            yield return Check(typeof(MoveablePlatform2D), typeof(MoveableInspector), null);

            static IEnumerator Check(Type component, Type inspector, string path)
            {
                var actor = new GameObject("Movement extension fields");
                try
                {
                    yield return InspectorFieldProbe.Check(actor.AddComponent(component), inspector, path, editable: true);
                }
                finally
                {
                    Object.DestroyImmediate(actor);
                }
            }
        }

        [Test]
        public void CharacterDiagnosticsPreserveGroundCacheAndOriginalComparison()
        {
            var gameObject = new GameObject("Character diagnostics");
            try
            {
                var character = gameObject.AddComponent<CharacterController2D>();
                var motorType = typeof(CharacterController2D);
                var ground = motorType.GetField("_isGrounded", InternalInstance);
                var speed = motorType.GetField("SpeedVertical", InternalInstance);
                var checkCount = motorType.GetField("CheckCount", InternalInstance);
                var diagnostics = typeof(CharacterController2DInspector).Assembly.GetType(
                    "YLFramework.Editor.Character2D.CharacterControllerDiagnostics", true);
                var isGrounded = diagnostics.GetMethod("IsGrounded", InternalStatic);

                ground.SetValue(character, true);
                speed.SetValue(character, 1f);
                checkCount.SetValue(character, 14);

                Assert.That(isGrounded.Invoke(null, new object[] { character }), Is.False);
                Assert.That(ground.GetValue(character), Is.True);
                Assert.That(diagnostics.GetMethod("ReadCheckCount", InternalStatic).Invoke(null, new object[] { character }),
                    Is.EqualTo(14));

                speed.SetValue(character, float.NaN);
                Assert.That(isGrounded.Invoke(null, new object[] { character }), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void ColliderGuidanceMatchesSupportedActiveAttachedShapes()
        {
            var gameObject = new GameObject("Character collider setup");
            try
            {
                var body = gameObject.AddComponent<Rigidbody2D>();
                gameObject.AddComponent<PolygonCollider2D>();
                var child = new GameObject("Attached collider");
                child.transform.SetParent(gameObject.transform, false);
                var collider = child.AddComponent<CircleCollider2D>();
                var hasCollider = typeof(CharacterController2DInspector).GetMethod("HasUsableCollider", InternalStatic);
                var arguments = new object[] { body, new List<Collider2D>() };

                Assert.That(hasCollider.Invoke(null, arguments), Is.True);
                collider.enabled = false;
                Assert.That(hasCollider.Invoke(null, arguments), Is.False);
                collider.enabled = true;
                child.SetActive(false);
                Assert.That(hasCollider.Invoke(null, arguments), Is.False);
                child.SetActive(true);
                collider.isTrigger = true;
                Assert.That(hasCollider.Invoke(null, arguments), Is.False);
                collider.isTrigger = false;
                child.AddComponent<Rigidbody2D>();
                Assert.That(hasCollider.Invoke(null, arguments), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void PathMeasureUsesInspectorSnapshotWithoutChangingTheMotor()
        {
            var gameObject = new GameObject("Moveable path");
            try
            {
                var moveable = gameObject.AddComponent<Moveable>();
                moveable.Positions.Add(Vector3.right);
                var scratch = (List<Vector3>)typeof(Moveable).GetField("_pathPoints", InternalInstance)
                    .GetValue(moveable);
                scratch.Add(Vector3.back);

                using var snapshot = new SerializedObject(moveable);
                using var positions = snapshot.FindProperty("positions");
                positions.arraySize = 2;
                using var first = positions.GetArrayElementAtIndex(0);
                using var second = positions.GetArrayElementAtIndex(1);
                first.vector3Value = Vector3.zero;
                second.vector3Value = Vector3.zero;
                var measure = typeof(MoveableInspector).GetMethod("TryMeasurePath", InternalStatic);
                var arguments = new object[] { snapshot, 0, 0f, null };

                Assert.That(measure.Invoke(null, arguments), Is.True);
                Assert.That(arguments[1], Is.EqualTo(2));
                Assert.That(arguments[2], Is.EqualTo(0f));

                second.vector3Value = new Vector3(3, 4, 0);
                Assert.That(measure.Invoke(null, arguments), Is.True);
                Assert.That(arguments[2], Is.EqualTo(5f));
                second.vector3Value = new Vector3(float.NaN, 0, 0);
                Assert.That(measure.Invoke(null, arguments), Is.False);
                Assert.That((string)arguments[3], Does.Contain("节点 2").And.Contain("坐标必须有限"));
                first.vector3Value = Vector3.left * float.MaxValue;
                second.vector3Value = Vector3.right * float.MaxValue;
                Assert.That(measure.Invoke(null, arguments), Is.False);
                Assert.That((string)arguments[3], Does.Contain("节点 2").And.Contain("超出范围"));

                using var source = snapshot.FindProperty("positionType");
                using var transforms = snapshot.FindProperty("transforms");
                source.intValue = (int)PositionType.Transforms;
                transforms.arraySize = 2;
                using var transform = transforms.GetArrayElementAtIndex(0);
                transform.objectReferenceValue = gameObject.transform;
                Assert.That(measure.Invoke(null, arguments), Is.False);
                Assert.That((string)arguments[3], Does.Contain("节点 2").And.Contain("缺少 Transform"));

                Assert.That(moveable.PositionType, Is.EqualTo(PositionType.Positions));
                Assert.That(moveable.Positions, Is.EqualTo(new[] { Vector3.right }));
                Assert.That(scratch, Is.EqualTo(new[] { Vector3.back }));
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        [UnityTest]
        public IEnumerator SceneEditOwnerTransfersAndReleasesOnSelectionChange()
        {
            var gameObject = new GameObject("Scene edit owner");
            var otherObject = new GameObject("Another scene object");
            var previousSelection = Selection.objects;
            var moveable = gameObject.AddComponent<Moveable>();
            otherObject.AddComponent<Moveable>();
            var catcher = gameObject.AddComponent<PlatformCatcher2D>();
            catcher.areas = new[] { new Area(), new Area { from = Vector3.left, to = Vector3.right } };
            var moveableEditor = UnityEditor.Editor.CreateEditor(moveable);
            var catcherEditor = UnityEditor.Editor.CreateEditor(catcher);
            var editing = typeof(MoveableInspector).Assembly.GetType(
                "YLFramework.Editor.Platform2D.MovementSceneEditing", true);
            var canEdit = editing.GetMethod("CanEdit", InternalStatic);
            var begin = editing.GetMethod("Begin", InternalStatic);
            var isEditing = editing.GetMethod("IsEditing", InternalStatic);
            var index = editing.GetProperty("SelectedIndex", InternalStatic);
            Action draw = () => { };
            int moveableRow = -1;
            int catcherRow = -1;
            try
            {
                Selection.activeGameObject = gameObject;
                yield return null;
                Assert.That(canEdit.Invoke(null, new object[] { moveable }), Is.True);
                Assert.That(isEditing.Invoke(null, new object[] { moveableEditor }), Is.False);

                begin.Invoke(null, new object[] { moveableEditor, draw, (Action<int>)(value => moveableRow = value), 2 });
                Assert.That(moveableRow, Is.EqualTo(2));
                begin.Invoke(null, new object[] { catcherEditor, draw, (Action<int>)(value => catcherRow = value), 1 });
                Assert.That(isEditing.Invoke(null, new object[] { moveableEditor }), Is.False);
                Assert.That(moveableRow, Is.EqualTo(-1));
                Assert.That(isEditing.Invoke(null, new object[] { catcherEditor }), Is.True);
                Assert.That(catcherRow, Is.EqualTo(1));

                // 撤销端点修改时 Unity 可能再次通知同一选区。只清行号，不应退出当前线段编辑。
                Undo.IncrementCurrentGroup();
                using (var data = new SerializedObject(catcher))
                using (var from = data.FindProperty("areas.Array.data[1].from"))
                {
                    from.vector3Value = Vector3.up;
                    Assert.That(data.ApplyModifiedProperties(), Is.True);
                    Undo.FlushUndoRecordObjects();
                }
                Assert.That(catcher.areas[1].from, Is.EqualTo(Vector3.up));
                Undo.PerformUndo();
                yield return null;
                Assert.That(catcher.areas[1].from, Is.EqualTo(Vector3.left));
                Assert.That(Selection.activeGameObject, Is.SameAs(gameObject));
                Assert.That(isEditing.Invoke(null, new object[] { catcherEditor }), Is.True);
                Assert.That(index.GetValue(null), Is.EqualTo(-1));
                Assert.That(catcherRow, Is.EqualTo(-1));

                Selection.activeGameObject = otherObject;
                yield return null;
                Assert.That(isEditing.Invoke(null, new object[] { catcherEditor }), Is.False);

                Selection.activeGameObject = gameObject;
                yield return null;
                begin.Invoke(null, new object[] { catcherEditor, draw, (Action<int>)(value => catcherRow = value), 1 });
                Assert.That(catcherRow, Is.EqualTo(1));
                Selection.objects = new Object[] { gameObject, otherObject };
                yield return null;
                Assert.That(Selection.count, Is.EqualTo(2));
                var selectedMoveable = Selection.activeGameObject.GetComponent<Moveable>();
                Assert.That(canEdit.Invoke(null, new object[] { selectedMoveable }), Is.False);
                Assert.That(canEdit.Invoke(null, new object[] { catcher }), Is.False);
                Assert.That(isEditing.Invoke(null, new object[] { catcherEditor }), Is.False);
                Assert.That(index.GetValue(null), Is.EqualTo(-1));
                Assert.That(catcherRow, Is.EqualTo(-1));
            }
            finally
            {
                Selection.objects = previousSelection;
                Undo.ClearUndo(catcher);
                Object.DestroyImmediate(moveableEditor);
                Object.DestroyImmediate(catcherEditor);
                Object.DestroyImmediate(gameObject);
                Object.DestroyImmediate(otherObject);
            }
        }

        [UnityTest]
        public IEnumerator SceneHandleCaptureEndsOnlyInItsOwnViewWhileItStillOwnsTheControl()
        {
            var editing = typeof(MoveableInspector).Assembly.GetType(
                "YLFramework.Editor.Platform2D.MovementSceneEditing", true);
            var track = editing.GetMethod("TrackHandleCapture", InternalStatic);
            var end = editing.GetMethod("TryEndHandleCapture", InternalStatic);
            var begin = editing.GetMethod("Begin", InternalStatic);
            var previousSelection = Selection.objects;
            var actor = new GameObject("Handle owner");
            var editor = UnityEditor.Editor.CreateEditor(actor.AddComponent<Moveable>());

            // 这里验证所有权判定，不写 IMGUI 的真实热控件。
            const int View = 1;
            const int OtherView = 2;
            const int Handle = 11;
            const int OtherTool = 12;
            int selectedRow = -1;
            void Track(int before, int after) => track.Invoke(null, new object[] { View, before, after });
            bool ShouldRelease(int view, int control, bool focused = true) =>
                (bool)end.Invoke(null, new object[] { view, control, focused });
            void Begin()
            {
                Action<int> selectRow = row => selectedRow = row;
                begin.Invoke(null, new object[] { editor, (Action)(() => { }), selectRow, 1 });
                Assert.That(selectedRow, Is.EqualTo(1));
            }

            try
            {
                Selection.activeGameObject = actor;
                yield return null;
                Begin();
                Track(OtherTool, OtherTool);
                Assert.That(ShouldRelease(View, OtherTool, focused: false), Is.False);
                Track(0, Handle);
                Assert.That(ShouldRelease(View, Handle), Is.False);
                Assert.That(ShouldRelease(OtherView, Handle, focused: false), Is.False);
                Assert.That(ShouldRelease(View, Handle, focused: false), Is.True);
                Assert.That(ShouldRelease(View, Handle, focused: false), Is.False);

                Track(0, Handle);
                Track(Handle, 0);
                Assert.That(ShouldRelease(View, Handle, focused: false), Is.False);
                Track(0, Handle);
                Assert.That(ShouldRelease(View, OtherTool, focused: false), Is.False);
                Assert.That(ShouldRelease(View, Handle, focused: false), Is.False);

                Track(0, Handle);
                Selection.activeGameObject = null;
                yield return null;
                Assert.That(selectedRow, Is.EqualTo(-1));
                Assert.That(ShouldRelease(OtherView, Handle), Is.False);
                Assert.That(ShouldRelease(View, Handle), Is.True);
                Selection.activeGameObject = actor;
                yield return null;
                Begin();
                Track(0, Handle);
                Object.DestroyImmediate(editor);
                Assert.That(ShouldRelease(View, Handle), Is.True);
            }
            finally
            {
                Selection.objects = previousSelection;
                if (editor)
                {
                    Object.DestroyImmediate(editor);
                }
                Object.DestroyImmediate(actor);
                if (end != null)
                {
                    ShouldRelease(View, 0);
                }
            }
        }

        [Test]
        public void SceneEndpointEditHandlesParentShearNegativeScaleUndoAndPrefabOverride()
        {
            string path = "Assets/YLMovementEditorTest-" + Guid.NewGuid().ToString("N") + ".prefab";
            var source = new GameObject("Catcher prefab");
            var parent = new GameObject("Catcher parent");
            try
            {
                var start = new Vector3(-0.3f, 0.7f, 1f);
                var end = new Vector3(0.4f, 0.8f, 0.9f);
                source.AddComponent<PlatformCatcher2D>().areas = new[] { new Area { from = start, to = end } };
                var prefab = PrefabUtility.SaveAsPrefabAsset(source, path);
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent.transform);
                var catcher = instance.GetComponent<PlatformCatcher2D>();
                parent.transform.SetPositionAndRotation(new Vector3(9, 3, -2), Quaternion.Euler(13, 0, 26));
                parent.transform.localScale = new Vector3(-2, 3, 0.75f);
                catcher.transform.localRotation = Quaternion.Euler(34, -24, 22);
                catcher.transform.localScale = new Vector3(1f, 0.8f, 1.7f);
                var matrices = typeof(PlatformCatcher2DInspector).GetMethod("TryGetEndpointMatrices", InternalStatic);
                var write = typeof(PlatformCatcher2DInspector).GetMethod("TryWriteEndpoint", InternalStatic);
                var arguments = new object[] { catcher.transform, default(Matrix4x4), default(Matrix4x4) };
                Assert.That(matrices.Invoke(null, arguments), Is.True);
                var toWorld = (Matrix4x4)arguments[1];
                var toLocal = (Matrix4x4)arguments[2];

                using var serialized = new SerializedObject(catcher);
                using var property = serialized.FindProperty("areas.Array.data[0].from");
                var draggedWorldPoint = new Vector3(3.3f, 9.4f, 1.5f);
                Undo.IncrementCurrentGroup();
                Assert.That(write.Invoke(null, new object[] { property, draggedWorldPoint, toLocal }), Is.True);
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                Undo.FlushUndoRecordObjects();
                Assert.That(Vector3.Distance(toWorld.MultiplyPoint3x4(catcher.areas[0].from), draggedWorldPoint),
                    Is.LessThan(0.0001f));
                Assert.That(catcher.areas[0].to, Is.EqualTo(end));
                var overrides = PrefabUtility.GetPropertyModifications(instance);
                Assert.That(overrides?.Any(change =>
                    change.propertyPath.StartsWith("areas.Array.data[0].from.", StringComparison.Ordinal)), Is.True);

                Undo.PerformUndo();
                Assert.That(catcher.areas[0].from, Is.EqualTo(start));
                Assert.That(catcher.areas[0].to, Is.EqualTo(end));

                parent.transform.localScale = new Vector3(-2, 0, 0.75f);
                Assert.That(matrices.Invoke(null, arguments), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(parent);
                Object.DestroyImmediate(source);
                AssetDatabase.DeleteAsset(path);
            }
        }
    }
}
