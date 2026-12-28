using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Excel;
using YLFramework.Integrations.Excel.Editor;

namespace YLFramework.Tests.Extensions.Data
{
    [TestFixture]
    [Category("YL.Module.Excel")]
    public class ExcelAuthoringTests
    {
        public enum Mode : long
        {
            Off = 0,
            On = 4294967296
        }
        [Serializable]
        public class Row
        {
            [ExcelScriptableObjectId] public int Id;
            public string Name;
            public Mode State;
            public List<int> Numbers;
            public long Count;
            public float Rate;
            [ExcelIgnore] public string Ignored;
            [Scale] public int Scaled;
        }
        public class ExplicitColumnRow
        {
            [ExcelScriptableObjectId] public int id;
            [ExcelColumnName("old_custom_column"), UnityEngine.Serialization.FormerlySerializedAs("unity_alias_only")] public string renamed;
            [UnityEngine.Serialization.FormerlySerializedAs("not_a_workbook_column")] public string plain;
        }
        public sealed class ScaleAttribute : CustomExcelFieldImportAndExport
        {
            public override object Import(object owner, object value, ExcelFieldsType type)
            {
                if (!(owner is Row))
                {
                    throw new InvalidOperationException("Converter did not receive the actual staged row.");
                }

                return int.Parse(Convert.ToString(value, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) * 10;
            }
            public override object Export(object owner, object value, ExcelFieldsType type) => (int)value / 10;
            public override void SetValue(object owner, FieldInfo field, object value) => field.SetValue(owner, value);
        }

        private string _folder;
        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Environment.GetEnvironmentVariable("YL_EXCEL_TEST_OUTPUT") ?? Path.Combine(Path.GetTempPath(), "YLExcelTests"), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(global::YLFramework.Testing.PackageTestPaths.Physical(_folder));
        }
        private string FilePath(string name) => Path.Combine(_folder, name);
        private static List<Row> Original() => new List<Row> { new Row { Id = 1, Name = "old", Numbers = new List<int> { 8 }, State = Mode.Off, Count = 3, Rate = 0.5f, Scaled = 20 }, new Row { Id = 9, Name = "remove", Numbers = new List<int>() } };

        [Test]
        public void ExplicitColumnsWorkAcrossAssembliesWithoutBorrowingUnityAliases()
        {
            string workbook = FilePath("explicit-column-contract.xlsx"), json = FilePath("explicit-column-contract.json");
            ExcelAuthoring.ListToExcel(
                new[] { new ExplicitColumnRow { id = 7, renamed = "stable", plain = "plain" } }, workbook);
            using (var plan = ExcelAuthoring.PreviewJson(workbook, json))
            {
                Assert.That(plan.Errors, Is.Empty);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            }
            var row = JArray.Parse(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(json))).Single();
            Assert.That((string)row["old_custom_column"], Is.EqualTo("stable"));
            Assert.That((string)row["plain"], Is.EqualTo("plain"));
            Assert.That(row["renamed"], Is.Null);
            Assert.That(row["unity_alias_only"], Is.Null);
            Assert.That(row["not_a_workbook_column"], Is.Null);
        }

#if YL_GAMEPLAY_PACKAGE
        [Test]
        [Category("YL.Module.ExcelGameplay")]
        public void EveryExistingDomainColumnHasAnExplicitAssemblyIndependentName()
        {
            var owners = new[] { typeof(YLFramework.Skill.SkillsConfig), typeof(YLFramework.Skill.SkillConfigData), typeof(YLFramework.Buff.BuffsConfig),
                typeof(YLFramework.Buff.BuffConfigData), typeof(YLFramework.Buff.EffectData), typeof(YLFramework.Mission.MissionsConfig),
                typeof(YLFramework.Mission.MissionConfigData), typeof(YLFramework.Mission.MissionParameter), typeof(YLFramework.Mission.MissionCondition),
                typeof(YLFramework.Equipment.EquipmentsConfig), typeof(YLFramework.Equipment.EquipmentConfigData),
                typeof(YLFramework.DataAssets.ScriptableObjectConfigs), typeof(YLFramework.DataAssets.ScriptableObjectData) };
            var columns = owners.SelectMany(type => type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                .Where(field => field.GetCustomAttribute<ExcelIgnore>() == null && field.GetCustomAttribute<ExcelColumnNameAttribute>() != null)
                .Select(field => field.DeclaringType.Name + "." + field.Name + "=" + field.GetCustomAttribute<ExcelColumnNameAttribute>().Name).ToArray();
            Assert.That(columns, Is.EquivalentTo(new[]
            {
                "SkillsConfig.startId=start_id", "SkillsConfig.typeScriptGuid=type_script_guid",
                "SkillConfigData.skillName=skill_name", "SkillConfigData.cooldownSeconds=cooling_time",
                "SkillConfigData.simultaneousSkillIds=canbe_released_at_the_same_time", "SkillConfigData.allowCancellation=active_cancellation",
                "SkillConfigData.skillClassFullName=skill_class_full_name",
                "BuffsConfig.startId=start_id", "BuffsConfig.typeScriptGuid=type_script_guid",
                "BuffConfigData.id=buff_id", "BuffConfigData.buffName=buff_name", "BuffConfigData.buffClassFullName=buff_class_full_name",
                "EffectData.effectName=effect_name",
                "MissionsConfig.startId=start_id", "MissionsConfig.parameters=param", "MissionsConfig.displayName=display_name",
                "MissionsConfig.typeScriptGuid=type_script_guid", "MissionConfigData.missionName=mission_name",
                "MissionConfigData.missionTypeClassFullName=mission_type_class_fullname", "MissionConfigData.resetParamOnCompleted=reset_param_on_completed",
                "MissionParameter.onlySetInProgress=only_can_set_in_progress", "MissionParameter.onlySetLarger=only_can_set_larger",
                "MissionParameter.description=des", "MissionParameter.customData=custom_data", "MissionCondition.paramName=param_name",
                "EquipmentsConfig.startId=start_id", "EquipmentsConfig.typeScriptGuid=type_script_guid",
                "EquipmentConfigData.equipmentName=equipment_name", "EquipmentConfigData.equipmentClassFullName=equipment_class_full_name",
                "ScriptableObjectConfigs.typeScriptGuid=type_script_guid", "ScriptableObjectData.configName=config_name", "ScriptableObjectData.description=des"
            }), "The 32 actual workbook columns are an independent current protocol, not a Unity alias inventory.");
            Assert.That(columns.Length, Is.EqualTo(32));
        }
#endif

        [Test]
        public void LossyConversionAlreadyPresentAtPreviewStillReportsActualFieldUpdate()
        {
            var rows = new List<Row> { new Row { Id = 1, Name = "same", Scaled = 21 } };
            string path = FilePath("lossy-existing.xlsx");
            ExcelAuthoring.ListToExcel(rows, path);
            using (var plan = ExcelAuthoring.PreviewList(path, rows))
            {
                Assert.That(plan.Errors, Is.Empty);
                var changes = plan.Changes;
                Assert.That(changes.Count, Is.EqualTo(1),
                    "Export(21) and Export(20) both equal 2, but confirmation still overwrites the actual value.");
                Assert.That(changes[0].Kind, Is.EqualTo(ExcelChangeKind.Update));
                Assert.That(changes[0].Before, Does.Contain("\"Scaled\":21"));
                Assert.That(changes[0].After, Does.Contain("\"Scaled\":20"));
                Assert.That(rows[0].Scaled, Is.EqualTo(21));
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            }
            Assert.That(rows[0].Scaled, Is.EqualTo(20));
        }

        internal static void WriteWorkbook(string path, string[] names, string[] types, params object[][] values)
            => SaveWorkbook(path, WorkbookRows(names, types, values));

        private static List<Dictionary<string, object>> WorkbookRows(string[] names, string[] types, object[][] values)
        {
            var headers = new[]
            {
                names.Cast<object>().ToArray(),
                types.Cast<object>().ToArray(),
                names.Select(name => (object)("note:" + name)).ToArray()
            };
            var rows = new List<Dictionary<string, object>>();
            foreach (var row in headers.Concat(values))
            {
                rows.Add(row.Select((value, index) => new { value, index }).ToDictionary(x => "C" + x.index, x => x.value));
            }
            return rows;
        }

        private static void SaveWorkbook(string path, object data)
        {
            var backend = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType("MiniExcelLibs.MiniExcel")).FirstOrDefault(type => type != null)
                ?? Type.GetType("MiniExcelLibs.MiniExcel, MiniExcel", true);
            var save = backend.GetMethods().Single(method =>
                method.Name == "SaveAs" && method.GetParameters()[0].ParameterType == typeof(string));
            var format = Enum.Parse(backend.Assembly.GetType("MiniExcelLibs.ExcelType"), "XLSX");
            save.Invoke(null, new[] { path, data, false, "Sheet1", format, null, false });
        }

        [Test]
        public void RealXlsxRoundTripKeepsThreeHeadersEnumJsonLongAndCustomConversion()
        {
            var source = new List<Row> { new Row { Id = 2, Name = "name", State = Mode.On, Numbers = new List<int> { 1, 3 }, Count = 9007199254740993, Rate = 1.25f, Scaled = 70, Ignored = "secret" } };
            string path = FilePath("roundtrip.xlsx");
            ExcelAuthoring.ListToExcel(source, path);
            Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path)).Take(2), Is.EqualTo(new byte[] { 80, 75 }));
            var target = Original();
            using (var plan = ExcelAuthoring.PreviewList(path, target))
            {
                Assert.That(plan.Errors, Is.Empty);
                Assert.That(target[0].Name, Is.EqualTo("old"), "Preview must not mutate targets.");
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            }
            Assert.That(target.Count, Is.EqualTo(1));
            Assert.That(target[0].Id, Is.EqualTo(2));
            Assert.That(target[0].State, Is.EqualTo(Mode.On));
            Assert.That(target[0].Numbers, Is.EqualTo(new[] { 1, 3 }));
            Assert.That(target[0].Count, Is.EqualTo(9007199254740993));
            Assert.That(target[0].Rate, Is.EqualTo(1.25f));
            Assert.That(target[0].Scaled, Is.EqualTo(70));
            Assert.That(target[0].Ignored, Is.Null);
        }
        [TestCase(false)]
        [TestCase(true)]
        public void MissingIdHeaderCannotRemoveListEntries(bool includeRow)
        {
            string path = FilePath("missing-id.xlsx");
            WriteWorkbook(path, new[] { "Name" }, new[] { "string" },
                includeRow ? new[] { new object[] { "new" } } : Array.Empty<object[]>());
            var target = Original();
            var before = target.ToArray();
            using var plan = ExcelAuthoring.PreviewList(path, target);
            Assert.That(plan.Errors.Any(error => error.Contains("缺少 ID 列") && error.Contains("Id")), Is.True);
            Assert.That(plan.Changes, Is.Empty);
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            Assert.That(target, Is.EqualTo(before));
        }

        public sealed class RowWithNamedId
        {
            [ExcelScriptableObjectId, ExcelColumnName("entry_id")] public int Key;
        }

        public sealed class RowWithoutId
        {
            public string Name;
        }

        [Test]
        public void EmptyWorkbookUsesTheProtocolNameOfTheDeclaredId()
        {
            string path = FilePath("named-id.xlsx");
            WriteWorkbook(path, new[] { "Key" }, new[] { "int" });
            var rows = new List<RowWithNamedId> { new RowWithNamedId { Key = 1 } };
            using var plan = ExcelAuthoring.PreviewList(path, rows);
            Assert.That(plan.Errors, Has.Some.Contains("entry_id"));
            Assert.That(plan.Changes, Is.Empty);
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            Assert.That(rows.Count, Is.EqualTo(1));
        }

        [Test]
        public void AListWithoutAnIdStillMatchesByRow()
        {
            string path = FilePath("no-id.xlsx");
            WriteWorkbook(path, new[] { "Name" }, new[] { "string" }, new object[] { "new" });
            var rows = new List<RowWithoutId> { new RowWithoutId { Name = "old" } };
            using var plan = ExcelAuthoring.PreviewList(path, rows);
            Assert.That(plan.Errors, Is.Empty);
            Assert.That(plan.Changes.Select(change => (change.Kind, change.Key)),
                Is.EqualTo(new[] { (ExcelChangeKind.Update, "row:0") }));
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            Assert.That(rows.Single().Name, Is.EqualTo("new"));
        }

        [Test]
        public void WrongIdTypeInAnEmptySheetCannotDeleteListEntries()
        {
            string path = FilePath("wrong-id-type.xlsx");
            WriteWorkbook(path, new[] { "Name", "Id" }, new[] { "string", "string" });
            var target = Original();
            var before = target.ToArray();
            using var plan = ExcelAuthoring.PreviewList(path, target);
            Assert.That(plan.Changes, Is.Empty);
            Assert.That(plan.Errors, Has.Some.Contains("B2").And.Contains("Id"));
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            Assert.That(target, Is.EqualTo(before));
        }

        [Test]
        public void ValidHeaderOnlyListStillPreviewsDeletionAndRequiresConfirmation()
        {
            string path = FilePath("empty.xlsx");
            WriteWorkbook(path, new[] { "Id" }, new[] { "int" });
            var target = Original();
            using var plan = ExcelAuthoring.PreviewList(path, target);
            Assert.That(plan.Errors, Is.Empty);
            Assert.That(plan.Changes.Select(change => (change.Kind, change.Key)),
                Is.EquivalentTo(new[] { (ExcelChangeKind.Delete, "1"), (ExcelChangeKind.Delete, "9") }));
            Assert.That(target.Count, Is.EqualTo(2));
            Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            Assert.That(target, Is.Empty);
        }

        [Test]
        public void PreviewReportsAddsUpdatesDeletesAndCancelPreservesReferences()
        {
            var target = Original();
            var before = target.ToArray();
            string path = FilePath("changes.xlsx");
            ExcelAuthoring.ListToExcel(new[]
            {
                new Row { Id = 1, Name = "new", Numbers = new List<int>() },
                new Row { Id = 2, Name = "add", Numbers = new List<int>() }
            }, path);
            using (var plan = ExcelAuthoring.PreviewList(path, target))
            {
                Assert.That(plan.Changes.Select(change => (change.Kind, change.Key)),
                    Is.EquivalentTo(new[]
                    {
                        (ExcelChangeKind.Update, "1"), (ExcelChangeKind.Add, "2"), (ExcelChangeKind.Delete, "9")
                    }));
                Assert.That(plan.Commit(false), Is.EqualTo(ExcelCommitResult.Cancelled));
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Cancelled),
                    "Cancelled plans cannot later write.");
            }
            Assert.That(target, Is.EqualTo(before));
            Assert.That(target[0].Name, Is.EqualTo("old"));
        }

#if YL_GAMEPLAY_PACKAGE
        [TestCase(typeof(YLFramework.Buff.BuffConfigData), "buff_id", "id", "buff_name", "buffName")]
        [TestCase(typeof(YLFramework.Skill.SkillConfigData), "id", "id", "skill_name", "skillName")]
        [TestCase(typeof(YLFramework.Equipment.EquipmentConfigData), "id", "id", "equipment_name", "equipmentName")]
        [Category("YL.Module.ExcelGameplay")]
        public void ExistingDomainWorkbookHeadersRemainStableAfterFieldRenames(Type type, string oldId,
            string currentId, string oldName, string currentName)
        {
            var source = UnityEngine.ScriptableObject.CreateInstance(type);
            try
            {
                type.GetField(currentId).SetValue(source, 7);
                type.GetField(currentName).SetValue(source, "legacy workbook value");
                var workbook = FilePath("domain-headers.xlsx");
                var json = FilePath("domain-headers.json");
                ExcelAuthoring.ScriptableObjectToExcel(new[] { source }, workbook, dataType: type);
                using (var plan = ExcelAuthoring.PreviewJson(workbook, json))
                {
                    Assert.That(plan.Errors, Is.Empty);
                    Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
                }
                var row = JArray.Parse(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(json))).Single();
                Assert.That((int?)row[oldId], Is.EqualTo(7), oldId);
                Assert.That((string)row[oldName], Is.EqualTo("legacy workbook value"), oldName);
                if (oldId != currentId)
                {
                    Assert.That(row[currentId], Is.Null, "Do not silently create a new ID column.");
                }
                Assert.That(row[currentName], Is.Null, "C# authoring names must not rename shipped worksheet columns.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(source);
            }
        }

#endif
        [Test]
        public void InvalidNumberAndJsonGiveCoordinatesAndPreserveEntireList()
        {
            string path = FilePath("bad.xlsx");
            WriteWorkbook(path, new[] { "Id", "Rate", "Numbers" }, new[] { "int", "float", "json" }, new object[] { 1, "not-float", "[broken" });
            var target = Original();
            var before = target.ToArray();
            using (var plan = ExcelAuthoring.PreviewList(path, target))
            {
                Assert.That(plan.Errors.Any(e => e.Contains("B4")), Is.True);
                Assert.That(plan.Errors.Any(e => e.Contains("C4")), Is.True);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }
            Assert.That(target, Is.EqualTo(before));
            Assert.That(target[0].Numbers, Is.EqualTo(new[] { 8 }));
        }

        [Test]
        public void RuntimeRootsDoNotStoreUnusedWorkbookPaths()
        {
            Assert.That(typeof(YLFramework.DataAssets.ScriptableObjectConfigs).GetField("excel_path"), Is.Null);
        }
        [Test]
        public void DuplicateHeaderDuplicateIdAndUnknownEnumAreNotSilentlyDropped()
        {
            string duplicateHeader = FilePath("header.xlsx");
            WriteWorkbook(duplicateHeader, new[] { "Id", "Id" }, new[] { "int", "int" }, new object[] { 1, 1 });
            using (var plan = ExcelAuthoring.PreviewList(duplicateHeader, Original()))
            {
                Assert.That(plan.Errors, Is.Not.Empty);
            }

            string duplicateId = FilePath("id.xlsx");
            WriteWorkbook(duplicateId, new[] { "Id", "State" }, new[] { "int", "enum" }, new object[] { 1, "Off" }, new object[] { 1, "bad-enum" });
            using (var plan = ExcelAuthoring.PreviewList(duplicateId, Original()))
            {
                Assert.That(plan.Errors.Any(e => e.Contains("B5")), Is.True);
                Assert.That(plan.Errors.Any(e => e.Contains("重复")), Is.True);
            }
        }
        [Test]
        public void ChangedSourceOrTargetAfterPreviewRefusesStaleCommit()
        {
            string path = FilePath("stale.xlsx");
            ExcelAuthoring.ListToExcel(new[] { new Row { Id = 1, Name = "new", Numbers = new List<int>() } }, path);
            var target = Original();
            using (var plan = ExcelAuthoring.PreviewList(path, target))
            {
                target[0].Name = "user-edit";
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
                Assert.That(target[0].Name, Is.EqualTo("user-edit"));
            }
            using (var plan = ExcelAuthoring.PreviewList(path, target))
            {
                File.AppendAllText(global::YLFramework.Testing.PackageTestPaths.Physical(path), "changed");
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }
        }
        [Test]
        public void JsonPreviewCancellationAndLockedDestinationPreservePreviousFile()
        {
            string path = FilePath("json.xlsx"), json = FilePath("out.json");
            WriteWorkbook(path, new[] { "Id", "State", "Numbers", "_private" }, new[] { "int", "enum", "json", "string" }, new object[] { 7, "On", "[2,4]", "hidden" });
            File.WriteAllText(global::YLFramework.Testing.PackageTestPaths.Physical(json), "old-json");
            using (var plan = ExcelAuthoring.PreviewJson(path, json, "_"))
            {
                Assert.That(plan.Commit(false), Is.EqualTo(ExcelCommitResult.Cancelled));
                Assert.That(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(json)), Is.EqualTo("old-json"));
            }
            using (var plan = ExcelAuthoring.PreviewJson(path, json, "_"))
            using (File.Open(global::YLFramework.Testing.PackageTestPaths.Physical(json), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }

            Assert.That(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(json)), Is.EqualTo("old-json"));
            using (var plan = ExcelAuthoring.PreviewJson(path, json, "_"))
            {
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            }

            var data = JArray.Parse(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(json)));
            Assert.That((int)data[0]["Id"], Is.EqualTo(7));
            Assert.That((string)data[0]["State"], Is.EqualTo("On"));
            Assert.That(data[0]["Numbers"].ToObject<int[]>(), Is.EqualTo(new[] { 2, 4 }));
            Assert.That(data[0]["_private"], Is.Null);
        }

        [Test]
        public void JsonWindowPreviewsWorkbookOrderExplicitSheetAndCaseSensitivePrefixWithoutCreatingFile()
        {
            string workbook = FilePath("window-sheets.xlsx");
            string replacement = FilePath("window-replacement.xlsx");
            string destination = FilePath("window-new.json");
            var columns = new[] { "Name", "skip_note", "Skip_note" };
            var types = new[] { "string", "string", "string" };
            SaveWorkbook(workbook, new Dictionary<string, object>
            {
                ["Zeta"] = WorkbookRows(columns, types, new[] { new object[] { "first", "hidden", "visible" } }),
                ["Alpha"] = WorkbookRows(columns, types, new[] { new object[] { "second", "hidden", "visible" } })
            });
            WriteWorkbook(replacement, new[] { "Name" }, new[] { "string" }, new object[] { "replacement" });

            var window = CreateJsonWindow(workbook, destination);
            try
            {
                Assert.That(InvokeJsonWindow(window, "ReadSheetNames"), Is.EqualTo(new[] { "Zeta", "Alpha" }));
                InvokeJsonWindow(window, "SetExcludedPrefix", "skip_");
                var first = GenerateJsonWindowPreview(window);
                var creation = first.Changes.Single();
                Assert.That(InvokeJsonWindow(window, "GetStatus"), Is.EqualTo("新建文件"));
                Assert.That(creation.Before, Is.Null);
                var row = JArray.Parse(creation.After).Single();
                Assert.That((string)row["Name"], Is.EqualTo("first"));
                Assert.That(row["skip_note"], Is.Null);
                Assert.That((string)row["Skip_note"], Is.EqualTo("visible"));

                InvokeJsonWindow(window, "SetSheet", "Alpha");
                Assert.That(GetJsonWindowPreview(window), Is.Null);
                Assert.That(first.Result, Is.EqualTo(ExcelCommitResult.Cancelled));
                var second = GenerateJsonWindowPreview(window);
                var secondRow = JArray.Parse(second.Changes.Single().After).Single();
                Assert.That((string)secondRow["Name"], Is.EqualTo("second"));

                InvokeJsonWindow(window, "SetWorkbook", replacement);
                Assert.That(second.Result, Is.EqualTo(ExcelCommitResult.Cancelled));
                Assert.That(InvokeJsonWindow(window, "ReadSheetNames"), Is.EqualTo(new[] { "Sheet1" }));
                var newWorkbook = GenerateJsonWindowPreview(window);
                var replacementRow = JArray.Parse(newWorkbook.Changes.Single().After).Single();
                Assert.That((string)replacementRow["Name"], Is.EqualTo("replacement"));
                Assert.That(File.Exists(destination), Is.False);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
            }
        }

        [Test]
        public void JsonWindowRetainsIdenticalSettingsAndCancelsPreviewsAfterEditsDiscardOrClose()
        {
            string workbook = FilePath("window-lifecycle.xlsx");
            string destination = FilePath("window-lifecycle.json");
            string nextDestination = FilePath("window-edited.json");
            WriteWorkbook(workbook, new[] { "Id" }, new[] { "int" }, new object[] { 1 });
            var window = CreateJsonWindow(workbook, destination);
            try
            {
                var first = GenerateJsonWindowPreview(window);
                InvokeJsonWindow(window, "SetWorkbook", workbook);
                InvokeJsonWindow(window, "SetDestination", destination);
                InvokeJsonWindow(window, "SetSheet", string.Empty);
                InvokeJsonWindow(window, "SetExcludedPrefix", string.Empty);
                Assert.That(GetJsonWindowPreview(window), Is.SameAs(first));
                Assert.That(first.Result, Is.EqualTo(ExcelCommitResult.Pending));

                foreach (var (setter, value) in new[] { ("SetDestination", nextDestination), ("SetExcludedPrefix", "_") })
                {
                    var pending = GetJsonWindowPreview(window);
                    InvokeJsonWindow(window, "BeginExportConfirmation");
                    InvokeJsonWindow(window, setter, value);
                    Assert.That(GetJsonWindowPreview(window), Is.Null);
                    Assert.That(pending.Result, Is.EqualTo(ExcelCommitResult.Cancelled));
                    InvokeJsonWindow(window, "ExportPreview");
                    var renewed = GenerateJsonWindowPreview(window);
                    InvokeJsonWindow(window, "ExportPreview");
                    Assert.That(renewed.Result, Is.EqualTo(ExcelCommitResult.Pending));
                }

                var discarded = GetJsonWindowPreview(window);
                InvokeJsonWindow(window, "BeginExportConfirmation");
                InvokeJsonWindow(window, "DiscardPreview");
                Assert.That(GetJsonWindowPreview(window), Is.Null);
                Assert.That(discarded.Result, Is.EqualTo(ExcelCommitResult.Cancelled));
                InvokeJsonWindow(window, "ExportPreview");

                var closed = GenerateJsonWindowPreview(window);
                InvokeJsonWindow(window, "BeginExportConfirmation");
                UnityEngine.Object.DestroyImmediate(window);
                Assert.That(closed.Result, Is.EqualTo(ExcelCommitResult.Cancelled));
                Assert.That(File.Exists(destination), Is.False);
                Assert.That(File.Exists(nextDestination), Is.False);
            }
            finally
            {
                if (window != null)
                {
                    UnityEngine.Object.DestroyImmediate(window);
                }
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void JsonWindowRequiresConfirmationAndKeepsThePreviewOnCancel(bool isOverwrite)
        {
            const string OriginalJson = "[0]";
            string workbook = FilePath("window-confirm.xlsx");
            string destination = FilePath("window-confirm.json");
            WriteWorkbook(workbook, new[] { "Id" }, new[] { "int" }, new object[] { 7 });
            if (isOverwrite)
            {
                File.WriteAllText(destination, OriginalJson);
            }

            var window = CreateJsonWindow(workbook, destination);
            try
            {
                var plan = GenerateJsonWindowPreview(window);
                string previewStatus = isOverwrite ? "覆盖已有文件" : "新建文件";
                Assert.That(InvokeJsonWindow(window, "GetStatus"), Is.EqualTo(previewStatus));
                var expected = Encoding.UTF8.GetBytes(plan.Changes.Single().After);

                InvokeJsonWindow(window, "ExportPreview");
                Assert.That(plan.Result, Is.EqualTo(ExcelCommitResult.Pending));
                AssertDestinationUnchanged();

                InvokeJsonWindow(window, "BeginExportConfirmation");
                Assert.That(InvokeJsonWindow(window, "GetStatus"), Is.EqualTo("待确认导出"));
                AssertDestinationUnchanged();
                InvokeJsonWindow(window, "CancelExportConfirmation");
                Assert.That(GetJsonWindowPreview(window), Is.SameAs(plan));
                Assert.That(InvokeJsonWindow(window, "GetStatus"), Is.EqualTo(previewStatus));
                InvokeJsonWindow(window, "ExportPreview");
                Assert.That(plan.Result, Is.EqualTo(ExcelCommitResult.Pending));
                AssertDestinationUnchanged();

                InvokeJsonWindow(window, "BeginExportConfirmation");
                InvokeJsonWindow(window, "ExportPreview");
                Assert.That(plan.Result, Is.EqualTo(ExcelCommitResult.Applied));
                Assert.That(File.ReadAllBytes(destination), Is.EqualTo(expected));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
            }

            void AssertDestinationUnchanged()
            {
                if (isOverwrite)
                {
                    Assert.That(File.ReadAllText(destination), Is.EqualTo(OriginalJson));
                }
                else
                {
                    Assert.That(File.Exists(destination), Is.False);
                }
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void JsonWindowRevalidatesBothFilesAtConfirmationAndExportsTheRegeneratedPreviewBytes(bool changeWorkbook)
        {
            const string OriginalJson = "[0]";
            const string ChangedJson = "[42]";
            string workbook = FilePath("window-export.xlsx");
            string destination = FilePath("window-export.json");
            WriteWorkbook(workbook, new[] { "Id" }, new[] { "int" }, new object[] { 7 });
            File.WriteAllText(destination, OriginalJson);

            var window = CreateJsonWindow(workbook, destination);
            try
            {
                var stale = GenerateJsonWindowPreview(window);
                var overwrite = stale.Changes.Single();
                Assert.That(InvokeJsonWindow(window, "GetStatus"), Is.EqualTo("覆盖已有文件"));
                Assert.That(overwrite.Before, Is.EqualTo(OriginalJson));
                Assert.That(File.ReadAllText(destination), Is.EqualTo(OriginalJson));

                InvokeJsonWindow(window, "BeginExportConfirmation");
                if (changeWorkbook)
                {
                    string replacement = FilePath("window-replacement.xlsx");
                    WriteWorkbook(replacement, new[] { "Id" }, new[] { "int" }, new object[] { 8 });
                    File.Copy(replacement, workbook, true);
                }
                else
                {
                    File.WriteAllText(destination, ChangedJson);
                }

                InvokeJsonWindow(window, "ExportPreview");
                Assert.That(GetJsonWindowPreview(window), Is.SameAs(stale));
                Assert.That(stale.Result, Is.EqualTo(ExcelCommitResult.Failed));
                Assert.That(InvokeJsonWindow(window, "GetStatus"), Is.EqualTo("导出失败"));
                string issue = changeWorkbook ? "工作簿在预览后已变更" : "JSON 目标在预览后已变更";
                Assert.That(stale.Errors, Has.Some.Contains(issue));
                string preservedJson = changeWorkbook ? OriginalJson : ChangedJson;
                Assert.That(File.ReadAllText(destination), Is.EqualTo(preservedJson));

                var fresh = GenerateJsonWindowPreview(window);
                var change = fresh.Changes.Single();
                Assert.That(change.Before, Is.EqualTo(preservedJson));
                var output = change.After;
                Assert.That((int)JArray.Parse(output).Single()["Id"], Is.EqualTo(changeWorkbook ? 8 : 7));
                InvokeJsonWindow(window, "BeginExportConfirmation");
                InvokeJsonWindow(window, "ExportPreview");
                Assert.That(fresh.Result, Is.EqualTo(ExcelCommitResult.Applied));
                Assert.That(InvokeJsonWindow(window, "GetStatus"), Is.EqualTo("已导出"));
                Assert.That(File.ReadAllBytes(destination), Is.EqualTo(Encoding.UTF8.GetBytes(output)));

                var unchanged = GenerateJsonWindowPreview(window);
                Assert.That(unchanged.Changes, Is.Empty);
                Assert.That(InvokeJsonWindow(window, "GetStatus"), Is.EqualTo("内容相同"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
            }
        }

        [UnityTest]
        public IEnumerator JsonWindowKeepsTheWorkbookErrorNextToTheInputOnTheCompactPreviewPage()
        {
            string workbook = FilePath("compact.xlsx");
            string output = FilePath("compact.json");
            WriteWorkbook(workbook, new[] { "Id" }, new[] { "int" }, new object[] { 8 });
            var window = CreateJsonWindow(workbook, output);
            try
            {
                window.ShowUtility();
                window.position = new UnityEngine.Rect(48, 60, 360, 240);
                var root = window.rootVisualElement;
                for (int frame = 0; frame < 60 && !(root.Q("json-generate")?.worldBound.height > 0); frame++)
                {
                    yield return null;
                }
                Assert.That(root.Q("json-generate")?.worldBound.height, Is.GreaterThan(0f));
                var plan = GenerateJsonWindowPreview(window);
                yield return null;
                var input = root.Q<TextField>("json-workbook");
                input.value = output;
                var error = root.Q<Label>("json-workbook-error");
                for (int frame = 0; frame < 60 && !(error.worldBound.height > 0); frame++)
                {
                    yield return null;
                }
                Assert.That(plan.Result, Is.EqualTo(ExcelCommitResult.Cancelled));
                Assert.That(GetJsonWindowPreview(window), Is.Null);
                Assert.That(root.Q("json-settings").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Assert.That(error.text, Does.Contain(".xlsx"));
                Assert.That(error.worldBound.height, Is.GreaterThan(0f));
                Assert.That(root.worldBound.Contains(error.worldBound.center), Is.True);
                var fix = root.Q<Button>("json-fix-input");
                Assert.That(fix?.worldBound.height, Is.GreaterThan(0f));
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = fix;
                    fix.SendEvent(submit);
                }
                input.value = workbook;
                yield return null;
                Assert.That(root.Q("json-settings").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(string.IsNullOrEmpty(error.text), Is.True);
                Assert.That(root.Q("json-generate").enabledInHierarchy, Is.True);
                var fresh = GenerateJsonWindowPreview(window);
                Assert.That(fresh, Is.Not.SameAs(plan));
                Assert.That(root.Q<Button>("json-review").text, Is.EqualTo("核对导出…"));
                Assert.That(File.Exists(output), Is.False);
            }
            finally
            {
                window.Close();
            }
        }

        [UnityTest]
        public IEnumerator JsonWindowKeepsNarrowPreviewUntilASeparateConfirmationAndExportsUntruncatedText()
        {
            string workbook = FilePath("window-long.xlsx");
            string output = FilePath("window-long.json");
            string body = "<b>原文</b>" + new string('界', 16400) + "终点";
            WriteWorkbook(workbook, new[] { "name", "Price", "price" }, new[] { "string", "int", "int" },
                new object[] { body, 12, 34 });
            var window = CreateJsonWindow(workbook, output);
            try
            {
                window.ShowUtility();
                window.position = new UnityEngine.Rect(45, 60, 360, 260);
                var root = window.rootVisualElement;
                yield return Ready(() => root.Q<Button>("json-generate")?.worldBound.height > 0);
                var generate = root.Q<Button>("json-generate");
                Assert.That(generate.ClassListContains("yl-primary"), Is.True);
                root.Q<Foldout>("json-options").value = true;
                root.Q<TextField>("json-prefix").value = "Price";
                Press("json-generate");
                yield return Ready(() => root.Q<Button>("json-review")?.worldBound.height > 0);
                Assert.That(generate.text, Is.EqualTo("重新预览"));
                Assert.That(generate.ClassListContains("yl-primary"), Is.False);
                Assert.That(root.Q("json-review").ClassListContains("yl-primary"), Is.True);
                var plan = GetJsonWindowPreview(window);
                Assert.That(plan.Errors, Is.Empty);
                var text = root.Q<TextField>("json-content");
                Assert.That(text.isReadOnly && text.multiline, Is.True);
                Assert.That(text.Q<TextElement>().enableRichText, Is.False);
                Assert.That(text.textSelection.isSelectable, Is.True);
                Assert.That(text.value, Is.EqualTo(plan.Changes.Single().After.Substring(0, 16000)));
                Assert.That(text.value, Does.Contain("\n  {").And.Contain("\n    \"name\""));
                Assert.That(text.resolvedStyle.whiteSpace, Is.EqualTo(WhiteSpace.NoWrap));
                var code = root.Q<ScrollView>("json-code-scroll");
                yield return Ready(() => code.horizontalScroller.highValue > 0);
                Assert.That(code.worldBound.xMax, Is.LessThanOrEqualTo(root.worldBound.xMax + 1));
                Assert.That(text.value, Does.Contain("<b>原文</b>").And.Not.Contain("终点"));
                Assert.That(root.Q("json-copy-content").enabledInHierarchy, Is.True);
                Assert.That(root.worldBound.Contains(root.Q("json-review").worldBound.center), Is.True);
                Press("json-review");
                yield return Ready(() => root.Q<Button>("json-cancel")?.worldBound.height > 0);
                Assert.That(generate.enabledSelf, Is.False);
                Assert.That(root.Q("json-export").ClassListContains("yl-primary"), Is.True);
                Assert.That(File.Exists(output), Is.False);
                var cancel = root.Q<Button>("json-cancel");
                Assert.That(root.Q("json-export").worldBound.xMax, Is.LessThan(cancel.worldBound.xMin));
                foreach (var type in new[] { UnityEngine.EventType.MouseDown, UnityEngine.EventType.MouseUp })
                {
                    window.SendEvent(new UnityEngine.Event
                    {
                        type = type,
                        mousePosition = cancel.worldBound.center,
                        clickCount = 2,
                        button = 0
                    });
                }
                yield return null;
                Assert.That(root.Q("json-confirm-actions").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(plan.CanCommit, Is.True);
                Assert.That(File.Exists(output), Is.False);
                Press("json-cancel");
                Assert.That(generate.enabledSelf, Is.True);
                Assert.That(GetJsonWindowPreview(window), Is.SameAs(plan));
                Assert.That(File.Exists(output), Is.False);
                Press("json-page-0");
                Press("json-page-1");
                Press("json-review");
                Press("json-export");
                Assert.That(plan.Result, Is.EqualTo(ExcelCommitResult.Applied));
                var row = JArray.Parse(File.ReadAllText(output)).Single();
                Assert.That((string)row["name"], Is.EqualTo(body));
                Assert.That(row["Price"], Is.Null);
                Assert.That((int)row["price"], Is.EqualTo(34));
                Assert.That(root.Q("json-copy-path"), Is.Not.Null);
                Assert.That(root.Q("json-locate").ClassListContains("yl-primary"), Is.True);
                Assert.That(generate.ClassListContains("yl-primary"), Is.False);

                void Press(string name)
                {
                    var button = root.Q<Button>(name);
                    Assert.That(button, Is.Not.Null, name);
                    Assert.That(button.enabledInHierarchy, Is.True, name);
                    using var submit = NavigationSubmitEvent.GetPooled();
                    submit.target = button;
                    button.SendEvent(submit);
                }
            }
            finally
            {
                window.Close();
            }

            static IEnumerator Ready(Func<bool> ready)
            {
                for (int frame = 0; frame < 60 && !ready(); frame++)
                {
                    yield return null;
                }
                Assert.That(ready(), Is.True);
            }
        }

        [Test]
        public void JsonWindowProtectsNewlyCreatedLockedAndReadOnlyDestinations()
        {
            string workbook = FilePath("window-lock.xlsx");
            string output = FilePath("window-lock.json");
            WriteWorkbook(workbook, new[] { "Id" }, new[] { "int" }, new object[] { 8 });
            var window = CreateJsonWindow(workbook, output);
            try
            {
                var newFile = GenerateJsonWindowPreview(window);
                InvokeJsonWindow(window, "BeginExportConfirmation");
                File.WriteAllText(output, "[42]");
                InvokeJsonWindow(window, "ExportPreview");
                Assert.That(newFile.Result, Is.EqualTo(ExcelCommitResult.Failed));
                Assert.That(File.ReadAllText(output), Is.EqualTo("[42]"));

                var overwrite = GenerateJsonWindowPreview(window);
                InvokeJsonWindow(window, "BeginExportConfirmation");
                using (File.Open(output, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    InvokeJsonWindow(window, "ExportPreview");
                }
                Assert.That(overwrite.Result, Is.EqualTo(ExcelCommitResult.Failed));
                Assert.That(overwrite.Errors, Is.Not.Empty);
                Assert.That(File.ReadAllText(output), Is.EqualTo("[42]"));

                var readOnly = GenerateJsonWindowPreview(window);
                InvokeJsonWindow(window, "BeginExportConfirmation");
                var attributes = File.GetAttributes(output);
                try
                {
                    File.SetAttributes(output, attributes | FileAttributes.ReadOnly);
                    InvokeJsonWindow(window, "ExportPreview");
                    Assert.That(readOnly.Result, Is.EqualTo(ExcelCommitResult.Failed));
                    Assert.That(readOnly.Errors, Is.Not.Empty);
                    Assert.That(File.ReadAllText(output), Is.EqualTo("[42]"));
                }
                finally
                {
                    File.SetAttributes(output, attributes);
                }
                Assert.That(Directory.GetFiles(_folder, ".*.tmp.json"), Is.Empty);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
            }
        }

        private static ExcelJsonWindow CreateJsonWindow(string workbook, string destination)
        {
            var window = UnityEngine.ScriptableObject.CreateInstance<ExcelJsonWindow>();
            InvokeJsonWindow(window, "SetWorkbook", workbook);
            InvokeJsonWindow(window, "SetDestination", destination);
            return window;
        }

        private static object InvokeJsonWindow(ExcelJsonWindow window, string name, params object[] arguments)
        {
            var method = window.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, name);
            return method.Invoke(window, arguments);
        }

        private static ExcelImportPlan GetJsonWindowPreview(ExcelJsonWindow window)
        {
            var field = window.GetType().GetField("_preview", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "The JSON window must own its preview plan.");
            return (ExcelImportPlan)field.GetValue(window);
        }

        private static ExcelImportPlan GenerateJsonWindowPreview(ExcelJsonWindow window)
        {
            InvokeJsonWindow(window, "GeneratePreview");
            var plan = GetJsonWindowPreview(window);
            Assert.That(plan, Is.Not.Null);
            Assert.That(plan.Errors, Is.Empty);
            Assert.That(plan.CanCommit, Is.True);
            return plan;
        }

        [Test]
        public void BadWorkbookAndCancelledJsonNeverCreateDestination()
        {
            string path = FilePath("corrupt.xlsx"), json = FilePath("untouched.json");
            File.WriteAllText(global::YLFramework.Testing.PackageTestPaths.Physical(path), "not a zip");
            using (var plan = ExcelAuthoring.PreviewJson(path, json))
            {
                Assert.That(plan.Errors, Is.Not.Empty);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }
            Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(json)), Is.False);
        }
        [Test]
        public void InvariantCultureAndRowsAfterThirtyBlankRowsArePreserved()
        {
            var previous = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
                string path = FilePath("gaps.xlsx");
                var rows = new List<object[]> { new object[] { 1, "1.25" } };
                rows.AddRange(Enumerable.Range(0, 35).Select(i => new object[] { null, null }));
                rows.Add(new object[] { 2, "2.5" });
                WriteWorkbook(path, new[] { "Id", "Rate" }, new[] { "int", "float" }, rows.ToArray());
                var target = new List<Row>();
                using (var plan = ExcelAuthoring.PreviewList(path, target))
                {
                    Assert.That(plan.Errors, Is.Empty);
                    Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
                }
                Assert.That(target.Select(r => r.Rate), Is.EqualTo(new[] { 1.25f, 2.5f }));
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }

        public class ReferenceRow
        {
            public int Id;
            public UnityEngine.Object Reference;
        }
        [Test]
        public void MalformedGuidIsDiagnosedBeforeCallingAssetDatabaseAndKeepsList()
        {
            string path = FilePath("guid.xlsx");
            WriteWorkbook(path, new[] { "Id", "Reference" }, new[] { "int", "objectreference" }, new object[] { 1, "not-a-guid" });
            var old = new ReferenceRow { Id = 9 };
            var target = new List<ReferenceRow> { old };
            using (var plan = ExcelAuthoring.PreviewList(path, target))
            {
                Assert.That(plan.Errors.Any(e => e.Contains("B4") && e.Contains("GUID")), Is.True);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }
            Assert.That(target.Single(), Is.SameAs(old));
        }
        [Test]
        public void CustomConversionExceptionCannotPartiallyReplaceList()
        {
            string path = FilePath("custom-error.xlsx");
            WriteWorkbook(path, new[] { "Id", "Scaled" }, new[] { "int", "int" }, new object[] { 1, 2 }, new object[] { 2, "bad" });
            var target = Original();
            using (var plan = ExcelAuthoring.PreviewList(path, target))
            {
                Assert.That(plan.Errors.Any(e => e.Contains("B5")), Is.True);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }
            Assert.That(target[0].Scaled, Is.EqualTo(20));
            Assert.That(target[1].Id, Is.EqualTo(9));
        }
        [Test]
        public void LockedWorkbookExportKeepsBytesAndCleansOnlyItsTemporaryFile()
        {
            string path = FilePath("locked.xlsx");
            File.WriteAllText(global::YLFramework.Testing.PackageTestPaths.Physical(path), "previous bytes");
            using (File.Open(global::YLFramework.Testing.PackageTestPaths.Physical(path), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<IOException>(() => ExcelAuthoring.ListToExcel(Original(), path));
            }

            Assert.That(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(path)), Is.EqualTo("previous bytes"));
            Assert.That(Directory.GetFiles(global::YLFramework.Testing.PackageTestPaths.Physical(_folder), ".*.tmp.xlsx"), Is.Empty);
        }
        [Test]
        public void DuplicateTargetsAndIncompleteHeadersFailWithoutWrites()
        {
            string path = FilePath("short.xlsx");
            WriteWorkbook(path, new[] { "Id" }, new[] { "int" }, new object[] { 1 });
            var targets = new List<Row> { new Row { Id = 1 }, new Row { Id = 1 } };
            using (var plan = ExcelAuthoring.PreviewList(path, targets))
            {
                Assert.That(plan.Errors.Any(e => e.Contains("目标 ID 重复")), Is.True);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }
            WriteWorkbook(FilePath("wrong-type.xlsx"), new[] { "Id" }, new[] { "mystery" }, new object[] { 1 });
            using (var plan = ExcelAuthoring.PreviewList(FilePath("wrong-type.xlsx"), Original()))
            {
                Assert.That(plan.Errors.Any(e => e.Contains("A2")), Is.True);
            }
        }
        [Test]
        public void NumericalEnumUsesItsRealUnderlyingTypeAndInvalidValueFails()
        {
            string path = FilePath("numeric-enum.xlsx");
            WriteWorkbook(path, new[] { "Id", "State" }, new[] { "int", "enum" }, new object[] { 1, "4294967296" });
            var target = new List<Row>();
            using (var plan = ExcelAuthoring.PreviewList(path, target))
            {
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            }

            Assert.That(target[0].State, Is.EqualTo(Mode.On));
            string invalid = FilePath("undefined-enum.xlsx");
            WriteWorkbook(invalid, new[] { "Id", "State" }, new[] { "int", "enum" }, new object[] { 1, 2 });
            using (var plan = ExcelAuthoring.PreviewList(invalid, target))
            {
                Assert.That(plan.Errors.Any(e => e.Contains("B4")), Is.True);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
            }
            Assert.That(target[0].State, Is.EqualTo(Mode.On));
        }
        [Test]
        public void DisposeCancelsAndSuccessfulCommitCannotBeRepeated()
        {
            string path = FilePath("once.xlsx");
            ExcelAuthoring.ListToExcel(new[] { new Row { Id = 2, Numbers = new List<int>() } }, path);
            var target = Original();
            var cancelled = ExcelAuthoring.PreviewList(path, target);
            cancelled.Dispose();
            Assert.That(cancelled.Commit(true), Is.EqualTo(ExcelCommitResult.Cancelled));
            using (var plan = ExcelAuthoring.PreviewList(path, target))
            {
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
                target[0].Name = "subsequent-edit";
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
                Assert.That(target[0].Name, Is.EqualTo("subsequent-edit"));
            }
        }
        public class UnsignedRow
        {
            public int Id;
            public uint Number;
            public ulong Count;
        }
        [Test]
        public void UnsignedIntegerBoundariesSurviveListAndJsonExportsWithoutTruncation()
        {
            string path = FilePath("unsigned.xlsx"), json = FilePath("unsigned.json");
            ExcelAuthoring.ListToExcel(
                new[] { new UnsignedRow { Id = 1, Number = uint.MaxValue, Count = ulong.MaxValue } }, path);
            var target = new List<UnsignedRow>();
            using (var plan = ExcelAuthoring.PreviewList(path, target))
            {
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            }

            Assert.That(target[0].Number, Is.EqualTo(uint.MaxValue));
            Assert.That(target[0].Count, Is.EqualTo(ulong.MaxValue));
            using (var plan = ExcelAuthoring.PreviewJson(path, json))
            {
                Assert.That(plan.Errors, Is.Empty);
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Applied));
            }
            var data = JArray.Parse(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(json)));
            Assert.That((uint)data[0]["Number"], Is.EqualTo(uint.MaxValue));
            Assert.That((ulong)data[0]["Count"], Is.EqualTo(ulong.MaxValue));
        }
        [Test]
        public void LossyCustomExportAndIgnoredFieldCannotHideTargetEditsAfterPreview()
        {
            string path = FilePath("hidden-edits.xlsx");
            ExcelAuthoring.ListToExcel(new[] { new Row { Id = 1, Scaled = 50 } }, path);
            var target = Original();
            using (var plan = ExcelAuthoring.PreviewList(path, target))
            {
                target[0].Scaled = 21;
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
                Assert.That(target[0].Scaled, Is.EqualTo(21));
            }
            using (var plan = ExcelAuthoring.PreviewList(path, target))
            {
                target[0].Ignored = "new user edit";
                Assert.That(plan.Commit(true), Is.EqualTo(ExcelCommitResult.Failed));
                Assert.That(target[0].Ignored, Is.EqualTo("new user edit"));
            }
        }

        // 只替换原生文件对话框的路径和确认选择，执行与菜单相同的导出路径。
        internal static void ExportAtPath<T>(string command, IEnumerable<T> rows, string path, Func<string, bool> confirm)
        {
            var method = typeof(ExcelAuthoringCommands).GetMethod(command, BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null);
            var action = (Action<IEnumerable<T>, string, Func<string, bool>>)method.MakeGenericMethod(typeof(T))
                .CreateDelegate(typeof(Action<IEnumerable<T>, string, Func<string, bool>>));
            action(rows, path, confirm);
        }

        [Test]
        public void InteractiveListExportCapturesBeforeConfirmationAndKeepsDirectExportSemantics()
        {
            string path = FilePath("confirmed.xlsx");
            var rows = Original();
            const string Command = nameof(ExcelAuthoringCommands.ExportList);
            ExportAtPath<Row>(Command, null, "", _ => throw new InvalidOperationException());
            ExportAtPath(Command, rows, path, _ => throw new InvalidOperationException());
            var first = File.ReadAllBytes(path);
            Assert.That(first.Length, Is.Positive);
            ExportAtPath<Row>(Command, null, path, _ => false);
            CollectionAssert.AreEqual(first, File.ReadAllBytes(path));

            Assert.Throws<InvalidOperationException>(() => ExportAtPath(Command, rows, path, destination =>
            {
                File.WriteAllText(destination, "external");
                return true;
            }));
            Assert.That(File.ReadAllText(path), Is.EqualTo("external"));
            ExportAtPath(Command, rows, path, _ => true);
            using (var preview = ExcelAuthoring.PreviewList(path, rows))
            {
                Assert.That(preview.Errors, Is.Empty);
                Assert.That(preview.Changes, Is.Empty);
            }

            ExcelAuthoring.ListToExcel(ChangedRows(), path);
            using (var preview = ExcelAuthoring.PreviewList(path, rows))
            {
                Assert.That(preview.Errors, Is.Empty);
                Assert.That(preview.Changes, Is.Empty);
            }

            IEnumerable<Row> ChangedRows()
            {
                File.WriteAllText(path, "external");
                foreach (var row in rows)
                {
                    yield return row;
                }
            }
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void InteractiveListExportRejectsAChangedTargetDuringEnumeration(bool overwrite, bool deleted)
        {
            string path = FilePath("list.xlsx");
            if (overwrite)
            {
                File.WriteAllText(path, "before");
            }
            var error = Assert.Throws<InvalidOperationException>(() =>
                ExportAtPath(nameof(ExcelAuthoringCommands.ExportList), Rows(), path, _ => true));
            Assert.That(error.Message, Does.Contain("重新选择导出路径"));
            Assert.That(File.Exists(path), Is.EqualTo(!deleted));
            if (!deleted)
            {
                Assert.That(File.ReadAllText(path), Is.EqualTo("external"));
            }
            Assert.That(Directory.GetFiles(_folder, ".*.tmp.xlsx"), Is.Empty);

            IEnumerable<Row> Rows()
            {
                if (deleted)
                {
                    File.Delete(path);
                }
                else
                {
                    File.WriteAllText(path, "external");
                }
                yield return Original()[0];
            }
        }

        internal static object CaptureOutput(string destination)
        {
            var output = typeof(ExcelAuthoring).Assembly.GetType(
                "YLFramework.Integrations.Excel.Editor.ExcelOutput", true);
            return output.GetMethod("Capture", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { destination, "changed during export" });
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ConfirmedOverwritePreservesExternalEditsMadeDuringStaging(bool isOverwrite)
        {
            string destination = FilePath("changed.json");
            if (isOverwrite)
            {
                File.WriteAllText(destination, "[0]");
            }
            byte[] external = Encoding.UTF8.GetBytes("[1]");
            var captured = CaptureOutput(destination);
            var stage = captured.GetType().GetMethod("Write", BindingFlags.Instance | BindingFlags.NonPublic);
            Action<string> write = temporary =>
            {
                File.WriteAllText(temporary, "[2]");
                File.WriteAllBytes(destination, external);
            };

            var error = Assert.Throws<TargetInvocationException>(() =>
                stage.Invoke(captured, new object[] { write }));
            Assert.That(error.InnerException, Is.InstanceOf<InvalidOperationException>());
            Assert.That(error.InnerException.Message, Is.EqualTo("changed during export"));
            Assert.That(File.ReadAllBytes(destination), Is.EqualTo(external));
            Assert.That(Directory.GetFiles(_folder, ".*.tmp.json"), Is.Empty);
        }

        [Test]
        public void RestoringAMissingAssetDoesNotOverwriteAFileCreatedDuringStaging()
        {
            var destination = FilePath("recreated.asset");
            var files = typeof(ExcelAuthoring).Assembly.GetType(
                "YLFramework.Integrations.Excel.Editor.ExcelFiles", true);
            var stage = files.GetMethod("WriteStaged", BindingFlags.Static | BindingFlags.NonPublic);
            string staged = null;
            Action<string> write = temporary =>
            {
                staged = temporary;
                File.WriteAllText(temporary, "backup");
                File.WriteAllText(destination, "external");
            };

            var error = Assert.Throws<TargetInvocationException>(() =>
                stage.Invoke(null, new object[] { destination, write, false }));
            Assert.That(error.InnerException, Is.InstanceOf<IOException>());
            Assert.That(File.ReadAllText(destination), Is.EqualTo("external"));
            Assert.That(File.Exists(staged), Is.False);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void WriterExceptionAfterPartialTemporaryOutputKeepsDestinationAndRemovesTemporary(bool isConfirmed)
        {
            string path = FilePath("fault.json");
            File.WriteAllText(global::YLFramework.Testing.PackageTestPaths.Physical(path), "original");
            var files = typeof(ExcelAuthoring).Assembly.GetType(
                "YLFramework.Integrations.Excel.Editor.ExcelFiles", true);
            Action<string> writer = temporary =>
            {
                File.WriteAllText(global::YLFramework.Testing.PackageTestPaths.Physical(temporary), "partial");
                throw new IOException("injected writer failure");
            };
            var error = Assert.Throws<TargetInvocationException>(() =>
            {
                if (isConfirmed)
                {
                    var captured = CaptureOutput(path);
                    captured.GetType().GetMethod("Write", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(captured, new object[] { writer });
                }
                else
                {
                    files.GetMethod("WriteAtomic", BindingFlags.Static | BindingFlags.NonPublic)
                        .Invoke(null, new object[] { path, writer });
                }
            });
            Assert.That(error.InnerException, Is.TypeOf<IOException>());
            Assert.That(error.InnerException.Message, Is.EqualTo("injected writer failure"));
            Assert.That(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(path)), Is.EqualTo("original"));
            Assert.That(Directory.GetFiles(global::YLFramework.Testing.PackageTestPaths.Physical(_folder)).Select(Path.GetFileName), Is.EqualTo(new[] { "fault.json" }));
        }
        [Test]
        public void EmptyBaseListTemplateIncludesBoundDerivedColumnsAndRejectsIncompatibleBinding()
        {
            string path = FilePath("bound-template.xlsx");
            var values = new List<YLFramework.DataAssets.ScriptableObjectData>();
            ExcelAuthoring.ScriptableObjectToExcel(values, path, dataType: typeof(ExcelBoundDataFixture));
            var backend = Type.GetType("MiniExcelLibs.MiniExcel, MiniExcel", true);
            var query = backend.GetMethods().Single(m => m.Name == "Query" && !m.IsGenericMethod && m.GetParameters()[0].ParameterType == typeof(string));
            var rows = (IEnumerable)query.Invoke(null, new object[] { path, false, null, Enum.Parse(backend.Assembly.GetType("MiniExcelLibs.ExcelType"), "XLSX"), "A1", null });
            var headers = ((IDictionary<string, object>)rows.Cast<object>().First()).Values.Select(v => Convert.ToString(v)).ToArray();
            Assert.That(headers, Does.Contain("power"));
            Assert.That(headers, Does.Contain("flavor"));
            Assert.That(headers, Does.Contain("id"));
            Assert.That(headers, Does.Not.Contain("parent"));
            byte[] before = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path));
            Assert.Throws<ArgumentException>(() =>
                ExcelAuthoring.ScriptableObjectToExcel(values, path, dataType: typeof(string)));
            Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path)), Is.EqualTo(before));
        }
    }
}
