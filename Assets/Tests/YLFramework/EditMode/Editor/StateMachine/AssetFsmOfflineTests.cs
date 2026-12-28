using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.StateMachine;
using YLFramework.StateMachine;
using YLFramework.StateMachine.Acceptance;
using YLFramework.Testing.EditorFixtures;
using YLFramework.Tests.Extensions.Shared;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Extensions.Behavior
{
    [Category("YL.Module.StateMachine")]
    public class AssetFsmOfflineTests
    {
        private static string StateMachineSource => global::YLFramework.Testing.PackageTestPaths.Physical("Packages/com.kano.ylframework.state-machine");
        private static Type Model(string name)
        {
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("YLFramework.StateMachine." + name)).FirstOrDefault(t => t != null);
            Assert.That(type, Is.Not.Null, name + " has not been integrated.");
            return type;
        }

        public class ExtendedConfiguration : RuntimeFsmController
        {
            [InspectorFieldProbe.Track] public int patrolRadius = 2;
        }

        public sealed class CustomConfiguration : ExtendedConfiguration
        {
        }

        [CustomEditor(typeof(CustomConfiguration))]
        public sealed class CustomConfigurationEditor : UnityEditor.Editor
        {
        }

        [UnityEngine.TestTools.UnityTest]
        public IEnumerator DerivedGraphShowsOneEditableFieldInItsNativeInspector()
        {
            var asset = ScriptableObject.CreateInstance<ExtendedConfiguration>();
            try
            {
                yield return InspectorFieldProbe.Check(asset, typeof(FsmConfigurationInspector),
                    nameof(asset.patrolRadius), editable: true);
            }
            finally
            {
                Object.DestroyImmediate(asset);
            }
        }

        [TestCase(typeof(ExtendedConfiguration), typeof(FsmConfigurationInspector))]
        [TestCase(typeof(CustomConfiguration), typeof(CustomConfigurationEditor))]
        public void DerivedConfigurationKeepsGraphInspectorUnlessItHasItsOwnEditor(Type type, Type expected)
        {
            var asset = (ExtendedConfiguration)ScriptableObject.CreateInstance(type);
            UnityEditor.Editor editor = null;
            try
            {
                editor = UnityEditor.Editor.CreateEditor(asset);
                Assert.That(editor, Is.TypeOf(expected));
                using var field = editor.serializedObject.FindProperty(nameof(ExtendedConfiguration.patrolRadius));
                field.intValue = 5;
                Assert.That(editor.serializedObject.ApplyModifiedProperties(), Is.True);
                Assert.That(asset.patrolRadius, Is.EqualTo(5));
                Assert.That(asset.states, Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(editor);
                Undo.ClearUndo(asset);
                Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void PlayerBuildRequiresTheExactDiscoveredAssemblySetAndContent()
        {
            string runtime = typeof(FsmController).Assembly.Location;
            string editor = typeof(FsmStateCreator).Assembly.Location;
            using var sha = SHA256.Create();
            string digest = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(runtime))).Replace("-", string.Empty).ToLowerInvariant();
            var expected = new Dictionary<string, string>(StringComparer.Ordinal);
            Assert.That(() => StateMachinePackageAcceptanceTests.VerifyAssemblyInputs(expected, Array.Empty<string>()),
                Throws.InvalidOperationException.With.Message.Contains("discovery"));

            expected.Add(runtime, digest);
            StateMachinePackageAcceptanceTests.VerifyAssemblyInputs(expected, new[] { runtime });
            Assert.That(() => StateMachinePackageAcceptanceTests.VerifyAssemblyInputs(expected, Array.Empty<string>()),
                Throws.InvalidOperationException.With.Message.Contains(runtime));
            Assert.That(() => StateMachinePackageAcceptanceTests.VerifyAssemblyInputs(expected, new[] { runtime, editor }),
                Throws.InvalidOperationException.With.Message.Contains(editor));

            expected[runtime] = new string('0', 64);
            Assert.That(() => StateMachinePackageAcceptanceTests.VerifyAssemblyInputs(expected, new[] { runtime }),
                Throws.InvalidOperationException.With.Message.Contains(digest));
        }

        [Test]
        public void ConfiguredRuntimeAndAuthoringHaveTheirOwnAssemblies()
        {
            Assert.That(typeof(FsmController).Assembly.GetName().Name, Is.EqualTo("YLFramework.StateMachine"));
            Assert.That(typeof(FsmStateCreator).Assembly.GetName().Name, Is.EqualTo("YLFramework.StateMachine.Editor"));
            Assert.That(typeof(FsmController).Assembly, Is.Not.SameAs(typeof(YLFramework.Foundation.AssemblyTool).Assembly));
            Assert.That(typeof(FsmEditorWindow).Assembly, Is.SameAs(typeof(FsmStateCreator).Assembly));
            Assert.That(typeof(FsmStateCreator).Assembly.GetType("YLFramework.StateMachine.FsmEditorWindow"), Is.Null);
            Assert.That(typeof(FsmEditorWindow).Assembly.GetType("YLFramework.Editor.StateMachine.FsmAboutWindow"), Is.Null);
        }

        [TestCase(typeof(FsmController), "runtimeFsmControllerLayers")]
        [TestCase(typeof(FsmStateNodeData), "isDefaultState")]
        [TestCase(typeof(FsmStateNodeData), "stateScripts")]
        [TestCase(typeof(FsmStateNodeData), "isBuiltInState")]
        [TestCase(typeof(FsmStateNodeData), "builtInStateName")]
        [TestCase(typeof(FsmTransitionData), "groupConditions")]
        [TestCase(typeof(FsmTransitionData), "autoSwitch")]
        public void CurrentSerializedFieldsHaveNoRetiredReaders(Type owner, string fieldName)
        {
            var field = owner.GetField(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(field, Is.Not.Null);
            Assert.That(field.GetCustomAttributesData().Select(attribute => attribute.AttributeType.FullName),
                Does.Not.Contain("UnityEngine.Serialization.FormerlySerializedAsAttribute"), owner.FullName + "." + fieldName);
        }

        [Test]
        public void RuntimeHasNoEditorOrOriginalFrameworkDependency()
        {
            var path = Path.Combine(StateMachineSource, "Runtime/Systems/StateMachine");
            Assert.That(Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)), Is.True);
            foreach (var file in Directory.GetFiles(global::YLFramework.Testing.PackageTestPaths.Physical(path), "*.cs", SearchOption.AllDirectories))
            {
                var source = File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(file));
                Assert.That(source.Contains("using UnityEditor") || source.Contains("UnityEditor."), Is.False, file);
                Assert.That(source, Does.Contain("namespace YLFramework.StateMachine"), file);
                foreach (Match import in Regex.Matches(source, @"(?m)^using\s+([^;]+);"))
                {
                    CollectionAssert.Contains(new[] { "System", "System.Collections", "System.Collections.Generic",
                        "System.Text", "UnityEngine", "UnityEngine.Serialization" }, import.Groups[1].Value, file);
                }
                Assert.That(source.Contains("YLFramework.Utilities.FSM"), Is.False, "The two FSMs must not share a new execution kernel.");
            }
        }

        [Test]
        public void ViewportAndNavigationAreIsolatedFromAuthoringData()
        {
            var first = ScriptableObject.CreateInstance<RuntimeFsmController>();
            var second = ScriptableObject.CreateInstance<RuntimeFsmController>();
            try
            {
                var context = (Context)Activator.CreateInstance(typeof(Context), true);
                var before = EditorJsonUtility.ToJson(first);
                var dirty = EditorUtility.GetDirtyCount(first);
                var view = context.GetView(first);
                view.Layers.Add("Nested");
                view.Position = Vector3.right * 50;
                view.Scale = Vector3.one * 0.7f;
                view.HasViewport = true;
                Assert.That(context.GetView(second).HasViewport, Is.False);
                Assert.That(context.GetView(second).Layers, Is.Empty);
                Assert.That(context.GetView(first), Is.SameAs(view));
                Assert.That(first.GetCurrentShowStateNodeData("Missing"), Is.Null);
                Assert.That(EditorJsonUtility.ToJson(first), Is.EqualTo(before));
                Assert.That(EditorUtility.GetDirtyCount(first), Is.EqualTo(dirty));
                using var serialized = new SerializedObject(first);
                foreach (var name in new[] { "layers", "viewScale", "viewPosition", "originGuid", "OriginGuid" })
                {
                    Assert.That(serialized.FindProperty(name), Is.Null, name);
                }
            }
            finally
            {
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
            }
        }

        [Test]
        public void UndoAncestorRenameFallsBackBeforeCreatingAnotherState()
        {
            var asset = ScriptableObject.CreateInstance<RuntimeFsmController>();
            try
            {
                var context = (Context)Activator.CreateInstance(typeof(Context), true);
                context.RuntimeFsmController = asset;
                asset.states.Add(new FsmStateNodeData
                {
                    name = "Outer",
                    isDefaultState = true,
                    isSubStateMachine = true
                });
                asset.states.Add(new FsmStateNodeData
                {
                    name = "Inner",
                    isDefaultState = true,
                    isSubStateMachine = true,
                    parents = new() { "Outer" }
                });
                asset.states.Add(new FsmStateNodeData
                {
                    name = "Idle",
                    isDefaultState = true,
                    parents = new() { "Outer", "Inner" }
                });
                Undo.IncrementCurrentGroup();
                Assert.That(FsmStateNodeFactory.Rename(asset, asset.states[0], "Renamed"), Is.True);
                Undo.FlushUndoRecordObjects();
                context.AddLayer("Renamed");
                context.AddLayer("Inner");
                Assert.That(context.Layers, Is.EqualTo(new[] { "Renamed", "Inner" }));

                Undo.PerformUndo();
                asset.ClearCache();
                Assert.That(asset.GetStateNodeData("Idle").parents, Is.EqualTo(new[] { "Outer", "Inner" }));
                var dirty = EditorUtility.GetDirtyCount(asset);
                Assert.That(context.Layers, Is.Empty);
                Assert.That(EditorUtility.GetDirtyCount(asset), Is.EqualTo(dirty));

                var added = FsmStateNodeFactory.CreateStateNode(asset, "New", default, false,
                    parent: new List<string>(context.Layers));
                Assert.That(added.BaseLayer(), Is.True);
                Assert.That(asset.ValidateConfiguration(out var error), Is.True, error);
            }
            finally
            {
                Undo.ClearUndo(asset);
                Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void GraphUsesPublicManipulatorsAndNoGraphsInternalApi()
        {
            var path = Path.Combine(StateMachineSource, "Editor/Systems/StateMachine");
            Assert.That(Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)), Is.True);
            var graph = File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(Path.Combine(path, "GUI/WindowGraphView/FsmStateGraphView.cs")));
            Assert.That(graph.Contains("new SelectionDragger()"), Is.True);
            Assert.That(graph.Contains("new RectangleSelector()"), Is.True);
            Assert.That(graph.Contains("new GridBackground()"), Is.True);
            Assert.That(Directory.GetFiles(global::YLFramework.Testing.PackageTestPaths.Physical(path), "FSMSelectionDragger.cs", SearchOption.AllDirectories), Is.Empty);
            foreach (var source in Directory.GetFiles(global::YLFramework.Testing.PackageTestPaths.Physical(path), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText))
            {
                Assert.That(source.Contains("UnityEditor.Graphs") || source.Contains("Packages/"), Is.False);
                Assert.That(source, Does.Contain("namespace YLFramework.Editor.StateMachine"));
            }
        }

        [Test]
        public void LayerDrawerDoesNotConsumeAnotherCallersDisabledScope()
        {
            var host = new GameObject("Layer drawer fixture");
            host.SetActive(false);
            var window = ScriptableObject.CreateInstance<E0ReorderableTestWindow>();
            try
            {
                var controller = host.AddComponent<FsmController>();
                using var serialized = new SerializedObject(controller);
                var layers = serialized.FindProperty("runtimeFsmControllerLayers");
                layers.arraySize = 1;
                var layer = layers.GetArrayElementAtIndex(0);
                var drawer = new CustomRuntimeFsmControllerLayer();
                window.ShowUtility();
                foreach (int width in new[] { 300, 560 })
                {
                    window.position = new Rect(100, 100, width, 180);
                    window.Dispatch(EventType.MouseDown, () =>
                    {
                        bool initial = GUI.enabled;
                        float labelWidth = EditorGUIUtility.labelWidth;
                        foreach (bool disabled in new[] { false, true })
                        {
                            using (new EditorGUI.DisabledScope(disabled))
                            {
                                bool before = GUI.enabled;
                                drawer.OnGUI(new Rect(0, 50, width, 48), layer, GUIContent.none);
                                Assert.That(GUI.enabled, Is.EqualTo(before));
                                Assert.That(EditorGUIUtility.labelWidth, Is.EqualTo(labelWidth));
                            }
                            Assert.That(GUI.enabled, Is.EqualTo(initial));
                        }
                    });
                }
            }
            finally
            {
                window.Close();
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void ReorderUsesSerializedOwnershipAndConditionErrorsDoNotEraseEdges()
        {
            var controller = ScriptableObject.CreateInstance<RuntimeFsmController>();
            var helper = ScriptableObject.CreateInstance<FsmTransitionInspectorHelper>();
            UnityEditor.Editor editor = null;
            try
            {
                controller.states.Add(new FsmStateNodeData { name = "Idle", isDefaultState = true });
                controller.states.Add(new FsmStateNodeData { name = "Run" });
                controller.parameters.Add(new FsmParameterData { name = "Speed", parameterType = ParameterType.Float });
                var edge = new FsmTransitionData { fromStateName = "Idle", toStateName = "Run" };
                var group = new GroupCondition();
                group.conditions.Add(new FsmConditionData { parameterName = "Speed", targetValue = 1 });
                group.conditions.Add(new FsmConditionData { parameterName = "Speed", targetValue = 2 });
                edge.groupConditions.Add(group);
                controller.transitions.Add(edge);
                Assert.That(controller.ValidateConfiguration(out var error), Is.True, error);

                helper.controller = controller;
                helper.transition = edge;
                editor = UnityEditor.Editor.CreateEditor(helper);
                Assert.That(editor, Is.InstanceOf<FsmTransitionInspector>());
                var list = ((FsmTransitionInspector)editor).GetReorderableList(group);
                Assert.That(list, Is.Not.Null);
                var property = list.serializedProperty;
                Assert.That(property.serializedObject.targetObject, Is.SameAs(controller));
                Assert.That(property.MoveArrayElement(1, 0), Is.True);
                Assert.That(property.serializedObject.ApplyModifiedPropertiesWithoutUndo(), Is.True);
                var conditions = controller.transitions.Single().groupConditions.Single().conditions;
                CollectionAssert.AreEqual(new[] { 2f, 1f }, conditions.Select(condition => condition.targetValue));

                // 条件引用无效会阻止运行，作者仍须看见并能修复这条边。
                conditions[0].parameterName = "Missing";
                controller.ClearCache();
                Assert.That(controller.ValidateConfiguration(out error), Is.False);
                Assert.That(controller.GetCurrentShowTransitionData(string.Empty).Single(), Is.SameAs(controller.transitions.Single()));
            }
            finally
            {
                if (editor)
                {
                    Object.DestroyImmediate(editor);
                }
                Object.DestroyImmediate(helper);
                Object.DestroyImmediate(controller);
            }
        }

        [TestCase(typeof(FsmController), nameof(FsmController.Initialized), typeof(Action))]
        [TestCase(typeof(FsmController), nameof(FsmController.StateChanged), typeof(Action<string, string>))]
        [TestCase(typeof(FsmParameterData), nameof(FsmParameterData.ValueChanged), typeof(Action))]
        [TestCase(typeof(FsmCondition), nameof(FsmCondition.ConditionMet), typeof(Action))]
        [TestCase(typeof(FsmConditionGroup), nameof(FsmConditionGroup.ConditionMet), typeof(Action))]
        public void RuntimeNotificationsOnlyExposeSubscription(Type owner, string name, Type handlerType)
        {
            var notification = owner.GetEvent(name);
            Assert.That(notification, Is.Not.Null);
            Assert.That(notification.EventHandlerType, Is.EqualTo(handlerType));
            Assert.That(notification.GetAddMethod(), Is.Not.Null);
            Assert.That(notification.GetRemoveMethod(), Is.Not.Null);
            Assert.That(notification.GetRaiseMethod(), Is.Null);
            Assert.That(owner.GetField(name), Is.Null);
        }

        [Test]
        public void ParameterChangeCommitsBeforeNotificationAndDoesNotNotifyEqualValue()
        {
            var data = new FsmParameterData();
            int notifications = 0;
            void Observe()
            {
                Assert.That(data.Value, Is.EqualTo(3f));
                notifications++;
            }

            data.ValueChanged += Observe;
            data.Value = 3f;
            data.Value = 3f;
            data.ValueChanged -= Observe;
            data.Value = 4f;
            Assert.That(notifications, Is.EqualTo(1));
        }

        [Test]
        public void EachScriptRetainsItsOwnCreateFlagAcrossInterruptedNodeEntry()
        {
            var type = Model("FsmCreationTracker");
            var tracker = Activator.CreateInstance(type, new object[] { 2 });
            var mark = type.GetMethod("TryMarkCreated");
            Assert.That(mark.Invoke(tracker, new object[] { 0 }), Is.EqualTo(true));
            // Entry interrupted after script 0. Script 1 has never been reached.
            Assert.That(mark.Invoke(tracker, new object[] { 0 }), Is.EqualTo(false));
            Assert.That(mark.Invoke(tracker, new object[] { 1 }), Is.EqualTo(true));
            Assert.That(mark.Invoke(tracker, new object[] { 1 }), Is.EqualTo(false));
        }

        [Test]
        public void NewScriptCreationRejectsOccupiedPathWithoutChangingExistingBytes()
        {
            string directory = Path.Combine(Environment.GetEnvironmentVariable("YL_TEST_OUTPUT_ROOT") ?? Path.GetTempPath(),
                "WriterTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(global::YLFramework.Testing.PackageTestPaths.Physical(directory));
            try
            {
                string path = Path.Combine(directory, "Occupied.cs");
                File.WriteAllText(global::YLFramework.Testing.PackageTestPaths.Physical(path), "// Existing filename/type mismatch must not authorize an overwrite.\nclass DifferentType {}\n");
                byte[] before = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path));
                var writer = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType("YLFramework.Editor.StateMachine.FsmStateFileWriter"))
                    .Single(type => type != null);
                var method = writer.GetMethod("TryWriteNew");
                var args = new object[] { path, "class Replacement {}", null };
                Assert.That(method.Invoke(null, args), Is.EqualTo(false));
                CollectionAssert.AreEqual(before, File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path)));
                Assert.That((string)args[2], Does.Contain("Occupied.cs"));
                string fresh = Path.Combine(directory, "Fresh.cs");
                Assert.That(method.Invoke(null, new object[] { fresh, "class Fresh {}", null }), Is.EqualTo(true));
                Assert.That(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(fresh)), Is.EqualTo("class Fresh {}"));
            }
            finally
            {
                Directory.Delete(global::YLFramework.Testing.PackageTestPaths.Physical(directory), true);
            }
        }

        [TestCase("EqualCompare", 2f, 2f, true)]
        [TestCase("NotEqualCompare", 2f, 3f, true)]
        [TestCase("GreaterCompare", 2f, 3f, false)]
        [TestCase("LessCompare", 2f, 3f, true)]
        public void OriginalComparatorsEvaluateRealDataAndRejectMissingParameter(string comparer, float value, float target, bool expected)
        {
            var parameter = Activator.CreateInstance(Model(nameof(FsmParameterData)));
            parameter.GetType().GetProperty("Value").SetValue(parameter, value);
            var compare = Activator.CreateInstance(Model(comparer));
            var method = compare.GetType().GetMethod(nameof(IParameterComparer.Matches));
            Assert.That(method.Invoke(compare, new[] { parameter, (object)target }), Is.EqualTo(expected));
            Assert.That(method.Invoke(compare, new object[] { null, target }), Is.EqualTo(false));
        }

        [Test]
        public void BaseParentCopyIsNullSafeAndDoesNotAliasHierarchy()
        {
            var type = Model(nameof(FsmStateNodeData));
            var node = Activator.CreateInstance(type);
            Assert.That((IList)type.GetMethod("GetParent").Invoke(node, null), Is.Empty);
            type.GetField("parents").SetValue(node, new List<string> { "Root", "Child" });
            var copy = (List<string>)type.GetMethod("GetParent").Invoke(node, null);
            copy.Clear();
            Assert.That(type.GetProperty("ParentPath").GetValue(node), Is.EqualTo("Root/Child"));
            Assert.That(type.GetProperty("Parent").GetValue(node), Is.EqualTo("Child"));
        }

        [Test]
        public void NewNodeBuiltInFlagsAreSafeBeforeNamingAndParentAssignment()
        {
            var node = Activator.CreateInstance(Model(nameof(FsmStateNodeData)));
            foreach (var name in new[] { "IsAnyState", "IsEntryState", "IsUpState" })
            {
                Assert.That(node.GetType().GetProperty(name).GetValue(node), Is.EqualTo(false));
            }
        }

        [TestCase("Any State", "IsAnyState")]
        [TestCase("Entry", "IsEntryState")]
        public void BuiltInIdentityRequiresExplicitMetadataInsteadOfReservedName(string builtInName, string propertyName)
        {
            var node = new FsmStateNodeData { name = builtInName };
            var property = typeof(FsmStateNodeData).GetProperty(propertyName);
            Assert.That(property.GetValue(node), Is.False, "A reserved name alone is not a current-format built-in identity.");
            node.isBuiltInState = true;
            Assert.That(property.GetValue(node), Is.False, "The built-in kind is also required.");
            node.isBuiltInState = false;
            node.builtInStateName = builtInName;
            Assert.That(property.GetValue(node), Is.False, "The explicit built-in flag is required.");
            node.isBuiltInState = true;
            node.name = "DifferentDisplayName";
            Assert.That(property.GetValue(node), Is.True);
            Assert.That(node.DisplayName, Is.EqualTo(builtInName));
        }

        [Test]
        public void TriggerQueueConsumesOnceAndResetOrCloseDiscardPendingTokens()
        {
            var type = Model("FsmTriggerQueue");
            var queue = Activator.CreateInstance(type, true);
            type.GetMethod("Enqueue").Invoke(queue, new object[] { 42 });
            type.GetMethod("Enqueue").Invoke(queue, new object[] { 42 });
            Assert.That(type.GetMethod("TryTake").Invoke(queue, new object[] { 42, false }), Is.EqualTo(false));
            Assert.That(type.GetMethod("TryTake").Invoke(queue, new object[] { 42, true }), Is.EqualTo(true));
            Assert.That(type.GetMethod("GetCount").Invoke(queue, new object[] { 42 }), Is.EqualTo(1));
            type.GetMethod("Reset").Invoke(queue, new object[] { 42 });
            Assert.That(type.GetMethod("TryTake").Invoke(queue, new object[] { 42, true }), Is.EqualTo(false));
            type.GetMethod("Enqueue").Invoke(queue, new object[] { 42 });
            type.GetMethod("Clear").Invoke(queue, null);
            Assert.That(type.GetMethod("GetCount").Invoke(queue, new object[] { 42 }), Is.EqualTo(0));
        }

        [Test]
        public void TransitionCycleGuardIsFrameBasedAndRecoversWithoutScaledTime()
        {
            var type = Model("FsmTransitionBudget");
            var budget = Activator.CreateInstance(type, true);
            var enter = type.GetMethod("TryEnter");
            for (int i = 0; i < 32; i++)
            {
                Assert.That(enter.Invoke(budget, new object[] { 7, "Loop" }), Is.EqualTo(true));
            }

            Assert.That(enter.Invoke(budget, new object[] { 7, "Loop" }), Is.EqualTo(false));
            Assert.That(enter.Invoke(budget, new object[] { 7, "Other" }), Is.EqualTo(false));
            Assert.That(enter.Invoke(budget, new object[] { 8, "Loop" }), Is.EqualTo(true));
        }

        private static string Validate(IList<FsmStateNodeData> states, IList<FsmParameterData> parameters, IList<FsmTransitionData> transitions)
            => (string)Model("FsmConfigurationValidator").GetMethod("Validate").Invoke(null, new object[] { states, parameters, transitions });

        [Test]
        public void ValidHierarchyAndTransitionSchemaIsAccepted()
        {
            var states = new[] { new FsmStateNodeData { name = "Root", isDefaultState = true, isSubStateMachine = true }, new FsmStateNodeData { name = "Child", isDefaultState = true, parents = new List<string> { "Root" } } };
            Assert.That(Validate(states, new FsmParameterData[0], new FsmTransitionData[0]), Is.Null);
        }

        [Test]
        public void BrokenParentReferenceIsDiagnosedWithStateAndField()
        {
            var states = new[] { new FsmStateNodeData { name = "Idle", isDefaultState = true }, new FsmStateNodeData { name = "Walk", parents = new List<string> { "Deleted" } } };
            var error = Validate(states, new FsmParameterData[0], new FsmTransitionData[0]);
            Assert.That(error, Does.Contain("Walk").And.Contain("parents").And.Contain("Deleted"));
        }

        [Test]
        public void MissingTransitionParameterIsDiagnosedBeforeStateConstruction()
        {
            var states = new[] { new FsmStateNodeData { name = "Idle", isDefaultState = true }, new FsmStateNodeData { name = "Walk" } };
            var transition = new FsmTransitionData { fromStateName = "Idle", toStateName = "Walk" };
            transition.conditions.Add(new FsmConditionData { parameterName = "Deleted" });
            var error = Validate(states, new FsmParameterData[0], new[] { transition });
            Assert.That(error, Does.Contain("Idle:Walk").And.Contain("Deleted"));
        }

        [Test]
        public void DuplicateDefaultsAndCyclicParentsAreRejected()
        {
            var states = new[] { new FsmStateNodeData { name = "A", isDefaultState = true }, new FsmStateNodeData { name = "B", isDefaultState = true } };
            Assert.That(Validate(states, new FsmParameterData[0], new FsmTransitionData[0]),
                Does.Contain("状态「B」").And.Contain("默认状态重复"));
            states[1].isDefaultState = false;
            states[1].parents = new List<string> { "B" };
            Assert.That(Validate(states, new FsmParameterData[0], new FsmTransitionData[0]), Does.Contain("parents"));
        }
    }
}
