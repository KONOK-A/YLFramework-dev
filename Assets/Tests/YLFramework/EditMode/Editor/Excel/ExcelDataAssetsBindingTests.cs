using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.DataAssets;
using YLFramework.Editor.DataAssets;
using YLFramework.Integrations.Excel.Editor;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Extensions.Data
{
    [TestFixture]
    [Category("YL.Module.Excel")]
    public class ExcelDataAssetsBindingTests
    {
        private ScriptableObjectConfigs _root;
        private string _folder;
        private string _workbook;
        private string _entries;
        private byte[] _original;
        [SetUp]
        public void SetUp()
        {
            string name = "YLExcelBinding-" + Guid.NewGuid().ToString("N");
            _folder = "Assets/" + name;
            AssetDatabase.CreateFolder("Assets", name);
            _root = ScriptableObject.CreateInstance<ScriptableObjectConfigs>();
            AssetDatabase.CreateAsset(_root, _folder + "/Root.asset");
            var sample = ScriptableObject.CreateInstance<ExcelBoundDataFixture>();
            try
            {
                var script = MonoScript.FromScriptableObject(sample);
                Assert.That(script, Is.Not.Null, "Fixture MonoScript must be genuinely imported by Unity.");
                ScriptableObjectConfigsController.SetDataType(_root, script);
                ScriptableObjectConfigsController.Save(_root);
            }
            finally
            {
                Object.DestroyImmediate(sample);
            }
            _entries = ScriptableObjectConfigsController.GetDataPath(_root);
            _original = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(_folder + "/Root.asset"));
            string output = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp/Extensions.Data.Excel/Unity", name);
            Directory.CreateDirectory(global::YLFramework.Testing.PackageTestPaths.Physical(output));
            _workbook = Path.Combine(output, "bound.xlsx");
            ExcelAuthoringTests.WriteWorkbook(_workbook, new[] { "id", "config_name", "power" }, new[] { "int", "string", "int" }, new object[] { 1, "bound data", 42 });
        }
        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(_entries) && AssetDatabase.IsValidFolder(_entries))
            {
                AssetDatabase.DeleteAsset(_entries);
            }

            if (!string.IsNullOrEmpty(_folder))
            {
                AssetDatabase.DeleteAsset(_folder);
            }
        }
        [UnityTest]
        public IEnumerator WorkbookPreviewUsesTheOriginalAssetWhenTheFormChangesOrCloses()
        {
            var existing = Resources.FindObjectsOfTypeAll<ExcelPreviewWindow>();
            var form = ScriptableObject.CreateInstance<DataAssetsWorkbookWindow>();
            ExcelPreviewWindow preview = null;
            try
            {
                form.SetRoot(null);
                form.ShowUtility();
                form.position = new Rect(65, 72, 360, 240);
                var root = form.rootVisualElement;
                yield return WaitFor(() => root.Q<Button>("workbook-preview")?.worldBound.height > 0);
                Assert.That(root.Q<Button>("workbook-export").enabledInHierarchy, Is.False);
                root.Q<ObjectField>("workbook-root").value = _root;
                var path = root.Q<TextField>("workbook-path");
                var hint = root.Q<Label>("workbook-path-issue");
                var browse = root.Q<Button>("workbook-browse");
                var menu = root.Q<Button>("workbook-menu");
                Assert.That(path.worldBound.center.y, Is.EqualTo(browse.worldBound.center.y).Within(1f));
                Assert.That(menu.worldBound.center.y, Is.EqualTo(browse.worldBound.center.y).Within(1f));
                Assert.That(menu.worldBound.width, Is.GreaterThanOrEqualTo(24f));
                var more = menu.Q(className: "yl-icon-ellipsis");
                Assert.That(more.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(more.worldBound.center.x, Is.EqualTo(menu.worldBound.center.x).Within(1));
                Assert.That(more.worldBound.center.y, Is.EqualTo(menu.worldBound.center.y).Within(1));
                Assert.That(root.Q<Button>("workbook-export").enabledInHierarchy, Is.True);
                Assert.That(root.Q<Button>("workbook-preview").enabledInHierarchy, Is.False);
                Assert.That(hint.ClassListContains("yl-warning"), Is.False, "未选择导入文件不应标成导出警告。");
                Assert.That(hint.ClassListContains("yl-error"), Is.False);
                path.value = Path.ChangeExtension(_workbook, ".csv");
                Assert.That(hint.ClassListContains("yl-warning") || hint.ClassListContains("yl-error"), Is.True);
                Assert.That(hint.text, Does.Contain(".xlsx"));
                Assert.That(root.Q<Button>("workbook-export").enabledInHierarchy, Is.True);
                Assert.That(root.Q<Button>("workbook-preview").enabledInHierarchy, Is.False);
                path.value = _workbook;
                Assert.That(path.tooltip, Is.EqualTo(_workbook));
                Assert.That(root.Q<Label>("workbook-root-path").tooltip, Is.EqualTo(AssetDatabase.GetAssetPath(_root)));
                Assert.That(root.Q("workbook-output").Q<Label>().text, Does.Contain("整个工作簿").And.Contain("工作表").And.Contain("格式"));
                Submit(root, "workbook-preview");
                preview = Resources.FindObjectsOfTypeAll<ExcelPreviewWindow>().Except(existing).Single();
                var plan = preview.Plan;
                Assert.That(plan.CanCommit, Is.True);
                Assert.That(_root.configs, Is.Empty);
                Assert.That(DataAssetsWorkbookMemory.TryGetPath(_root, out _), Is.False);

                form.SetRoot(null);
                Assert.That(path.value, Is.Empty);
                form.Close();
                preview.position = new Rect(65, 76, 440, 320);
                var controls = preview.rootVisualElement;
                yield return WaitFor(() => controls.Q<Button>("preview-switch")?.worldBound.height > 0);
                Assert.That(controls.Q<Label>("preview-target").text, Is.EqualTo(AssetDatabase.GetAssetPath(_root)));
                Assert.That(controls.Q<Label>("preview-source").text, Is.EqualTo(_workbook));
                var search = controls.Q<ToolbarSearchField>("preview-search");
                search.value = "unknown";
                Assert.That(controls.Q<ListView>("preview-list").itemsSource, Is.Empty);
                search.value = "Bound";
                Assert.That(controls.Q<ListView>("preview-list").itemsSource.Count, Is.EqualTo(1));
                Submit(controls, "preview-switch");
                yield return WaitFor(() => controls.Q("preview-details").worldBound.width > 380);
                Assert.That(controls.Q<Label>("preview-after").text, Does.Contain("bound data"));

                // 经过确认的提交入口。原生确认框的取消和继续另由交互宿主实测。
                typeof(ExcelPreviewWindow).GetMethod("ApplyPlan", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(preview, null);
                Assert.That(plan.Result, Is.EqualTo(ExcelCommitResult.Applied));
                Assert.That(_root.GetScriptableObjectData<ExcelBoundDataFixture>(1).power, Is.EqualTo(42));
                Assert.That(DataAssetsWorkbookMemory.TryGetPath(_root, out var remembered), Is.True);
                Assert.That(remembered, Is.EqualTo(Path.GetFullPath(_workbook)));
            }
            finally
            {
                if (preview)
                {
                    preview.Close();
                }
                if (form)
                {
                    form.Close();
                }
                DataAssetsWorkbookMemory.Forget(_root);
            }

            static IEnumerator WaitFor(Func<bool> ready)
            {
                for (int i = 0; i < 60 && !ready(); i++)
                {
                    yield return null;
                }
                Assert.That(ready(), Is.True);
            }

            static void Submit(VisualElement root, string name)
            {
                var button = root.Q<Button>(name);
                Assert.That(button.enabledInHierarchy, Is.True);
                using var submit = NavigationSubmitEvent.GetPooled();
                submit.target = button;
                button.SendEvent(submit);
            }
        }

        [Test]
        public void OneWorkbookEntryWithAndWithoutLocalization()
        {
            foreach (var assembly in new[] { typeof(DataAssetsExcelCommands).Assembly, typeof(global::YLFramework.Resource.ResourceSystem).Assembly })
            {
                Assert.That(assembly.GetReferencedAssemblies().Any(reference =>
                    reference.Name.StartsWith("YLFramework.Localization", StringComparison.Ordinal) ||
                    reference.Name.StartsWith("Unity.Localization", StringComparison.Ordinal)), Is.False);
            }

            using var plan = DataAssetsExcelCommands.PreviewImport(_root, _workbook);
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            var expected = _root.GetScriptableObjectData<ExcelBoundDataFixture>(1);
            Assert.That(expected.power, Is.EqualTo(42));
            var output = Path.ChangeExtension(_workbook, ".round-trip.xlsx");
            try
            {
                DataAssetsExcelCommands.Export(_root, output);
                using var echo = DataAssetsExcelCommands.PreviewImport(_root, output);
                Assert.That(echo.Errors, Is.Empty);
                Assert.That(echo.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
                Assert.That(_root.GetScriptableObjectData(1), Is.SameAs(expected));
                Assert.That(expected.power, Is.EqualTo(42));
            }
            finally
            {
                DataAssetsWorkbookMemory.Forget(_root);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void MissingOrConflictingIdsCannotPublishPartialRows(bool missing)
        {
            string workbook = Path.ChangeExtension(_workbook, ".invalid.xlsx");
            if (missing)
            {
                ExcelAuthoringTests.WriteWorkbook(workbook, new[] { "power" }, new[] { "int" }, new object[] { 5 });
            }
            else
            {
                ExcelAuthoringTests.WriteWorkbook(workbook, new[] { "id", "power" }, new[] { "int", "int" },
                    new object[] { 1, 5 }, new object[] { 1, 6 });
            }
            using var plan = DataAssetsExcelCommands.PreviewImport(_root, workbook);
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            Assert.That(plan.Errors, Is.Not.Empty);
            Assert.That(_root.configs, Is.Empty);
            Assert.That(AssetDatabase.IsValidFolder(_entries), Is.False);
            var rootPath = global::YLFramework.Testing.PackageTestPaths.Physical(AssetDatabase.GetAssetPath(_root));
            Assert.That(File.ReadAllBytes(rootPath), Is.EqualTo(_original));
        }

        [Test]
        public void BaseListUsesBoundDerivedFieldsAndCreatesOwnedFolderOnlyAfterConfirmation()
        {
            using (var plan = DataAssetsExcelCommands.PreviewImport(_root, _workbook))
            {
                Assert.That(plan.Errors, Is.Empty);
                Assert.That(Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(_entries)), Is.False);
                Assert.That(plan.Commit(false), Is.EqualTo(ExcelCommitResult.Cancelled));
            }
            Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(_folder + "/Root.asset")), Is.EqualTo(_original));
            Assert.That(Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(_entries)), Is.False);
            using (var plan = DataAssetsExcelCommands.PreviewImport(_root, _workbook))
            {
                Assert.That(plan.Errors, Is.Empty);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            }
            Assert.That(_root.configs, Has.Count.EqualTo(1));
            Assert.That(_root.configs[0], Is.TypeOf<ExcelBoundDataFixture>());
            Assert.That(_root.configs[0].configName, Is.EqualTo("bound data"));
            Assert.That(((ExcelBoundDataFixture)_root.configs[0]).power, Is.EqualTo(42));
            Assert.That(_root.configs[0].parent, Is.SameAs(_root));
            Assert.That(AssetDatabase.GetAssetPath(_root.configs[0]), Is.EqualTo(_entries + "/1.asset"));
            Assert.That(_root.GetScriptableObjectData(1), Is.SameAs(_root.configs[0]));
        }
        [Test]
        public void BuiltInDataColumnsKeepTheirExistingWorkbookNames()
        {
            string workbook = Path.ChangeExtension(_workbook, ".columns.xlsx");
            ExcelAuthoringTests.WriteWorkbook(workbook, new[] { "id", "config_name", "des" },
                new[] { "int", "string", "string" }, new object[] { 1, "legacy name", "legacy description" });
            using var plan = DataAssetsExcelCommands.PreviewImport(_root, workbook);
            Assert.That(plan.Errors, Is.Empty);
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            var row = _root.configs.Single();
            Assert.That(row.configName, Is.EqualTo("legacy name"));
            Assert.That(row.description, Is.EqualTo("legacy description"));
        }

        [Test]
        public void InvalidTypeScriptGuidProducesVisibleFailureAndLeavesRootUnchanged()
        {
            _root.typeScriptGuid = "ffffffffffffffffffffffffffffffff";
            ScriptableObjectConfigsController.Save(_root);
            byte[] before = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(_folder + "/Root.asset"));
            using (var plan = DataAssetsExcelCommands.PreviewImport(_root, _workbook))
            {
                Assert.That(plan.Errors.Any(e => e.Contains("typeScriptGuid")), Is.True);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }
            Assert.That(_root.configs, Is.Empty);
            Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(_folder + "/Root.asset")), Is.EqualTo(before));
        }

        [Test]
        public void DuplicateDataAssetDiagnosticUsesOneBasedRowNumbers()
        {
            var first = ScriptableObjectConfigsController.CreateData(typeof(ExcelBoundDataFixture), _root);
            var second = ScriptableObjectConfigsController.CreateData(typeof(ExcelBoundDataFixture), _root);
            second.id = first.id;
            EditorUtility.SetDirty(second);
            ScriptableObjectConfigsController.Save(_root);

            using var plan = DataAssetsExcelCommands.PreviewImport(_root, _workbook);
            Assert.That(plan.Errors,
                Has.Some.Contains("第 2 行：ID 1 重复，首次出现在第 1 行。"));
        }
        [Test]
        public void SelectedRootWorkbookMenuReplacesDirectImportAndExportMenus()
        {
            const string WorkbookMenu = "Assets/YLFramework/编辑数据工作簿";
            var menus = TypeCache.GetMethodsWithAttribute<MenuItem>()
                .Where(method => method.DeclaringType.Assembly == typeof(DataAssetsWorkbookWindow).Assembly)
                .SelectMany(method => method.GetCustomAttributes<MenuItem>(),
                    (method, attribute) => (Method: method, Attribute: attribute))
                .ToArray();

            Assert.That(menus.Select(entry => (entry.Attribute.menuItem, entry.Attribute.validate, entry.Method.DeclaringType)),
                Is.EquivalentTo(new[]
                {
                    (WorkbookMenu, false, typeof(DataAssetsWorkbookWindow)),
                    (WorkbookMenu, true, typeof(DataAssetsWorkbookWindow)),
                    ("YLFramework/数据/Excel 数据工作簿", false, typeof(DataAssetsWorkbookWindow)),
                    ("YLFramework/数据/Excel 转 JSON", false, typeof(ExcelJsonWindow))
                }));

            var validate = menus.Single(entry => entry.Attribute.validate).Method;
            var selection = Selection.objects;
            var transient = ScriptableObject.CreateInstance<ScriptableObjectConfigs>();
            try
            {
                Selection.activeObject = _root;
                Assert.That(validate.Invoke(null, null), Is.True);
                Selection.activeObject = transient;
                Assert.That(validate.Invoke(null, null), Is.False);
                Selection.activeObject = null;
                Assert.That(validate.Invoke(null, null), Is.False);
            }
            finally
            {
                Selection.objects = selection;
                Object.DestroyImmediate(transient);
            }

            Assert.That(typeof(ScriptableObjectConfigsController).Assembly.GetReferencedAssemblies()
                .Any(reference => reference.Name == "YLFramework.Excel.Editor" || reference.Name == "MiniExcel"), Is.False);
        }
        [Test]
        public void ExplicitPreviewDoesNotPersistWorkbookPathInRuntimeRoot()
        {
            Assert.That(typeof(ScriptableObjectConfigs).GetField("excel_path"), Is.Null);
            byte[] before = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(_folder + "/Root.asset"));
            using (var plan = DataAssetsExcelCommands.PreviewImport(_root, _workbook))
            {
                Assert.That(plan.Errors, Is.Empty);
                Assert.That(plan.Commit(false), Is.EqualTo(ExcelCommitResult.Cancelled));
            }
            Assert.That(EditorJsonUtility.ToJson(_root), Does.Not.Contain("excel_path"));
            Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(_folder + "/Root.asset")), Is.EqualTo(before));
            Assert.That(Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(_entries)), Is.False);
        }
        [Test]
        public void WorkbookWindowCannotOverwriteAFileCreatedDuringExportOrRememberItsPath()
        {
            using var plan = DataAssetsExcelCommands.PreviewImport(_root, _workbook);
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            var row = _root.GetScriptableObjectData<ExcelBoundDataFixture>(1);
            string output = Path.ChangeExtension(_workbook, ".new.xlsx");
            byte[] external = { 1, 2, 3 };
            var form = ScriptableObject.CreateInstance<DataAssetsWorkbookWindow>();
            try
            {
                form.SetRoot(_root);
                Assert.That(File.Exists(output), Is.False);
                row.ExportingFlavor = () => File.WriteAllBytes(output, external);
                typeof(DataAssetsWorkbookWindow).GetMethod("ExportTo", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(form, new object[] { _root, output });

                Assert.That(File.ReadAllBytes(output), Is.EqualTo(external));
                Assert.That(Directory.GetFiles(Path.GetDirectoryName(output), ".*.tmp.xlsx"), Is.Empty);
                Assert.That(DataAssetsWorkbookMemory.TryGetPath(_root, out _), Is.False);

                // 不经窗口的直接导出仍按原契约替换整个工作簿。
                DataAssetsExcelCommands.Export(_root, output);
                using var echo = DataAssetsExcelCommands.PreviewImport(_root, output);
                Assert.That(echo.CanCommit, Is.True, string.Join("\n", echo.Errors));
                Assert.That(DataAssetsWorkbookMemory.TryGetPath(_root, out var remembered), Is.True);
                Assert.That(remembered, Is.EqualTo(Path.GetFullPath(output)));
            }
            finally
            {
                row.ExportingFlavor = null;
                Object.DestroyImmediate(form);
                DataAssetsWorkbookMemory.Forget(_root);
            }
        }

        [Test]
        public void WorkbookCommandRequiresFreshConfirmationIfTheSelectedFileChanges()
        {
            var export = typeof(DataAssetsExcelCommands).GetMethod("ExportWorkbook",
                BindingFlags.Static | BindingFlags.NonPublic);
            var captured = ExcelAuthoringTests.CaptureOutput(_workbook);
            byte[] external = { 9, 8, 7 };
            File.WriteAllBytes(_workbook, external);
            try
            {
                var error = Assert.Throws<TargetInvocationException>(() =>
                    export.Invoke(null, new[] { _root, captured }));
                Assert.That(error.InnerException, Is.InstanceOf<InvalidOperationException>());
                Assert.That(error.InnerException.Message, Is.EqualTo("changed during export"));
                Assert.That(File.ReadAllBytes(_workbook), Is.EqualTo(external));
                Assert.That(Directory.GetFiles(Path.GetDirectoryName(_workbook), ".*.tmp.xlsx"), Is.Empty);
                Assert.That(DataAssetsWorkbookMemory.TryGetPath(_root, out _), Is.False);

                export.Invoke(null, new[] { _root, ExcelAuthoringTests.CaptureOutput(_workbook) });
                using var echo = DataAssetsExcelCommands.PreviewImport(_root, _workbook);
                Assert.That(echo.CanCommit, Is.True, string.Join("\n", echo.Errors));
                Assert.That(DataAssetsWorkbookMemory.TryGetPath(_root, out var remembered), Is.True);
                Assert.That(remembered, Is.EqualTo(Path.GetFullPath(_workbook)));
            }
            finally
            {
                DataAssetsWorkbookMemory.Forget(_root);
            }
        }

        [Test]
        public void ExportRemembersWorkbookForRevealByAssetGuid()
        {
            string output = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp/Extensions.Data.Excel/Unity",
                Path.GetFileName(_folder), "exported.xlsx");
            Directory.CreateDirectory(global::YLFramework.Testing.PackageTestPaths.Physical(Path.GetDirectoryName(output)));
            try
            {
                DataAssetsExcelCommands.Export(_root, output);
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(output)), Is.True);
                Assert.That(DataAssetsWorkbookMemory.TryGetPath(_root, out var remembered), Is.True);
                Assert.That(remembered, Is.EqualTo(Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical(output))));
                Assert.That(DataAssetsWorkbookMemory.CanReveal(_root), Is.True);
                string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_root));
                Assert.That(AssetDatabase.MoveAsset(AssetDatabase.GetAssetPath(_root), _folder + "/Renamed.asset"), Is.Empty);
                Assert.That(AssetDatabase.AssetPathToGUID(_folder + "/Renamed.asset"), Is.EqualTo(guid));
                Assert.That(DataAssetsWorkbookMemory.TryGetPath(_root, out var afterMove), Is.True);
                Assert.That(afterMove, Is.EqualTo(Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical(output))));
            }
            finally
            {
                DataAssetsWorkbookMemory.Forget(_root);
            }
        }
    }
}
