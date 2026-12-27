using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Attributes;
using YLFramework.Buff;
using YLFramework.Mission;
using YLFramework.Skill;
using YLFramework.Editor.Buff;
using YLFramework.Editor.Domain;
using YLFramework.Editor.Mission;
using YLFramework.Editor.Skill;
using YLFramework.Testing.Editor;
using Object = UnityEngine.Object;

#if UNITY_6000_2_OR_NEWER
using DomainTreeState = UnityEditor.IMGUI.Controls.TreeViewState<int>;
#else
using DomainTreeState = UnityEditor.IMGUI.Controls.TreeViewState;
#endif

namespace YLFramework.Tests.Extensions.Domain
{
    public class DomainReviewAssetTests
    {
        private string _folder;
        private string[] _absentParents = Array.Empty<string>();
        [SetUp]
        public void Setup()
        {
            _absentParents = DomainTestAssets.CaptureAbsentParents();
            _folder = "Assets/DomainReviewFixture-" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", System.IO.Path.GetFileName(_folder));
        }
        [TearDown] public void Cleanup() => DomainTestAssets.DeleteFolder(_folder, _absentParents);

        private sealed class FixtureSkill : SkillBase
        {
        }

        private sealed class FixtureBuff : BuffBase
        {
        }

        private sealed class FixtureMission : MissionBase
        {
        }

        [TestCase(typeof(SkillsConfig))]
        [TestCase(typeof(BuffsConfig))]
        [TestCase(typeof(MissionsConfig))]
        public void IndexPublishesAllOrNothing(Type rootType)
        {
            var root = ScriptableObject.CreateInstance(rootType);
            try
            {
                switch (root)
                {
                    case SkillsConfig skills:
                        CheckIndex(skills.skills, skills.GetSkillConfigData, (row, id) => row.id = id);
                        break;
                    case BuffsConfig buffs:
                        CheckIndex(buffs.buffs, buffs.GetBuffData, (row, id) => row.id = id);
                        break;
                    case MissionsConfig missions:
                        CheckIndex(missions.missions, missions.GetMissionConfigData, (row, id) => row.id = id);
                        break;
                    default:
                        Assert.Fail(rootType.FullName);
                        break;
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private static void CheckIndex<T>(List<T> rows, Func<int, T> find, Action<T, int> setId)
            where T : ScriptableObject
        {
            var first = ScriptableObject.CreateInstance<T>();
            var duplicate = ScriptableObject.CreateInstance<T>();
            var last = ScriptableObject.CreateInstance<T>();
            var replacement = ScriptableObject.CreateInstance<T>();
            try
            {
                setId(first, 9);
                setId(duplicate, 9);
                setId(last, 10);
                rows.AddRange(new[] { first, duplicate, last });
                var missing = Assert.Catch(() => find(500));
                var existing = Assert.Catch(() => find(10));
                Assert.That(missing.Message, Does.Contain("9"));
                Assert.That(existing.Message, Does.Contain("9"));
                setId(duplicate, 11);
                Assert.That(find(10), Is.SameAs(last));
                setId(last, 12);
                Assert.That(find(10), Is.Null);
                Assert.That(find(12), Is.SameAs(last));
                setId(replacement, 12);
                rows[2] = replacement;
                Assert.That(find(12), Is.SameAs(replacement));
            }
            finally
            {
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(duplicate);
                Object.DestroyImmediate(last);
                Object.DestroyImmediate(replacement);
            }
        }

        [Test]
        public void ParameterIndexPublishesAllOrNothing()
        {
            var root = ScriptableObject.CreateInstance<MissionsConfig>();
            try
            {
                root.parameters.Add(new MissionParameter { name = "score" });
                root.parameters.Add(new MissionParameter { name = "score" });
                var last = new MissionParameter { name = "count" };
                root.parameters.Add(last);
                Assert.That(Assert.Catch(() => root.GetMissionParam("missing")).Message, Does.Contain("score"));
                Assert.That(Assert.Catch(() => root.GetMissionParam("count")).Message, Does.Contain("score"));
                root.parameters[1].name = "damage";
                Assert.That(root.GetMissionParam("count"), Is.SameAs(last));
                last.name = "total";
                Assert.That(root.GetMissionParam("count"), Is.Null);
                root.parameters[2] = new MissionParameter { name = "total" };
                Assert.That(root.GetMissionParam("total"), Is.SameAs(root.parameters[2]));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [TestCase(typeof(SkillsConfig), typeof(SkillConfigData), typeof(SkillBase), typeof(FixtureSkill),
            "skills", "skillClassGuid", "skillClassFullName")]
        [TestCase(typeof(BuffsConfig), typeof(BuffConfigData), typeof(BuffBase), typeof(FixtureBuff),
            "buffs", "buffClassGuid", "buffClassFullName")]
        [TestCase(typeof(MissionsConfig), typeof(MissionConfigData), typeof(MissionBase), typeof(FixtureMission),
            "missions", "missionTypeGuid", "missionTypeClassFullName")]
        public void RefreshRepairsOnlyOwnedBindingsAndSavesOnlyTheirFile(Type rootType,
            Type dataType, Type baseType, Type scriptType, string entries, string guidField, string nameField)
        {
            var root = ScriptableObject.CreateInstance(rootType);
            AssetDatabase.CreateAsset(root, _folder + "/root.asset");
            var list = (IList)rootType.GetField(entries).GetValue(root);
            var guid = dataType.GetField(guidField);
            var name = dataType.GetField(nameField);
            ScriptableObject Add(string key, string fullName, bool borrowed = false)
            {
                var data = ScriptableObject.CreateInstance(dataType);
                dataType.GetField("parent").SetValue(data, root);
                guid.SetValue(data, key);
                name.SetValue(data, fullName);
                list.Add(data);
                if (borrowed)
                {
                    AssetDatabase.CreateAsset(data, _folder + "/borrowed.asset");
                }
                else
                {
                    AssetDatabase.AddObjectToAsset(data, root);
                }
                return data;
            }

            var stale = Add("stale", scriptType.FullName);
            var missing = Add("", scriptType.FullName);
            var renamed = Add("valid", "Game.OldName");
            var unresolved = Add("stale", "Game.Unavailable");
            var borrowed = Add("stale", scriptType.FullName, true);
            EditorUtility.SetDirty(root);
            AssetDatabase.SaveAssetIfDirty(root);
            EditorUtility.SetDirty(borrowed);
            var index = new DomainScriptIndex(baseType, new[] { ("valid", scriptType) });
            switch (root)
            {
                case SkillsConfig skills:
                    YLFramework.Editor.Skill.ScriptBindController.RefreshBindings(skills, index);
                    break;
                case BuffsConfig buffs:
                    YLFramework.Editor.Buff.ScriptBindController.RefreshBindings(buffs, index);
                    break;
                case MissionsConfig missions:
                    YLFramework.Editor.Mission.ScriptBindController.RefreshBindings(missions, index);
                    break;
            }

            Assert.That(guid.GetValue(stale), Is.EqualTo("valid"));
            Assert.That(guid.GetValue(missing), Is.EqualTo("valid"));
            Assert.That(name.GetValue(renamed), Is.EqualTo(scriptType.FullName));
            Assert.That(guid.GetValue(unresolved), Is.EqualTo("stale"));
            Assert.That(guid.GetValue(borrowed), Is.EqualTo("stale"));
            Assert.That(EditorUtility.IsDirty(borrowed), Is.True);
            Assert.That(EditorUtility.IsDirty(stale), Is.False);
            Assert.That(EditorUtility.IsDirty(renamed), Is.False);
        }

        private abstract class AbstractMission : MissionBase
        {
        }

        private sealed class GenericMission<T> : MissionBase
        {
        }

        private sealed class PrivateConstructorMission : MissionBase
        {
            private PrivateConstructorMission()
            {
            }
        }

        [Test]
        public void ConfigurationAndRuntimeCandidatesDifferOnPublicConstructors()
        {
            var parent = typeof(MissionBase);
            var candidate = typeof(PrivateConstructorMission);
            Assert.That(DomainTypeRules.IsConcrete(parent, candidate), Is.True);
            Assert.That(DomainTypeRules.CanBind(parent, candidate), Is.False);
            Assert.That(DomainTypeRules.IsConcrete(parent, typeof(GenericMission<>)), Is.False);
            Assert.That(DomainTypeRules.CanBind(parent, typeof(GenericMission<int>)), Is.True);
            Assert.That(DomainTypeRules.IsConcrete(parent, typeof(FixtureSkill)), Is.False);
            Assert.That(DomainTypeRules.IsConcrete(parent, null), Is.False);
        }

        private sealed class SkillWithCustomField : SkillConfigData
        {
            [CustomSkillConfigDataIdGui] public int extraId = 1;
        }

        [UnityTest]
        public IEnumerator BindingCustomFieldsKeepsOnlyTheCurrentSelectionAndReleasesOnDisable()
        {
            var table = ScriptableObject.CreateInstance<SkillsConfig>();
            var custom = ScriptableObject.CreateInstance<SkillWithCustomField>();
            var ordinary = ScriptableObject.CreateInstance<SkillConfigData>();
            var window = ScriptableObject.CreateInstance<YLFramework.Editor.Skill.ConfigsWindow>();
            try
            {
                custom.id = 101;
                ordinary.id = 102;
                custom.parent = ordinary.parent = table;
                table.skills.Add(custom);
                table.skills.Add(ordinary);
                window.SetCurrentConfigs(table);
                window.SetSelection(custom.id);
                window.ShowUtility();
                yield return null;
                var root = window.rootVisualElement;
                var fields = SelectedProperties();
                var extra = fields[nameof(custom.extraId)];
                Assert.That(extra.serializedObject.targetObject, Is.SameAs(custom));
                var control = root.Q<IMGUIContainer>("domain-extraId");
                Assert.That(control, Is.Not.Null);

                window.SetSelection(custom.id);
                Assert.That(SelectedProperties()[nameof(custom.extraId)], Is.SameAs(extra));
                Assert.That(root.Q("domain-extraId"), Is.SameAs(control));
                window.SetSelection(ordinary.id);
                Assert.That(fields, Is.Empty);
                Assert.That(SelectedProperties().ContainsKey(nameof(custom.extraId)), Is.False);
                Assert.That(root.Q("domain-extraId"), Is.Null);

                window.SetSelection(custom.id);
                fields = SelectedProperties();
                Assert.That(fields, Is.Not.Empty);
                Assert.That(root.Q("domain-extraId"), Is.Not.SameAs(control));
                window.Close();
                Assert.That(fields, Is.Empty);
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Object.DestroyImmediate(ordinary);
                Object.DestroyImmediate(custom);
                Object.DestroyImmediate(table);
            }

            Dictionary<string, SerializedProperty> SelectedProperties()
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var session = window.GetType().GetField("_entries", flags).GetValue(window);
                var fields = typeof(GameplayEntriesView<SkillConfigData>).GetField("_fields", flags).GetValue(session);
                return (Dictionary<string, SerializedProperty>)typeof(DomainFields).GetField("_fields", flags).GetValue(fields);
            }
        }

        [Test]
        public void FieldAttributeOverridesBuiltInDrawerAndKeepsStateOnlyForItsSelection()
        {
            var skill = ScriptableObject.CreateInstance<SkillWithCustomField>();
            try
            {
                var fallback = new List<string>();
                void AddDefault(VisualElement _, SerializedProperty field) => fallback.Add(field.name);
                var host = new VisualElement();
                using var fields = new DomainFields(skill, (_, _) => Assert.Fail("绑定不能写入数据。"));
                fields.AddSpecial(host, nameof(skill.extraId), AddDefault);
                var custom = host.Q<IMGUIContainer>("domain-extraId");
                Assert.That(custom, Is.Not.Null);
                Assert.That(typeof(SkillWithCustomField).GetField(nameof(skill.extraId))
                    .GetCustomAttribute<CustomPropertyGui>(), Is.TypeOf<CustomSkillConfigDataIdGui>());
                fields.AddSpecial(host, nameof(skill.extraId), AddDefault);
                fields.AddSpecial(host, nameof(skill.id), AddDefault);
                Assert.That(host.Query<IMGUIContainer>().ToList().Single(), Is.SameAs(custom));
                Assert.That(fallback, Is.EqualTo(new[] { nameof(skill.id) }));
                fields.Dispose();
                var other = new VisualElement();
                using var next = new DomainFields(skill, (_, _) => Assert.Fail());
                next.AddSpecial(other, nameof(skill.extraId), AddDefault);
                Assert.That(other.Q<IMGUIContainer>("domain-extraId"), Is.Not.Null.And.Not.SameAs(custom));
            }
            finally
            {
                Object.DestroyImmediate(skill);
            }
        }

        [Test]
        public void NewTableAdvancesFromTheHighestNonNegativeStartId()
        {
            Assert.That(GameplayWindowGUI.NextTableStartId(Array.Empty<int>()), Is.EqualTo(1000));
            Assert.That(GameplayWindowGUI.NextTableStartId(new[] { -5, -10 }), Is.EqualTo(1000));
            Assert.That(GameplayWindowGUI.NextTableStartId(new[] { 25, 3456, 123 }), Is.EqualTo(4456));
        }

        [TestCase(typeof(MissionBase), "Mission/MissionBase.cs")]
        [TestCase(typeof(BuffBase), "Buff/BuffBase.cs")]
        public void ConcreteBaseScriptsCanBeResolvedByGuidAndName(Type type, string relativePath)
        {
            var path = "Packages/com.kano.ylframework.gameplay/Runtime/" + relativePath;
            var guid = AssetDatabase.AssetPathToGUID(path);
            Assert.That(guid, Is.Not.Empty);
            var index = DomainScriptIndex.Rescan(type);
            Assert.That(index.Resolve(guid, null), Is.EqualTo((guid, type.FullName)));
            Assert.That(index.Resolve(null, type.FullName).Guid, Is.EqualTo(guid));
            Assert.That(DomainScriptIndex.DerivedTypes(type), Has.No.Member(type));
        }

        [TestCase(typeof(AbstractMission))]
        [TestCase(typeof(GenericMission<>))]
        [TestCase(typeof(PrivateConstructorMission))]
        public void ScriptIndexRejectsNonInstantiableMissionTypes(Type candidate)
        {
            var index = new DomainScriptIndex(typeof(MissionBase), new[]
            {
                ("bad", candidate), ("valid", typeof(FixtureMission))
            });
            Assert.That(index.Resolve("bad", null).Guid, Is.Null);
            Assert.That(index.Resolve(null, candidate.FullName).Guid, Is.Null);
            Assert.That(index.Resolve("valid", null).FullName, Is.EqualTo(typeof(FixtureMission).FullName));
        }

        [Test]
        public void ScriptIndexRejectsAmbiguousNamesAndUnrelatedTypesWhileRespectingKnownGuids()
        {
            var type = typeof(FixtureSkill);
            var index = new DomainScriptIndex(typeof(SkillBase), new[]
            {
                ("first", type), ("second", type), ("other", typeof(FixtureBuff))
            });

            Assert.That(index.Resolve("stale", type.FullName).Guid, Is.Null);
            Assert.That(index.GuidForClass(type.FullName), Is.Empty);
            Assert.That(index.GuidForClass(typeof(FixtureBuff).FullName), Is.Empty);
            Assert.That(index.Resolve("other", typeof(FixtureBuff).FullName).Guid, Is.Null);
            Assert.That(index.Resolve("first", null), Is.EqualTo(("first", type.FullName)));
        }

        [Test]
        public void SearchFiltersSelectionInSelectionOrderWithoutLosingHiddenRows()
        {
            var root = ScriptableObject.CreateInstance<SkillsConfig>();
            AssetDatabase.CreateAsset(root, _folder + "/skills.asset");
            AddSkill(root, 101, "火球术");
            AddSkill(root, 202, "治疗术");
            AddSkill(root, 303, "火焰盾");
            using var tree = new SkillListTree(new DomainTreeState(), root);
            tree.Reload();
            var selection = new[] { 303, 202, 101 };
            tree.SetSelection(selection);
            tree.searchString = "火";
            Assert.That(tree.VisibleSelection(), Is.EqualTo(new[] { 303, 101 }));
            Assert.That(tree.GetSelection(), Is.EqualTo(selection));
            tree.searchString = string.Empty;
            Assert.That(tree.VisibleSelection(), Is.EqualTo(selection));
            tree.SetSelection(new[] { 202 });
            tree.searchString = "火";
            Assert.That(tree.VisibleSelection(), Is.Empty);
            tree.searchString = string.Empty;
            Assert.That(tree.VisibleSelection(), Is.EqualTo(new[] { 202 }));
        }

        [Test]
        public void CreationRejectsPersistentInputAndBatchOverflowPublishesNothing()
        {
            var root = ScriptableObject.CreateInstance<SkillsConfig>();
            AssetDatabase.CreateAsset(root, _folder + "/root.asset");
            var other = ScriptableObject.CreateInstance<SkillsConfig>();
            AssetDatabase.CreateAsset(other, _folder + "/other.asset");
            var borrowed = AddSkill(other, 7, "借用");
            Assert.Throws<InvalidOperationException>(() => SkillsConfigController.CreateSkillConfigData(borrowed, root));
            Assert.That(borrowed.parent, Is.SameAs(other));
            Assert.That(borrowed.id, Is.EqualTo(7));
            Assert.That(borrowed.skillName, Is.EqualTo("借用"));
            root.startId = int.MaxValue - 1;
            Assert.Throws<OverflowException>(() => SkillsConfigController.Copy(root, new[] { borrowed, borrowed }));
            Assert.That(root.skills, Is.Empty);
            Assert.That(AssetDatabase.IsValidFolder(SkillsConfigController.GetSkillConfigDataPath(root)), Is.False);
            Assert.That(other.skills.Single(), Is.SameAs(borrowed));
        }

        [Test]
        public void ScriptChoiceAndCopyNamesAreSavedInTheFirstAssetVersion()
        {
            var root = ScriptableObject.CreateInstance<BuffsConfig>();
            var path = _folder + "/buffs.asset";
            AssetDatabase.CreateAsset(root, path);
            var type = typeof(BuffBase);
            var script = DomainScriptIndex.Rescan(type).Resolve(null, type.FullName);
            Assert.That(script.Guid, Is.Not.Empty);
            int id = BuffsConfigController.Create(typeof(BuffConfigData), root, script);
            var source = root.GetBuffData(id);
            var ids = BuffsConfigController.Copy(root, new[] { source, source });
            Assert.That(ids, Is.EqualTo(new[] { id + 1, id + 2 }));
            Assert.That(EditorUtility.IsDirty(root), Is.False);
            foreach (var data in root.buffs)
            {
                Assert.That(EditorUtility.IsDirty(data), Is.False);
                AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(data),
                    ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            root = AssetDatabase.LoadAssetAtPath<BuffsConfig>(path);
            Assert.That(root.buffs.Select(data => data.buffName),
                Is.EqualTo(new[] { $"Buff:{id}", $"Buff:{id} (1)", $"Buff:{id} (2)" }));
            foreach (var data in root.buffs)
            {
                Assert.That(data.parent, Is.SameAs(root));
                Assert.That(data.buffClassGuid, Is.EqualTo(script.Guid));
                Assert.That(data.buffClassFullName, Is.EqualTo(script.FullName));
            }
        }

        [Test]
        public void SkillSearchKeepsOnlyMatchingRowsActionableAndRevealsTheSavedCopy()
        {
            var root = ScriptableObject.CreateInstance<SkillsConfig>();
            AssetDatabase.CreateAsset(root, _folder + "/skills.asset");
            var first = AddSkill(root, 101, "火球术");
            AddSkill(root, 202, "治疗术");
            root.skills.Add(null);
            using var tree = new SkillListTree(new DomainTreeState(), root);
            tree.Reload();
            tree.SetSelection(new[] { 101, 202 });
            tree.searchString = "火球";
            Assert.That(tree.TotalCount, Is.EqualTo(2));
            Assert.That(tree.MatchCount, Is.EqualTo(1));
            Assert.That(tree.IsVisible(101), Is.True);
            Assert.That(tree.IsVisible(202), Is.False);
            Assert.That(tree.VisibleSelection(), Is.EqualTo(new[] { 101 }));
            tree.searchString = "202";
            Assert.That(tree.IsVisible(202), Is.True);
            tree.searchString = "无匹配";
            Assert.That(tree.MatchCount, Is.Zero);
            Assert.That(tree.VisibleSelection(), Is.Empty);
            tree.searchString = "火球";

            int opened = 0;
            tree.DetailsRequested += () => opened++;
            tree.Duplicate(new[] { first });
            Assert.That(opened, Is.EqualTo(1));
            Assert.That(tree.searchString, Is.Empty);
            Assert.That(tree.GetSelection(), Is.EqualTo(new[] { 203 }));
            var copy = root.GetSkillConfigData(203);
            Assert.That(copy.skillName, Is.EqualTo("火球术 (1)"));
            Assert.That(EditorUtility.IsDirty(copy), Is.False);
            Assert.That(AssetDatabase.GetAssetPath(copy), Does.StartWith(SkillsConfigController.GetSkillConfigDataPath(root) + "/"));
            Assert.That(root.skills[2], Is.Null);

            tree.searchString = "火球";
            copy.skillName = "冰锥";
            tree.RefreshName(copy.id);
            Assert.That(tree.searchString, Is.Empty);
            Assert.That(tree.GetSelection(), Is.EqualTo(new[] { copy.id }));
        }

        [Test]
        public void SimultaneousSkillsRejectDuplicatesAndStaleChoicesAndSupportUndo()
        {
            var root = ScriptableObject.CreateInstance<SkillsConfig>();
            AssetDatabase.CreateAsset(root, _folder + "/skills.asset");
            var owner = AddSkill(root, 101, "火球术");
            var first = AddSkill(root, 102, "治疗术");
            var second = AddSkill(root, 103, "冰锥");
            try
            {
                Assert.That(CustomSkillConfigDataSkillGui.ApplyChoice(root, owner, owner, -1, null), Is.False);
                Assert.That(CustomSkillConfigDataSkillGui.ApplyChoice(root, owner, first, -1, null), Is.True);
                Assert.That(CustomSkillConfigDataSkillGui.ApplyChoice(root, owner, first, -1, null), Is.False);
                Undo.IncrementCurrentGroup();
                Assert.That(CustomSkillConfigDataSkillGui.ApplyChoice(root, owner, second, 0, first.id), Is.True);
                Assert.That(CustomSkillConfigDataSkillGui.ApplyChoice(root, owner, first, 0, first.id), Is.False);
                Assert.That(owner.simultaneousSkillIds, Is.EqualTo(new[] { second.id }));
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(owner.simultaneousSkillIds, Is.EqualTo(new[] { first.id }));
            }
            finally
            {
                Undo.ClearUndo(owner);
            }
        }

        [Test]
        public void SkillDeletionConfirmsTheWholeSelectionAndPreservesBorrowedAssets()
        {
            var root = ScriptableObject.CreateInstance<SkillsConfig>();
            AssetDatabase.CreateAsset(root, _folder + "/skills.asset");
            var borrowed = AddSkill(root, 101, "治疗术");
            int id = SkillsConfigController.CreateSkillConfigData(typeof(SkillConfigData), root);
            var owned = root.GetSkillConfigData(id);
            string path = AssetDatabase.GetAssetPath(owned);
            using var tree = new SkillListTree(new DomainTreeState(), root);
            tree.Reload();
            var targets = new[] { borrowed, owned };
            tree.SetSelection(new[] { 101, id });
            int prompts = 0;
            tree.ConfirmDelete(targets, (_, message, _, _) =>
            {
                prompts++;
                Assert.That(message, Does.Contain("治疗术").And.Contain($"ID {id}").And.Contain("无法撤销"));
                return false;
            });
            Assert.That(prompts, Is.EqualTo(1));
            Assert.That(tree.GetSelection(), Is.EquivalentTo(new[] { 101, id }));
            Assert.That(root.skills, Is.EqualTo(targets));
            Assert.That(AssetDatabase.LoadMainAssetAtPath(path), Is.SameAs(owned));

            tree.ConfirmDelete(targets, (_, _, _, _) => true);
            Assert.That(root.skills, Is.Empty);
            Assert.That(tree.GetSelection(), Is.Empty);
            Assert.That(AssetDatabase.LoadMainAssetAtPath(path), Is.Null);
            Assert.That(AssetDatabase.LoadMainAssetAtPath(_folder + "/101.asset"), Is.SameAs(borrowed));
        }

        [Test]
        public void BuffSearchExcludesHiddenSelectionAndRevealsTheNewCopy()
        {
            var root = ScriptableObject.CreateInstance<BuffsConfig>();
            AssetDatabase.CreateAsset(root, _folder + "/buffs.asset");
            int first = BuffsConfigController.CreateBuffConfigData(typeof(BuffConfigData), root);
            int second = BuffsConfigController.CreateBuffConfigData(typeof(BuffConfigData), root);
            var original = root.GetBuffData(first);
            original.buffName = "持续回复";
            using var tree = new BuffListTree(new DomainTreeState(), root);
            tree.Reload();
            tree.SetSelection(new[] { first, second });
            tree.searchString = "回复";
            Assert.That(tree.VisibleSelection(), Is.EqualTo(new[] { first }));
            Assert.That(tree.MatchCount, Is.EqualTo(1));

            int opened = 0;
            tree.DetailsRequested += () => opened++;
            tree.Duplicate(new[] { original });
            Assert.That(tree.searchString, Is.Empty);
            Assert.That(tree.TotalCount, Is.EqualTo(3));
            Assert.That(opened, Is.EqualTo(1));
            var copy = root.GetBuffData(tree.GetSelection()[0]);
            Assert.That(copy, Is.Not.SameAs(original));
            Assert.That(copy.buffName, Does.StartWith(original.buffName).And.Not.EqualTo(original.buffName));
            string path = AssetDatabase.GetAssetPath(copy);
            int confirmations = 0;
            tree.ConfirmDelete(new[] { copy }, (_, message, _, _) =>
            {
                confirmations++;
                Assert.That(message, Does.Contain(copy.buffName));
                return false;
            });
            Assert.That(confirmations, Is.EqualTo(1));
            Assert.That(AssetDatabase.LoadMainAssetAtPath(path), Is.SameAs(copy));
            Assert.That(root.buffs, Does.Contain(copy));
        }

        [TestCase(-1)]
        [TestCase(0)]
        public void InspectorEffectPickerRequiresRegisteredEditableBuffAtOpenAndCommit(int index)
        {
            var table = ScriptableObject.CreateInstance<BuffsConfig>();
            var buff = ScriptableObject.CreateInstance<BuffConfigData>();
            var first = ScriptableObject.CreateInstance<EffectData>();
            var second = ScriptableObject.CreateInstance<EffectData>();
            var path = _folder + "/buff.asset";
            AssetDatabase.CreateAsset(table, _folder + "/table.asset");
            AssetDatabase.CreateAsset(first, _folder + "/first.asset");
            AssetDatabase.CreateAsset(second, _folder + "/second.asset");
            buff.parent = table;
            buff.effects.Add(first);
            table.buffs.Add(buff);
            AssetDatabase.CreateAsset(buff, path);
            AssetDatabase.SaveAssetIfDirty(buff);
            var original = System.IO.File.ReadAllBytes(path);

            var pending = Open();
            table.buffs.Remove(buff);
            Reject(pending);
            pending = Open();
            table.buffs.Add(buff);
            Reject(pending);

            foreach (var target in new Object[] { table, buff })
            {
                var flags = target.hideFlags;
                pending = Open();
                target.hideFlags |= HideFlags.NotEditable;
                Reject(pending);
                pending = Open();
                target.hideFlags = flags;
                Reject(pending);
            }

            pending = Open();
            buff.effects.Add(first);
            pending.ApplySelection(second);
            Assert.That(buff.effects, Is.EqualTo(new[] { first, first }));
            buff.effects.RemoveAt(1);
            Assert.That(System.IO.File.ReadAllBytes(path), Is.EqualTo(original));

            Open().ApplySelection(second);
            Assert.That(buff.effects, Is.EqualTo(index < 0 ? new[] { first, second } : new[] { second }));
            Assert.That(EditorUtility.IsDirty(buff), Is.False);
            Assert.That(System.IO.File.ReadAllBytes(path), Is.Not.EqualTo(original));

            SelectEffectPopWindow Open() => new SelectEffectPopWindow(buff, index, null);

            void Reject(SelectEffectPopWindow picker)
            {
                picker.ApplySelection(second);
                Assert.That(buff.effects, Is.EqualTo(new[] { first }));
                Assert.That(System.IO.File.ReadAllBytes(path), Is.EqualTo(original));
            }
        }

        [Test]
        public void BuffEffectPickerAllowsRepeatedEffectsButRejectsAReplacementAfterReordering()
        {
            var buff = ScriptableObject.CreateInstance<BuffConfigData>();
            var first = ScriptableObject.CreateInstance<EffectData>();
            var second = ScriptableObject.CreateInstance<EffectData>();
            AssetDatabase.CreateAsset(buff, _folder + "/buff.asset");
            AssetDatabase.CreateAsset(first, _folder + "/first.asset");
            AssetDatabase.CreateAsset(second, _folder + "/second.asset");
            Assert.That(CustomBuffConfigDataEffectsGui.ApplyEffect(buff, -1, null, first), Is.True);
            Assert.That(CustomBuffConfigDataEffectsGui.ApplyEffect(buff, -1, null, first), Is.True);
            Assert.That(CustomBuffConfigDataEffectsGui.ApplyEffect(buff, -1, null, second), Is.True);
            var previous = buff.effects.ToArray();
            buff.effects.Reverse();
            Assert.That(CustomBuffConfigDataEffectsGui.ApplyEffect(buff, -1, previous, second), Is.False);
            Assert.That(CustomBuffConfigDataEffectsGui.ApplyEffect(buff, 1, previous, second), Is.False);
            Assert.That(buff.effects, Is.EqualTo(new[] { second, first, first }));
            Assert.That(CustomBuffConfigDataEffectsGui.ApplyEffect(buff, 1, buff.effects.ToArray(), second), Is.True);
            Assert.That(buff.effects, Is.EqualTo(new[] { second, second, first }));
        }

        [Test]
        public void LocatingAConditionParameterPreservesTheMissionAndCancellingDeletionKeepsTheReference()
        {
            var root = ScriptableObject.CreateInstance<MissionsConfig>();
            AssetDatabase.CreateAsset(root, _folder + "/missions.asset");
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            mission.parent = root;
            mission.id = 301;
            mission.missionName = "收集花瓣";
            var parameter = new MissionParameter { name = "花瓣数", type = MissionParamType.Int };
            root.parameters.Add(parameter);
            root.parameters.Add(new MissionParameter { name = "已交付", type = MissionParamType.Bool });
            mission.conditions.Add(new MissionCondition { paramName = parameter.name });
            AssetDatabase.AddObjectToAsset(mission, root);
            root.missions.Add(mission);
            using var missions = new MissionListTree(new DomainTreeState(), root);
            using var parameters = new ParamListTree(new DomainTreeState(), root);
            missions.Reload();
            parameters.Reload();
            missions.SelectAndReveal(new[] { mission.id });
            missions.searchString = "收集";
            parameters.searchString = "已交付";

            Assert.That(parameters.TrySelectParameter(parameter.name), Is.True);
            Assert.That(parameters.searchString, Is.Empty);
            Assert.That(parameters.VisibleSelection(), Is.EqualTo(new[] { MissionManager.StringToHash(parameter.name) }));
            Assert.That(parameters.TrySelectParameter("已移除的参数"), Is.False);
            Assert.That(missions.searchString, Is.EqualTo("收集"));
            Assert.That(missions.VisibleSelection(), Is.EqualTo(new[] { mission.id }));
            int prompts = 0;
            parameters.ConfirmDelete(new[] { parameter }, (_, message, _, _) =>
            {
                prompts++;
                Assert.That(message, Does.Contain(parameter.name).And.Contain(mission.missionName));
                return false;
            });
            Assert.That(prompts, Is.EqualTo(1));
            Assert.That(root.parameters, Does.Contain(parameter));
            Assert.That(mission.conditions[0].paramName, Is.EqualTo(parameter.name));
        }

        private SkillConfigData AddSkill(SkillsConfig root, int id, string name)
        {
            var skill = ScriptableObject.CreateInstance<SkillConfigData>();
            skill.id = id;
            skill.skillName = name;
            skill.parent = root;
            AssetDatabase.CreateAsset(skill, $"{_folder}/{id}.asset");
            root.skills.Add(skill);
            root.ClearCache();
            EditorUtility.SetDirty(root);
            AssetDatabase.SaveAssetIfDirty(root);
            return skill;
        }

        [TestCase("Skill")]
        [TestCase("Buff")]
        [TestCase("Mission")]
        public void EntryRenameAndDeletePreserveRootSiblingAndBorrowedFile(string module)
        {
            var rootType = module == "Skill" ? typeof(SkillsConfig) : module == "Buff" ? typeof(BuffsConfig) : typeof(MissionsConfig);
            var dataType = module == "Skill" ? typeof(SkillConfigData) : module == "Buff" ? typeof(BuffConfigData) : typeof(MissionConfigData);
            var listName = module == "Skill" ? "skills" : module == "Buff" ? "buffs" : "missions";
            var root = ScriptableObject.CreateInstance(rootType);
            var rootPath = _folder + "/root.asset";
            AssetDatabase.CreateAsset(root, rootPath);
            var values = (IList)rootType.GetField(listName).GetValue(root);
            var idField = dataType.GetField("id");
            var first = ScriptableObject.CreateInstance(dataType);
            var sibling = ScriptableObject.CreateInstance(dataType);
            var borrowed = ScriptableObject.CreateInstance(dataType);
            var entries = new[] { first, sibling, borrowed };
            for (var i = 0; i < entries.Length; i++)
            {
                idField.SetValue(entries[i], 100 + i);
                dataType.GetField("parent").SetValue(entries[i], root);
                dataType.GetField(module == "Skill" ? "skillName" : module == "Buff" ? "buffName" : "missionName").SetValue(entries[i], "entry-" + i);
                values.Add(entries[i]);
            }
            AssetDatabase.AddObjectToAsset(first, root);
            AssetDatabase.AddObjectToAsset(sibling, root);
            AssetDatabase.CreateAsset(borrowed, _folder + "/borrowed.asset");
            EditorUtility.SetDirty(root);
            AssetDatabase.SaveAssetIfDirty(root);
            var name = root.name;
            idField.SetValue(first, 200);
            var author = typeof(SkillsConfigController).Assembly.GetType("YLFramework.Editor." + module + "." + module + "Authoring");
            author.GetMethod("Rename", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { first });
            Assert.That(AssetDatabase.GetAssetPath(root), Is.EqualTo(rootPath));
            Assert.That(root.name, Is.EqualTo(name));
            Assert.That(first.name, Is.EqualTo("200"));
            var treeType = author.Assembly.GetType("YLFramework.Editor." + module + "." + module + "ListTree");
            var state = new UnityEditor.IMGUI.Controls.TreeViewState();
            var tree = Activator.CreateInstance(treeType, state, root);
            try
            {
                DomainTestAssets.ConfirmEntryRemoval(tree, first);
                Assert.That(AssetDatabase.LoadMainAssetAtPath(rootPath), Is.SameAs(root));
                Assert.That(AssetDatabase.IsSubAsset(sibling), Is.True);
                Assert.That(values.Count, Is.EqualTo(2));
                DomainTestAssets.ConfirmEntryRemoval(tree, borrowed);
                Assert.That(AssetDatabase.LoadMainAssetAtPath(_folder + "/borrowed.asset"), Is.SameAs(borrowed));
                Assert.That(values.Count, Is.EqualTo(1));
            }
            finally
            {
                ((IDisposable)tree).Dispose();
            }
        }

        [TestCase("Skill")]
        [TestCase("Buff")]
        [TestCase("Mission")]
        public void NonemptyMissingDataScriptBindingCannotFallBackToBase(string module)
        {
            var type = module == "Skill" ? typeof(SkillsConfig) : module == "Buff" ? typeof(BuffsConfig) : typeof(MissionsConfig);
            var root = ScriptableObject.CreateInstance(type);
            try
            {
                type.GetField("typeScriptGuid").SetValue(root, "ffffffffffffffffffffffffffffffff");
                var author = typeof(SkillsConfigController).Assembly.GetType("YLFramework.Editor." + module + "." + module + "Authoring");
                var error = Assert.Throws<TargetInvocationException>(() => author.GetMethod("GetDataType", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { root }));
                Assert.That(error.InnerException, Is.InstanceOf<InvalidOperationException>());
                Assert.That(error.InnerException.Message, Does.Contain("ffffffffffffffffffffffffffffffff"));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [TestCase("Skill")]
        [TestCase("Buff")]
        [TestCase("Mission")]
        public void SelectionChangeAndReleaseDropStatefulDefaultDrawers(string module)
        {
            var type = module == "Skill" ? typeof(SkillConfigData) :
                module == "Buff" ? typeof(BuffConfigData) : typeof(MissionConfigData);
            var first = ScriptableObject.CreateInstance(type);
            var second = ScriptableObject.CreateInstance(type);
            try
            {
                var left = new VisualElement();
                using var previous = new DomainFields(first, (_, _) => Assert.Fail("已经释放的字段不能写入。"));
                previous.AddField(left, "id");
                var priorId = left.Q<IntegerField>("domain-id");
                Assert.That(priorId, Is.Not.Null);
                int original = priorId.value;
                previous.Dispose();

                var right = new VisualElement();
                using var current = new DomainFields(second, (_, _) => Assert.Fail("已经释放的字段不能写入。"));
                current.AddField(right, "id");
                var currentId = right.Q<IntegerField>("domain-id");
                Assert.That(currentId, Is.Not.Null.And.Not.SameAs(priorId));
                int next = currentId.value;
                priorId.value = original + 71;
                Assert.That(type.GetField("id").GetValue(first), Is.EqualTo(original));
                Assert.That(currentId.value, Is.EqualTo(next));
                current.Dispose();
                currentId.value = next + 72;
                Assert.That(type.GetField("id").GetValue(second), Is.EqualTo(next));
                var field = typeof(DomainFields).GetField("_fields", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That((IDictionary)field.GetValue(previous), Is.Empty);
                Assert.That((IDictionary)field.GetValue(current), Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
            }
        }

        [Test]
        public void MissionClipboardDistinguishesTwoSubassetsInOneFile()
        {
            var root = ScriptableObject.CreateInstance<MissionsConfig>();
            AssetDatabase.CreateAsset(root, _folder + "/missions.asset");
            for (var i = 0; i < 2; i++)
            {
                var data = ScriptableObject.CreateInstance<MissionConfigData>();
                data.parent = root;
                data.id = 100 + i;
                data.missionName = "mission-" + i;
                data.rewards.Add(new RewardInfo { id = i + 1, count = 1 });
                AssetDatabase.AddObjectToAsset(data, root);
                root.missions.Add(data);
            }
            EditorUtility.SetDirty(root);
            AssetDatabase.SaveAssetIfDirty(root);
            var tree = new MissionListTree(new UnityEditor.IMGUI.Controls.TreeViewState(), root);
            tree.Reload();
            try
            {
                tree.SetSelection(new[] { 100, 101 });
                using var clipboard = new TestClipboard();
                clipboard.Write(() => typeof(MissionListTree)
                    .GetMethod("CopySelection", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(tree, null));
                typeof(MissionListTree).GetMethod("PasteSelection", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(tree, null);
                Assert.That(root.missions.Count, Is.EqualTo(4));
                Assert.That(root.missions[2].rewards[0].id, Is.EqualTo(1));
                Assert.That(root.missions[3].rewards[0].id, Is.EqualTo(2));
                Assert.That(root.missions[2], Is.Not.SameAs(root.missions[3]));
            }
            finally
            {
                tree.Dispose();
            }
        }

        [Test]
        public void ParameterDuplicateKeepsCustomConfigurationAndResetsRuntime()
        {
            var root = ScriptableObject.CreateInstance<MissionsConfig>();
            AssetDatabase.CreateAsset(root, _folder + "/parameters.asset");
            var source = new MissionParameter { name = "parameter" };
            source.Value = 7;
            typeof(MissionParameter).GetField("customData", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(source, new System.Collections.Generic.List<string> { "category" });
            root.parameters.Add(source);
            var tree = new ParamListTree(new UnityEditor.IMGUI.Controls.TreeViewState(), root);
            try
            {
                typeof(ParamListTree).GetMethod("CopyMissionParam", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(tree, new object[] { source });
                Assert.That(root.parameters.Count, Is.EqualTo(2));
                Assert.That(root.parameters[1].name, Is.Not.EqualTo(source.name));
                Assert.That(root.parameters[1].ContainsCustomData("category"), Is.True);
                Assert.That(root.parameters[1].Value, Is.Zero);
                Assert.That(source.Value, Is.EqualTo(7));
            }
            finally
            {
                tree.Dispose();
            }
        }
    }
}
