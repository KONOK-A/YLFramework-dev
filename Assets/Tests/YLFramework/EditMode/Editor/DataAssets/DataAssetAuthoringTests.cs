using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.DataAssets;
using YLFramework.Editor.Common;
using Object = UnityEngine.Object;
using YLFramework.Editor.DataAssets;

namespace YLFramework.Tests.DataAssets
{
    public class DataAssetAuthoringTests
    {
        private string _folder;
        private string _childFolder;
        private ScriptableObjectConfigs _root;
        private string[] _absentParents = Array.Empty<string>();

        [Test]
        public void DataAssetsHasItsOwnRuntimeAndEditorWithoutReverseMainOrExcelDependencies()
        {
            var runtime = typeof(ScriptableObjectConfigs).Assembly;
            var editor = typeof(ScriptableObjectConfigsController).Assembly;
            Assert.That(runtime.GetName().Name, Is.EqualTo("YLFramework.DataAssets"));
            Assert.That(editor.GetName().Name, Is.EqualTo("YLFramework.DataAssets.Editor"));
            Assert.That(typeof(global::YLFramework.Resource.ResourceSystem).Assembly.GetType(typeof(ScriptableObjectConfigs).FullName), Is.Null);
            Assert.That(typeof(global::YLFramework.Editor.Core.CreateModuleCommand).Assembly.GetType(typeof(ScriptableObjectConfigsController).FullName), Is.Null);
            Assert.That(runtime.GetReferencedAssemblies().Select(reference => reference.Name), Does.Not.Contain("YLFramework.Excel.Editor"));
            Assert.That(editor.GetReferencedAssemblies().Select(reference => reference.Name), Does.Not.Contain("YLFramework.Excel.Editor").And.Not.Contain("MiniExcel"));
        }

        [TestCase("5e54610ded7e2994aaa66cefe28b02ce", "Runtime/Systems/DataAssets/ScriptableObjectConfigs.cs")]
        [TestCase("a1743beab98e80e47b2c8b4917852add", "Runtime/Systems/DataAssets/ScriptableObjectData.cs")]
        [TestCase("20a3d0268ac5c82468c0535097f0aaa6", "Editor/Systems/DataAssets/ScriptableObjectConfigsController.cs")]
        public void MovedDataAssetsKeepTheirOriginalScriptGuids(string guid, string relative)
        {
            Assert.That(AssetDatabase.GUIDToAssetPath(guid), Is.EqualTo("Packages/com.kano.ylframework.data-assets/" + relative));
        }

        [TestCase(typeof(ScriptableObjectConfigs), "typeScriptGuid", "type_script_guid")]
        [TestCase(typeof(ScriptableObjectData), "configName", "config_name")]
        [TestCase(typeof(ScriptableObjectData), "description", "des")]
        public void CurrentUnityFieldsHaveNoRetiredReaderWhileWorkbookColumnsRemainExplicit(Type type, string name, string column)
        {
            var field = type.GetField(name);
            Assert.That(field, Is.Not.Null);
            Assert.That(field.GetCustomAttributes(typeof(UnityEngine.Serialization.FormerlySerializedAsAttribute), false), Is.Empty);
            var attribute = (global::YLFramework.Excel.ExcelColumnNameAttribute)Attribute.GetCustomAttribute(field,
                typeof(global::YLFramework.Excel.ExcelColumnNameAttribute));
            Assert.That(attribute, Is.Not.Null);
            Assert.That(attribute.Name, Is.EqualTo(column));
        }

        [SetUp]
        public void SetUp()
        {
            CaptureAbsentParents("Assets/YLFrameworkData/DataAssets", "Assets/YLFrameworkData");
            _folder = "Assets/__YLDataAssets_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", _folder.Substring("Assets/".Length));
            _root = ScriptableObject.CreateInstance<ScriptableObjectConfigs>();
            AssetDatabase.CreateAsset(_root, _folder + "/Items.asset");
            _childFolder = ScriptableObjectConfigsController.GetDataPath(_root);
        }

        [TearDown]
        public void TearDown()
        {
            if (_root)
            {
                foreach (var item in _root.configs)
                {
                    if (item)
                    {
                        Undo.ClearUndo(item);
                    }
                }

                Undo.ClearUndo(_root);
            }
            if (TestContext.CurrentContext.Result.Outcome.Status == NUnit.Framework.Interfaces.TestStatus.Failed)
            {
                Console.WriteLine("Preserved failed DataAssets fixture: " + _folder + " | " + _childFolder);
                return;
            }
            AssetDatabase.DeleteAsset(_folder);
            if (AssetDatabase.IsValidFolder(_childFolder))
            {
                AssetDatabase.DeleteAsset(_childFolder);
            }

            foreach (var path in _absentParents)
            {
                if (Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)) && Directory.GetFileSystemEntries(global::YLFramework.Testing.PackageTestPaths.Physical(path)).Length == 0)
                {
                    Assert.That(AssetDatabase.DeleteAsset(path), Is.True, path);
                }
            }
        }

        private void CaptureAbsentParents(params string[] paths) => _absentParents = paths
            .Where(path => !Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)) && !File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)) && !File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta"))).ToArray();

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [Category("YL.Test.ParentCleanup")]
        public void TearDownRemovesOnlyNewEmptyParentDirectories(bool existedBefore, bool containsForeignFile)
        {
            var scope = "Assets/__YLParentCleanup_" + Guid.NewGuid().ToString("N");
            var parents = new[] { scope + "/Parent/Leaf", scope + "/Parent" };
            var originalParents = _absentParents;
            var passed = false;
            Assert.That(AssetDatabase.CreateFolder("Assets", Path.GetFileName(scope)), Is.Not.Empty);
            void CreateParents()
            {
                AssetDatabase.CreateFolder(scope, "Parent");
                AssetDatabase.CreateFolder(parents[1], "Leaf");
            }

            try
            {
                if (existedBefore)
                {
                    CreateParents();
                }

                CaptureAbsentParents(parents);
                if (!existedBefore)
                {
                    CreateParents();
                }

                var guids = parents.Select(AssetDatabase.AssetPathToGUID).ToArray();
                var metadata = parents.Select(path => File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta"))).ToArray();
                var foreignFile = parents[0] + "/Keep.txt";
                if (containsForeignFile)
                {
                    File.WriteAllText(global::YLFramework.Testing.PackageTestPaths.Physical(foreignFile), "preserve foreign content");
                    AssetDatabase.ImportAsset(foreignFile, ImportAssetOptions.ForceSynchronousImport);
                }

                TearDown();
                var shouldRemain = existedBefore || containsForeignFile;
                for (var index = 0; index < parents.Length; index++)
                {
                    var path = parents[index];
                    Assert.That(Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)), Is.EqualTo(shouldRemain), path);
                    Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta")), Is.EqualTo(shouldRemain), path + ".meta");
                    if (shouldRemain)
                    {
                        Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guids[index]));
                        CollectionAssert.AreEqual(metadata[index], File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta")));
                    }
                }

                if (containsForeignFile)
                {
                    Assert.That(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(foreignFile)), Is.EqualTo("preserve foreign content"));
                }

                passed = true;
            }
            finally
            {
                _absentParents = originalParents;
                if (passed)
                {
                    AssetDatabase.DeleteAsset(scope);
                }
                else
                {
                    Console.WriteLine("Preserved failed parent cleanup fixture: " + scope);
                }
            }
        }

        [Test]
        public void EmptyRangeMissingSlotsAndSameCountIdMutationDoNotUseStaleCache()
        {
            Assert.That(_root.MinId, Is.Zero);
            Assert.That(_root.MaxId, Is.Zero);
            var item = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            Assert.That(_root.GetScriptableObjectData(1), Is.SameAs(item));
            item.id = 17;
            Assert.That(_root.GetScriptableObjectData(1), Is.Null);
            Assert.That(_root.GetScriptableObjectData(17), Is.SameAs(item));
            Assert.That(_root.MinId, Is.EqualTo(17));
            _root.configs[0] = null;
            Assert.That(_root.TryGetIdRange(out _, out _), Is.False);
        }

        [Test]
        public void DuplicateFailureCannotPublishPartialCacheAndRepairRestoresQueries()
        {
            var first = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var second = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            second.id = first.id;
            Assert.Throws<InvalidOperationException>(() => _root.GetScriptableObjectData(first.id));
            Assert.Throws<InvalidOperationException>(() => _root.GetScriptableObjectData(first.id));
            second.id = 8;
            Assert.That(_root.GetScriptableObjectData(8), Is.SameAs(second));
            Assert.That(_root.MaxId, Is.EqualTo(8));
        }

        [Test]
        public void IndexPublishesAllOrNothing()
        {
            var first = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var second = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var last = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            first.id = 9;
            second.id = 9;
            last.id = 10;
            Assert.That(() => _root.GetScriptableObjectData(500), Throws.InvalidOperationException.With.Message.Contains("9"));
            Assert.That(() => _root.GetScriptableObjectData(10), Throws.InvalidOperationException.With.Message.Contains("9"));
            second.id = 11;
            Assert.That(_root.GetScriptableObjectData(10), Is.SameAs(last));
        }

        [Test]
        public void SameCountAndSameIdReferenceReplacementReturnsCurrentObject()
        {
            var first = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var second = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            _root.configs.RemoveAt(1);
            Assert.That(_root.GetScriptableObjectData(1), Is.SameAs(first));
            second.id = 1;
            _root.configs[0] = second;
            Assert.That(_root.GetScriptableObjectData(1), Is.SameAs(second));
        }

        [TestCase(0, "", "", Category = "YL.Contract.DataAssets.ZeroAndEmpty")]
        [TestCase(17, "current-data-name", "current-data-description")]
        public void CurrentDataRootAndRowColdReadKeepsExplicitValuesListsParentAndScriptBindings(int id, string name, string description)
        {
            string rootPath = AssetDatabase.GetAssetPath(_root);
            _root.name = "CurrentDataRoot";
            ScriptableObjectConfigsController.SetDataType(_root,
                AssetDatabase.LoadAssetAtPath<MonoScript>("Packages/com.kano.ylframework.data-assets/Runtime/Systems/DataAssets/ScriptableObjectData.cs"));
            var data = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            data.id = id;
            data.configName = name;
            data.description = description;
            data.icon.projectName = "current-icons";
            data.icon.iconName = "icons/current";
            EditorUtility.SetDirty(data);
            EditorUtility.SetDirty(_root);
            ScriptableObjectConfigsController.Save(_root);
            string rowPath = AssetDatabase.GetAssetPath(data);
            string rootGuid = AssetDatabase.AssetPathToGUID(rootPath), rowGuid = AssetDatabase.AssetPathToGUID(rowPath);
            Resources.UnloadAsset(data);
            Resources.UnloadAsset(_root);
            _root = AssetDatabase.LoadAssetAtPath<ScriptableObjectConfigs>(rootPath);
            data = AssetDatabase.LoadAssetAtPath<ScriptableObjectData>(rowPath);
            Assert.That(_root, Is.Not.Null);
            Assert.That(data, Is.Not.Null);
            Assert.That(AssetDatabase.AssetPathToGUID(rootPath), Is.EqualTo(rootGuid));
            Assert.That(AssetDatabase.AssetPathToGUID(rowPath), Is.EqualTo(rowGuid));
            Assert.That(_root.GetType(), Is.EqualTo(typeof(ScriptableObjectConfigs)));
            Assert.That(data.GetType(), Is.EqualTo(typeof(ScriptableObjectData)));
            Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(_root))), Is.EqualTo("5e54610ded7e2994aaa66cefe28b02ce"));
            Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(data))), Is.EqualTo("a1743beab98e80e47b2c8b4917852add"));
            Assert.That(_root.typeScriptGuid, Is.EqualTo("a1743beab98e80e47b2c8b4917852add"));
            Assert.That(_root.GetDataType(), Is.EqualTo(typeof(ScriptableObjectData)));
            Assert.That(_root.configs.Single(), Is.SameAs(data));
            Assert.That(data.parent, Is.SameAs(_root));
            Assert.That(data.id, Is.EqualTo(id));
            Assert.That(data.configName, Is.EqualTo(name));
            Assert.That(data.description, Is.EqualTo(description));
            Assert.That(data.icon.projectName, Is.EqualTo("current-icons"));
            Assert.That(data.icon.iconName, Is.EqualTo("icons/current"));
            Assert.That(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(rowPath)), Does.Not.Contain("config_name:").And.Not.Contain("des:"));
            Assert.That(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(rootPath)), Does.Contain("typeScriptGuid:").And.Not.Contain("type_script_guid:"));
        }

        [Test]
        public void CreateCopyAndSaveReopenPreserveConcreteDataParentAndTypeGuid()
        {
            var temporary = ScriptableObject.CreateInstance<DataAssetTestData>();
            var script = MonoScript.FromScriptableObject(temporary);
            Object.DestroyImmediate(temporary);
            ScriptableObjectConfigsController.SetDataType(_root, script);
            var guid = _root.typeScriptGuid;
            var first = (DataAssetTestData)ScriptableObjectConfigsController.CreateData(typeof(DataAssetTestData), _root);
            first.amount = 23;
            first.configName = "Potion";
            first.icon.projectName = "items";
            first.icon.iconName = "icons/potion";
            var copy = (DataAssetTestData)ScriptableObjectConfigsController.CopyData(_root, first);
            Assert.That(copy.amount, Is.EqualTo(23));
            Assert.That(copy.id, Is.EqualTo(2));
            Assert.That(copy.configName, Is.EqualTo("Potion (1)"));
            Assert.That(copy.parent, Is.SameAs(_root));
            Assert.That(_root.GetScriptableObjectData("Potion (1)"), Is.SameAs(copy));
            Assert.That(_root.GetIcon(copy.id).TryGetAddress(out var address), Is.True);
            Assert.That(address.ToString(), Is.EqualTo("items:icons/potion"));
            ScriptableObjectConfigsController.Save(_root);
            AssetDatabase.ImportAsset(_folder + "/Items.asset", ImportAssetOptions.ForceUpdate);
            var reopened = AssetDatabase.LoadAssetAtPath<ScriptableObjectConfigs>(_folder + "/Items.asset");
            Assert.That(reopened.typeScriptGuid, Is.EqualTo(guid));
            Assert.That(reopened.GetDataType(), Is.EqualTo(typeof(DataAssetTestData)));
            Assert.That(((DataAssetTestData)reopened.GetScriptableObjectData(2)).amount, Is.EqualTo(23));
            Assert.That(reopened.GetScriptableObjectData(2).parent, Is.SameAs(reopened));
            Assert.Throws<ArgumentException>(() => ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), reopened));
        }

        [Test]
        public void SavingCurrentDataDoesNotFlushAnUnrelatedDirtyAssetOrReplaceUnknownFiles()
        {
            string materialPath = _folder + "/Unrelated.mat";
            var material = new Material(Shader.Find("Sprites/Default")) { color = Color.blue };
            AssetDatabase.CreateAsset(material, materialPath);
            byte[] materialBytes = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(materialPath));
            byte[] materialMeta = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(materialPath + ".meta"));
            string unknownPath = _folder + "/Keep.txt";
            File.WriteAllText(global::YLFramework.Testing.PackageTestPaths.Physical(unknownPath), "preserve unknown author content");
            AssetDatabase.ImportAsset(unknownPath, ImportAssetOptions.ForceSynchronousImport);
            byte[] unknownBytes = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(unknownPath));
            byte[] unknownMeta = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(unknownPath + ".meta"));
            material.color = Color.red;
            EditorUtility.SetDirty(material);
            var row = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            row.configName = "saved current data";
            EditorUtility.SetDirty(row);
            ScriptableObjectConfigsController.Save(_root);
            Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(materialPath)), Is.EqualTo(materialBytes));
            Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(materialPath + ".meta")), Is.EqualTo(materialMeta));
            Assert.That(EditorUtility.IsDirty(material), Is.True);
            Assert.That(material.color, Is.EqualTo(Color.red));
            Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(unknownPath)), Is.EqualTo(unknownBytes));
            Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(unknownPath + ".meta")), Is.EqualTo(unknownMeta));
            string rowPath = AssetDatabase.GetAssetPath(row);
            AssetDatabase.ImportAsset(rowPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            Assert.That(AssetDatabase.LoadAssetAtPath<ScriptableObjectData>(rowPath).configName, Is.EqualTo("saved current data"));
        }

        [Test]
        public void InvalidTypeBindingIsReportedRatherThanDowngradedToBaseData()
        {
            _root.typeScriptGuid = "ffffffffffffffffffffffffffffffff";
            Assert.That(ScriptableObjectConfigsController.Validate(_root).Any(x => x.Message.Contains("typeScriptGuid")), Is.True);
            Assert.Throws<InvalidOperationException>(() => ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root));
        }

        [Test]
        public void RenameRejectsDuplicateBeforeMutationAndSupportsUndo()
        {
            var first = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var second = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            Assert.Throws<InvalidOperationException>(() => ScriptableObjectConfigsController.RenameData(_root, second, first.id, "bad"));
            Assert.That(second.id, Is.EqualTo(2));
            ScriptableObjectConfigsController.RenameData(_root, second, 9, "Elixir");
            Assert.That(_root.GetName(9), Is.EqualTo("Elixir"));
            Undo.PerformUndo();
            Assert.That(_root.GetScriptableObjectData(9), Is.Null);
            Assert.That(_root.GetScriptableObjectData(2), Is.SameAs(second));
        }

        [Test]
        public void StableSortPreservesMissingSlotsDuplicateReferencesAndUndo()
        {
            var first = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var second = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            _root.configs = new System.Collections.Generic.List<ScriptableObjectData> { second, null, first, first };
            ScriptableObjectConfigsController.Sort(_root, DataAssetSort.Id, true);
            Assert.That(_root.configs, Is.EqualTo(new[] { first, first, second, null }));
            Undo.PerformUndo();
            Assert.That(_root.configs, Is.EqualTo(new[] { second, null, first, first }));
        }

        [Test]
        public void DeleteCancelAndForeignReferencesDoNotDeleteAnyAsset()
        {
            var owned = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var external = ScriptableObject.CreateInstance<ScriptableObjectData>();
            AssetDatabase.CreateAsset(external, _folder + "/External.asset");
            _root.configs.Add(external);
            Assert.That(ScriptableObjectConfigsController.DeleteData(_root, owned, false), Is.False);
            Assert.Throws<InvalidOperationException>(() => ScriptableObjectConfigsController.DeleteData(_root, external, true));
            Assert.That(AssetDatabase.LoadAssetAtPath<ScriptableObjectData>(_folder + "/External.asset"), Is.SameAs(external));
            Assert.That(_root.configs.Count, Is.EqualTo(2));
            ScriptableObjectConfigsController.RemoveReference(_root, 1, external);
            Assert.That(_root.configs.Count, Is.EqualTo(1));
            Undo.PerformUndo();
            Assert.That(_root.configs[1], Is.SameAs(external));
        }

        [Test]
        public void DeleteOwnedChildAndRootNeverCascadeIntoExternalAssets()
        {
            var item = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var path = AssetDatabase.GetAssetPath(item);
            Assert.That(ScriptableObjectConfigsController.DeleteData(_root, item, true), Is.True);
            Assert.That(_root, Is.Not.Null);
            Assert.That(_root.configs, Is.Empty);
            Assert.That(AssetDatabase.LoadAssetAtPath<ScriptableObjectData>(path), Is.Null);
            var external = ScriptableObject.CreateInstance<ScriptableObjectData>();
            AssetDatabase.CreateAsset(external, _folder + "/External.asset");
            _root.configs.Add(external);
            Assert.That(ScriptableObjectConfigsController.DeleteRoot(_root, false), Is.False);
            Assert.That(ScriptableObjectConfigsController.DeleteRoot(_root, true), Is.True);
            Assert.That(AssetDatabase.LoadAssetAtPath<ScriptableObjectData>(_folder + "/External.asset"), Is.SameAs(external));
        }

        [Test]
        public void SubAssetDeletionOnlyDestroysChildAndCanUndo()
        {
            var child = ScriptableObject.CreateInstance<ScriptableObjectData>();
            child.parent = _root;
            child.id = 5;
            AssetDatabase.AddObjectToAsset(child, _root);
            _root.configs.Add(child);
            Assert.That(ScriptableObjectConfigsController.IsOwned(_root, child), Is.True, "Immediate sub-assets must be editable before their first save.");
            Assert.That(ScriptableObjectConfigsController.DeleteData(_root, child, true), Is.True);
            Assert.That(AssetDatabase.LoadAssetAtPath<ScriptableObjectConfigs>(_folder + "/Items.asset"), Is.SameAs(_root));
            Undo.PerformUndo();
            Assert.That(_root.configs.Count, Is.EqualTo(1));
            Assert.That(_root.configs[0] && _root.configs[0].id == 5, Is.True);
        }

        [Test]
        public void DiagnosticsLocateMissingAndDuplicateAndDisappearAfterRepair()
        {
            var first = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var second = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            second.id = first.id;
            _root.configs.Add(null);
            var errors = ScriptableObjectConfigsController.Validate(_root);
            Assert.That(errors.Any(x => x.Row == 1 && x.Asset == second && x.Message.Contains("重复")), Is.True);
            Assert.That(errors.Any(x => x.Row == 2 && x.Message.Contains("缺少条目引用")), Is.True);
            second.id = 8;
            ScriptableObjectConfigsController.RemoveReference(_root, 2, null);
            Assert.That(ScriptableObjectConfigsController.Validate(_root), Is.Empty);
        }

        [Test]
        public void MissingAssetDiagnosticKeepsPublicAssetNullForDestroyedReference()
        {
            var missing = ScriptableObject.CreateInstance<ScriptableObjectData>();
            _root.configs.Add(missing);
            Object.DestroyImmediate(missing);
            Assert.That(missing == null, Is.True);
            Assert.That(ReferenceEquals(_root.configs[0], missing), Is.True);

            var issue = ScriptableObjectConfigsController.Validate(_root).Single();
            Assert.That(issue.Row, Is.Zero);
            Assert.That(ReferenceEquals(issue.Asset, null), Is.True);
            using var tree = new ScriptableObjectListTree(_root, new TreeViewState());
            var expected = tree.GetData(issue.Row + 1);
            Assert.That(ReferenceEquals(expected, missing), Is.True);
            ScriptableObjectConfigsController.RemoveReference(_root, issue.Row, expected);
            Assert.That(_root.configs, Is.Empty);
        }

        [TestCase(DataAssetSort.Id, false)]
        [TestCase(DataAssetSort.Name, true)]
        public void FilteredRowsFollowTheSortedSlotOrder(DataAssetSort field, bool ascending)
        {
            var first = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var second = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            first.id = 2;
            first.configName = "Shared Zeta";
            second.id = 10;
            second.configName = "Shared Alpha";
            using var tree = new ScriptableObjectListTree(_root, new TreeViewState());
            tree.searchString = "Shared";

            ScriptableObjectConfigsController.Sort(_root, field, ascending);
            tree.RefreshKeepingSelection();

            Assert.That(_root.configs, Is.EqualTo(new[] { second, first }));
            Assert.That(tree.GetRows().Select(row => tree.GetData(row.id)), Is.EqualTo(new[] { second, first }));
        }

        [Test]
        public void DuplicateBusinessIdsAndMissingRowsKeepDistinctSelectableTreeRows()
        {
            var first = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var second = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            second.id = first.id;
            _root.configs.Add(null);
            using var tree = new ScriptableObjectListTree(_root, new TreeViewState());
            Assert.That(tree.GetRows().Select(row => row.id), Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(tree.GetData(1), Is.SameAs(first));
            Assert.That(tree.GetData(2), Is.SameAs(second));
            Assert.That(tree.GetData(3), Is.Null);
        }

        [Test]
        public void RefreshAfterAnotherWindowReordersKeepsSelectionOnActualObject()
        {
            var first = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var second = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            using var tree = new ScriptableObjectListTree(_root, new TreeViewState());
            tree.SetSelection(new[] { 2 });
            ScriptableObjectData selected = null;
            tree.Selected = value => selected = value;
            _root.configs = new System.Collections.Generic.List<ScriptableObjectData> { second, first };
            tree.RefreshKeepingSelection();
            Assert.That(tree.GetSelection(), Is.EqualTo(new[] { 1 }));
            Assert.That(selected, Is.SameAs(second));
        }

        [Test]
        public void IconFieldKeepsTheMainAssetSeparateFromBorrowedImages()
        {
            var field = new YLEditorForm.IconField("preview");
            var locate = field.Q<Button>("preview");
            var image = locate.Q<Image>();
            const string Address = "Icons/Inventory/Equipment/Ranger/Bow.png";
            field.Bind("ui", Address, new EditorAssetTool.IconPreview(_root, null));
            Assert.That(locate.userData, Is.SameAs(_root));
            Assert.That(locate.enabledSelf, Is.True);
            Assert.That(image.ClassListContains("yl-icon-image-off"), Is.True);
            Assert.That(field.text, Does.EndWith("Ranger/Bow.png"));
            Assert.That(field.tooltip, Is.EqualTo("ui/" + Address));

            var borrowed = Texture2D.whiteTexture;
            field.Bind("ui", Address, new EditorAssetTool.IconPreview(_root, borrowed));
            Assert.That(image.image, Is.SameAs(borrowed));
            Assert.That(locate.userData, Is.SameAs(_root));
            Assert.That(image.ClassListContains("yl-icon-image-off"), Is.False);
            field.Bind("ui", null, EditorAssetTool.GetIconPreview("ui", null));
            Assert.That(field.text, Does.Contain("地址不完整"));
            Assert.That(field.Q<Label>("preview-issue").text, Does.Contain("请补全"));
            Assert.That(locate.enabledSelf, Is.False);
            Assert.That(image.image, Is.Null);
            field.Bind("", "", default);
            Assert.That(field.text, Does.Contain("未配置"));
            Assert.That(locate.userData, Is.Null);
            Assert.That(locate.enabledSelf, Is.False);
            Assert.That(image.ClassListContains("yl-icon-triangle-alert"), Is.False);
            Assert.That(field.Q<Label>("preview-issue").text, Is.Empty);

            var removed = ScriptableObject.CreateInstance<ScriptableObjectConfigs>();
            string path = _folder + "/Removed.asset";
            AssetDatabase.CreateAsset(removed, path);
            var oldPreview = new EditorAssetTool.IconPreview(removed, borrowed);
            Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
            field.Bind("ui", Address, oldPreview);
            Assert.That(locate.enabledSelf, Is.False);
            Assert.That(locate.userData, Is.Null);
            Assert.That(image.image, Is.Null);
        }

        [UnityTest, Category("YL.Window")]
        public IEnumerator DeletedIconTargetChangesTheWholePreviewToAWarningOnClick()
        {
            const string Address = "Icons/Equipment/Ranger/Bow.png";
            var entry = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            entry.icon = new IconInfo { projectName = "ui", iconName = Address };
            string path = _folder + "/Preview.asset";
            var asset = ScriptableObject.CreateInstance<ScriptableObjectConfigs>();
            AssetDatabase.CreateAsset(asset, path);
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            var previous = EditorAssetTool.PreviewResolver;
            Foldout field;
            try
            {
                EditorAssetTool.PreviewResolver = (_, _) => asset;
                window.SetCurrentConfigs(_root);
                window.ShowUtility();
                window.position = new Rect(80, 80, 920, 600);
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q<ListView>("data-entries")?.itemsSource?.Count == 1);
                root.Q<ListView>("data-entries").SetSelection(0);
                yield return WaitFor(() => ReferenceEquals(root.Q<Button>("data-preview")?.userData, asset));
                var locate = root.Q<Button>("data-preview");
                field = locate.GetFirstAncestorOfType<Foldout>();
                field.value = true;
                yield return WaitFor(() => locate.worldBound.height > 0 && root.panel.Pick(locate.worldBound.center) == locate);
                Assert.That(locate.enabledInHierarchy, Is.True);
                int clicks = 0;
                locate.clicked += () => clicks++;

                // 模拟列表下一轮刷新前资产已被移除，点击时必须再次检查定位目标。
                Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                Assert.That(locate.enabledInHierarchy, Is.True);
                foreach (var type in new[] { EventType.MouseDown, EventType.MouseUp })
                {
                    window.SendEvent(new Event
                    {
                        type = type,
                        button = 0,
                        clickCount = 1,
                        mousePosition = locate.worldBound.center
                    });
                }
                Assert.That(clicks, Is.EqualTo(1));
                Assert.That(locate.enabledSelf, Is.False);
                Assert.That(locate.userData, Is.Null);
                var image = locate.Q<Image>();
                Assert.That(image.image, Is.Null);
                Assert.That(image.ClassListContains("yl-icon-image-off"), Is.False);
                Assert.That(image.ClassListContains("yl-icon-triangle-alert"), Is.True);
                Assert.That(field.ClassListContains("yl-icon-warning"), Is.True);
                Assert.That(field.Q<Label>("data-preview-issue").text, Does.Contain("资产已移除"));
                Assert.That(locate.tooltip, Does.Contain("资产已移除"));
                field.value = false;
                Assert.That(field.text, Does.Contain("预览失败").And.EndWith("Ranger/Bow.png"));
                Assert.That(field.tooltip, Does.Contain("ui/" + Address).And.Contain("资产已移除"));
                Assert.That(entry.icon.iconName, Is.EqualTo(Address));
            }
            finally
            {
                EditorAssetTool.PreviewResolver = previous;
                window.SetCurrentConfigs(null);
                window.Close();
            }
            Assert.That(field.ClassListContains("yl-icon-warning"), Is.False);
            Assert.That(field.tooltip, Does.Not.Contain(Address));
            Assert.That(field.Q<Label>("data-preview-issue").text, Is.Empty);
            var released = field.Q<Button>("data-preview");
            Assert.That(released.enabledSelf, Is.False);
            Assert.That(released.userData, Is.Null);
            Assert.That(released.Q<Image>().ClassListContains("yl-icon-triangle-alert"), Is.False);
        }

        [UnityTest, Category("YL.Window")]
        public IEnumerator MissingIconsNeverBecomePingTargetsWhenSelectionChanges()
        {
            var invalid = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            invalid.icon = new IconInfo { projectName = "ui", iconName = "missing" };
            var valid = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            valid.icon = new IconInfo { projectName = "ui", iconName = "registered" };
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            var previous = EditorAssetTool.PreviewResolver;
            try
            {
                EditorAssetTool.PreviewResolver = (_, path) => path == "registered" ? _root : null;
                window.SetCurrentConfigs(_root);
                window.ShowUtility();
                window.position = new Rect(80, 80, 920, 600);
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q<ListView>("data-entries")?.itemsSource?.Count == 2);
                var list = root.Q<ListView>("data-entries");
                list.SetSelection(1);
                yield return WaitFor(() => ReferenceEquals(root.Q<Button>("data-preview")?.userData, _root));
                var previousPreview = root.Q<Button>("data-preview");
                Assert.That(previousPreview.enabledSelf, Is.True);
                var field = previousPreview.GetFirstAncestorOfType<Foldout>();
                field.value = true;
                yield return WaitFor(() => previousPreview.worldBound.height > 0);
                // 展开后滚动视口还会调整位置，待面板完成下一次布局再用世界坐标点选。
                yield return null;
                var project = field.Q<TextField>("data-icon.projectName");
                var path = field.Q<TextField>("data-icon.iconName");
                Assert.That(path.worldBound.xMin, Is.EqualTo(project.worldBound.xMin).Within(1));
                Assert.That(path.worldBound.xMax, Is.EqualTo(project.worldBound.xMax).Within(1));
                Assert.That(previousPreview.worldBound.xMin, Is.GreaterThan(path.worldBound.xMax));
                Assert.That(project.isDelayed || path.isDelayed, Is.False, "通用数据沿用即时绑定。");
                foreach (var input in new[] { project, path })
                {
                    var picker = input.parent.Q<Button>();
                    Assert.That(picker.worldBound.xMax, Is.EqualTo(input.worldBound.xMax).Within(1));
                    Assert.That(picker.tooltip, Does.Contain(input.label));
                    Assert.That(root.panel.Pick(picker.worldBound.center), Is.SameAs(picker));
                }
                Assert.That(previousPreview.worldBound.width, Is.EqualTo(previousPreview.worldBound.height).Within(1));

                Undo.IncrementCurrentGroup();
                Undo.RecordObject(valid, "修改图标地址");
                valid.icon.iconName = "missing";
                EditorUtility.SetDirty(valid);
                Undo.FlushUndoRecordObjects();
                yield return WaitFor(() => !previousPreview.enabledSelf);
                Assert.That(previousPreview.userData, Is.Null);
                Undo.PerformUndo();
                yield return WaitFor(() => previousPreview.enabledSelf);
                Assert.That(previousPreview.userData, Is.SameAs(_root));
                list.SetSelection(0);
                yield return WaitFor(() => root.Q<Button>("data-preview")?.enabledSelf == false);
                Assert.That(previousPreview.userData, Is.Null);
                Assert.That(previousPreview.Q<Image>().image, Is.Null);
                var button = root.Q<Button>("data-preview");
                Assert.That(button.userData, Is.Null);
                Assert.That(button.tooltip, Does.Contain("资源预览失败"));
                var placeholder = button.Q<Image>();
                Assert.That(placeholder.image, Is.Null);
                Assert.That(placeholder.ClassListContains("yl-icon-triangle-alert"), Is.True);
            }
            finally
            {
                EditorAssetTool.PreviewResolver = previous;
                window.SetCurrentConfigs(null);
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator SortIndicatorTracksTheWholeTableAfterRenameFilterAndUndo()
        {
            var first = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var second = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            first.configName = "A";
            second.configName = "B";
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                window.SetCurrentConfigs(_root);
                window.ShowUtility();
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q<ListView>("data-entries")?.itemsSource?.Count == 2);
                var list = root.Q<ListView>("data-entries");
                var byId = root.Q<Button>("data-sort-id");
                var byName = root.Q<Button>("data-sort-name");
                var idArrow = byId.Q(className: "yl-icon-arrow-up");
                var nameArrow = byName.Q(className: "yl-icon-arrow-up");
                Assert.That(byId.text, Is.EqualTo("ID"));
                Assert.That(byName.text, Is.EqualTo("名称"));
                Assert.That(idArrow.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Sort(byId);
                yield return WaitFor(() => IsSorted(idArrow, true));
                Assert.That(nameArrow.style.display.value, Is.EqualTo(DisplayStyle.None));
                Sort(byId);
                yield return WaitFor(() => IsSorted(idArrow, false));
                Assert.That(_root.configs, Is.EqualTo(new[] { second, first }));
                Sort(byId);
                yield return WaitFor(() => IsSorted(idArrow, true));
                Assert.That(_root.configs, Is.EqualTo(new[] { first, second }));
                list.SetSelection(0);
                yield return WaitFor(() => root.Q<IntegerField>("data-id")?.value == first.id);
                root.Q<IntegerField>("data-id").value = 99;
                yield return WaitFor(() => idArrow.style.display.value == DisplayStyle.None);
                Assert.That(first.id, Is.EqualTo(99));
                Assert.That(_root.configs, Is.EqualTo(new[] { first, second }));

                // 单行筛选下仍按整表重新升序，撤销重排后不能留下过期箭头。
                var search = root.Q<ToolbarSearchField>("data-search");
                search.value = "A";
                Assert.That(list.itemsSource.Count, Is.EqualTo(1));
                Sort(byId);
                yield return WaitFor(() => IsSorted(idArrow, true));
                Assert.That(_root.configs, Is.EqualTo(new[] { second, first }));
                Undo.PerformUndo();
                yield return WaitFor(() => idArrow.style.display.value == DisplayStyle.None);
                Assert.That(_root.configs, Is.EqualTo(new[] { first, second }));
                search.value = "";
                Sort(byName);
                yield return WaitFor(() => IsSorted(nameArrow, true));
                ScriptableObjectConfigsController.RenameData(_root, first, first.id, "Z");
                yield return WaitFor(() => nameArrow.style.display.value == DisplayStyle.None);
                Assert.That(_root.configs, Is.EqualTo(new[] { first, second }));
            }
            finally
            {
                window.SetCurrentConfigs(null);
                window.Close();
            }

            static bool IsSorted(VisualElement arrow, bool ascending) =>
                arrow.style.display.value == DisplayStyle.Flex && arrow.style.rotate.value.angle.value == (ascending ? 0 : 180);

            static void Sort(Button button)
            {
                using var submit = NavigationSubmitEvent.GetPooled();
                submit.target = button;
                button.SendEvent(submit);
            }
        }

        [UnityTest]
        public IEnumerator WindowFiltersByRealSlotAndPreservesExternalReadOnlySelection()
        {
            var own = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            own.configName = "Owned";
            own.description = "原始说明";
            var borrowed = ScriptableObject.CreateInstance<ScriptableObjectData>();
            borrowed.configName = "Borrowed";
            borrowed.id = own.id;
            AssetDatabase.CreateAsset(borrowed, _folder + "/Borrowed.asset");
            _root.configs.AddRange(new[] { borrowed, null, borrowed });
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                window.SetCurrentConfigs(_root);
                window.ShowUtility();
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q<ListView>("data-entries")?.itemsSource?.Count == 4);
                var list = root.Q<ListView>("data-entries");
                var search = root.Q<ToolbarSearchField>("data-search");
                list.SetSelection(1);
                yield return WaitFor(() => root.Q<TextField>("data-name")?.value == "Borrowed");
                Assert.That(root.Q<TextField>("data-name").enabledInHierarchy, Is.False);
                search.value = "Borrowed";
                yield return WaitFor(() => list.itemsSource.Count == 2);
                Assert.That(list.itemsSource.Cast<int>(), Is.EqualTo(new[] { 1, 3 }));
                list.SetSelection(1);
                search.value = string.Empty;
                yield return WaitFor(() => list.selectedIndex == 3);
                list.SetSelection(2);
                yield return WaitFor(() => root.Q<Label>("data-prompt")?.text.Contains("第 3 行") == true);
                list.SetSelection(0);
                yield return WaitFor(() => root.Q<TextField>("data-name")?.value == "Owned");
                Assert.That(root.Q<TextField>("data-name").enabledInHierarchy, Is.True);
                var text = root.Q<TextField>("data-description");
                string original = own.description;
                using (var other = new SerializedObject(own))
                {
                    using var description = other.FindProperty(nameof(own.description));
                    description.stringValue = "从另一个 Inspector 修改";
                    Assert.That(other.ApplyModifiedProperties(), Is.True);
                }
                yield return WaitFor(() => text.value == own.description);
                Assert.That(own.description, Is.EqualTo("从另一个 Inspector 修改"));
                Undo.PerformUndo();
                yield return WaitFor(() => text.value == original);
                Assert.That(root.Q("data-description"), Is.SameAs(text));
                Assert.That(own.description, Is.EqualTo(original));
                _root.configs.Reverse();
                EditorUtility.SetDirty(_root);
                yield return WaitFor(() => list.selectedIndex == 3);
                Assert.That(root.Q<TextField>("data-name").value, Is.EqualTo("Owned"));
                Assert.That(borrowed.configName, Is.EqualTo("Borrowed"));
                window.SetCurrentConfigs(null);
                yield return WaitFor(() => root.Q<Button>("data-save")?.enabledInHierarchy == false);
            }
            finally
            {
                window.SetCurrentConfigs(null);
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator RenamingFilteredDataKeepsOnlyTheEditedSlotSelected()
        {
            var hidden = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var active = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            hidden.configName = "铁甲";
            active.configName = "长剑";
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                window.SetCurrentConfigs(_root);
                window.ShowUtility();
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q<ListView>("data-entries")?.itemsSource?.Count == 2);
                var list = root.Q<ListView>("data-entries");
                var search = root.Q<ToolbarSearchField>("data-search");
                list.SetSelection(new[] { 0, 1 });
                search.value = "长剑";
                Assert.That(list.itemsSource, Is.EqualTo(new[] { 1 }));
                search.value = "";
                Assert.That(list.selectedIndices, Is.EqualTo(new[] { 0, 1 }));

                search.value = "长剑";
                var name = root.Q<TextField>("data-name");
                Assert.That(name.isDelayed, Is.True);
                name.value = "短剑";
                yield return WaitFor(() => list.itemsSource.Count == 2);
                Assert.That(search.value, Is.Empty);
                Assert.That(list.selectedIndices, Is.EqualTo(new[] { 1 }));
                Assert.That(root.Q<TextField>("data-name"), Is.SameAs(name));
                Assert.That(active.configName, Is.EqualTo("短剑"));
                Assert.That(hidden.configName, Is.EqualTo("铁甲"));
            }
            finally
            {
                window.SetCurrentConfigs(null);
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator DelayedEditConflictStaysWithItsEntryUntilReviewed()
        {
            var entry = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var other = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            entry.configName = "原名";
            other.configName = "另一项";
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                window.SetCurrentConfigs(_root);
                window.ShowUtility();
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q<ListView>("data-entries")?.itemsSource?.Count == 2);
                var list = root.Q<ListView>("data-entries");
                list.SetSelection(0);
                yield return WaitFor(() => root.Q<TextField>("data-name")?.value == "原名");
                var locate = root.Q<Button>("data-locate-entry");
                yield return WaitFor(() => locate.worldBound.height > 0);
                Assert.That(locate.worldBound.center.y, Is.EqualTo(root.Q<Label>("data-title").worldBound.center.y).Within(1f));
                var identity = root.Q<Label>("data-identity");
                Assert.That(identity.text, Is.EqualTo($"ID {entry.id}"));
                Assert.That(identity.worldBound.xMax, Is.LessThanOrEqualTo(locate.worldBound.xMin + 1));
                var input = root.Q<IntegerField>("data-id").Q(className: "unity-base-field__input");
                Assert.That(input.worldBound.width, Is.InRange(80f, 121f));
                entry.configName = "外部值";
                EditorUtility.SetDirty(entry);
                root.Q<TextField>("data-name").value = "过期输入";
                yield return null;
                yield return null;
                var warning = root.Q<Label>("data-conflict");
                Assert.That(warning, Is.Not.Null, "刷新后仍要说明为何保留了外部值。");
                Assert.That(warning.text, Does.Contain("核对"));
                Assert.That(warning.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(entry.configName, Is.EqualTo("外部值"));
                root.Q<TextField>("data-name").value = "复核后的值";
                Assert.That(entry.configName, Is.EqualTo("复核后的值"));
                Assert.That(warning.text, Is.Empty);

                entry.configName = "再次改名";
                root.Q<TextField>("data-name").value = "再次过期";
                Assert.That(warning.text, Is.Not.Empty);
                list.SetSelection(1);
                yield return WaitFor(() => root.Q<TextField>("data-name")?.value == "另一项");
                Assert.That(string.IsNullOrEmpty(root.Q<Label>("data-conflict")?.text), Is.True);
                Assert.That(root.Q<Label>("workbench-copy-feedback")?.text ?? "", Does.Not.Contain("其他位置已修改"));
                Assert.That(entry.configName, Is.EqualTo("再次改名"));
            }
            finally
            {
                window.SetCurrentConfigs(null);
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator DelayedConflictsTrackOnlyDivergingFieldsAndClearWhenValuesConverge()
        {
            var entry = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            entry.configName = "原名";
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                window.SetCurrentConfigs(_root);
                window.ShowUtility();
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q<ListView>("data-entries")?.itemsSource?.Count == 1);
                root.Q<ListView>("data-entries").SetSelection(0);
                yield return WaitFor(() => root.Q<TextField>("data-name")?.value == "原名");
                var name = root.Q<TextField>("data-name");
                var id = root.Q<IntegerField>("data-id");
                var warning = root.Q<Label>("data-conflict");

                entry.configName = "双方相同";
                entry.id = 701;
                EditorUtility.SetDirty(entry);
                int version = EditorUtility.GetDirtyCount(entry);
                name.value = "双方相同";
                Assert.That(warning.text, Is.Empty);
                entry.id = 702;
                id.value = 702;
                Assert.That(warning.text, Is.Empty);
                Assert.That(EditorUtility.GetDirtyCount(entry), Is.EqualTo(version));

                entry.configName = "外部名称";
                name.value = "本地名称";
                Assert.That(warning.text, Does.Contain("名称"));
                id.value = 703;
                Assert.That(entry.id, Is.EqualTo(703));
                Assert.That(entry.configName, Is.EqualTo("外部名称"));
                Assert.That(warning.text, Does.Contain("名称"));
                entry.id = 704;
                id.value = 705;
                Assert.That(warning.text, Does.Contain("名称").And.Contain("ID"));
                Assert.That(entry.id, Is.EqualTo(704));
                name.value = "核对后名称";
                Assert.That(warning.text, Does.Contain("ID").And.Not.Contain("名称"));

                entry.id = 705;
                EditorUtility.SetDirty(entry);
                yield return WaitFor(() => id.value == 705);
                Assert.That(warning.text, Is.Empty);
                Assert.That(entry.configName, Is.EqualTo("核对后名称"));
            }
            finally
            {
                window.SetCurrentConfigs(null);
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator DelayedRenameRechecksTheDisplayedValueBeforeOverwritingExternalChanges()
        {
            var entry = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            entry.configName = "原名";
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                window.SetCurrentConfigs(_root);
                window.ShowUtility();
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q<ListView>("data-entries")?.itemsSource?.Count == 1);
                root.Q<ListView>("data-entries").SetSelection(0);
                yield return WaitFor(() => root.Q<TextField>("data-name")?.value == "原名");
                var name = root.Q<TextField>("data-name");
                var id = root.Q<IntegerField>("data-id");
                string path = AssetDatabase.GetAssetPath(entry);
                entry.configName = "外部修改";
                entry.id = 701;
                EditorUtility.SetDirty(entry);
                id.value = 702;
                Assert.That(entry.id, Is.EqualTo(701));
                Assert.That(id.value, Is.EqualTo(701));
                Assert.That(AssetDatabase.GetAssetPath(entry), Is.EqualTo(path));

                entry.configName = "另一处修改";
                name.value = "失焦时提交";
                Assert.That(entry.configName, Is.EqualTo("另一处修改"));
                Assert.That(name.value, Is.EqualTo(entry.configName));
                name.value = "复核后新名";
                Assert.That(entry.configName, Is.EqualTo("复核后新名"));
                Assert.That(entry.id, Is.EqualTo(701));
            }
            finally
            {
                window.SetCurrentConfigs(null);
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator LockingTheTableBetweenClickAndSaveKeepsTheDiskVersion()
        {
            var path = global::YLFramework.Testing.PackageTestPaths.Physical(AssetDatabase.GetAssetPath(_root));
            var before = File.ReadAllBytes(path);
            var originalFlags = _root.hideFlags;
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                _root.displayName = "待保存的配表";
                EditorUtility.SetDirty(_root);
                window.SetCurrentConfigs(_root);
                window.ShowUtility();
                var save = window.rootVisualElement.Q<Button>("data-save");
                yield return WaitFor(() => save.enabledInHierarchy);
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = save;
                    save.SendEvent(submit);
                }
                _root.hideFlags |= HideFlags.NotEditable;
                bool flushed = false;
                EditorApplication.delayCall += () => flushed = true;
                yield return WaitFor(() => flushed);
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
                Assert.That(EditorUtility.IsDirty(_root), Is.True);
            }
            finally
            {
                _root.hideFlags = originalFlags;
                window.SetCurrentConfigs(null);
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator SavingFromTheWindowCommitsTheClickedRootBeforeDeferredTableSwitch()
        {
            var own = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var other = ScriptableObject.CreateInstance<ScriptableObjectConfigs>();
            AssetDatabase.CreateAsset(other, _folder + "/Second.asset");
            var firstPath = global::YLFramework.Testing.PackageTestPaths.Physical(AssetDatabase.GetAssetPath(own));
            var secondPath = global::YLFramework.Testing.PackageTestPaths.Physical(AssetDatabase.GetAssetPath(other));
            var beforeFirst = File.ReadAllBytes(firstPath);
            var beforeSecond = File.ReadAllBytes(secondPath);
            other.displayName = "Not saved";
            EditorUtility.SetDirty(other);
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                window.SetCurrentConfigs(_root);
                window.ShowUtility();
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q<ListView>("data-entries")?.itemsSource?.Count == 1);
                root.Q<ListView>("data-entries").SetSelection(0);
                yield return WaitFor(() => root.Q<TextField>("data-name") != null);
                root.Q<TextField>("data-name").value = "ChangedInWindow";
                yield return WaitFor(() => root.Q<Button>("data-save").enabledInHierarchy);
                Assert.That(own.configName, Is.EqualTo("ChangedInWindow"));
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    var save = root.Q<Button>("data-save");
                    submit.target = save;
                    save.SendEvent(submit);
                }

                window.SetCurrentConfigs(other);
                yield return WaitFor(() => !EditorUtility.IsDirty(own) &&
                    root.Q<ListView>("data-entries").itemsSource.Count == 0);
                Assert.That(File.ReadAllBytes(firstPath), Is.Not.EqualTo(beforeFirst));
                Assert.That(File.ReadAllBytes(secondPath), Is.EqualTo(beforeSecond));
                Assert.That(EditorUtility.IsDirty(other), Is.True);
                window.SetCurrentConfigs(null);
                yield return WaitFor(() => !root.Q<Button>("data-save").enabledInHierarchy);
            }
            finally
            {
                window.SetCurrentConfigs(null);
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator FilteredWindowMenuRejectsStaleRowsAndUnlinksOnlyVisibleSlotsInOneUndo()
        {
            var a = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var b = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            a.configName = "Match";
            b.configName = "Hidden";
            _root.configs.Add(a);
            var path = AssetDatabase.GetAssetPath(a);
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                window.SetCurrentConfigs(_root);
                window.ShowUtility();
                window.position = new Rect(100, 100, 800, 480);
                var root = window.rootVisualElement;
                yield return WaitFor(() => root.Q<ListView>("data-entries")?.itemsSource?.Count == 3);
                var list = root.Q<ListView>("data-entries");
                var search = root.Q<ToolbarSearchField>("data-search");
                list.SetSelection(new[] { 0, 1, 2 });
                var create = root.Q<Button>("data-create");
                yield return WaitFor(() => create.worldBound.height > 0 && list.worldBound.height > 0);
                Assert.That(create.worldBound.center.y, Is.EqualTo(search.worldBound.center.y).Within(1f));
                float listTop = list.worldBound.yMin;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    search.value = "Match";
                    yield return WaitFor(() => list.selectedIndices.Count() == 2 &&
                        list.GetRootElementForIndex(0)?.worldBound.height > 0);
                    Assert.That(root.Q<Label>("data-count").text, Does.Contain("整表排序"));
                    Assert.That(list.worldBound.yMin, Is.EqualTo(listTop).Within(1f));
                    SendClick(list.GetRootElementForIndex(0).Q<Label>("data-row-name"), button: 1);
                    var panel = root.panel.visualTree;
                    yield return WaitFor(() => panel.Q("workbench-menu")?.worldBound.height > 0);
                    var menu = panel.Q("workbench-menu");
                    var unlink = menu.Query(className: "yl-workbench-menu-row").ToList().Single(item =>
                        item.Q<Label>(className: "yl-workbench-menu-caption").text == "解除引用（可撤销）");
                    if (attempt == 0)
                    {
                        search.value = "";
                    }
                    SendClick(unlink, button: 0);
                    // 菜单关闭后，命令才在列表的下一轮调度执行。等同一队列经过本次点击再切换筛选。
                    bool dispatched = false;
                    list.schedule.Execute(() => dispatched = true);
                    yield return WaitFor(() => menu.panel == null && dispatched);
                    if (attempt == 0)
                    {
                        Assert.That(_root.configs, Is.EqualTo(new[] { a, b, a }), "过期菜单不得更改条目。");
                    }
                }

                yield return WaitFor(() => _root.configs.Count == 1 && list.itemsSource.Count == 0);
                Assert.That(_root.configs, Is.EqualTo(new[] { b }));
                Assert.That(AssetDatabase.LoadAssetAtPath<ScriptableObjectData>(path), Is.SameAs(a));
                Undo.PerformUndo();
                yield return WaitFor(() => _root.configs.Count == 3 && list.itemsSource.Count == 2);
                Assert.That(_root.configs, Is.EqualTo(new[] { a, b, a }), "一次撤销必须按原顺序复原两个引用。");
            }
            finally
            {
                window.SetCurrentConfigs(null);
                window.Close();
            }
        }

        private static void SendClick(VisualElement element, int button)
        {
            var point = element.worldBound.center;
            using var down = PointerDownEvent.GetPooled(new Event
            {
                type = EventType.MouseDown,
                mousePosition = point,
                button = button
            });
            down.target = element;
            element.SendEvent(down);
            using var up = PointerUpEvent.GetPooled(new Event
            {
                type = EventType.MouseUp,
                mousePosition = point,
                button = button
            });
            up.target = element;
            element.SendEvent(up);
        }

        internal static IEnumerator WaitFor(Func<bool> ready, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        {
            double deadline = EditorApplication.timeSinceStartup + 5;
            while (!ready() && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.That(ready(), Is.True, $"第 {line} 行等待通用配置窗口刷新超时。");
        }

        [Test]
        public void MovingRootPreservesChildDirectoryAndOwnershipByGuid()
        {
            var item = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var before = ScriptableObjectConfigsController.GetDataPath(_root);
            Assert.That(AssetDatabase.MoveAsset(_folder + "/Items.asset", _folder + "/Moved.asset"), Is.Empty);
            Assert.That(ScriptableObjectConfigsController.GetDataPath(_root), Is.EqualTo(before));
            Assert.That(ScriptableObjectConfigsController.IsOwned(_root, item), Is.True);
        }

        [Test]
        public void RootDeleteRejectsUnownedSubAssetsBeforeDeletingOwnedChildren()
        {
            var owned = ScriptableObjectConfigsController.CreateData(typeof(ScriptableObjectData), _root);
            var path = AssetDatabase.GetAssetPath(owned);
            var unrelated = ScriptableObject.CreateInstance<ScriptableObjectData>();
            AssetDatabase.AddObjectToAsset(unrelated, _root);
            Assert.Throws<InvalidOperationException>(() => ScriptableObjectConfigsController.DeleteRoot(_root, true));
            Assert.That(AssetDatabase.LoadAssetAtPath<ScriptableObjectData>(path), Is.SameAs(owned));
            Assert.That(_root && unrelated, Is.True);
        }
    }

    public class DataAssetLayoutTests
    {
        private sealed class PreviewRoot : ScriptableObjectConfigs
        {
            [DropChance] public int capacity = 64;
        }

        [UnityTest, Category("YL.Window")]
        public IEnumerator DerivedPropertiesFitThePaneAndFollowTheSelectedAsset()
        {
            string path = $"Assets/__DataLayout_{Guid.NewGuid():N}.asset";
            var table = ScriptableObject.CreateInstance<ScriptableObjectConfigs>();
            var preview = ScriptableObject.CreateInstance<PreviewRoot>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            var root = window.rootVisualElement;
            try
            {
                table.displayName = "物品配置";
                AssetDatabase.CreateAsset(table, path);
                var owned = AddItem("银月草", 12);
                var borrowed = AddItem("清泉水", 6);
                borrowed.parent = null;
                EditorUtility.SetDirty(table);
                AssetDatabase.SaveAssetIfDirty(table);
                window.SetCurrentConfigs(table);
                window.ShowUtility();
                window.position = new Rect(60, 60, 1040, 680);
                yield return DataAssetAuthoringTests.WaitFor(() => root.Q<ListView>("data-entries")?.itemsSource?.Count == 2);
                var entries = root.Q<ListView>("data-entries");
                entries.SetSelection(0);
                var details = root.Q<ScrollView>("data-details");
                yield return DataAssetAuthoringTests.WaitFor(() => details.Q<Vector3Field>()?.worldBound.width > 0);
                var offset = details.Q<Vector3Field>();
                var amount = Property(nameof(owned.amount)).Q<IntegerField>();
                Assert.That(amount.value, Is.EqualTo(12));
                Assert.That(offset.value, Is.EqualTo(owned.spawnOffset));
                Assert.That(Property(nameof(owned.itemNotes)).Q<TextField>().multiline, Is.True);
                Assert.That(Property(nameof(owned.bonusLevels)), Is.Not.Null);
                yield return Capture("data-wide");
                float wideWidth = details.worldBound.width;
                float wideAmount = amount.Q(className: "unity-base-field__input").worldBound.width;

                window.position = new Rect(60, 60, 660, 680);
                yield return DataAssetAuthoringTests.WaitFor(() => details.worldBound.width < wideWidth - 100);
                yield return Capture("data-narrow");
                Assert.That(Property(nameof(owned.amount)).GetFirstAncestorOfType<Foldout>().text, Is.EqualTo("自定义属性"));
                Assert.That(wideAmount, Is.InRange(80f, 114f));
                Assert.That(details.contentViewport.worldBound.Overlaps(offset.worldBound), Is.True);
                Assert.That(offset.worldBound.xMax, Is.LessThanOrEqualTo(details.worldBound.xMax + 1));
                var components = offset.Query<FloatField>().ToList();
                Assert.That(components, Has.Count.EqualTo(3));
                foreach (var component in components)
                {
                    Assert.That(component.labelElement.worldBound.width, Is.LessThan(48));
                    Assert.That(component.Q(className: "unity-base-field__input").worldBound.width, Is.GreaterThan(20));
                }

                Undo.IncrementCurrentGroup();
                amount.value = 27;
                yield return DataAssetAuthoringTests.WaitFor(() => owned.amount == 27);
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                yield return DataAssetAuthoringTests.WaitFor(() => owned.amount == 12 && amount.value == 12);

                // 两张布局图之后再滚到自绘行。只改 SerializedProperty，由窗口负责提交。
                string drawerName = "data-custom-" + nameof(owned.dropChance);
                var drawer = details.Q<IMGUIContainer>(drawerName);
                Assert.That(drawer, Is.Not.Null);
                Assert.That(Property(nameof(owned.dropChance)), Is.Null);
                yield return IncrementChance(21);
                var firstCursor = owned.LastCursor;
                Assert.That(firstCursor, Is.Not.Null);
                yield return null;
                yield return IncrementChance(22);
                Assert.That(owned.LastCursor, Is.SameAs(firstCursor));
                Assert.That(owned.DrawerLabelWidth, Is.EqualTo(amount.labelElement.worldBound.width).Within(1));
                Assert.That(drawer.worldBound.height, Is.GreaterThanOrEqualTo(EditorGUIUtility.singleLineHeight));

                // 权限变化不影响归属。旧容器在下一轮刷新前也不得调用绘制器。
                foreach (var locked in new Object[] { owned, table })
                {
                    var original = locked.hideFlags;
                    int beforeLock = DropChanceAttribute.Instances;
                    try
                    {
                        locked.hideFlags |= HideFlags.NotEditable;
                        Assert.That(ScriptableObjectConfigsController.IsOwned(table, owned), Is.True);
                        owned.IncrementRequested = true;
                        drawer.MarkDirtyRepaint();
                        window.Repaint();
                        yield return DataAssetAuthoringTests.WaitFor(() =>
                            details.Q<TextField>("data-name")?.enabledInHierarchy == false);
                        Assert.That(details.Q<IMGUIContainer>(drawerName), Is.Null);
                        Assert.That(details.Q<PropertyField>(), Is.Null);
                        Assert.That(DropChanceAttribute.Instances, Is.EqualTo(beforeLock));
                        Assert.That(owned.IncrementRequested, Is.True);
                        Assert.That(owned.dropChance, Is.EqualTo(22));
                    }
                    finally
                    {
                        owned.IncrementRequested = false;
                        locked.hideFlags = original;
                    }
                    yield return DataAssetAuthoringTests.WaitFor(() => details.Q<IMGUIContainer>(drawerName) != null);
                    drawer = details.Q<IMGUIContainer>(drawerName);
                }
                yield return IncrementChance(23);
                Assert.That(owned.LastCursor, Is.Not.SameAs(firstCursor), "重新绑定不能使用已释放的游标。");
                int instances = DropChanceAttribute.Instances;
                entries.SetSelection(1);
                yield return DataAssetAuthoringTests.WaitFor(() => details.Q<TextField>("data-name")?.value == borrowed.configName);
                Assert.That(details.Q<PropertyField>(), Is.Null);
                Assert.That(details.Q<IMGUIContainer>(drawerName), Is.Null);
                Assert.That(DropChanceAttribute.Instances, Is.EqualTo(instances));
                Assert.That(borrowed.dropChance, Is.EqualTo(20));
                Assert.That(details.Q<TextField>("data-name").enabledInHierarchy, Is.False);
                var levels = details.Query<Foldout>().ToList().Single(foldout =>
                    foldout.text == ObjectNames.NicifyVariableName(nameof(borrowed.bonusLevels)));
                Assert.That(levels.childCount, Is.Zero);
                levels.value = true;
                Assert.That(levels.Query<TextField>().ToList().Any(field => field.value == "5" && !field.enabledInHierarchy),
                    Is.True);
                Assert.That(borrowed.amount, Is.EqualTo(6));
                entries.SetSelection(0);
                yield return DataAssetAuthoringTests.WaitFor(() => Property(nameof(owned.amount))?.Q<IntegerField>()?.value == 12);

                OpenSettings();
                yield return DataAssetAuthoringTests.WaitFor(() => root.Q<ObjectField>("data-class")?.worldBound.width > 0);
                Assert.That(root.Q<TextField>("data-display-name").enabledInHierarchy, Is.True);
                instances = DropChanceAttribute.Instances;
                window.SetCurrentConfigs(preview);
                yield return DataAssetAuthoringTests.WaitFor(() => entries.itemsSource?.Count == 0);
                OpenSettings();
                yield return DataAssetAuthoringTests.WaitFor(() => root.Q<TextField>("data-display-name")?.enabledInHierarchy == false);
                var settings = root.Q<ScrollView>("data-settings");
                Assert.That(settings.Q<PropertyField>(), Is.Null, "只读配表不应实例化自定义绘制器。");
                Assert.That(settings.Q<IMGUIContainer>("data-custom-" + nameof(preview.capacity)), Is.Null);
                Assert.That(DropChanceAttribute.Instances, Is.EqualTo(instances));
                Assert.That(settings.Query<TextField>().ToList().Any(field => field.value == "64" && !field.enabledInHierarchy),
                    Is.True, "只读配表仍要显示自定义值。");
                Assert.That(preview.capacity, Is.EqualTo(64));

                PropertyField Property(string name) =>
                    details.Query<PropertyField>().ToList().FirstOrDefault(field => field.bindingPath == name);

                IEnumerator Capture(string name)
                {
                    var left = root.Q("yl-split-left");
                    var divider = root.Q(className: "unity-two-pane-split-view__dragline-anchor");
                    yield return DataAssetAuthoringTests.WaitFor(() =>
                        Mathf.Abs(left.worldBound.xMax - divider.worldBound.xMin) <= 1 &&
                        Mathf.Abs(details.worldBound.xMin - divider.worldBound.xMax) <= 1);
                    yield return YLFramework.Testing.Editor.YLTestEntry.CaptureSettledWindow(window, name, left);
                }

                IEnumerator IncrementChance(int expected)
                {
                    yield return DataAssetAuthoringTests.WaitFor(() => drawer.worldBound.height > 0);
                    details.ScrollTo(drawer);
                    owned.IncrementRequested = true;
                    drawer.MarkDirtyRepaint();
                    window.Repaint();
                    yield return DataAssetAuthoringTests.WaitFor(() =>
                        !owned.IncrementRequested && owned.dropChance == expected);
                }
            }
            finally
            {
                window.SetCurrentConfigs(null);
                window.Close();
                Object.DestroyImmediate(preview);
                if (AssetDatabase.GetAssetPath(table) == path)
                {
                    foreach (var item in table.configs)
                    {
                        Undo.ClearUndo(item);
                    }
                    Undo.ClearUndo(table);
                    Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                }
                else
                {
                    Object.DestroyImmediate(table);
                }
            }

            DataAssetTestData AddItem(string title, int count)
            {
                var item = ScriptableObject.CreateInstance<DataAssetTestData>();
                item.name = title;
                item.configName = title;
                item.id = table.configs.Count + 1;
                item.amount = count;
                item.parent = table;
                item.spawnOffset = new Vector3(0.5f, 1, -2);
                item.itemNotes = "生长在林间空地。";
                table.configs.Add(item);
                AssetDatabase.AddObjectToAsset(item, table);
                return item;
            }

            void OpenSettings()
            {
                var button = root.Q<Button>("data-tab-settings");
                using var submit = NavigationSubmitEvent.GetPooled();
                submit.target = button;
                button.SendEvent(submit);
            }
        }
    }
}
