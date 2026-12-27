#if UNITY_EDITOR && YL_DOMAIN_EXCEL_PACKAGE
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
using YLFramework.Buff;
using YLFramework.Editor.Domain;
using YLFramework.Mission;
using YLFramework.Skill;
using YLFramework.Integrations.DomainExcel.Editor;
using YLFramework.Integrations.Excel.Editor;

namespace YLFramework.Domain.Excel.Tests
{
    [Category("YL.Module.ExcelGameplay")]
    public class DomainExcelAssetTests
    {
        public sealed class SkillForExcel : SkillBase
        {
        }
        public sealed class BuffForExcel : BuffBase
        {
        }
        public sealed class MissionForExcel : MissionBase
        {
        }
        private string _folder, _path;
        [SetUp]
        public void Setup()
        {
            _folder = "Assets/DomainExcelFixture-" + Guid.NewGuid().ToString("N");
            // Equipment 的当前构建保护只登记本用例新建的独占目录。
            var equipmentOwner = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("YLFramework.Tests.EquipmentAcceptance.EquipmentSettings")).FirstOrDefault(t => t != null);
            equipmentOwner?.GetMethod("OwnPath").Invoke(null, new object[] { _folder });
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(_folder));
            _path = Path.Combine(Path.GetTempPath(), "domain-excel-native-" + Guid.NewGuid().ToString("N") + ".xlsx");
        }
        [TearDown]
        public void Cleanup()
        {
            if (AssetDatabase.IsValidFolder(_folder))
                AssetDatabase.DeleteAsset(_folder);
            if (File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(_path)))
                File.Delete(global::YLFramework.Testing.PackageTestPaths.Physical(_path));
        }

        // 只替换原生路径与确认框，保留交互导出所用的目标捕获和领域分派。
        internal static void ExportFromMenu(ScriptableObject root, string path, bool parameters, Func<string, bool> confirm)
        {
            var method = typeof(DomainExcelCommands).GetMethod("ExportWorkbook", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(method, Is.Not.Null);
            var export = (Action<ScriptableObject, string, bool, Func<string, bool>>)method.CreateDelegate(
                typeof(Action<ScriptableObject, string, bool, Func<string, bool>>));
            export(root, path, parameters, confirm);
        }

        [TestCase(typeof(SkillsConfig), false)]
        [TestCase(typeof(BuffsConfig), false)]
        [TestCase(typeof(MissionsConfig), false)]
        [TestCase(typeof(MissionsConfig), true)]
        public void MenuExportRejectsWorkbookChangesDuringConfirmation(Type type, bool parameters)
        {
            var root = ScriptableObject.CreateInstance(type);
            try
            {
                ExportFromMenu(root, "", parameters, _ => throw new InvalidOperationException());
                Assert.That(File.Exists(_path), Is.False);
                ExportFromMenu(root, _path, parameters, _ => throw new InvalidOperationException());
                var original = File.ReadAllBytes(_path);
                Assert.That(original.Length, Is.Positive);
                ExportFromMenu(root, _path, parameters, _ => false);
                CollectionAssert.AreEqual(original, File.ReadAllBytes(_path));
                var error = Assert.Throws<InvalidOperationException>(() => ExportFromMenu(root, _path, parameters, message =>
                {
                    Assert.That(message, Does.Contain("工作表").And.Contain("格式").And.Contain(Path.GetFullPath(_path)));
                    Assert.That(message.Contains(".params.xlsx"), Is.EqualTo(parameters));
                    File.WriteAllText(_path, "external");
                    return true;
                }));
                Assert.That(error.Message, Does.Contain("重新选择导出路径"));
                Assert.That(File.ReadAllText(_path), Is.EqualTo("external"));
                Assert.That(Directory.GetFiles(Path.GetDirectoryName(_path),
                    "." + Path.GetFileNameWithoutExtension(_path) + ".*.tmp.xlsx"), Is.Empty);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [TestCase("skills")]
        [TestCase("buffs")]
        [TestCase("missions")]
        public void ExplicitClassChangeSurvivesRefresh(string sheet)
        {
            switch (sheet)
            {
                case "skills":
                    CheckBinding<SkillsConfig, SkillConfigData>(sheet, root => root.skills, DomainExcelCommands.PreviewImport,
                        YLFramework.Editor.Skill.ScriptBindController.RefreshBindings, typeof(SkillBase), typeof(ImportedSkill),
                        typeof(SkillForExcel), nameof(SkillConfigData.skillClassFullName), nameof(SkillConfigData.skillClassGuid));
                    break;
                case "buffs":
                    CheckBinding<BuffsConfig, BuffConfigData>(sheet, root => root.buffs, DomainExcelCommands.PreviewImport,
                        YLFramework.Editor.Buff.ScriptBindController.RefreshBindings, typeof(BuffBase), typeof(BuffBase),
                        typeof(BuffForExcel), nameof(BuffConfigData.buffClassFullName), nameof(BuffConfigData.buffClassGuid));
                    break;
                case "missions":
                    CheckBinding<MissionsConfig, MissionConfigData>(sheet, root => root.missions, DomainExcelCommands.PreviewImport,
                        YLFramework.Editor.Mission.ScriptBindController.RefreshBindings, typeof(MissionBase), typeof(MissionBase),
                        typeof(MissionForExcel), nameof(MissionConfigData.missionTypeClassFullName), nameof(MissionConfigData.missionTypeGuid));
                    break;
                default:
                    Assert.Fail(sheet);
                    break;
            }
        }

        private void CheckBinding<TRoot, TRow>(string sheet, Func<TRoot, List<TRow>> rows,
            Func<TRoot, string, ExcelImportPlan> preview, Action<TRoot, DomainScriptIndex> refresh, Type baseType,
            Type scriptType, Type nestedType, string nameField, string guidField)
            where TRoot : ScriptableObject where TRow : ScriptableObject
        {
            var scriptGuid = AssetDatabase.FindAssets(scriptType.Name + " t:MonoScript").Single(key =>
            {
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(key));
                return script && script.GetClass() == scriptType;
            });
            var path = _folder + "/" + sheet + ".asset";
            var root = ScriptableObject.CreateInstance<TRoot>();
            AssetDatabase.CreateAsset(root, path);
            var row = ScriptableObject.CreateInstance<TRow>();
            var name = typeof(TRow).GetField(nameField);
            var guid = typeof(TRow).GetField(guidField);
            typeof(TRow).GetField("id").SetValue(row, 123);
            typeof(TRow).GetField("parent").SetValue(row, root);
            name.SetValue(row, scriptType.FullName);
            guid.SetValue(row, scriptGuid);
            AssetDatabase.AddObjectToAsset(row, root);
            rows(root).Add(row);
            EditorUtility.SetDirty(root);
            AssetDatabase.SaveAssetIfDirty(root);
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(row, out var originalGuid, out long originalId), Is.True);
            try
            {
                ImportAndRefresh(nestedType, "");
                ImportAndRefresh(scriptType, scriptGuid);
            }
            finally
            {
                Undo.ClearUndo(row);
                Undo.ClearUndo(root);
            }

            void ImportAndRefresh(Type selected, string expectedGuid)
            {
                var imported = UnityEngine.Object.Instantiate(row);
                try
                {
                    name.SetValue(imported, selected.FullName);
                    ExcelAuthoring.ScriptableObjectToExcel(new[] { imported }, _path, sheet);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(imported);
                }

                using (var plan = preview(root, _path))
                {
                    Assert.That(plan.Errors, Is.Empty);
                    Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
                }

                Assert.That(name.GetValue(row), Is.EqualTo(selected.FullName));
                Assert.That(guid.GetValue(row), Is.EqualTo(expectedGuid));
                // 只刷新夹具根，避免维护菜单扫描和修改其他项目资产。
                refresh(root, DomainScriptIndex.Rescan(baseType));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                root = AssetDatabase.LoadAssetAtPath<TRoot>(path);
                row = rows(root).Single();
                Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(row, out var key, out long id), Is.True);
                Assert.That((key, id), Is.EqualTo((originalGuid, originalId)));
                Assert.That(name.GetValue(row), Is.EqualTo(selected.FullName));
                Assert.That(guid.GetValue(row), Is.EqualTo(expectedGuid));
            }
        }

        [TestCase("skills", false)]
        [TestCase("skills", true)]
        [TestCase("buffs", false)]
        [TestCase("buffs", true)]
        [TestCase("missions", false)]
        [TestCase("missions", true)]
        public void WorkbookCannotOverwriteOrRemoveAnotherRootsRow(string sheet, bool remove)
        {
            switch (sheet)
            {
                case "skills":
                    CheckForeignRow<SkillsConfig, SkillConfigData>(sheet, remove, root => root.skills,
                        DomainExcelCommands.PreviewImport, nameof(SkillConfigData.skillClassFullName), typeof(SkillForExcel));
                    break;
                case "buffs":
                    CheckForeignRow<BuffsConfig, BuffConfigData>(sheet, remove, root => root.buffs,
                        DomainExcelCommands.PreviewImport, nameof(BuffConfigData.buffClassFullName), typeof(BuffForExcel));
                    break;
                case "missions":
                    CheckForeignRow<MissionsConfig, MissionConfigData>(sheet, remove, root => root.missions,
                        DomainExcelCommands.PreviewImport, nameof(MissionConfigData.missionTypeClassFullName), typeof(MissionForExcel));
                    break;
            }
        }

        private void CheckForeignRow<TRoot, TRow>(string sheet, bool remove, Func<TRoot, List<TRow>> rows,
            Func<TRoot, string, ExcelImportPlan> preview, string scriptField, Type script)
            where TRoot : ScriptableObject where TRow : ScriptableObject
        {
            var borrower = ScriptableObject.CreateInstance<TRoot>();
            var owner = ScriptableObject.CreateInstance<TRoot>();
            var path = _folder + "/Borrower.asset";
            AssetDatabase.CreateAsset(borrower, path);
            AssetDatabase.CreateAsset(owner, _folder + "/Owner.asset");
            var row = ScriptableObject.CreateInstance<TRow>();
            var id = typeof(TRow).GetField("id");
            var parent = typeof(TRow).GetField("parent");
            id.SetValue(row, 123);
            parent.SetValue(row, owner);
            AssetDatabase.AddObjectToAsset(row, borrower);
            rows(owner).Add(row);
            rows(borrower).Add(row);
            EditorUtility.SetDirty(owner);
            EditorUtility.SetDirty(borrower);
            AssetDatabase.SaveAssetIfDirty(owner);
            AssetDatabase.SaveAssetIfDirty(borrower);
            var bytes = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path));
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(row, out var guid, out long localId), Is.True);

            var input = UnityEngine.Object.Instantiate(row);
            try
            {
                id.SetValue(input, remove ? 456 : 123);
                typeof(TRow).GetField(scriptField).SetValue(input, script.FullName);
                ExcelAuthoring.ScriptableObjectToExcel(new[] { input }, _path, sheet);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(input);
            }

            using var plan = preview(borrower, _path);
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            Assert.That(string.Join("\n", plan.Errors), Does.Contain("归属"));
            Assert.That(rows(borrower).Single(), Is.SameAs(row));
            Assert.That(rows(owner).Single(), Is.SameAs(row));
            Assert.That(parent.GetValue(row), Is.SameAs(owner));
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(row, out var currentGuid, out long currentId), Is.True);
            Assert.That((currentGuid, currentId), Is.EqualTo((guid, localId)));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path)));
        }

        [Test]
        public void UnchangedImportedSkillStillRequiresAValidRuntimeClass()
        {
            var root = ScriptableObject.CreateInstance<SkillsConfig>();
            AssetDatabase.CreateAsset(root, _folder + "/unchanged.asset");
            var row = ScriptableObject.CreateInstance<SkillConfigData>();
            row.id = 120;
            row.parent = root;
            row.skillName = "unchanged invalid row";
            row.skillClassFullName = "Missing.Current.SkillClass";
            AssetDatabase.AddObjectToAsset(row, root);
            root.skills.Add(row);
            EditorUtility.SetDirty(root);
            AssetDatabase.SaveAssetIfDirty(root);
            ExcelAuthoring.ScriptableObjectToExcel(root.skills, _path, "skills");
            using (var canonical = ExcelAuthoring.PreviewScriptableObjects(_path, root.skills, root, sheetName: "skills"))
            {
                Assert.That(canonical.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            }
            ExcelAuthoring.ScriptableObjectToExcel(root.skills, _path, "skills");
            using (var echo = ExcelAuthoring.PreviewScriptableObjects(_path, root.skills, root, sheetName: "skills"))
            {
                Assert.That(echo.Changes, Is.Empty, "The regression must present an unchanged workbook row, not an incidental serialization difference.");
            }
            using var plan = DomainExcelCommands.PreviewImport(root, _path);
            Assert.That(plan.CanCommit, Is.False, "Every imported staged row must be checked, not only display differences.");
            Assert.That(plan.Errors.Any(error => error.Contains("Missing.Current.SkillClass")), Is.True);
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            Assert.That(root.skills.Single(), Is.SameAs(row));

            var repaired = UnityEngine.Object.Instantiate(row);
            try
            {
                repaired.skillClassFullName = typeof(SkillForExcel).FullName;
                ExcelAuthoring.ScriptableObjectToExcel(new[] { repaired }, _path, "skills");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(repaired);
            }
            using var repair = DomainExcelCommands.PreviewImport(root, _path);
            Assert.That(repair.Commit(true), Is.EqualTo(ExcelCommitResult.Applied), string.Join("\n", repair.Errors));
            Assert.That(root.skills.Single(), Is.SameAs(row));
            Assert.That(row.parent, Is.SameAs(root));
            Assert.That(row.skillClassFullName, Is.EqualTo(typeof(SkillForExcel).FullName));
        }

        [Test]
        public void DirtySiblingInRootFileBlocksCommitWithoutSavingItsChanges()
        {
            var path = _folder + "/WithSibling.asset";
            var root = ScriptableObject.CreateInstance<SkillsConfig>();
            AssetDatabase.CreateAsset(root, path);
            var sibling = ScriptableObject.CreateInstance<SkillConfigData>();
            sibling.skillName = "saved";
            AssetDatabase.AddObjectToAsset(sibling, root);
            EditorUtility.SetDirty(sibling);
            AssetDatabase.SaveAssetIfDirty(sibling);
            var input = ScriptableObject.CreateInstance<SkillConfigData>();
            try
            {
                input.id = 40;
                input.skillClassFullName = typeof(SkillForExcel).FullName;
                ExcelAuthoring.ScriptableObjectToExcel(new[] { input }, _path, "skills");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(input);
            }

            using var plan = DomainExcelCommands.PreviewImport(root, _path);
            Assert.That(plan.CanCommit, Is.True, string.Join("\n", plan.Errors));
            var bytes = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path));
            sibling.skillName = "unsaved";
            EditorUtility.SetDirty(sibling);
            Assert.That(EditorUtility.IsDirty(root), Is.False);
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            Assert.That(root.skills, Is.Empty);
            Assert.That(sibling.skillName, Is.EqualTo("unsaved"));
            Assert.That(EditorUtility.IsDirty(sibling), Is.True);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path)));
            using var stale = DomainExcelCommands.PreviewImport(root, _path);
            Assert.That(stale.CanCommit, Is.False);
        }

        [Test]
        public void ParameterImportCanUndoWithoutOpeningAWindow()
        {
            var root = ScriptableObject.CreateInstance<MissionsConfig>();
            root.parameters.Add(new MissionParameter { name = "before" });
            AssetDatabase.CreateAsset(root, _folder + "/undo.asset");
            DomainExcelCommands.ExportParameters(new[] { new MissionParameter { name = "after" } }, _path);
            try
            {
                using var plan = DomainExcelCommands.PreviewParameters(root, _path);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
                Assert.That(root.GetMissionParam("after"), Is.Not.Null);
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(root.GetMissionParam("before"), Is.Not.Null);
                Assert.That(root.GetMissionParam("after"), Is.Null);
                Undo.PerformRedo();
                Assert.That(root.GetMissionParam("before"), Is.Null);
                Assert.That(root.GetMissionParam("after"), Is.Not.Null);
            }
            finally
            {
                Undo.ClearUndo(root);
            }
        }

        [UnityTest]
        public IEnumerator EntriesWindowOwnsAndCancelsTheSelectedRootPlan()
        {
            var root = ScriptableObject.CreateInstance<SkillsConfig>();
            AssetDatabase.CreateAsset(root, _folder + "/window.asset");
            var row = ScriptableObject.CreateInstance<SkillConfigData>();
            try
            {
                row.id = 11;
                row.skillName = "霜冻新星";
                row.skillClassFullName = typeof(SkillForExcel).FullName;
                ExcelAuthoring.ScriptableObjectToExcel(new[] { row }, _path, "skills");
                var window = DomainExcelCommands.ShowEntriesPreview(root, _path);
                var plan = window.Plan;
                try
                {
                    Assert.That(plan.CanCommit, Is.True, string.Join("\n", plan.Errors));
                    var controls = window.rootVisualElement;
                    for (int i = 0; i < 60 && controls.Q("preview-search") == null; i++)
                    {
                        yield return null;
                    }
                    var search = controls.Q<ToolbarSearchField>("preview-search");
                    Assert.That(search, Is.Not.Null);
                    search.value = "不存在的技能";
                    Assert.That(controls.Q<ListView>("preview-list").itemsSource, Is.Empty);
                    search.value = "新星";
                    Assert.That(controls.Q<Label>("preview-heading").text, Does.EndWith("11"));
                }
                finally
                {
                    window.Close();
                }
                Assert.That(plan.Result, Is.EqualTo(ExcelCommitResult.Cancelled));
                Assert.That(root.skills, Is.Empty);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(row);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CommitChecksRootAndInvalidatesWithoutWindow(bool replaceList)
        {
            var path = _folder + "/parameter-commit.asset";
            var root = ScriptableObject.CreateInstance<MissionsConfig>();
            var original = new MissionParameter { name = "old" };
            root.parameters.Add(original);
            AssetDatabase.CreateAsset(root, path);
            var target = root.parameters;
            Assert.That(root.GetMissionParam("old"), Is.SameAs(original));
            var physical = global::YLFramework.Testing.PackageTestPaths.Physical(path);
            var before = File.ReadAllBytes(physical);
            DomainExcelCommands.ExportParameters(new[] { new MissionParameter { name = "new" } }, _path);
            using var plan = DomainExcelCommands.PreviewParameters(root, _path);
            Assert.That(plan.CanCommit, Is.True, string.Join("\n", plan.Errors));
            if (replaceList)
            {
                root.parameters = new List<MissionParameter>(target);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
                Assert.That(plan.Errors, Is.Not.Empty);
                Assert.That(target.Single(), Is.SameAs(original));
                Assert.That(root.parameters.Single(), Is.SameAs(original));
                Assert.That(File.ReadAllBytes(physical), Is.EqualTo(before));
                return;
            }

            try
            {
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
                Assert.That(root.GetMissionParam("old"), Is.Null);
                Assert.That(root.GetMissionParam("new"), Is.SameAs(root.parameters.Single()));
                Assert.That(EditorUtility.IsDirty(root), Is.False);
                Assert.That(File.ReadAllBytes(physical), Is.Not.EqualTo(before));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                root = AssetDatabase.LoadAssetAtPath<MissionsConfig>(path);
                Assert.That(root.parameters.Single().name, Is.EqualTo("new"));
            }
            finally
            {
                Undo.ClearUndo(root);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RootParameterPlanRechecksDirtyStateAndNewConditionReferencesBeforeWriting(bool newReference)
        {
            var root = ScriptableObject.CreateInstance<MissionsConfig>();
            root.parameters.Add(new MissionParameter { name = "keep" });
            root.parameters.Add(new MissionParameter { name = "remove" });
            AssetDatabase.CreateAsset(root, _folder + "/parameters.asset");
            var row = ScriptableObject.CreateInstance<MissionConfigData>();
            row.id = 130;
            row.parent = root;
            row.missionTypeClassFullName = typeof(MissionBase).FullName;
            AssetDatabase.AddObjectToAsset(row, root);
            root.missions.Add(row);
            EditorUtility.SetDirty(root);
            AssetDatabase.SaveAssetIfDirty(root);
            DomainExcelCommands.ExportParameters(new[] { new MissionParameter { name = "keep" } }, _path);
            using var plan = DomainExcelCommands.PreviewParameters(root, _path);
            Assert.That(plan.CanCommit, Is.True);
            if (newReference)
            {
                row.conditions.Add(new MissionCondition { paramName = "remove" });
                EditorUtility.SetDirty(row);
                AssetDatabase.SaveAssetIfDirty(row);
            }
            else
            {
                root.displayName = "unsaved root change";
                EditorUtility.SetDirty(root);
            }
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            Assert.That(root.parameters.Select(parameter => parameter.name), Is.EqualTo(new[] { "keep", "remove" }));
            Assert.That(plan.Errors, Is.Not.Empty);
            Assert.That(typeof(DomainExcelCommands).GetNestedType("ParameterPreview", BindingFlags.NonPublic), Is.Null,
                "Parameter imports use the existing public Excel preview, not a second window.");
        }

        [Test]
        public void NewSkillUsesImportedClassAfterInitializeAndCancelDoesNotCreateAssets()
        {
            var root = ScriptableObject.CreateInstance<SkillsConfig>();
            AssetDatabase.CreateAsset(root, _folder + "/skills.asset");
            var data = ScriptableObject.CreateInstance<SkillConfigData>();
            try
            {
                data.id = 100;
                data.skillName = "xlsx skill";
                data.skillClassFullName = typeof(SkillForExcel).FullName;
                ExcelAuthoring.ScriptableObjectToExcel(new[] { data }, _path, "skills");
                using (var cancel = DomainExcelCommands.PreviewImport(root, _path))
                {
                    Assert.That(cancel.Errors, Is.Empty);
                    Assert.That(cancel.Commit(false), Is.EqualTo(ExcelCommitResult.Cancelled));
                    Assert.That(root.skills, Is.Empty);
                }
                using var apply = DomainExcelCommands.PreviewImport(root, _path);
                Assert.That(apply.Errors, Is.Empty);
                Assert.That(apply.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
                Assert.That(root.skills[0].skillClassFullName, Is.EqualTo(data.skillClassFullName));
                Assert.That(root.skills[0].parent, Is.SameAs(root));
                Assert.That(AssetDatabase.IsSubAsset(root.skills[0]), Is.True);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(data);
            }
        }

        [Test]
        public void BuffEffectIdsUseRealAssetsAndUnknownIdsCannotCommit()
        {
            var root = ScriptableObject.CreateInstance<BuffsConfig>();
            AssetDatabase.CreateAsset(root, _folder + "/buffs.asset");
            var occupied = new HashSet<int>();
            foreach (var guid in AssetDatabase.FindAssets("t:EffectData"))
            {
                var asset = AssetDatabase.LoadAssetAtPath<EffectData>(AssetDatabase.GUIDToAssetPath(guid));
                if (asset)
                    occupied.Add(asset.id);
            }
            var id = int.MinValue;
            while (occupied.Contains(id))
                id++;
            var effect = ScriptableObject.CreateInstance<EffectData>();
            effect.id = id;
            AssetDatabase.CreateAsset(effect, _folder + "/effect.asset");
            var data = ScriptableObject.CreateInstance<BuffConfigData>();
            var unknown = ScriptableObject.CreateInstance<EffectData>();
            try
            {
                data.id = 100;
                data.buffClassFullName = typeof(BuffBase).FullName;
                data.effects.Add(effect);
                ExcelAuthoring.ScriptableObjectToExcel(new[] { data }, _path, "buffs");
                using (var apply = DomainExcelCommands.PreviewImport(root, _path))
                {
                    Assert.That(apply.Errors, Is.Empty);
                    Assert.That(apply.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
                }
                Assert.That(root.buffs[0].effects[0], Is.SameAs(effect));
                do
                {
                    id++;
                } while (occupied.Contains(id));
                unknown.id = id;
                data.effects.Clear();
                data.effects.Add(unknown);
                ExcelAuthoring.ScriptableObjectToExcel(new[] { data }, _path, "buffs");
                using var invalid = DomainExcelCommands.PreviewImport(root, _path);
                Assert.That(invalid.Errors, Is.Not.Empty);
                Assert.That(invalid.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
                Assert.That(root.buffs[0].effects[0], Is.SameAs(effect));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(data);
                UnityEngine.Object.DestroyImmediate(unknown);
            }
        }

        [Test]
        public void MissionImportReadsActualConditionArrayAndRejectsUnknownParameterWithoutChangingRoot()
        {
            var root = ScriptableObject.CreateInstance<MissionsConfig>();
            root.parameters.Add(new MissionParameter { name = "amount", type = MissionParamType.Int });
            AssetDatabase.CreateAsset(root, _folder + "/missions.asset");
            var data = ScriptableObject.CreateInstance<MissionConfigData>();
            try
            {
                data.id = 100;
                data.missionName = "xlsx mission";
                data.missionTypeClassFullName = typeof(MissionBase).FullName;
                data.conditions.Add(new MissionCondition { paramName = "amount", compareType = CompareType.GreaterEqual, target = 2 });
                var jsonProperty = typeof(MissionCondition).GetField(nameof(MissionCondition.paramName)).GetCustomAttributes(false)
                    .Single(attribute => attribute.GetType().FullName == "Newtonsoft.Json.JsonPropertyAttribute");
                Assert.That(jsonProperty.GetType().GetProperty("PropertyName").GetValue(jsonProperty), Is.EqualTo("param_name"),
                    "Nested snapshots retain the shipped Mission JSON key.");
                ExcelAuthoring.ScriptableObjectToExcel(new[] { data }, _path, "missions");
                using (var cancel = DomainExcelCommands.PreviewImport(root, _path))
                {
                    Assert.That(cancel.Errors, Is.Empty);
                    Assert.That(cancel.Commit(false), Is.EqualTo(ExcelCommitResult.Cancelled));
                    Assert.That(root.missions, Is.Empty);
                }
                using (var apply = DomainExcelCommands.PreviewImport(root, _path))
                {
                    Assert.That(apply.Errors, Is.Empty);
                    Assert.That(apply.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
                }
                Assert.That(root.missions[0].conditions[0].paramName, Is.EqualTo("amount"));
                Assert.That(root.missions[0].conditions[0].target, Is.EqualTo(2));
                Assert.That(root.missions[0].parent, Is.SameAs(root));
                data.conditions[0].paramName = "missing";
                ExcelAuthoring.ScriptableObjectToExcel(new[] { data }, _path, "missions");
                using var invalid = DomainExcelCommands.PreviewImport(root, _path);
                Assert.That(invalid.CanCommit, Is.False);
                Assert.That(invalid.Errors.Any(error => error.Contains("missing")), Is.True);
                Assert.That(invalid.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
                Assert.That(root.missions[0].conditions[0].paramName, Is.EqualTo("amount"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(data);
            }
        }
    }
}
#endif
