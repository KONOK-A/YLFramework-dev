using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Equipment;
using YLFramework.Editor.Equipment;

namespace YLFramework.Tests.Extensions.Equipment
{
    internal sealed class EquipmentDeletionFence : AssetModificationProcessor
    {
        internal static string BlockedPath;

        private static AssetDeleteResult OnWillDeleteAsset(string path, RemoveAssetOptions options) =>
            path == BlockedPath ? AssetDeleteResult.FailedDelete : AssetDeleteResult.DidNotDelete;
    }

    public class EquipmentAuthoringTests
    {
        private const string SelectedConfig = "YLFramework.Equipment.SelectedConfig";
        private string _previousSelection;
        private EquipmentsConfig _root;
        private string _folder;
        private string _entries;
        private string[] _absentParents = Array.Empty<string>();
        private static Type Controller => typeof(EquipmentsConfigController).Assembly.GetType("YLFramework.Editor.Equipment.EquipmentsConfigController");
        private static object Call(string name, params object[] args)
        {
            Assert.That(Controller, Is.Not.Null, "YL equipment authoring has not been migrated.");
            var method = Controller.GetMethods(BindingFlags.Static | BindingFlags.Public).Single(m => m.Name == name && m.GetParameters().Length == args.Length && m.GetParameters().Select((p, i) => p.ParameterType.IsInstanceOfType(args[i])).All(v => v));
            try
            {
                return method.Invoke(null, args);
            }
            catch (TargetInvocationException error)
            {
                ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                throw;
            }
        }
        [SetUp]
        public void SetUp()
        {
            _previousSelection = EditorUserSettings.GetConfigValue(SelectedConfig);
            _absentParents = new[] { "Assets/YLFrameworkData/Equipment", "Assets/YLFrameworkData" }
                .Where(path => !Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)) && !File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)) && !File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta"))).ToArray();
            Assert.That(Controller, Is.Not.Null, "YL equipment authoring has not been migrated.");
            var parent = "Assets/Tests/YLFramework/Fixtures/Extensions";
            _folder = parent + "/EqAuthor-" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder(parent, Path.GetFileName(_folder));
            _root = ScriptableObject.CreateInstance<EquipmentsConfig>();
            _root.startId = 1000;
            AssetDatabase.CreateAsset(_root, _folder + "/Root.asset");
            _entries = "Assets/YLFrameworkData/Equipment/" + AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_root));
            Assert.That(AssetDatabase.IsValidFolder(_entries), Is.False);
        }

        // 模拟带着配表重开窗口，避免主动切表在 Unity 2022 给原本不存在的工程键留下空值。
        private void SetInitialTable(ConfigsWindow window)
        {
            using var serialized = new SerializedObject(window);
            serialized.FindProperty("currentEquipmentConfig").objectReferenceValue = _root;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        [TearDown]
        public void TearDown()
        {
            Assert.That(EditorUserSettings.GetConfigValue(SelectedConfig) == _previousSelection, Is.True,
                "装备窗口夹具不应改变工程记住的配表。");
            if (TestContext.CurrentContext.Result.Outcome.Status == NUnit.Framework.Interfaces.TestStatus.Failed)
            {
                Console.WriteLine("Preserved failed equipment fixture: " + _folder + " | " + _entries);
                return;
            }

            if (_root)
            {
                _root.Equipments.Clear();
            }

            if (_entries != null && AssetDatabase.IsValidFolder(_entries))
            {
                AssetDatabase.DeleteAsset(_entries);
            }

            if (_folder != null)
            {
                AssetDatabase.DeleteAsset(_folder);
            }

            foreach (var path in _absentParents)
            {
                if (Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)) && Directory.GetFileSystemEntries(global::YLFramework.Testing.PackageTestPaths.Physical(path)).Length == 0)
                {
                    Assert.That(AssetDatabase.DeleteAsset(path), Is.True, path);
                }
            }
        }

        [Test]
        public void ScriptCaptionKeepsTheShortestDistinctDeclaringType()
        {
            var choices = new[] { typeof(Left.Item), typeof(Right.Item), typeof(EquipmentAuthoringTests) };
            Assert.That(YLEditorPicker.ShortTypeName(choices[0], choices), Is.EqualTo("Left+Item"));
            Assert.That(YLEditorPicker.ShortTypeName(choices[1], choices), Is.EqualTo("Right+Item"));
            Assert.That(YLEditorPicker.ShortTypeName(choices[2], choices), Is.EqualTo(nameof(EquipmentAuthoringTests)));
        }

        private static class Left
        {
            internal sealed class Item
            {
            }
        }

        private static class Right
        {
            internal sealed class Item
            {
            }
        }

        [Test, Order(-1), Category("YL.Test.ParentCleanup")]
        public void TearDownReturnsNewEmptyEquipmentParents()
        {
            Call("CreateEquipmentConfigData", typeof(EquipmentConfigData), _root);
            TearDown();
            foreach (var path in _absentParents)
            {
                Assert.That(Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)), Is.False, path);
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta")), Is.False, path + ".meta");
            }
        }

        // 复用宿主会保留失败现场，选用两个尚未分配的连续 ID，不改动其他表。
        private int FindAvailablePairStart()
        {
            int start = _root.startId;
            while (EquipmentsConfigController.ContainsId(start + 1) || EquipmentsConfigController.ContainsId(start + 2))
            {
                start += 2;
            }
            return start;
        }

        [Test]
        public void GenerateIdSkipsAnEntryInAnotherTable()
        {
            int start = FindAvailablePairStart();
            _root.startId = start;
            var other = ScriptableObject.CreateInstance<EquipmentsConfig>();
            AssetDatabase.CreateAsset(other, _folder + "/Other.asset");
            var reserved = ScriptableObject.CreateInstance<EquipmentConfigData>();
            reserved.id = start + 1;
            reserved.parent = other;
            AssetDatabase.AddObjectToAsset(reserved, other);
            other.Equipments.Add(reserved);
            EditorUtility.SetDirty(other);
            AssetDatabase.SaveAssetIfDirty(other);

            Assert.That(EquipmentsConfigController.GenerateId(_root), Is.EqualTo(start + 2));
            Assert.That(_root.Equipments, Is.Empty);
            Assert.That(other.Equipments.Single(), Is.SameAs(reserved));
        }

        [Test]
        public void CreateAndCopyKeepDerivedFieldsWithoutSavingUnrelatedDirtyAsset()
        {
            int start = FindAvailablePairStart();
            _root.startId = start;
            var unrelated = ScriptableObject.CreateInstance<EquipmentDerivedData>();
            AssetDatabase.CreateAsset(unrelated, _folder + "/Unrelated.asset");
            var bytes = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(_folder + "/Unrelated.asset"));
            unrelated.bonus = 90;
            EditorUtility.SetDirty(unrelated);
            var id = (int)Call("CreateEquipmentConfigData", typeof(EquipmentDerivedData), _root);
            Assert.That(id, Is.EqualTo(start + 1));
            var first = _root.GetEquipmentConfigData(id) as EquipmentDerivedData;
            Assert.That(first.bonus, Is.EqualTo(17));
            first.bonus = 33;
            var copyId = (int)Call("CopyEquipmentConfigData", first, _root);
            var copy = _root.GetEquipmentConfigData(copyId) as EquipmentDerivedData;
            Assert.That(copyId, Is.EqualTo(start + 2));
            Assert.That(copy.bonus, Is.EqualTo(33));
            Assert.That(copy.parent, Is.SameAs(_root));
            Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(copy)), Is.Not.EqualTo(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(first))));
            Assert.That(EditorUtility.IsDirty(unrelated), Is.True);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(_folder + "/Unrelated.asset")));
        }

        [Test]
        public void DeleteExternalReferenceDoesNotDeleteItsFileOrOtherSubassets()
        {
            var external = ScriptableObject.CreateInstance<EquipmentConfigData>();
            external.id = 1010;
            var marker = ScriptableObject.CreateInstance<EquipmentDerivedData>();
            var path = _folder + "/External.asset";
            AssetDatabase.CreateAsset(external, path);
            AssetDatabase.AddObjectToAsset(marker, external);
            AssetDatabase.SaveAssetIfDirty(external);
            _root.Equipments.Add(external);
            var bytes = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path));
            Call("DeleteEquipmentConfigData", external, _root);
            Assert.That(_root.Equipments, Is.Empty);
            Assert.That(external && marker, Is.True);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path)));
        }

        [Test]
        public void RemovingForeignEquipmentInGeneratedFolderPreservesItsFile()
        {
            var owner = ScriptableObject.CreateInstance<EquipmentsConfig>();
            AssetDatabase.CreateAsset(owner, _folder + "/Owner.asset");
            var id = EquipmentsConfigController.CreateEquipmentConfigData(typeof(EquipmentConfigData), _root);
            var row = _root.GetEquipmentConfigData(id);
            row.parent = owner;
            owner.Equipments.Add(row);
            EditorUtility.SetDirty(row);
            EditorUtility.SetDirty(owner);
            AssetDatabase.SaveAssetIfDirty(row);
            AssetDatabase.SaveAssetIfDirty(owner);
            var path = AssetDatabase.GetAssetPath(row);
            var guid = AssetDatabase.AssetPathToGUID(path);
            var bytes = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path));

            EquipmentsConfigController.DeleteEquipmentConfigData(row, _root);
            Assert.That(_root.Equipments, Is.Empty);
            Assert.That(row && owner.Equipments.Contains(row), Is.True);
            Assert.That(row.parent, Is.SameAs(owner));
            Assert.That(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets), Is.EqualTo(guid));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path)));
        }

        [Test]
        public void RefusedRootDeletionLeavesEntriesAndRootUntouched()
        {
            EquipmentsConfigController.CreateEquipmentConfigData(typeof(EquipmentConfigData), _root);
            string rootPath = AssetDatabase.GetAssetPath(_root);
            var row = _root.Equipments.Single();
            string path = AssetDatabase.GetAssetPath(row);
            string guid = AssetDatabase.AssetPathToGUID(path);
            var bytes = File.ReadAllBytes(path);
            var rootBytes = File.ReadAllBytes(rootPath);
            EquipmentDeletionFence.BlockedPath = rootPath;
            try
            {
                Assert.That(AssetDatabase.DeleteAsset(rootPath), Is.False);
                Assert.That(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets), Is.EqualTo(guid));
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
                CollectionAssert.AreEqual(rootBytes, File.ReadAllBytes(rootPath));
                Assert.That(_root.Equipments.Single(), Is.SameAs(row));
            }
            finally
            {
                EquipmentDeletionFence.BlockedPath = null;
            }

            Assert.That(AssetDatabase.DeleteAsset(rootPath), Is.True);
            Assert.That(File.Exists(path), Is.False);
            Assert.That(AssetDatabase.IsValidFolder(_entries), Is.False);
        }

        [Test]
        public void ExplicitRefreshFindsNewRowsInNonEmptyOwnerFolder()
        {
            Call("CreateEquipmentConfigData", typeof(EquipmentConfigData), _root);
            var extra = ScriptableObject.CreateInstance<EquipmentConfigData>();
            extra.id = 1008;
            extra.parent = _root;
            AssetDatabase.CreateAsset(extra, _entries + "/Extra.asset");
            Assert.That(_root.Equipments.Count, Is.EqualTo(1));
            Call("RefreshEntries", _root);
            Assert.That(_root.GetEquipmentConfigData(1008), Is.SameAs(extra));
            Assert.That(_root.Equipments.Count, Is.EqualTo(2));
        }

        [Test]
        public void InvalidDataBindingIsDiagnosedAndIdEditUndoRefreshesLookup()
        {
            _root.typeScriptGuid = "invalid-guid";
            Assert.That(Assert.Throws<InvalidOperationException>(() => Call("GetDataType", _root)).Message, Does.Contain("invalid-guid"));
            _root.typeScriptGuid = "";
            int originalId = (int)Call("CreateEquipmentConfigData", typeof(EquipmentConfigData), _root);
            var data = _root.GetEquipmentConfigData(originalId);
            int editedId = originalId + 4;
            Undo.IncrementCurrentGroup();
            using (var serialized = new SerializedObject(data))
            {
                serialized.FindProperty("id").intValue = editedId;
                serialized.ApplyModifiedProperties();
            }
            Undo.FlushUndoRecordObjects();
            Assert.That(_root.GetEquipmentConfigData(editedId), Is.SameAs(data));
            Undo.PerformUndo();
            Assert.That(_root.GetEquipmentConfigData(originalId), Is.SameAs(data));
            Assert.That(_root.GetEquipmentConfigData(editedId), Is.Null);
        }

        [UnityTest]
        public IEnumerator WindowsOwnSeparateTreeAndSelectionState()
        {
            int id = (int)Call("CreateEquipmentConfigData", typeof(EquipmentConfigData), _root);
            var a = ScriptableObject.CreateInstance<ConfigsWindow>();
            var b = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                SetInitialTable(a);
                SetInitialTable(b);
                a.SetSelection(id);
                a.ShowUtility();
                b.ShowUtility();
                yield return null;
                var first = a.rootVisualElement.Q<ListView>("gameplay-entries");
                var second = b.rootVisualElement.Q<ListView>("gameplay-entries");
                Assert.That(first, Is.Not.Null.And.Not.SameAs(second));
                Assert.That(first.selectedIndex, Is.EqualTo(0));
                Assert.That(second.selectedIndex, Is.EqualTo(-1));
                var detail = typeof(ConfigsWindow).GetField("_detail", BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.That(detail.GetValue(a), Is.SameAs(_root.GetEquipmentConfigData(id)));
                Assert.That(detail.GetValue(b), Is.Null);
                a.rootVisualElement.Q<ToolbarSearchField>("gameplay-search").value = "无匹配";
                Assert.That(detail.GetValue(a), Is.Null);
                Assert.That(second.itemsSource, Has.Count.EqualTo(1));
            }
            finally
            {
                a.Close();
                b.Close();
            }
        }

        [Test]
        public void DeletingOwnedEntrySupportsUndoRedoWithoutLosingGuid()
        {
            var id = (int)Call("CreateEquipmentConfigData", typeof(EquipmentConfigData), _root);
            var row = _root.GetEquipmentConfigData(id);
            var path = AssetDatabase.GetAssetPath(row);
            var guid = AssetDatabase.AssetPathToGUID(path);
            Undo.IncrementCurrentGroup();
            Call("DeleteEquipmentConfigData", row, _root);
            Undo.FlushUndoRecordObjects();
            Assert.That(_root.Equipments, Is.Empty);
            Undo.PerformUndo();
            var restored = AssetDatabase.LoadAssetAtPath<EquipmentConfigData>(path);
            Assert.That(restored, Is.Not.Null);
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
            Assert.That(_root.GetEquipmentConfigData(id), Is.SameAs(restored));
            Undo.PerformRedo();
            Assert.That(_root.Equipments, Is.Empty);
            Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)), Is.False);
        }

        [Test]
        public void FilteredEquipmentActionsKeepTheSelectionAndAssetWhenCancelled()
        {
            int first = (int)Call("CreateEquipmentConfigData", typeof(EquipmentConfigData), _root);
            int second = (int)Call("CreateEquipmentConfigData", typeof(EquipmentConfigData), _root);
            var selected = _root.GetEquipmentConfigData(first);
            string path = AssetDatabase.GetAssetPath(selected);
            selected.equipmentName = "旅人披风";
            using var tree = new EquipmentListTree(new TreeViewState(), _root);
            tree.Reload();
            tree.SelectEquipment(first);
            tree.searchString = second.ToString();
            Assert.That(tree.GetVisibleSelection(), Is.Empty);
            tree.searchString = "披风";
            Assert.That(tree.GetVisibleSelection().Select(tree.GetDefinition), Is.EqualTo(new[] { selected }));
            int prompts = 0;
            tree.ConfirmDelete(new[] { selected }, (_, message, _, _) =>
            {
                prompts++;
                Assert.That(message, Does.Contain("旅人披风").And.Contain(first.ToString()));
                return false;
            });
            Assert.That(prompts, Is.EqualTo(1));
            Assert.That(tree.Selected, Is.SameAs(selected));
            Assert.That(AssetDatabase.LoadMainAssetAtPath(path), Is.SameAs(selected));
            Assert.That(_root.Equipments.Count, Is.EqualTo(2));
        }

        [Test]
        public void TreeSelectionFollowsObjectAcrossReorderAndUndo()
        {
            var id = (int)Call("CreateEquipmentConfigData", typeof(EquipmentConfigData), _root);
            Call("CreateEquipmentConfigData", typeof(EquipmentConfigData), _root);
            var selected = _root.GetEquipmentConfigData(id);
            using var tree = new EquipmentListTree(new TreeViewState(), _root);
            tree.SelectEquipment(id);
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(_root, "Reorder fixture");
            _root.Equipments.Reverse();
            EditorUtility.SetDirty(_root);
            Undo.FlushUndoRecordObjects();
            tree.Reload();
            Assert.That(tree.Selected, Is.SameAs(selected));
            Undo.PerformUndo();
            Assert.That(tree.Selected, Is.SameAs(selected));
        }

        [Test]
        public void OldDeletionDoesNotTouchReplacementFileDuringUnrelatedUndo()
        {
            var id = (int)Call("CreateEquipmentConfigData", typeof(EquipmentConfigData), _root);
            var row = _root.GetEquipmentConfigData(id);
            var path = AssetDatabase.GetAssetPath(row);
            Call("DeleteEquipmentConfigData", row, _root);
            var replacement = ScriptableObject.CreateInstance<EquipmentConfigData>();
            AssetDatabase.CreateAsset(replacement, path);
            var guid = AssetDatabase.AssetPathToGUID(path);
            var bytes = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path));
            var unrelated = ScriptableObject.CreateInstance<EquipmentDerivedData>();
            try
            {
                Undo.IncrementCurrentGroup();
                Undo.RecordObject(unrelated, "Unrelated fixture edit");
                unrelated.bonus = 77;
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path)));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(unrelated);
            }
        }

        [UnityTest, Category("YL.Window")]
        public IEnumerator SwitchingSourceKeepsTheConfigTypeAndHiddenEquipmentValues()
        {
            int id = EquipmentsConfigController.CreateEquipmentConfigData(typeof(EquipmentConfigData), _root);
            var data = _root.GetEquipmentConfigData(id);
            data.equipmentType = EquipmentType.Asset;
            data.projectName = "inventory";
            data.assetName = "weapons/axe";
            data.equipmentClassFullName = "Missing.Axe";
            EquipmentConfigDataInspector.SaveEditedEntry(data);
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                SetInitialTable(window);
                window.ShowUtility();
                window.position = new Rect(80, 80, 900, 600);
                yield return null;
                window.SetSelection(id);
                yield return null;
                var root = window.rootVisualElement;
                var configType = root.Q<ObjectField>("domain-m_Script");
                Assert.That(configType.label, Is.EqualTo("配置类型"));
                Assert.That(configType.enabledInHierarchy, Is.False);
                Assert.That(configType.GetFirstAncestorOfType<Foldout>().text, Is.EqualTo("基础信息"));
                var source = root.Q<YLEditorMenu.SelectField<int>>("domain-equipmentType");
                Assert.That(source.GetFirstAncestorOfType<Foldout>().Contains(configType), Is.False);
                Undo.IncrementCurrentGroup();
                source.value = (int)EquipmentType.Script;
                yield return null;
                Assert.That(data.equipmentType, Is.EqualTo(EquipmentType.Script));
                Assert.That(data.assetName, Is.EqualTo("weapons/axe"));
                Assert.That(data.projectName, Is.EqualTo("inventory"));
                Assert.That(root.Q<Button>("domain-equipmentClassFullName").text, Does.Contain("未找到"));
                Assert.That(root.Q("equipment-class-warning").worldBound.height, Is.Positive);
                Assert.That(root.Q("equipment-prefab-source").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.Q("equipment-script-source").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));

                Undo.PerformUndo();
                yield return null;
                Assert.That(data.equipmentType, Is.EqualTo(EquipmentType.Asset));
                Assert.That(data.equipmentClassFullName, Is.EqualTo("Missing.Axe"));
                Assert.That(root.Q<TextField>("domain-assetName").value, Is.EqualTo("weapons/axe"));
                Assert.That(root.Q("domain-assetName").worldBound.height, Is.Positive);
                Assert.That(root.Q("equipment-script-source").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(data);
            }
        }

        [UnityTest]
        public IEnumerator SavedInspectorAddressRefreshesOnlyTheSelectedEquipment() =>
            CheckInspectorSource(EquipmentType.Asset);

        [UnityTest]
        public IEnumerator SavedInspectorClassAndGuidRefreshTogether() =>
            CheckInspectorSource(EquipmentType.Script);

        private IEnumerator CheckInspectorSource(EquipmentType type)
        {
            int id = EquipmentsConfigController.CreateEquipmentConfigData(typeof(EquipmentConfigData), _root);
            var data = _root.GetEquipmentConfigData(id);
            data.equipmentType = type;
            EquipmentConfigDataInspector.SaveEditedEntry(data);
            var inspector = UnityEditor.Editor.CreateEditor(data);
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                Assert.That(inspector, Is.TypeOf<EquipmentConfigDataInspector>());
                SetInitialTable(window);
                window.ShowUtility();
                window.position = new Rect(80, 80, 900, 600);
                yield return null;
                window.SetSelection(id);
                yield return null;
                var root = window.rootVisualElement;
                var target = inspector.serializedObject;
                Assert.That(EditorUtility.IsDirty(data), Is.False);
                if (type == EquipmentType.Asset)
                {
                    using var project = target.FindProperty(nameof(data.projectName));
                    using var address = target.FindProperty(nameof(data.assetName));
                    project.stringValue = "inventory";
                    address.stringValue = "weapons/sword";
                    Assert.That(target.ApplyModifiedProperties(), Is.True);
                    EquipmentConfigDataInspector.SaveEditedEntry(data);
                }
                else
                {
                    var script = CustomEquipmentConfigDataClassGui.Candidates()
                        .Single(candidate => candidate == typeof(EquipmentInspectorSource));
                    Assert.That(CustomEquipmentConfigDataClassGui.BindType(data, script), Is.True);
                    Assert.That(data.equipmentClassGuid, Is.Not.Empty);
                }
                Assert.That(EditorUtility.IsDirty(data), Is.False);
                typeof(ConfigsWindow).GetMethod("OnInspectorUpdate", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(window, null);
                yield return null;
                Assert.That(root.Q<ListView>("gameplay-entries").selectedIndex, Is.Zero);
                if (type == EquipmentType.Asset)
                {
                    Assert.That(root.Q<TextField>("domain-projectName").value, Is.EqualTo("inventory"));
                    var path = root.Q<TextField>("domain-assetName");
                    Assert.That(path.value, Is.EqualTo("weapons/sword"));
                    path.value = "weapons/axe";
                    target.Update();
                    using var address = target.FindProperty(nameof(data.assetName));
                    Assert.That(address.stringValue, Is.EqualTo("weapons/axe"));
                }
                else
                {
                    var picker = root.Q<Button>("domain-equipmentClassFullName");
                    Assert.That(picker.text, Is.EqualTo(nameof(EquipmentInspectorSource)));
                    Assert.That(picker.tooltip, Is.EqualTo(data.equipmentClassFullName));
                    var actions = picker.parent.Query<Button>().ToList();
                    Assert.That(actions.Single(button => button.text == "打开").enabledInHierarchy, Is.True);
                    var locate = actions.Single(button => button.text == "定位");
                    Assert.That(locate.enabledInHierarchy, Is.True);
                    Assert.That(locate.tooltip, Does.Contain(AssetDatabase.GUIDToAssetPath(data.equipmentClassGuid)));
                }
                Assert.That(EditorUtility.IsDirty(data), Is.False);
            }
            finally
            {
                window.Close();
                UnityEngine.Object.DestroyImmediate(inspector);
            }
        }

        [UnityTest, Category("YL.Window")]
        public IEnumerator SavedSourceChangesPreserveAnActiveAddressDraft()
        {
            int id = EquipmentsConfigController.CreateEquipmentConfigData(typeof(EquipmentConfigData), _root);
            var data = _root.GetEquipmentConfigData(id);
            data.equipmentType = EquipmentType.Asset;
            data.projectName = "old";
            data.assetName = "weapons/axe";
            EquipmentConfigDataInspector.SaveEditedEntry(data);
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                SetInitialTable(window);
                window.ShowUtility();
                window.position = new Rect(80, 80, 900, 600);
                window.Focus();
                yield return null;
                window.SetSelection(id);
                yield return null;
                var root = window.rootVisualElement;
                var project = root.Q<TextField>("domain-projectName");
                project.Focus();
                project.SelectAll();
                window.SendEvent(new Event { type = EventType.KeyDown, character = 'B' });
                window.SendEvent(new Event { type = EventType.KeyUp, character = 'B' });
                Assert.That(project.text, Is.EqualTo("B"));
                Assert.That(data.projectName, Is.EqualTo("old"));

                EditExternally(nameof(data.assetName), "weapons/sword");
                Assert.That(root.Q<TextField>("domain-projectName"), Is.SameAs(project));
                Assert.That(project.text, Is.EqualTo("B"));
                Assert.That(data.projectName, Is.EqualTo("old"));
                EditExternally(nameof(data.projectName), "inventory");
                Assert.That(root.Q<TextField>("domain-projectName"), Is.SameAs(project));
                Assert.That(project.text, Is.EqualTo("B"));
                var issue = root.Q<Label>("domain-projectName-error");
                Assert.That(issue.text, Is.Not.Empty);
                Assert.That(issue.style.display.value, Is.Not.EqualTo(DisplayStyle.None));
                window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
                window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Return });
                yield return null;
                Assert.That(data.projectName, Is.EqualTo("inventory"));
                Assert.That(data.assetName, Is.EqualTo("weapons/sword"));
                Assert.That(EditorUtility.IsDirty(data), Is.False);
            }
            finally
            {
                window.Close();
            }

            void EditExternally(string name, string value)
            {
                using var external = new SerializedObject(data);
                using var field = external.FindProperty(name);
                field.stringValue = value;
                Assert.That(external.ApplyModifiedProperties(), Is.True);
                EquipmentConfigDataInspector.SaveEditedEntry(data);
                typeof(ConfigsWindow).GetMethod("OnInspectorUpdate", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(window, null);
            }
        }

        [UnityTest]
        public IEnumerator SameObjectMetadataChangesRefreshTreeLabelsAndSearch()
        {
            var id = (int)Call("CreateEquipmentConfigData", typeof(EquipmentConfigData), _root);
            var row = _root.GetEquipmentConfigData(id);
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                window.position = new Rect(80, 80, 900, 600);
                SetInitialTable(window);
                window.ShowUtility();
                Assert.That(window.titleContent.text, Is.EqualTo("YL 装备配置"));
                yield return null;
                var ui = window.rootVisualElement;
                var list = ui.Q<ListView>("gameplay-entries");
                row.equipmentName = "UpdatedEquipmentMetadata";
                window.SendEvent(new Event { type = EventType.Repaint });
                typeof(ConfigsWindow).GetMethod("OnInspectorUpdate", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(window, null);
                yield return null;
                var labels = list.Query<Label>(className: "gameplay-row-name").ToList();
                Assert.That(labels.Any(label => label.text == row.equipmentName), Is.True);

                window.SetSelection(id);
                var search = ui.Q<ToolbarSearchField>("gameplay-search");
                search.value = "UpdatedEquipmentMetadata";
                Assert.That(list.itemsSource, Has.Count.EqualTo(1));
                var field = ui.Q<TextField>("domain-equipmentName");
                field.Focus();
                yield return null;
                field.value = "铁甲";
                Assert.That(search.value, Is.Empty);
                Assert.That(list.selectedIndex, Is.Zero);
                Assert.That(ui.Q<TextField>("domain-equipmentName"), Is.SameAs(field));
                var focused = ui.focusController.focusedElement as VisualElement;
                Assert.That(focused == field || field.Contains(focused), Is.True);
                Assert.That(row.equipmentName, Is.EqualTo("铁甲"));
                Assert.That(EditorUtility.IsDirty(row), Is.False);
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator RenamingFilteredEquipmentKeepsTheActiveFieldAndExcludesHiddenSelections()
        {
            EquipmentsConfigController.CreateEquipmentConfigData(typeof(EquipmentConfigData), _root);
            EquipmentsConfigController.CreateEquipmentConfigData(typeof(EquipmentConfigData), _root);
            var hidden = _root.Equipments[0];
            var active = _root.Equipments[1];
            hidden.equipmentName = "铁甲";
            active.equipmentName = "长剑";
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                SetInitialTable(window);
                window.ShowUtility();
                window.position = new Rect(80, 80, 900, 600);
                window.Focus();
                yield return null;
                var ui = window.rootVisualElement;
                var list = ui.Q<ListView>("gameplay-entries");
                var search = ui.Q<ToolbarSearchField>("gameplay-search");
                list.SetSelection(new[] { 0, 1 });
                search.value = "长剑";
                Assert.That(list.itemsSource, Is.EqualTo(new[] { 1 }));
                search.value = "";
                Assert.That(list.selectedIndices, Is.EqualTo(new[] { 0, 1 }));

                search.value = "长剑";
                // 多选占位页刚切回单条详情。先验证真实输入焦点，再检查改名时能否保留。
                var field = ui.Q<TextField>("domain-equipmentName");
                double deadline = EditorApplication.timeSinceStartup + 5;
                while (!(field.worldBound.height > 0) && EditorApplication.timeSinceStartup < deadline)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(field.worldBound.height, Is.GreaterThan(0));
                field.Focus();
                yield return null;
                var before = ui.focusController.focusedElement as VisualElement;
                Assert.That(before == field || field.Contains(before), Is.True, "改名前装备名称输入框应已获得焦点。");
                field.value = "短";
                Assert.That(search.value, Is.Empty);
                Assert.That(list.selectedIndices, Is.EqualTo(new[] { 1 }));
                Assert.That(ui.Q<TextField>("domain-equipmentName"), Is.SameAs(field));
                var focused = ui.focusController.focusedElement as VisualElement;
                Assert.That(focused == field || field.Contains(focused), Is.True);
                field.value = "短剑";
                Assert.That(active.equipmentName, Is.EqualTo("短剑"));
                Assert.That(hidden.equipmentName, Is.EqualTo("铁甲"));
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator BrowsingAndFilteringDoNotPublishPendingEquipmentChanges()
        {
            int id = EquipmentsConfigController.CreateEquipmentConfigData(typeof(EquipmentDerivedData), _root);
            var entry = (EquipmentDerivedData)_root.GetEquipmentConfigData(id);
            string path = global::YLFramework.Testing.PackageTestPaths.Physical(AssetDatabase.GetAssetPath(entry));
            var saved = File.ReadAllBytes(path);
            entry.bonus = 99;
            entry.equipmentType = EquipmentType.Script;
            entry.equipmentClassFullName = "Legacy.PendingType";
            EditorUtility.SetDirty(entry);
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                SetInitialTable(window);
                window.ShowUtility();
                yield return null;
                window.SetSelection(id);
                yield return null;
                var ui = window.rootVisualElement;
                Assert.That(ui.Q("domain-bonus"), Is.Not.Null);
                var search = ui.Q<ToolbarSearchField>("gameplay-search");
                search.value = "无匹配";
                yield return null;
                Assert.That(ui.Q("domain-bonus"), Is.Null);
                search.value = "";
                yield return null;
                Assert.That(ui.Q("domain-bonus"), Is.Not.Null);
                Assert.That(entry.equipmentClassFullName, Is.EqualTo("Legacy.PendingType"));
                Assert.That(entry.bonus, Is.EqualTo(99));
                Assert.That(EditorUtility.IsDirty(entry), Is.True);
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(saved));

                // 真正编辑派生字段时仍须沿用装备的单资产保存规则。
                var bonus = ui.Q("domain-bonus").Q<IntegerField>();
                bonus.Focus();
                yield return null;
                bonus.value = 112;
                yield return null;
                Assert.That(entry.bonus, Is.EqualTo(112));
                Assert.That(EditorUtility.IsDirty(entry), Is.False);
                Assert.That(File.ReadAllBytes(path), Is.Not.EqualTo(saved));
            }
            finally
            {
                window.Close();
            }
        }

        [Test]
        public void RemovingOneRepeatedSlotPreservesTheOtherReferenceAndTheFile()
        {
            int first = (int)Call("CreateEquipmentConfigData", typeof(EquipmentConfigData), _root);
            int second = (int)Call("CreateEquipmentConfigData", typeof(EquipmentConfigData), _root);
            var repeated = _root.GetEquipmentConfigData(first);
            var other = _root.GetEquipmentConfigData(second);
            string path = AssetDatabase.GetAssetPath(repeated);
            _root.Equipments.Add(repeated);
            EditorUtility.SetDirty(_root);
            AssetDatabase.SaveAssetIfDirty(_root);
            Undo.IncrementCurrentGroup();
            ConfigsWindow.RemoveSlots(_root, new[] { 2 });
            Undo.FlushUndoRecordObjects();
            Assert.That(_root.Equipments, Is.EqualTo(new[] { repeated, other }));
            Assert.That(AssetDatabase.LoadMainAssetAtPath(path), Is.SameAs(repeated));
            Undo.PerformUndo();
            Assert.That(_root.Equipments, Is.EqualTo(new[] { repeated, other, repeated }));
            Assert.That(AssetDatabase.LoadMainAssetAtPath(path), Is.SameAs(repeated));
        }
    }
}
