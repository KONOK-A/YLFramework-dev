using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Excel;
using YLFramework.Integrations.Excel.Editor;
using AssetRow = YLFramework.Tests.Extensions.Data.ExcelAssetRowFixture;
using Object = UnityEngine.Object;
using Owner = YLFramework.Tests.Extensions.Data.ExcelAssetOwnerFixture;

namespace YLFramework.Tests.Extensions.Data
{
    /// <summary>必须在主Unity运行；离线runner仅编译本类，不执行AssetDatabase或GUI。</summary>
    [TestFixture]
    [Category("YL.Module.Excel")]
    public class ExcelAssetAuthoringTests
    {
        private string _assetFolder;
        private string _diskFolder;
        private Owner _owner;
        public sealed class ReferenceRow
        {
            [ExcelScriptableObjectId] public int Id;
            public Object Reference;
        }
        [SetUp]
        public void SetUp()
        {
            string name = "YLExcel-" + Guid.NewGuid().ToString("N");
            _assetFolder = "Assets/" + name;
            AssetDatabase.CreateFolder("Assets", name);
            _diskFolder = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp/Extensions.Data.Excel/Unity", name);
            Directory.CreateDirectory(global::YLFramework.Testing.PackageTestPaths.Physical(_diskFolder));
            _owner = ScriptableObject.CreateInstance<Owner>();
            AssetDatabase.CreateAsset(_owner, _assetFolder + "/Owner.asset");
            Add(1, "old");
            Add(9, "remove");
            EditorUtility.SetDirty(_owner);
            AssetDatabase.SaveAssetIfDirty(_owner);
        }
        [TearDown]
        public void TearDown()
        {
            foreach (var window in Resources.FindObjectsOfTypeAll<ExcelPreviewWindow>()
                .Where(w => w.titleContent.text == WindowTitle))
            {
                window.Close();
            }

            if (TestContext.CurrentContext.Result.Outcome.Status == NUnit.Framework.Interfaces.TestStatus.Failed)
            {
                Console.WriteLine("Preserved failed Excel asset fixture: " + _assetFolder + " | " + _diskFolder);
                return;
            }
            if (!string.IsNullOrEmpty(_assetFolder))
            {
                AssetDatabase.DeleteAsset(_assetFolder);
            }
        }
        private const string WindowTitle = "YLExcel-Test-Preview";
        private AssetRow Add(int id, string text)
        {
            var row = ScriptableObject.CreateInstance<AssetRow>();
            row.Id = id;
            row.Text = text;
            row.name = "Row-" + id;
            row.Parent = _owner;
            AssetDatabase.AddObjectToAsset(row, _owner);
            _owner.rows.Add(row);
            return row;
        }
        private ExcelImportPlan Preview(string path, string folder = null, Action<AssetRow> initialize = null)
            => ExcelAuthoring.PreviewScriptableObjects(path, _owner.rows, _owner, folder, initialize: initialize);
        private byte[] OwnerBytes() => File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(_assetFolder + "/Owner.asset"));
        private string WriteNewWorkbook()
        {
            string path = Path.Combine(_diskFolder, "data.xlsx");
            var changed = Object.Instantiate(_owner.rows[0]);
            var added = ScriptableObject.CreateInstance<AssetRow>();
            try
            {
                changed.Text = "updated";
                changed.State = ExcelAssetState.On;
                changed.Numbers = new List<int> { 2, 5 };
                changed.Reference = _owner.rows[0];
                added.Id = 2;
                added.Text = "added";
                ExcelAuthoring.ScriptableObjectToExcel(new List<AssetRow> { changed, added }, path);
            }
            finally
            {
                Object.DestroyImmediate(changed);
                Object.DestroyImmediate(added);
            }
            return path;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void InteractiveAssetExportPreservesAnExternallyChangedTarget(bool overwrite)
        {
            string path = Path.Combine(_diskFolder, "assets.xlsx");
            if (overwrite)
            {
                File.WriteAllText(path, "before");
            }
            var assets = OwnerBytes();
            var error = Assert.Throws<InvalidOperationException>(() => ExcelAuthoringTests.ExportAtPath(
                nameof(ExcelAuthoringCommands.ExportScriptableObjects), Rows(), path, _ => true));
            Assert.That(error.Message, Does.Contain("重新选择导出路径"));
            Assert.That(File.ReadAllText(path), Is.EqualTo("external"));
            Assert.That(Directory.GetFiles(_diskFolder, ".*.tmp.xlsx"), Is.Empty);
            CollectionAssert.AreEqual(assets, OwnerBytes());

            IEnumerable<AssetRow> Rows()
            {
                File.WriteAllText(path, "external");
                yield return _owner.rows[0];
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MissingIdHeaderCannotRemoveOwnedAssets(bool includeRow)
        {
            string path = Path.Combine(_diskFolder, "missing-id.xlsx");
            ExcelAuthoringTests.WriteWorkbook(path, new[] { "Text" }, new[] { "string" },
                includeRow ? new[] { new object[] { "new" } } : Array.Empty<object[]>());
            var before = OwnerBytes();
            var rows = _owner.rows.ToArray();
            using var plan = Preview(path);
            Assert.That(plan.Errors.Any(e => e.Contains("缺少 ID 列") && e.Contains("Id")), Is.True);
            Assert.That(plan.Changes, Is.Empty);
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            Assert.That(OwnerBytes(), Is.EqualTo(before));
            Assert.That(_owner.rows, Is.EqualTo(rows));
        }

        [Test]
        public void WrongIdTypeInAnEmptySheetCannotDeleteOwnedAssets()
        {
            string path = Path.Combine(_diskFolder, "wrong-id-type.xlsx");
            ExcelAuthoringTests.WriteWorkbook(path, new[] { "Id", "Text" }, new[] { "string", "string" });
            var before = OwnerBytes();
            var rows = _owner.rows.ToArray();
            using var plan = Preview(path);
            Assert.That(plan.Changes, Is.Empty);
            Assert.That(plan.Errors, Has.Some.Contains("A2").And.Contains("Id"));
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            Assert.That(OwnerBytes(), Is.EqualTo(before));
            Assert.That(_owner.rows, Is.EqualTo(rows));
        }

        private sealed class RowWithExplicitKey : YLFramework.DataAssets.ScriptableObjectData
        {
            [ExcelScriptableObjectId, ExcelColumnName("entry_key")] public int EntryKey;
        }

        [Test]
        public void ConcreteRowCanOverrideTheBaseTypesImplicitId()
        {
            var root = ScriptableObject.CreateInstance<YLFramework.DataAssets.ScriptableObjectConfigs>();
            AssetDatabase.CreateAsset(root, _assetFolder + "/Polymorphic.asset");
            string path = Path.Combine(_diskFolder, "concrete-key.xlsx");
            ExcelAuthoringTests.WriteWorkbook(path, new[] { "DATA_TYPE_FULL_CLASS_NAME", "entry_key" },
                new[] { "string", "int" }, new object[] { typeof(RowWithExplicitKey).FullName, 7 });
            using var plan = ExcelAuthoring.PreviewScriptableObjects(path, root.configs, root);

            Assert.That(plan.Errors, Is.Empty);
            Assert.That(plan.Changes.Select(change => (change.Kind, change.Key)),
                Is.EqualTo(new[] { (ExcelChangeKind.Add, "7") }));
            Assert.That(plan.Commit(false), Is.EqualTo(ExcelCommitResult.Cancelled));
            Assert.That(root.configs, Is.Empty);
        }

        [Test]
        public void ValidHeaderOnlyAssetWorkbookCanPreviewAndCancelDeletion()
        {
            string path = Path.Combine(_diskFolder, "empty.xlsx");
            ExcelAuthoring.ScriptableObjectToExcel(new List<AssetRow>(), path);
            var before = OwnerBytes();
            using var plan = Preview(path);
            Assert.That(plan.Errors, Is.Empty);
            Assert.That(plan.Changes.Select(change => (change.Kind, change.Key)),
                Is.EquivalentTo(new[] { (ExcelChangeKind.Delete, "1"), (ExcelChangeKind.Delete, "9") }));
            Assert.That(plan.Commit(false), Is.EqualTo(ExcelCommitResult.Cancelled));
            Assert.That(OwnerBytes(), Is.EqualTo(before));
        }

        [Test]
        public void PreviewAndCancelPreserveAssetBytesAndReferences()
        {
            string path = WriteNewWorkbook();
            byte[] before = OwnerBytes();
            var rows = _owner.rows.ToArray();
            using (var plan = Preview(path))
            {
                Assert.That(plan.Errors, Is.Empty);
                Assert.That(OwnerBytes(), Is.EqualTo(before));
                Assert.That(plan.Commit(false), Is.EqualTo(ExcelCommitResult.Cancelled));
            }
            Assert.That(OwnerBytes(), Is.EqualTo(before));
            Assert.That(_owner.rows, Is.EqualTo(rows));
            Assert.That(_owner.rows[0].Text, Is.EqualTo("old"));
        }
        [Test]
        public void ConfirmUpdatesInPlaceAndSavesNewSubassetAndTypedGuidReference()
        {
            // 参照资产不参与待删除列表，验证GUID:localFileID而非同GUID主资产回退。
            var reference = ScriptableObject.CreateInstance<AssetRow>();
            reference.Id = 42;
            AssetDatabase.AddObjectToAsset(reference, _owner);
            EditorUtility.SetDirty(_owner);
            AssetDatabase.SaveAssetIfDirty(_owner);
            var old = _owner.rows[0];
            var changed = Object.Instantiate(old);
            var added = ScriptableObject.CreateInstance<AssetRow>();
            string path = Path.Combine(_diskFolder, "confirmed.xlsx");
            try
            {
                changed.Text = "updated";
                changed.State = ExcelAssetState.On;
                changed.Reference = reference;
                changed.Numbers = new List<int> { 2, 5 };
                added.Id = 2;
                ExcelAuthoring.ScriptableObjectToExcel(new List<AssetRow> { changed, added }, path);
            }
            finally
            {
                Object.DestroyImmediate(changed);
                Object.DestroyImmediate(added);
            }
            using (var plan = Preview(path, initialize: row => row.Parent = _owner))
            {
                Assert.That(plan.Errors, Is.Empty);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            }
            Assert.That(_owner.rows[0], Is.SameAs(old));
            Assert.That(old.Text, Is.EqualTo("updated"));
            Assert.That(old.name, Is.EqualTo("Row-1"));
            Assert.That(old.State, Is.EqualTo(ExcelAssetState.On));
            Assert.That(old.Numbers, Is.EqualTo(new[] { 2, 5 }));
            Assert.That(old.Reference, Is.SameAs(reference));
            Assert.That(_owner.rows.Select(r => r.Id), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(_owner.rows.All(r => r.Parent == _owner), Is.True);
            AssetDatabase.ImportAsset(_assetFolder + "/Owner.asset", ImportAssetOptions.ForceUpdate);
            var reloaded = AssetDatabase.LoadAssetAtPath<Owner>(_assetFolder + "/Owner.asset");
            Assert.That(reloaded.rows.Select(r => r.Id), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(reloaded.rows[0].Reference, Is.SameAs(reference));
            Assert.That(AssetDatabase.LoadAllAssetsAtPath(_assetFolder + "/Owner.asset").OfType<AssetRow>().Select(r => r.Id), Is.EquivalentTo(new[] { 1, 2, 42 }));
        }
        [Test]
        public void MissingGuidAndUnavailableTypeBlockAllAssetChanges()
        {
            string path = Path.Combine(_diskFolder, "invalid-guid.xlsx");
            ExcelAuthoringTests.WriteWorkbook(path, new[] { "Id", "Reference" }, new[] { "int", "objectreference" }, new object[] { 1, "ffffffffffffffffffffffffffffffff" });
            byte[] before = OwnerBytes();
            using (var plan = Preview(path))
            {
                Assert.That(plan.Errors.Any(e => e.Contains("B4") && e.Contains("GUID")), Is.True);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }
            string unavailable = Path.Combine(_diskFolder, "unavailable-type.xlsx");
            ExcelAuthoringTests.WriteWorkbook(unavailable, new[] { "DATA_TYPE_FULL_CLASS_NAME", "Id" }, new[] { "string", "int" }, new object[] { "Missing.Type", 1 });
            using (var plan = Preview(unavailable))
            {
                Assert.That(plan.Errors.Any(e => e.Contains("Missing.Type")), Is.True);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }
            Assert.That(OwnerBytes(), Is.EqualTo(before));
            Assert.That(_owner.rows.Select(r => r.Id), Is.EqualTo(new[] { 1, 9 }));
        }

#if YL_GAMEPLAY_PACKAGE
        [Test]
        [Category("YL.Module.ExcelGameplay")]
        public void LegacyBuffIdWorkbookUpdatesTheSameOwnedSubassetWithoutChangingItsIdentity()
        {
            var owner = ScriptableObject.CreateInstance<YLFramework.Buff.BuffsConfig>();
            var ownerPath = _assetFolder + "/Buffs.asset";
            AssetDatabase.CreateAsset(owner, ownerPath);
            var row = ScriptableObject.CreateInstance<YLFramework.Buff.BuffConfigData>();
            row.id = 7;
            row.buffName = "previous";
            row.parent = owner;
            AssetDatabase.AddObjectToAsset(row, owner);
            owner.buffs.Add(row);
            EditorUtility.SetDirty(row);
            EditorUtility.SetDirty(owner);
            AssetDatabase.SaveAssetIfDirty(owner);
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(row, out string guid, out long fileId), Is.True);
            var meta = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(ownerPath + ".meta"));
            var before = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(ownerPath));
            var path = Path.Combine(_diskFolder, "legacy-buff-id.xlsx");
            ExcelAuthoringTests.WriteWorkbook(path, new[] { "buff_id", "buff_name", "duration" },
                new[] { "int", "string", "float" }, new object[] { 7, "legacy updated", 2.5f });
            using (var plan = ExcelAuthoring.PreviewScriptableObjects(path, owner.buffs, owner,
                initialize: value => value.parent = owner))
            {
                Assert.That(plan.Errors, Is.Empty);
                Assert.That(row.buffName, Is.EqualTo("previous"));
                CollectionAssert.AreEqual(before, File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(ownerPath)));
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            }
            Assert.That(owner.buffs.Single(), Is.SameAs(row));
            Assert.That(row.id, Is.EqualTo(7));
            Assert.That(row.buffName, Is.EqualTo("legacy updated"));
            Assert.That(row.duration, Is.EqualTo(2.5f));
            Assert.That(row.parent, Is.SameAs(owner));
            AssetDatabase.ImportAsset(ownerPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var reloaded = AssetDatabase.LoadAssetAtPath<YLFramework.Buff.BuffsConfig>(ownerPath);
            Assert.That(reloaded.buffs.Single().buffName, Is.EqualTo("legacy updated"));
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(reloaded.buffs.Single(),
                out string restoredGuid, out long restoredFileId), Is.True);
            Assert.That(restoredGuid, Is.EqualTo(guid));
            Assert.That(restoredFileId, Is.EqualTo(fileId));
            CollectionAssert.AreEqual(meta, File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(ownerPath + ".meta")));
        }

#endif
        [Test]
        public void DomainInitializationFailureAndDirtyOwnerNeverWriteAssets()
        {
            string path = WriteNewWorkbook();
            byte[] before = OwnerBytes();
            using (var plan = Preview(path,
                initialize: row => throw new InvalidOperationException("domain binding rejected")))
            {
                Assert.That(plan.Errors.Any(e => e.Contains("domain binding rejected")), Is.True);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }
            _owner.rows[0].Text = "unsaved user edit";
            EditorUtility.SetDirty(_owner.rows[0]);
            using (var plan = Preview(path))
            {
                Assert.That(plan.Errors.Any(e => e.Contains("请先保存条目")), Is.True);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }
            Assert.That(_owner.rows[0].Text, Is.EqualTo("unsaved user edit"));
            Assert.That(OwnerBytes(), Is.EqualTo(before));
        }
        [Test]
        public void ClosingRealPreviewWindowCancelsAndReleasesStagedObjects()
        {
            string path = WriteNewWorkbook();
            byte[] before = OwnerBytes();
            int originalCount = Resources.FindObjectsOfTypeAll<AssetRow>().Length;
            using var plan = Preview(path);
            var window = ExcelAuthoringCommands.ShowPreview(plan);
            string initialTitle = window.titleContent.text;
            window.titleContent = new GUIContent(WindowTitle);
            window.Repaint();
            window.Close();
            Assert.That(initialTitle, Is.EqualTo("YL Excel 导入预览"));
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Cancelled));
            Assert.That(OwnerBytes(), Is.EqualTo(before));
            Assert.That(Resources.FindObjectsOfTypeAll<AssetRow>().Length, Is.EqualTo(originalCount));
        }

        [UnityTest]
        public IEnumerator FilteringAPreviewStillAppliesHiddenDeletesOnlyToItsOwnTarget()
        {
            var path = WriteNewWorkbook();
            using var first = Preview(path);
            using var other = Preview(path);
            var window = ExcelAuthoringCommands.ShowPreview(first);
            window.titleContent = new GUIContent(WindowTitle);
            var second = ExcelAuthoringCommands.ShowPreview(other);
            second.titleContent = new GUIContent(WindowTitle);
            try
            {
                second.Close();
                Assert.That(other.Result, Is.EqualTo(ExcelCommitResult.Cancelled));
                Assert.That(first.CanCommit, Is.True);
                window.position = new Rect(52, 66, 840, 470);
                window.Focus();
                var controls = window.rootVisualElement;
                yield return WaitForPreview(controls);
                var filter = controls.Q<Button>("preview-filter-2");
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = filter;
                    filter.SendEvent(submit);
                }
                var search = controls.Q<ToolbarSearchField>("preview-search");
                var status = controls.Q<Label>("preview-status");
                search.value = "missing";
                Assert.That(status.text, Does.Contain("整批 3 项").And.Contain("删除 1 项").And.Contain("显示 0 项"));
                Assert.That(controls.Q<Button>("preview-apply").enabledInHierarchy, Is.True);
                search.value = "1";
                Assert.That(status.text, Does.Contain("整批 3 项").And.Contain("删除 1 项").And.Contain("显示 1 项"));
                Assert.That(controls.Q<ListView>("preview-list").itemsSource.Count, Is.EqualTo(1));
                Assert.That(controls.Q<Label>("preview-summary").text, Does.Contain("删除 1"));
                Assert.That(controls.Q<Label>("preview-before").text, Does.Contain("old"));
                Assert.That(controls.Q<Label>("preview-after").text, Does.Contain("updated"));
                Assert.That(_owner.rows.Select(row => row.Id), Is.EqualTo(new[] { 1, 9 }));

                int notifications = 0;
                window.Applied += () => notifications++;
                typeof(ExcelPreviewWindow).GetMethod("ApplyPlan", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(window, null);
                Assert.That(first.Result, Is.EqualTo(ExcelCommitResult.Applied));
                Assert.That(notifications, Is.EqualTo(1));
                Assert.That(_owner.rows.Select(row => row.Id), Is.EqualTo(new[] { 1, 2 }));
                Assert.That(_owner.rows[0].Text, Is.EqualTo("updated"));
                Assert.That(EditorUtility.IsDirty(_owner), Is.False);
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                if (second)
                {
                    second.Close();
                }
            }
        }

        private static IEnumerator WaitForPreview(VisualElement root)
        {
            for (int i = 0; i < 60 && !(root.Q<Button>("preview-apply")?.worldBound.height > 0); i++)
            {
                yield return null;
            }
            Assert.That(root.Q<Button>("preview-apply")?.worldBound.height, Is.GreaterThan(0f));
        }

        [UnityTest]
        public IEnumerator PreviewSearchKeepsSourceIndicesAndOnlyUsesReliableTopLevelNames()
        {
            var before = new Dictionary<string, string>
            {
                ["herb"] = "Item:{\"Name\":\"银月草\",\"Price\":20}",
                ["map"] = "Item:{\"Name\":\"旧地图\"}",
                ["star"] = "Item:{\"Power\":1E+30,\"Name\":\"恒星\"}",
                ["shell"] = "Item:{\"name\":\"贝壳\"}"
            };
            var after = new Dictionary<string, string>
            {
                ["herb"] = "Item:{\"Name\":\"银月草\",\"Price\":35}",
                ["map"] = "Item:{\"Name\":\"海港地图\"}",
                ["star"] = "Item:{\"Power\":2E+30,\"Name\":\"超新星\"}",
                ["other"] = "Item:{\"Name\":\"银月草\",\"Tags\":[1,2]}",
                ["row:3"] = "Item:{\"Name\":\"" + new string('长', 16000) + "Moon\"}",
                ["duplicate"] = "Item:{\"Name\":\"歧义\",\"Name\":\"歧义\"}",
                ["mixed"] = "Item:{\"Name\":\"歧义\",\"name\":\"歧义\"}",
                ["nested"] = "Item:{\"Meta\":{\"Name\":\"歧义\"}}",
                ["broken"] = "Item:{\"Name\":\"歧义\"}{}",
                ["Assets/Data/items.json"] = "歧义"
            };
            using var plan = new ExcelImportPlan();
            typeof(ExcelImportPlan).GetMethod("Diff", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(plan, new object[] { before, after });
            var window = ExcelAuthoringCommands.ShowPreview(plan);
            window.titleContent = new GUIContent(WindowTitle);
            try
            {
                window.position = new Rect(52, 65, 840, 470);
                var root = window.rootVisualElement;
                yield return WaitForPreview(root);
                var search = root.Q<ToolbarSearchField>("preview-search");
                var list = root.Q<ListView>("preview-list");
                Assert.That(search, Is.Not.Null);
                void Find(string query, string key)
                {
                    search.value = query;
                    Assert.That(list.itemsSource.Count, Is.EqualTo(1), query);
                    Assert.That(root.Q<Label>("preview-heading").text, Does.EndWith(key), query);
                }

                Find(" HERB ", "herb");
                Assert.That(root.Q<Label>("preview-status").text, Is.EqualTo("当前计划无法应用"));
                Assert.That(root.Q<Button>("preview-apply").enabledInHierarchy, Is.False);
                search.value = "银月";
                Assert.That(list.itemsSource.Count, Is.EqualTo(2));
                Assert.That(root.Q<Label>("preview-before").text, Is.EqualTo(before["herb"]));
                Assert.That(root.Q<Label>("preview-after").text, Is.EqualTo(after["herb"]));
                Find("other", "other");
                search.value = "银月";
                Assert.That(root.Q<Label>("preview-heading").text, Does.EndWith("other"));
                Find("旧地图", "map");
                Find("海港", "map");
                Find("贝壳", "shell");
                Find("恒星", "star");
                Find("超新星", "star");
                Assert.That(root.Q("preview-differences"), Is.Null);
                Assert.That(root.Q("preview-fallback"), Is.Not.Null);
                Assert.That(root.Q<Label>("preview-after").text, Is.EqualTo(after["star"]));
                Find("moON", "row:3");
                Find("ROW:3", "row:3");
                Find("data/items", "Assets/Data/items.json");
                search.value = "歧义";
                Assert.That(list.itemsSource, Is.Empty);
                Assert.That(root.Q("preview-heading"), Is.Null);
                Assert.That(root.Q("preview-after"), Is.Null);
                Find("broken", "broken");
                search.value = "";
                Assert.That(list.itemsSource.Count, Is.EqualTo(plan.Changes.Count));
                Assert.That(root.Q<Label>("preview-heading").text, Does.EndWith("broken"));
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator ChangeSummaryHighlightsOnlyUnambiguousFieldsAndAlwaysRetainsOriginalSnapshots()
        {
            const string From = "Item:{\"Name\":\"银月草\",\"Price\":20,\"Code\":9007199254740993,\"Note\":null," +
                "\"Gone\":null,\"Stamp\":\"2023-05-06T11:45:00Z\",\"Ref\":\"a:b\"}";
            const string To = "Item:{\"Name\":\"银月草\",\"Price\":35,\"Code\":\"9007199254740993\",\"Note\":\"\"," +
                "\"New\":null,\"Stamp\":\"2023-05-06T11:45:00Z\",\"Ref\":\"a:b\\\"\"}";
            var before = new Dictionary<string, string>
            {
                ["herb"] = From,
                ["class"] = From,
                ["changedNested"] = "Items.First:{\"Meta\":{\"Price\":1}}",
                ["order"] = "Item:{\"x\":1,\"y\":2}",
                ["duplicate"] = From,
                ["nested"] = From,
                ["rounding"] = From,
                ["large"] = From,
                ["broken"] = From
            };
            var after = new Dictionary<string, string>
            {
                ["herb"] = To,
                ["class"] = "Other:{\"Price\":35}",
                ["changedNested"] = "Items.Second:{\"Meta\":{\"Price\":1}}",
                ["order"] = "Item:{\"y\":2,\"x\":1}",
                ["duplicate"] = "Item:{\"Price\":1,\"Price\":35}",
                ["nested"] = "Item:{\"Meta\":{\"Price\":35}}",
                ["rounding"] = "Item:{\"Price\":1.000000000000000000000000000000001}",
                ["large"] = "Item:{\"Note\":\"" + new string('草', 16000) + "\"}",
                ["broken"] = "Item:{"
            };
            using var plan = new ExcelImportPlan();
            typeof(ExcelImportPlan).GetMethod("Diff", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(plan, new object[] { before, after });
            var window = ExcelAuthoringCommands.ShowPreview(plan);
            window.titleContent = new GUIContent(WindowTitle);
            try
            {
                window.position = new Rect(52, 65, 840, 470);
                var root = window.rootVisualElement;
                yield return WaitForPreview(root);
                var list = root.Q<ListView>("preview-list");
                Assert.That(list.itemsSource.Count, Is.EqualTo(before.Count));
                for (int row = 0; row < plan.Changes.Count; row++)
                {
                    list.SetSelection(row);
                    var change = plan.Changes[row];
                    var diff = root.Q("preview-differences");
                    if (change.Key == "herb")
                    {
                        Assert.That(diff, Is.Not.Null);
                        var cells = diff.Query<Label>().ToList().Select(label => label.text).ToList();
                        CollectionAssert.AreEqual(new[]
                        {
                            "字段", "修改前", "修改后",
                            "Price", "20", "35",
                            "Code", "9007199254740993", "\"9007199254740993\"",
                            "Note", "null", "\"\"",
                            "Gone", "null", "（缺失）",
                            "Ref", "\"a:b\"", "\"a:b\\\"\"",
                            "New", "（缺失）", "null"
                        }, cells);
                        Assert.That(cells, Does.Not.Contain("Name").And.Not.Contain("Stamp"));
                        var original = root.Q<Foldout>("preview-original");
                        Assert.That(original.value, Is.False);
                        original.value = true;
                    }
                    else
                    {
                        Assert.That(diff, Is.Null, change.Key);
                        string reason = change.Key switch
                        {
                            "class" or "changedNested" => "条目类型已变更，原引用可能失效",
                            "duplicate" => "字段名重复",
                            "nested" => "嵌套",
                            "rounding" => "精度",
                            "large" => "过长",
                            "broken" => "完整",
                            "order" => "顺序",
                            _ => throw new InvalidOperationException(change.Key)
                        };
                        Assert.That(root.Q<Label>("preview-fallback")?.text, Does.Contain(reason), change.Key);
                        Assert.That(change.Kind, Is.EqualTo(ExcelChangeKind.Update));
                    }

                    Assert.That(root.Q<Label>("preview-before").text, Is.EqualTo(change.Before));
                    Assert.That(root.Q<Button>("preview-after-copy").enabledInHierarchy, Is.True);
                    if (change.Key != "large")
                    {
                        Assert.That(root.Q<Label>("preview-after").text, Is.EqualTo(change.After));
                    }
                    Assert.That(change.After, Is.EqualTo(after[change.Key]));
                }
                Assert.That(plan.Result, Is.EqualTo(ExcelCommitResult.Pending));
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator PreviewReportsAppliedOnceEvenWhenStagingCleanupFails()
        {
            using var plan = new ExcelImportPlan();
            const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            int writes = 0;
            Action apply = () => writes++;
            Action release = () => throw new IOException("Fixture cleanup failure");
            plan.GetType().GetMethod("Prepare", PrivateInstance).Invoke(plan, new object[] { apply, release });
            var windowType = typeof(ExcelPreviewWindow);
            var window = ExcelAuthoringCommands.ShowPreview(plan);
            window.titleContent = new GUIContent(WindowTitle);
            try
            {
                yield return WaitForPreview(window.rootVisualElement);
                int notifications = 0;
                window.Applied += () => notifications++;
                var applyPlan = windowType.GetMethod("ApplyPlan", PrivateInstance);
                applyPlan.Invoke(window, null);
                applyPlan.Invoke(window, null);
                Assert.That(writes, Is.EqualTo(1));
                Assert.That(notifications, Is.EqualTo(1));
                Assert.That(window, Is.Not.Null);
                Assert.That(windowType.GetField("_applyError", PrivateInstance).GetValue(window),
                    Does.Contain("Fixture cleanup failure"));
                var root = window.rootVisualElement;
                Assert.That(root.Q<Label>("preview-status").text, Is.EqualTo("已应用，暂存清理失败"));
                Assert.That(root.Q<Button>("preview-apply").enabledInHierarchy, Is.False);
                Assert.That(root.Q<Label>("preview-raw").text, Does.Contain("Fixture cleanup failure"));
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
            }
        }
        private string UseStandaloneRows()
        {
            AssetDatabase.CreateFolder(_assetFolder, "Entries");
            string folder = _assetFolder + "/Entries";
            var rows = _owner.rows.Select(Object.Instantiate).ToArray();
            _owner.rows.Clear();
            foreach (var row in rows)
            {
                row.name = "Standalone-" + row.Id;
                AssetDatabase.CreateAsset(row, folder + "/" + row.Id + ".asset");
                _owner.rows.Add(row);
            }
            EditorUtility.SetDirty(_owner);
            AssetDatabase.SaveAssetIfDirty(_owner);
            return folder;
        }
        [Test]
        public void ExplicitOwnedFolderUpdatesAddsDeletesStandaloneAssetsAndKeepsGuid()
        {
            string folder = UseStandaloneRows();
            string guid = AssetDatabase.AssetPathToGUID(folder + "/1.asset");
            var changed = Object.Instantiate(_owner.rows[0]);
            var added = ScriptableObject.CreateInstance<AssetRow>();
            string path = Path.Combine(_diskFolder, "standalone.xlsx");
            try
            {
                changed.Text = "standalone updated";
                added.Id = 2;
                ExcelAuthoring.ScriptableObjectToExcel(new List<AssetRow> { changed, added }, path);
            }
            finally
            {
                Object.DestroyImmediate(changed);
                Object.DestroyImmediate(added);
            }
            using (var plan = Preview(path, folder, row => row.Parent = _owner))
            {
                Assert.That(plan.Errors, Is.Empty);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            }
            Assert.That(AssetDatabase.AssetPathToGUID(folder + "/1.asset"), Is.EqualTo(guid));
            Assert.That(AssetDatabase.LoadAssetAtPath<AssetRow>(folder + "/1.asset").Text, Is.EqualTo("standalone updated"));
            Assert.That(AssetDatabase.LoadAssetAtPath<AssetRow>(folder + "/2.asset").Parent, Is.SameAs(_owner));
            Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(folder + "/9.asset")), Is.False);
            Assert.That(_owner.rows.Select(r => r.Id), Is.EqualTo(new[] { 1, 2 }));
        }
        [Test]
        public void MainAssetsOutsideExplicitFolderAreNeverUpdatedOrDeleted()
        {
            string folder = UseStandaloneRows();
            string path = WriteNewWorkbook();
            byte[] rootBefore = OwnerBytes();
            byte[] itemBefore = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(folder + "/1.asset"));
            using (var plan = Preview(path, _assetFolder))
            {
                Assert.That(plan.Errors.Any(e => e.Contains("仅适用于明确归属的资产")), Is.True);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }
            Assert.That(OwnerBytes(), Is.EqualTo(rootBefore));
            Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(folder + "/1.asset")), Is.EqualTo(itemBefore));
            Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(folder + "/9.asset")), Is.True);
        }
        [Test]
        public void ReferenceToPendingRemovalIsRejectedBeforeAnyAssetWrite()
        {
            string path = Path.Combine(_diskFolder, "deleted-reference.xlsx");
            var changed = Object.Instantiate(_owner.rows[0]);
            try
            {
                changed.Reference = _owner.rows[1];
                ExcelAuthoring.ScriptableObjectToExcel(new List<AssetRow> { changed }, path);
            }
            finally
            {
                Object.DestroyImmediate(changed);
            }
            byte[] before = OwnerBytes();
            using (var plan = Preview(path))
            {
                Assert.That(plan.Errors.Any(e => e.Contains("Reference") && e.Contains("待删除")), Is.True);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }
            Assert.That(OwnerBytes(), Is.EqualTo(before));
            Assert.That(_owner.rows.Select(r => r.Id), Is.EqualTo(new[] { 1, 9 }));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DeletingNewReferenceAfterPreviewRejectsCommitAndPreservesOriginalTarget(bool plainList)
        {
            string referencePath = _assetFolder + "/NewReference.asset";
            var reference = ScriptableObject.CreateInstance<AssetRow>();
            reference.Id = 42;
            AssetDatabase.CreateAsset(reference, referencePath);
            string path = Path.Combine(_diskFolder, "stale-reference.xlsx");
            byte[] before = OwnerBytes();
            var original = new ReferenceRow { Id = 1 };
            var values = new List<ReferenceRow> { original };
            ExcelImportPlan preview;
            if (plainList)
            {
                ExcelAuthoring.ListToExcel(new[] { new ReferenceRow { Id = 1, Reference = reference } }, path);
                preview = ExcelAuthoring.PreviewList(path, values);
            }
            else
            {
                var changed = Object.Instantiate(_owner.rows[0]);
                try
                {
                    changed.Reference = reference;
                    ExcelAuthoring.ScriptableObjectToExcel(new List<AssetRow> { changed, _owner.rows[1] }, path);
                }
                finally
                {
                    Object.DestroyImmediate(changed);
                }
                preview = Preview(path, initialize: row => row.Parent = _owner);
            }
            using (var plan = preview)
            {
                Assert.That(plan.Errors, Is.Empty);
                Assert.That(AssetDatabase.DeleteAsset(referencePath), Is.True);
                Assert.That(OwnerBytes(), Is.EqualTo(before));
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
                Assert.That(plan.Errors, Is.Not.Empty);
            }
            Assert.That(OwnerBytes(), Is.EqualTo(before));
            Assert.That(_owner.rows.Select(r => r.Id), Is.EqualTo(new[] { 1, 9 }));
            Assert.That(_owner.rows[0].Reference, Is.Null);
            Assert.That(values[0], Is.SameAs(original));
            Assert.That(values[0].Reference, Is.Null);
        }

#if UNITY_EDITOR_WIN
        private delegate void RestoreFile(string path, byte[] original, ref int remainingWaitMs);

        [Test]
        public void RollbackNeverRetriesAnUnreadableFileWithoutAContentSnapshot()
        {
            // 公开提交结果不暴露整批回滚的剩余等待预算，需直接检验首次读取失败时没有消耗预算。
            var method = typeof(ExcelAuthoring).GetMethod(
                "RestoreAssetFile", BindingFlags.Static | BindingFlags.NonPublic);
            var restore = (RestoreFile)method.CreateDelegate(typeof(RestoreFile));
            string path = Path.Combine(_diskFolder, "exclusive.asset");
            var original = new byte[] { 1 };
            var external = new byte[] { 3 };
            int remainingWaitMs = 150;
            using (var writer = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                writer.WriteByte(2);
                writer.Flush();
                Assert.Throws<IOException>(() => restore(path, original, ref remainingWaitMs));
                // 首次读取就失败，等待解锁后无法区分导入产物和另一个写者的新内容。
                writer.Position = 0;
                writer.Write(external, 0, external.Length);
            }
            CollectionAssert.AreEqual(external, File.ReadAllBytes(path));
            Assert.That(remainingWaitMs, Is.EqualTo(150));
        }
#endif

        [Test]
        public void InjectedFailureAfterCreatingAnAssetRestoresOriginalsAndRemovesOwnedNewAsset()
        {
            string folder = UseStandaloneRows();
            var previous = _owner.rows.ToArray();
            var originalFiles = new Dictionary<string, byte[]>();
            foreach (var path in previous.Select(AssetDatabase.GetAssetPath).Concat(new[] { AssetDatabase.GetAssetPath(_owner) }))
            {
                originalFiles.Add(path, File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path)));
                originalFiles.Add(path + ".meta", File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta")));
            }
            var staged = new List<AssetRow> { Object.Instantiate(previous[0]), ScriptableObject.CreateInstance<AssetRow>(), ScriptableObject.CreateInstance<AssetRow>() };
            try
            {
                staged[0].Text = "partially updated before failure";
                staged[1].Id = 2;
                staged[2].Id = 3;
                foreach (var row in staged)
                {
                    row.Parent = _owner;
                    row.hideFlags = HideFlags.HideAndDontSave;
                }
                var existing = previous.ToDictionary(row => row.Id.ToString());
                var destinations = new Dictionary<string, string> { ["1"] = folder + "/1.asset", ["2"] = folder + "/2.asset" };
                // 公开预览会为每行生成目标路径，只有直接注入缺键才能在更新 1、实际创建 2 后确定性触发回滚。
                var apply = typeof(ExcelAuthoring).GetMethod(
                    "ApplyAssets", BindingFlags.Static | BindingFlags.NonPublic)
                    .MakeGenericMethod(typeof(AssetRow));
                var failure = Assert.Throws<TargetInvocationException>(() => apply.Invoke(null, new object[]
                {
                    _owner.rows, _owner, typeof(Owner).GetField(nameof(Owner.rows)), previous, staged,
                    existing, destinations, originalFiles, folder
                }));
                Assert.That(failure.InnerException, Is.TypeOf<KeyNotFoundException>(), "A rollback failure must not be hidden by weakening this assertion.");
                foreach (var file in originalFiles)
                {
                    Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(file.Key)), Is.EqualTo(file.Value), file.Key);
                }

                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(folder + "/2.asset")), Is.False);
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(folder + "/2.asset.meta")), Is.False);
                Assert.That(_owner.rows.Select(row => row.Id), Is.EqualTo(new[] { 1, 9 }));
                Assert.That(AssetDatabase.LoadAssetAtPath<AssetRow>(folder + "/1.asset").Text, Is.EqualTo("old"));
            }
            finally
            {
                foreach (var row in staged)
                {
                    if (row != null)
                    {
                        Object.DestroyImmediate(row);
                    }
                }
            }
        }
    }
}
