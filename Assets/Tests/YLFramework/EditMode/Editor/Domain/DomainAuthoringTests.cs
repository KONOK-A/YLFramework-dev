using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Buff;
using YLFramework.Mission;
using YLFramework.Testing.EditorFixtures;
using YLFramework.Skill;
using YLFramework.Editor.Buff;
using YLFramework.Editor.Common;
using YLFramework.Editor.Mission;
using YLFramework.Editor.Skill;
#if UNITY_6000_2_OR_NEWER
using TreeView = UnityEditor.IMGUI.Controls.TreeView<int>;
#else
using TreeView = UnityEditor.IMGUI.Controls.TreeView;
#endif

namespace YLFramework.Tests.Extensions.Domain
{
    public class DomainAuthoringTests
    {
        private string _folder;
        private string[] _absentParents = Array.Empty<string>();
        [SetUp]
        public void Setup()
        {
            _absentParents = DomainTestAssets.CaptureAbsentParents();
            _folder = "Assets/DomainFixture-" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", System.IO.Path.GetFileName(_folder));
        }
        [TearDown] public void Cleanup() => DomainTestAssets.DeleteFolder(_folder, _absentParents);

        [UnityTest]
        public IEnumerator DerivedSkillWindowCanOwnInputBeforeOptingIntoTheDefaultSplit()
        {
            var previous = EditorWindow.focusedWindow;
            var table = ScriptableObject.CreateInstance<SkillsConfig>();
            var window = ScriptableObject.CreateInstance<CustomSkillWindow>();
            try
            {
                window.SetCurrentConfigs(table);
                window.ShowUtility();
                window.position = new Rect(64, 80, 900, 510);
                window.Focus();
                for (int frame = 0; frame < 60 && !window.HasDrawn; frame++)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(window.HasDrawn, Is.True);
                var root = window.rootVisualElement;
                var point = root.LocalToWorld(CustomSkillWindow.Target.center);
                foreach (var type in new[] { EventType.MouseDown, EventType.MouseUp })
                {
                    window.SendEvent(new Event { type = type, mousePosition = point, button = 0, clickCount = 1 });
                }
                Assert.That(window.Clicks, Is.EqualTo(1));
                window.SetCurrentConfigs(null);
                yield return null;
                window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.K });
                Assert.That(window.Keys, Is.EqualTo(1));
                Assert.That(root.Q("gameplay-toolbar"), Is.Null);

                window.SetCurrentConfigs(table);
                Assert.That(root.Q("gameplay-toolbar"), Is.Null);
                window.HorizontalSplitPercent = 0.4f;
                window.UseDefaultLayout = true;
                for (int frame = 0; frame < 60 && Mathf.Abs(window.Left.width - 360) > 1; frame++)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(window.Left.width, Is.EqualTo(360).Within(1));
                Assert.That(window.Right.xMin, Is.GreaterThanOrEqualTo(window.Left.xMax));
                Assert.That(window.Right.width, Is.GreaterThan(500));
                Assert.That(root.Q("gameplay-search").visible, Is.True);
                Assert.That(root.Q("gameplay-details"), Is.Not.Null);
            }
            finally
            {
                window.Close();
                UnityEngine.Object.DestroyImmediate(table);
                if (previous)
                {
                    previous.Focus();
                }
            }
        }

        private sealed class CustomSkillWindow : YLFramework.Editor.Skill.ConfigsWindow
        {
            internal static readonly Rect Target = new Rect(610, 120, 180, 32);
            internal bool HasDrawn;
            internal bool UseDefaultLayout;
            internal int Clicks;
            internal int Keys;
            internal Rect Left;
            internal Rect Right;

            protected override void OnGUI()
            {
                if (UseDefaultLayout)
                {
                    base.OnGUI();
                    return;
                }
                if (Event.current.type == EventType.Repaint)
                {
                    HasDrawn = true;
                }
                if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.K)
                {
                    Keys++;
                    Event.current.Use();
                }
                if (GUI.Button(Target, "自绘整窗"))
                {
                    Clicks++;
                }
            }

            protected override void DrawGuiLeft(Rect rect)
            {
                Left = rect;
                base.DrawGuiLeft(rect);
            }

            protected override void DrawGuiRight(Rect rect)
            {
                Right = rect;
                base.DrawGuiRight(rect);
            }
        }

        [TestCase("Skill")]
        [TestCase("Buff")]
        [TestCase("Mission")]
        [Order(-1), Category("YL.Test.ParentCleanup")]
        public void CleanupReturnsNewEmptyGeneratedParents(string module)
        {
            var rootType = module == "Skill" ? typeof(SkillsConfig) : module == "Buff" ? typeof(BuffsConfig) : typeof(MissionsConfig);
            var dataType = module == "Skill" ? typeof(SkillConfigData) : module == "Buff" ? typeof(BuffConfigData) : typeof(MissionConfigData);
            var root = ScriptableObject.CreateInstance(rootType);
            AssetDatabase.CreateAsset(root, _folder + "/Root.asset");
            var controller = typeof(SkillsConfigController).Assembly.GetType("YLFramework.Editor." + module + "." +
                (module == "Skill" ? "Skills" : module == "Buff" ? "Buffs" : "Missions") + "ConfigController");
            controller.GetMethod("Create" + module + "ConfigData", new[] { typeof(Type), rootType })
                .Invoke(null, new object[] { dataType, root });
            Cleanup();
            foreach (var path in _absentParents)
            {
                Assert.That(Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)), Is.False, path);
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta")), Is.False, path + ".meta");
            }
        }

        [Test]
        public void MissionParameterClipboardPrefixKeepsItsExistingProtocolIdentity()
        {
            var type = typeof(MissionsConfigController).Assembly.GetType("YLFramework.Editor.Mission.ParamListTree", true);
            var prefix = type.GetField("ParameterCopyFlag", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(prefix, Is.Not.Null);
            Assert.That(prefix.GetRawConstantValue(), Is.EqualTo("YLFramework.MissionSystem.CopyParamter"));
        }

        [TestCase("Skill", false)]
        [TestCase("Skill", true)]
        [TestCase("Buff", false)]
        [TestCase("Buff", true)]
        [TestCase("Mission", false)]
        [TestCase("Mission", true)]
        [TestCase("Equipment", false)]
        [TestCase("Equipment", true)]
        public void CurrentDomainRootsKeepValuesListsParentAndScriptBindings(string module, bool enabled)
        {
            var types = module switch
            {
                "Skill" => (typeof(SkillsConfig), typeof(SkillConfigData), "skills"),
                "Buff" => (typeof(BuffsConfig), typeof(BuffConfigData), "buffs"),
                "Mission" => (typeof(MissionsConfig), typeof(MissionConfigData), "missions"),
                "Equipment" => (typeof(YLFramework.Equipment.EquipmentsConfig), typeof(YLFramework.Equipment.EquipmentConfigData), "equipments"),
                _ => throw new ArgumentOutOfRangeException(nameof(module), module, "Unknown Gameplay domain.")
            };
            var root = ScriptableObject.CreateInstance(types.Item1);
            var row = ScriptableObject.CreateInstance(types.Item2);
            root.name = "LegacyRoot";
            row.name = "LegacyRow";
            string rootPath = _folder + "/Root.asset";
            string rowPath = _folder + "/Row.asset";
            AssetDatabase.CreateAsset(root, rootPath);
            AssetDatabase.CreateAsset(row, rowPath);
            var list = (IList)types.Item1.GetField(types.Item3, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(root);
            list.Add(row);
            types.Item2.GetField("parent").SetValue(row, root);
            string scriptGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(row)));
            var rootFields = new List<(string Current, object Value)>
            {
                ("typeScriptGuid", scriptGuid),
                ("startId", enabled ? 42 : 0)
            };

            var rowFields = new List<(string Current, object Value)>();
            EffectData effect = null;
            var effectFields = new[] { (Current: "effectName", Value: (object)"legacy-effect") };
            if (module == "Skill")
            {
                rowFields.AddRange(new (string, object)[]
                {
                    ("skillName", "legacy-name"), ("cooldownSeconds", enabled ? 1.75f : 0f),
                    ("simultaneousSkillIds", new[] { 7, 9 }),
                    ("allowCancellation", enabled),
                    ("skillClassFullName", "Legacy.Runtime.Skill"), ("skillClassGuid", "legacy-guid")
                });
            }
            else if (module == "Buff")
            {
                effect = ScriptableObject.CreateInstance<EffectData>();
                AssetDatabase.AddObjectToAsset(effect, row);
                ((BuffConfigData)row).effects.Add(effect);
                rowFields.AddRange(new (string, object)[]
                {
                    ("id", enabled ? 17 : 0), ("buffName", "legacy-name"),
                    ("buffClassFullName", "Legacy.Runtime.Buff"), ("buffClassGuid", "legacy-guid")
                });
            }
            else if (module == "Mission")
            {
                rootFields.Add(("displayName", "legacy-root"));
                ((MissionsConfig)root).parameters.Add(new MissionParameter { name = "amount" });
                ((MissionConfigData)row).conditions.Add(new MissionCondition { paramName = "amount" });
                rootFields.AddRange(new (string, object)[]
                {
                    ("parameters", null),
                    ("parameters.Array.data[0].onlySetInProgress", !enabled),
                    ("parameters.Array.data[0].onlySetLarger", enabled),
                    ("parameters.Array.data[0].customData", new[] { "legacy-custom" })
                });
                rowFields.AddRange(new (string, object)[]
                {
                    ("missionName", "legacy-name"), ("missionTypeGuid", "legacy-guid"),
                    ("missionTypeClassFullName", "Legacy.Runtime.Mission"),
                    ("resetParamOnCompleted", enabled),
                    ("conditions.Array.data[0].paramName", "amount")
                });
            }
            else if (module == "Equipment")
            {
                rowFields.AddRange(new (string, object)[]
                {
                    ("equipmentName", "legacy-name"),
                    ("equipmentClassFullName", "Legacy.Runtime.Equipment"),
                    ("equipmentClassGuid", "legacy-guid")
                });
            }
            CurrentAssetValues(new SerializedObject(root), rootFields, true);
            CurrentAssetValues(new SerializedObject(row), rowFields, true);
            if (effect)
            {
                CurrentAssetValues(new SerializedObject(effect), effectFields, true);
                EditorUtility.SetDirty(effect);
            }
            var icon = new SerializedObject(row);
            icon.FindProperty("icon.projectName").stringValue = "legacy-project";
            icon.FindProperty("icon.iconName").stringValue = "icons/legacy";
            icon.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(root);
            EditorUtility.SetDirty(row);
            AssetDatabase.SaveAssetIfDirty(root);
            AssetDatabase.SaveAssetIfDirty(row);
            string rootGuid = AssetDatabase.AssetPathToGUID(rootPath);
            string rowGuid = AssetDatabase.AssetPathToGUID(rowPath);
            var rootMeta = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(rootPath + ".meta"));
            var rowMeta = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(rowPath + ".meta"));
            Resources.UnloadAsset(row);
            Resources.UnloadAsset(root);
            AssetDatabase.ImportAsset(rootPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(rowPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            root = (ScriptableObject)AssetDatabase.LoadAssetAtPath(rootPath, types.Item1);
            row = (ScriptableObject)AssetDatabase.LoadAssetAtPath(rowPath, types.Item2);
            CurrentAssetValues(new SerializedObject(root), rootFields, false);
            CurrentAssetValues(new SerializedObject(row), rowFields, false);
            if (module == "Buff")
            {
                var restoredEffect = AssetDatabase.LoadAllAssetsAtPath(rowPath).OfType<EffectData>().Single();
                CurrentAssetValues(new SerializedObject(restoredEffect), effectFields, false);
                Assert.That(((BuffConfigData)row).effects.Single(), Is.SameAs(restoredEffect));
            }
            Assert.That(types.Item2.GetField("parent").GetValue(row), Is.SameAs(root));
            Assert.That(((IList)types.Item1.GetField(types.Item3, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(root))[0], Is.SameAs(row));
            Assert.That(new SerializedObject(row).FindProperty("icon.iconName").stringValue, Is.EqualTo("icons/legacy"));
            Assert.That(AssetDatabase.AssetPathToGUID(rootPath), Is.EqualTo(rootGuid));
            Assert.That(AssetDatabase.AssetPathToGUID(rowPath), Is.EqualTo(rowGuid));
            Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(rootPath + ".meta")), Is.EqualTo(rootMeta));
            Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(rowPath + ".meta")), Is.EqualTo(rowMeta));
            EditorUtility.SetDirty(root);
            EditorUtility.SetDirty(row);
            AssetDatabase.SaveAssetIfDirty(root);
            AssetDatabase.SaveAssetIfDirty(row);
            AssetDatabase.ImportAsset(rootPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(rowPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            CurrentAssetValues(new SerializedObject(AssetDatabase.LoadAssetAtPath(rootPath, types.Item1)), rootFields, false);
            CurrentAssetValues(new SerializedObject(AssetDatabase.LoadAssetAtPath(rowPath, types.Item2)), rowFields, false);
        }

        [TestCase(typeof(SkillsConfig))]
        [TestCase(typeof(SkillConfigData))]
        [TestCase(typeof(BuffsConfig))]
        [TestCase(typeof(BuffConfigData))]
        [TestCase(typeof(EffectData))]
        [TestCase(typeof(MissionsConfig))]
        [TestCase(typeof(MissionConfigData))]
        [TestCase(typeof(MissionCondition))]
        [TestCase(typeof(MissionParameter))]
        [TestCase(typeof(YLFramework.Equipment.EquipmentsConfig))]
        [TestCase(typeof(YLFramework.Equipment.EquipmentConfigData))]
        public void CurrentDomainFieldsHaveNoRetiredUnityReader(Type type)
        {
            Assert.That(type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .SelectMany(field => field.GetCustomAttributes<UnityEngine.Serialization.FormerlySerializedAsAttribute>()), Is.Empty);
        }

        private static void CurrentAssetValues(SerializedObject serialized,
            IEnumerable<(string Current, object Value)> fields, bool prepare)
        {
            foreach (var field in fields)
            {
                var property = serialized.FindProperty(field.Current);
                Assert.That(property, Is.Not.Null, "Current field missing: " + field.Current);
                if (field.Value == null)
                {
                    Assert.That(property.arraySize, Is.EqualTo(1));
                }
                else if (field.Value is bool boolean)
                {
                    if (prepare)
                    {
                        property.boolValue = boolean;
                    }
                    else
                    {
                        Assert.That(property.boolValue, Is.EqualTo(boolean), field.Current);
                    }
                }
                else if (field.Value is int integer)
                {
                    if (prepare)
                    {
                        property.intValue = integer;
                    }
                    else
                    {
                        Assert.That(property.intValue, Is.EqualTo(integer), field.Current);
                    }
                }
                else if (field.Value is float number)
                {
                    if (prepare)
                    {
                        property.floatValue = number;
                    }
                    else
                    {
                        Assert.That(property.floatValue, Is.EqualTo(number), field.Current);
                    }
                }
                else if (field.Value is string text)
                {
                    if (prepare)
                    {
                        property.stringValue = text;
                    }
                    else
                    {
                        Assert.That(property.stringValue, Is.EqualTo(text), field.Current);
                    }
                }
                else
                {
                    var array = (Array)field.Value;
                    if (prepare)
                    {
                        property.arraySize = array.Length;
                    }

                    Assert.That(property.arraySize, Is.EqualTo(array.Length));
                    for (int i = 0; i < array.Length; i++)
                    {
                        var element = property.GetArrayElementAtIndex(i);
                        if (array.GetValue(i) is int item)
                        {
                            if (prepare)
                            {
                                element.intValue = item;
                            }
                            else
                            {
                                Assert.That(element.intValue, Is.EqualTo(item), field.Current);
                            }
                        }
                        else
                        {
                            if (prepare)
                            {
                                element.stringValue = (string)array.GetValue(i);
                            }
                            else
                            {
                                Assert.That(element.stringValue, Is.EqualTo(array.GetValue(i)), field.Current);
                            }
                        }
                    }
                }
            }

            if (prepare)
            {
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        [TestCase("Skill")]
        [TestCase("Buff")]
        [TestCase("Mission")]
        public void DeleteRootKeepsForeignContent(string module)
        {
            var rootPath = _folder + "/Root.asset";
            string entryPath;
            if (module == "Skill")
            {
                var root = ScriptableObject.CreateInstance<SkillsConfig>();
                AssetDatabase.CreateAsset(root, rootPath);
                SkillsConfigController.CreateSkillConfigData(typeof(SkillConfigData), root);
                entryPath = AssetDatabase.GetAssetPath(root.skills.Single());
            }
            else if (module == "Buff")
            {
                var root = ScriptableObject.CreateInstance<BuffsConfig>();
                AssetDatabase.CreateAsset(root, rootPath);
                BuffsConfigController.CreateBuffConfigData(typeof(BuffConfigData), root);
                entryPath = AssetDatabase.GetAssetPath(root.buffs.Single());
            }
            else
            {
                var root = ScriptableObject.CreateInstance<MissionsConfig>();
                AssetDatabase.CreateAsset(root, rootPath);
                MissionsConfigController.CreateMissionConfigData(typeof(MissionConfigData), root);
                entryPath = AssetDatabase.GetAssetPath(root.missions.Single());
            }

            var generated = entryPath.Substring(0, entryPath.LastIndexOf('/'));
            var guid = AssetDatabase.AssetPathToGUID(rootPath);
            Assert.That(guid, Is.Not.Empty);
            Assert.That(generated, Does.EndWith("/" + guid));
            var foreignPath = generated + "/Foreign.asset";
            var foreign = ScriptableObject.CreateInstance<EffectData>();
            AssetDatabase.CreateAsset(foreign, foreignPath);
            var foreignGuid = AssetDatabase.AssetPathToGUID(foreignPath);
            var bytes = File.ReadAllBytes(foreignPath);
            var subfolderGuid = AssetDatabase.CreateFolder(generated, "Unrelated");

            Assert.That(AssetDatabase.DeleteAsset(rootPath), Is.True);
            Assert.That(File.Exists(entryPath), Is.False);
            Assert.That(AssetDatabase.AssetPathToGUID(foreignPath, AssetPathToGUIDOptions.OnlyExistingAssets), Is.EqualTo(foreignGuid));
            Assert.That(AssetDatabase.AssetPathToGUID(generated + "/Unrelated", AssetPathToGUIDOptions.OnlyExistingAssets),
                Is.EqualTo(subfolderGuid));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(foreignPath));
            Assert.That(AssetDatabase.DeleteAsset(generated), Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DelayedCleanupNeverDeletesAReplacementAtTheSamePath(bool moveExistingAsset)
        {
            var root = ScriptableObject.CreateInstance<SkillsConfig>();
            var rootPath = _folder + "/Root.asset";
            AssetDatabase.CreateAsset(root, rootPath);
            SkillsConfigController.CreateSkillConfigData(typeof(SkillConfigData), root);
            var folder = SkillsConfigController.GetSkillConfigDataPath(root);
            var path = AssetDatabase.GetAssetPath(root.skills.Single());
            var guid = AssetDatabase.AssetPathToGUID(path);
            var replacementPath = _folder + "/Replacement.asset";
            var replacement = ScriptableObject.CreateInstance<SkillConfigData>();
            replacement.id = 7024;
            if (moveExistingAsset)
            {
                AssetDatabase.CreateAsset(replacement, replacementPath);
            }
            string replacementGuid = AssetDatabase.AssetPathToGUID(replacementPath);

            AssetDatabase.StartAssetEditing();
            try
            {
                Assert.That(AssetDatabase.DeleteAsset(rootPath), Is.True);
                Assert.That(File.Exists(path), Is.True, "清理必须等待 Unity 确认根删除。");
                Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                if (moveExistingAsset)
                {
                    Assert.That(AssetDatabase.MoveAsset(replacementPath, path), Is.Empty);
                }
                else
                {
                    // 同一批次原地重建时 Unity 可能沿用原 GUID，必须再核对对象与内容。
                    AssetDatabase.CreateAsset(replacement, path);
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            var actualGuid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
            Assert.That(actualGuid, Is.Not.Empty);
            if (moveExistingAsset)
            {
                Assert.That(actualGuid, Is.EqualTo(replacementGuid).And.Not.EqualTo(guid));
            }
            Assert.That(AssetDatabase.LoadAssetAtPath<SkillConfigData>(path).id, Is.EqualTo(7024));
            Assert.That(AssetDatabase.DeleteAsset(folder), Is.True);
        }

        [TestCase("Skill")]
        [TestCase("Buff")]
        [TestCase("Mission")]
        public void ManualRemovalOnlyUnlinksTheRowOwnedByAnotherRoot(string module)
        {
#if UNITY_6000_2_OR_NEWER
            var state = new UnityEditor.IMGUI.Controls.TreeViewState<int>();
#else
            var state = new UnityEditor.IMGUI.Controls.TreeViewState();
#endif
            switch (module)
            {
                case "Skill":
                    CheckUnlink<SkillsConfig, SkillConfigData>(root => root.skills, (row, owner) => row.parent = owner,
                        (root, row) =>
                        {
                            using var tree = new SkillListTree(state, root);
                            tree.Reload();
                            tree.ConfirmDelete(new[] { row }, (_, _, _, _) => true);
                        });
                    break;
                case "Buff":
                    CheckUnlink<BuffsConfig, BuffConfigData>(root => root.buffs, (row, owner) => row.parent = owner,
                        (root, row) =>
                        {
                            using var tree = new BuffListTree(state, root);
                            tree.Reload();
                            tree.ConfirmDelete(new[] { row }, (_, _, _, _) => true);
                        });
                    break;
                case "Mission":
                    CheckUnlink<MissionsConfig, MissionConfigData>(root => root.missions, (row, owner) => row.parent = owner,
                        (root, row) =>
                        {
                            using var tree = new MissionListTree(state, root);
                            tree.Reload();
                            tree.ConfirmDelete(new[] { row }, (_, _, _, _) => true);
                        });
                    break;
            }
        }

        private void CheckUnlink<TRoot, TRow>(Func<TRoot, List<TRow>> rows, Action<TRow, TRoot> setOwner,
            Action<TRoot, TRow> remove) where TRoot : ScriptableObject where TRow : ScriptableObject
        {
            var borrower = ScriptableObject.CreateInstance<TRoot>();
            var owner = ScriptableObject.CreateInstance<TRoot>();
            AssetDatabase.CreateAsset(borrower, _folder + "/Borrower.asset");
            AssetDatabase.CreateAsset(owner, _folder + "/Owner.asset");
            var row = ScriptableObject.CreateInstance<TRow>();
            typeof(TRow).GetField("id").SetValue(row, 7);
            setOwner(row, owner);
            AssetDatabase.AddObjectToAsset(row, borrower);
            rows(borrower).Add(row);
            rows(owner).Add(row);
            EditorUtility.SetDirty(borrower);
            EditorUtility.SetDirty(owner);
            AssetDatabase.SaveAssetIfDirty(borrower);
            AssetDatabase.SaveAssetIfDirty(owner);
            var before = EditorJsonUtility.ToJson(row);
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(row, out var guid, out long id), Is.True);
            remove(borrower, row);
            Assert.That(rows(borrower), Is.Empty);
            Assert.That(row && rows(owner).Single() == row, Is.True);
            Assert.That(EditorJsonUtility.ToJson(row), Is.EqualTo(before));
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(row, out var after, out long localId), Is.True);
            Assert.That((after, localId), Is.EqualTo((guid, id)));
        }

        [Test]
        public void DeletingRootPreservesOnlyTheRowBorrowedByAnUnsavedScene()
        {
            Assert.That(Application.isBatchMode && File.Exists(".yl-owner.json"), Is.True,
                "Only use the empty scene of an isolated YL test host.");
            var previous = SceneManager.GetActiveScene();
            bool shouldCreateScene = !string.IsNullOrEmpty(previous.path);
            if (!shouldCreateScene)
            {
                Assert.That(previous.rootCount, Is.Zero);
            }

            var root = ScriptableObject.CreateInstance<SkillsConfig>();
            var rootPath = _folder + "/Owner.asset";
            AssetDatabase.CreateAsset(root, rootPath);
            SkillsConfigController.CreateSkillConfigData(typeof(SkillConfigData), root);
            SkillsConfigController.CreateSkillConfigData(typeof(SkillConfigData), root);
            var generated = SkillsConfigController.GetSkillConfigDataPath(root);
            var borrowed = root.skills[0];
            var path = AssetDatabase.GetAssetPath(borrowed);
            var guid = AssetDatabase.AssetPathToGUID(path);
            var unused = AssetDatabase.GetAssetPath(root.skills[1]);
            var scene = shouldCreateScene ? EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive) : previous;
            GameObject host = null;
            try
            {
                if (shouldCreateScene)
                {
                    Assert.That(SceneManager.SetActiveScene(scene), Is.True);
                }
                host = new GameObject("Skill reference");
                Assert.That(host.scene, Is.EqualTo(scene));
                var director = host.AddComponent<PlayableDirector>();
                var key = new PropertyName("skill");
                director.SetReferenceValue(key, borrowed);
                EditorSceneManager.MarkSceneDirty(scene);
                Assert.That(scene.path, Is.Empty);
                Assert.That(scene.isDirty, Is.True);
                Assert.That(director.GetReferenceValue(key, out var isAssigned), Is.SameAs(borrowed));
                Assert.That(isAssigned, Is.True);

                Assert.That(AssetDatabase.DeleteAsset(rootPath), Is.True);
                Assert.That(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets), Is.EqualTo(guid));
                Assert.That(director.GetReferenceValue(key, out var isRetained) == borrowed && borrowed && isRetained, Is.True);
                Assert.That(File.Exists(unused), Is.False);
                Assert.That(scene.isDirty, Is.True);
                Assert.That(scene.path, Is.Empty);
            }
            finally
            {
                if (host)
                {
                    UnityEngine.Object.DestroyImmediate(host);
                }
                if (shouldCreateScene)
                {
                    SceneManager.SetActiveScene(previous);
                    EditorSceneManager.CloseScene(scene, true);
                }
                if (AssetDatabase.IsValidFolder(generated))
                {
                    Assert.That(AssetDatabase.DeleteAsset(generated), Is.True);
                }
            }
        }

        [Test]
        public void DeletingRootProtectsTheLivePrefabStageBeforeSaving()
        {
            Assert.That(Application.isBatchMode && File.Exists(".yl-owner.json"), Is.True);
            Assert.That(PrefabStageUtility.GetCurrentPrefabStage(), Is.Null);
            var path = _folder + "/Borrower.prefab";
            var host = new GameObject("Borrower", typeof(PlayableDirector));
            try
            {
                Assert.That(PrefabUtility.SaveAsPrefabAsset(host, path), Is.Not.Null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
            }

            var root = ScriptableObject.CreateInstance<SkillsConfig>();
            string ownerPath = _folder + "/Owner.asset";
            AssetDatabase.CreateAsset(root, ownerPath);
            SkillsConfigController.CreateSkillConfigData(typeof(SkillConfigData), root);
            var generated = SkillsConfigController.GetSkillConfigDataPath(root);
            var row = root.skills[0];
            var rowPath = AssetDatabase.GetAssetPath(row);
            var guid = AssetDatabase.AssetPathToGUID(rowPath);
            var bytes = File.ReadAllBytes(path);
            var stage = PrefabStageUtility.OpenPrefab(path);
            try
            {
                Assert.That(stage.assetPath, Is.EqualTo(path));
                Assert.That(PrefabStageUtility.GetCurrentPrefabStage(), Is.SameAs(stage), "Prefab stage must be current.");
                var director = stage.prefabContentsRoot.GetComponent<PlayableDirector>();
                var key = new PropertyName("skill");
                row = AssetDatabase.LoadAssetAtPath<SkillConfigData>(rowPath);
                Assert.That(row != null, Is.True, "The row must exist after opening the prefab stage.");
                director.SetReferenceValue(key, row);
                Assert.That(director.GetReferenceValue(key, out var isAssigned), Is.SameAs(row), "The stage must hold the row.");
                Assert.That(isAssigned, Is.True);
                Assert.That(AssetDatabase.GetDependencies(path), Does.Not.Contain(rowPath));
                Assert.That(AssetDatabase.DeleteAsset(ownerPath), Is.True);
                Assert.That(AssetDatabase.AssetPathToGUID(rowPath, AssetPathToGUIDOptions.OnlyExistingAssets), Is.EqualTo(guid));
                Assert.That(director.GetReferenceValue(key, out var isRetained) == row && row && isRetained, Is.True);
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes));
                director.ClearReferenceValue(key);
            }
            finally
            {
                if (stage && PrefabStageUtility.GetCurrentPrefabStage() == stage)
                {
                    StageUtility.GoToMainStage();
                }
                if (AssetDatabase.IsValidFolder(generated))
                {
                    Assert.That(AssetDatabase.DeleteAsset(generated), Is.True);
                }
            }
        }

        [Test]
        public void DeletingRootLeavesSharedAndMultiObjectFilesUntouched()
        {
            var root = ScriptableObject.CreateInstance<SkillsConfig>();
            var borrower = ScriptableObject.CreateInstance<SkillsConfig>();
            var rootPath = _folder + "/Owner.asset";
            AssetDatabase.CreateAsset(root, rootPath);
            AssetDatabase.CreateAsset(borrower, _folder + "/Borrower.asset");
            SkillsConfigController.CreateSkillConfigData(typeof(SkillConfigData), root);
            SkillsConfigController.CreateSkillConfigData(typeof(SkillConfigData), root);
            var shared = root.skills[0];
            var composite = root.skills[1];
            borrower.skills.Add(shared);
            EditorUtility.SetDirty(borrower);
            AssetDatabase.SaveAssetIfDirty(borrower);
            var extra = ScriptableObject.CreateInstance<EffectData>();
            AssetDatabase.AddObjectToAsset(extra, composite);
            EditorUtility.SetDirty(composite);
            AssetDatabase.SaveAssetIfDirty(composite);
            var generated = SkillsConfigController.GetSkillConfigDataPath(root);
            var compositePath = AssetDatabase.GetAssetPath(composite);
            var compositeGuid = AssetDatabase.AssetPathToGUID(compositePath);
            var sharedPath = AssetDatabase.GetAssetPath(shared);
            var sharedGuid = AssetDatabase.AssetPathToGUID(sharedPath);

            Assert.That(AssetDatabase.DeleteAsset(rootPath), Is.True);
            Assert.That(AssetDatabase.AssetPathToGUID(sharedPath, AssetPathToGUIDOptions.OnlyExistingAssets), Is.EqualTo(sharedGuid));
            Assert.That(borrower.skills[0], Is.SameAs(AssetDatabase.LoadAssetAtPath<SkillConfigData>(sharedPath)));
            Assert.That(AssetDatabase.AssetPathToGUID(compositePath, AssetPathToGUIDOptions.OnlyExistingAssets),
                Is.EqualTo(compositeGuid));
            Assert.That(AssetDatabase.LoadAllAssetsAtPath(compositePath), Does.Contain(extra));
            Assert.That(AssetDatabase.DeleteAsset(generated), Is.True);
        }

        [TestCase("Skill")]
        [TestCase("Buff")]
        [TestCase("Mission")]
        public void RootDeletionUsesItsOwnGeneratedDirectoryAndPreservesExternalAssets(string module)
        {
            var external = ScriptableObject.CreateInstance<EffectData>();
            AssetDatabase.CreateAsset(external, _folder + "/external.asset");
            ScriptableObject root = module == "Skill" ? ScriptableObject.CreateInstance<SkillsConfig>() : module == "Buff" ? ScriptableObject.CreateInstance<BuffsConfig>() : ScriptableObject.CreateInstance<MissionsConfig>();
            var rootPath = _folder + "/root.asset";
            AssetDatabase.CreateAsset(root, rootPath);
            string generated;
            if (root is SkillsConfig skill)
            {
                SkillsConfigController.CreateSkillConfigData(typeof(SkillConfigData), skill);
                generated = SkillsConfigController.GetSkillConfigDataPath(skill);
            }
            else if (root is BuffsConfig buff)
            {
                BuffsConfigController.CreateBuffConfigData(typeof(BuffConfigData), buff);
                generated = BuffsConfigController.GetBuffConfigDataPath(buff);
                buff.buffs[0].effects.Add(external);
            }
            else
            {
                var mission = (MissionsConfig)root;
                MissionsConfigController.CreateMissionConfigData(typeof(MissionConfigData), mission);
                generated = "Assets/YLFrameworkData/Mission/" + AssetDatabase.AssetPathToGUID(rootPath);
            }
            Assert.That(AssetDatabase.IsValidFolder(generated), Is.True);
            Assert.That(AssetDatabase.DeleteAsset(rootPath), Is.True);
            Assert.That(AssetDatabase.IsValidFolder(generated), Is.False);
            Assert.That(AssetDatabase.LoadAssetAtPath<EffectData>(_folder + "/external.asset"), Is.SameAs(external));
        }

        [TestCase("Skill")]
        [TestCase("Buff")]
        [TestCase("Mission")]
        public void AuthorTreeCopiesReordersUndoRedoesAndReopensCurrentDataBindings(string module)
        {
            var rootType = module == "Skill" ? typeof(SkillsConfig) : module == "Buff" ? typeof(BuffsConfig) : typeof(MissionsConfig);
            var dataType = module == "Skill" ? typeof(SkillConfigData) : module == "Buff" ? typeof(BuffConfigData) : typeof(MissionConfigData);
            var root = ScriptableObject.CreateInstance(rootType);
            string rootPath = _folder + "/" + module + ".asset";
            AssetDatabase.CreateAsset(root, rootPath);
            var listField = rootType.GetField(module == "Skill" ? "skills" : module == "Buff" ? "buffs" : "missions");
            IList Values() => (IList)listField.GetValue(root);
            var id = dataType.GetField("id");
            var controller = typeof(SkillsConfigController).Assembly.GetType("YLFramework.Editor." + module + "." +
                (module == "Skill" ? "Skills" : module == "Buff" ? "Buffs" : "Missions") + "ConfigController");
            controller.GetMethod("Create" + module + "ConfigData", new[] { typeof(Type), rootType }).Invoke(null, new object[] { dataType, root });
            var first = (ScriptableObject)Values()[0];
            string binding = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(first)));
            rootType.GetField("typeScriptGuid").SetValue(root, binding);
            var author = controller.Assembly.GetType("YLFramework.Editor." + module + "." + module + "Authoring");
            Assert.That(author.GetMethod("GetDataType", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { root }), Is.EqualTo(dataType));
            var icon = dataType.GetField("icon").GetValue(first);
            icon.GetType().GetField("projectName").SetValue(icon, "author-fixture");
            icon.GetType().GetField("iconName").SetValue(icon, "selected-icon");
            if (first is MissionConfigData mission)
            {
                ((MissionsConfig)root).parameters.Add(new MissionParameter { name = "amount", type = MissionParamType.Float });
                mission.conditions.Add(new MissionCondition { paramName = "amount", compareType = CompareType.GreaterEqual, target = 3 });
                mission.rewards.Add(new RewardInfo { id = 2, count = 4 });
            }
            if (first is BuffConfigData buff)
            {
                var effect = ScriptableObject.CreateInstance<EffectData>();
                effect.id = 8;
                AssetDatabase.CreateAsset(effect, _folder + "/effect.asset");
                buff.effects.Add(effect);
            }
            var treeType = controller.Assembly.GetType("YLFramework.Editor." + module + "." + module + "ListTree");
            var tree = (TreeView)Activator.CreateInstance(treeType, new UnityEditor.IMGUI.Controls.TreeViewState(), root);
            var previousFocus = EditorWindow.focusedWindow;
            var window = ScriptableObject.CreateInstance<YLFramework.Tests.Extensions.Shared.E0ReorderableTestWindow>();
            window.Tree = tree;
            window.ShowUtility();
            int copiedId;
            try
            {
                var targets = Array.CreateInstance(dataType, 1);
                targets.SetValue(first, 0);
                treeType.GetMethod("Duplicate", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(tree, new object[] { targets });
                Assert.That(Values().Count, Is.EqualTo(2));
                copiedId = (int)id.GetValue(Values()[1]);
                Assert.That(copiedId, Is.GreaterThan((int)id.GetValue(first)));
                Assert.That(tree.GetSelection(), Is.EqualTo(new[] { copiedId }));
                tree.Reload();
                var basis = treeType.BaseType;
                // 调用实际TreeView准备/放置路径，不冒称物理鼠标拖拽。
                window.Dispatch(EventType.MouseDrag, () => Assert.That(basis.GetMethod("PrepareDrag", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(tree, new object[] { new[] { (int)id.GetValue(first) } }), Is.True));
                var drop = basis.GetMethod("HandleDragAndDrop", BindingFlags.NonPublic | BindingFlags.Instance);
                var args = Activator.CreateInstance(drop.GetParameters()[0].ParameterType);
                void Set(string name, object value)
                {
                    var type = args.GetType();
                    var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (property != null)
                    {
                        property.SetValue(args, value);
                    }
                    else
                    {
                        type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).SetValue(args, value);
                    }
                }
                Set("parentItem", typeof(TreeView).GetProperty("rootItem", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(tree));
                Set("insertAtIndex", 2);
                Set("performDrop", true);
                window.Dispatch(EventType.DragPerform, () =>
                {
                    var key = (string)basis.GetField("_dragKey", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                    var drag = DragAndDrop.GetGenericData(key);
                    Assert.That(drop.Invoke(tree, new[] { args }), Is.EqualTo(DragAndDropVisualMode.Move),
                        $"Drag payload={drag != null}; refs={DragAndDrop.objectReferences.Length}; paths={DragAndDrop.paths?.Length ?? 0}");
                });
                Assert.That((int)id.GetValue(Values()[0]), Is.EqualTo(copiedId));
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(Values()[0], Is.SameAs(first));
                Undo.PerformRedo();
                Assert.That((int)id.GetValue(Values()[0]), Is.EqualTo(copiedId));
                DomainTestAssets.ConfirmEntryRemoval(tree, first);
                Assert.That(Values().Count, Is.EqualTo(1));
                var copy = (ScriptableObject)Values()[0];
                EditorUtility.SetDirty(copy);
                EditorUtility.SetDirty(root);
                AssetDatabase.SaveAssetIfDirty(copy);
                AssetDatabase.SaveAssetIfDirty(root);
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(root);
                if (previousFocus)
                {
                    previousFocus.Focus();
                }
            }
            AssetDatabase.ImportAsset(rootPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            root = (ScriptableObject)AssetDatabase.LoadAssetAtPath(rootPath, rootType);
            var reopened = (ScriptableObject)Values()[0];
            Assert.That((int)id.GetValue(reopened), Is.EqualTo(copiedId));
            Assert.That(dataType.GetField("parent").GetValue(reopened), Is.SameAs(root));
            Assert.That(rootType.GetField("typeScriptGuid").GetValue(root), Is.EqualTo(binding));
            Assert.That(icon.GetType().GetField("iconName").GetValue(dataType.GetField("icon").GetValue(reopened)), Is.EqualTo("selected-icon"));
            if (reopened is MissionConfigData restoredMission)
            {
                Assert.That(restoredMission.conditions.Single().paramName, Is.EqualTo(((MissionsConfig)root).parameters.Single().name));
                Assert.That(restoredMission.rewards.Single().count, Is.EqualTo(4));
            }
            if (reopened is BuffConfigData restoredBuff)
            {
                Assert.That(restoredBuff.effects.Single().id, Is.EqualTo(8));
            }
        }

        [Test]
        public void RootConfigsDoNotStoreWorkbookPaths()
        {
            Assert.That(typeof(SkillsConfig).GetField("excel_path"), Is.Null);
            Assert.That(typeof(BuffsConfig).GetField("excel_path"), Is.Null);
            Assert.That(typeof(MissionsConfig).GetField("excel_path"), Is.Null);
            var root = ScriptableObject.CreateInstance<MissionsConfig>();
            AssetDatabase.CreateAsset(root, _folder + "/missions.asset");
            Assert.That(EditorJsonUtility.ToJson(root), Does.Not.Contain("excel_path"));
        }

        private sealed class MissionPickerHost : EditorWindow
        {
        }

        [UnityTest]
        public IEnumerator MissionPickerSkipsAmbiguousAndInvalidParametersWithoutLosingSearchResults()
        {
            var host = ScriptableObject.CreateInstance<MissionPickerHost>();
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            mission.parent = table;
            table.missions.Add(mission);
            table.parameters.Add(new MissionParameter { name = "速度", type = MissionParamType.Float });
            table.parameters.Add(new MissionParameter { name = "速度", type = MissionParamType.Int });
            table.parameters.Add(new MissionParameter { name = "方向", type = MissionParamType.Int });
            table.parameters.Add(new MissionParameter { name = "失效", type = (MissionParamType)999 });
            table.parameters.Add(new MissionParameter { name = "完成", type = MissionParamType.Bool });
            var picker = new SelectParamPopWindow(240, table, mission) { MayApply = () => true };
            try
            {
                host.ShowUtility();
                host.position = new Rect(64, 80, 240, 240);
                host.Focus();
                var root = host.rootVisualElement;
                picker.BuildContent(root);
                var list = root.Q<ListView>("parameter-picker-list");
                var search = root.Q<ToolbarSearchField>("parameter-picker-search");
                for (int i = 0; i < 60 && !(list.GetRootElementForIndex(4)?.worldBound.height > 0); i++)
                {
                    yield return null;
                }
                Assert.That(list.GetRootElementForIndex(4)?.worldBound.height, Is.GreaterThan(0));
                Assert.That(list.selectedIndex, Is.EqualTo(2));
                search.Focus();
                Press(KeyCode.DownArrow);
                Assert.That(list.selectedIndex, Is.EqualTo(2));
                Press(KeyCode.DownArrow);
                Assert.That(list.selectedIndex, Is.EqualTo(4));
                Press(KeyCode.UpArrow);
                Assert.That(list.selectedIndex, Is.EqualTo(2));

                search.value = "Float";
                Assert.That(list.itemsSource.Count, Is.EqualTo(1));
                Assert.That(list.selectedIndex, Is.EqualTo(-1));
                Press(KeyCode.Return);
                Assert.That(mission.conditions, Is.Empty);
                search.value = "";
                Assert.That(list.selectedIndex, Is.EqualTo(2));
                Press(KeyCode.KeypadEnter);
                Assert.That(mission.conditions.Single().paramName, Is.EqualTo("方向"));
                Assert.That(mission.conditions[0].compareType, Is.EqualTo(CompareType.Greater));
            }
            finally
            {
                picker.OnClose();
                host.Close();
                Undo.ClearUndo(mission);
                UnityEngine.Object.DestroyImmediate(mission);
                UnityEngine.Object.DestroyImmediate(table);
            }

            void Press(KeyCode key)
            {
                host.SendEvent(new Event { type = EventType.KeyDown, keyCode = key });
                host.SendEvent(new Event { type = EventType.KeyUp, keyCode = key });
            }
        }

        [Test]
        public void MissionParameterRenameUpdatesOnlyItsConditionsAndCanUndo()
        {
            var root = ScriptableObject.CreateInstance<MissionsConfig>();
            var data = ScriptableObject.CreateInstance<MissionConfigData>();
            AssetDatabase.CreateAsset(root, _folder + "/missions.asset");
            AssetDatabase.AddObjectToAsset(data, root);
            root.parameters.Add(new MissionParameter { name = "old" });
            root.missions.Add(data);
            data.conditions.Add(new MissionCondition { paramName = "old" });
            AssetDatabase.SaveAssetIfDirty(root);
            var tree = new ParamListTree(new UnityEditor.IMGUI.Controls.TreeViewState(), root);
            tree.Reload();
            try
            {
                tree.RenameParam("old", "new");
                Assert.That(data.conditions[0].paramName, Is.EqualTo("new"));
                Assert.That(root.parameters[0].name, Is.EqualTo("new"));
                Undo.PerformUndo();
                Assert.That(root.parameters[0].name, Is.EqualTo("old"));
                Assert.That(data.conditions[0].paramName, Is.EqualTo("old"));
            }
            finally
            {
                tree.Dispose();
            }
        }
    }

    public sealed class DomainInspectorTests
    {
        private sealed class SkillTable : SkillsConfig
        {
            [InspectorFieldProbe.Track] public int bonus = 1;
        }

        private sealed class BuffTable : BuffsConfig
        {
            [InspectorFieldProbe.Track] public int bonus = 2;
        }

        private sealed class MissionTable : MissionsConfig
        {
            [InspectorFieldProbe.Track] public int bonus = 3;
        }

        private sealed class EquipmentTable : YLFramework.Equipment.EquipmentsConfig
        {
            [InspectorFieldProbe.Track] public int bonus = 4;
            [InspectorFieldProbe.Track, HideInInspector] public int hidden = 5;
        }

        private sealed class EquipmentEntry : YLFramework.Equipment.EquipmentConfigData
        {
            [InspectorFieldProbe.Track] public int durability = 25;
        }

        private sealed class ExtraEffect : EffectData
        {
            [InspectorFieldProbe.Track] public int bonus = 6;
        }

        private sealed class CustomTable : SkillsConfig
        {
        }

        [CustomEditor(typeof(CustomTable))]
        private sealed class BusinessInspector : UnityEditor.Editor
        {
        }

        [Category("YL.Window")]
        [TestCase(typeof(SkillsConfig), typeof(SkillsConfigInspector))]
        [TestCase(typeof(BuffsConfig), typeof(BuffsConfigInspector))]
        [TestCase(typeof(MissionsConfig), typeof(MissionConfigInspector))]
        [TestCase(typeof(YLFramework.Equipment.EquipmentsConfig), typeof(YLFramework.Editor.Equipment.EquipmentsConfigInspector))]
        [TestCase(typeof(EffectData), typeof(EffectDataInspector))]
        [TestCase(typeof(CustomTable), typeof(BusinessInspector))]
        public void BaseInspectorsAndExplicitBusinessInspectorKeepTheirTargets(Type targetType, Type inspectorType)
        {
            var asset = ScriptableObject.CreateInstance(targetType);
            UnityEditor.Editor inspector = null;
            try
            {
                inspector = UnityEditor.Editor.CreateEditor(asset);
                Assert.That(inspector, Is.TypeOf(inspectorType));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(inspector);
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [UnityTest, Category("YL.Window")]
        public IEnumerator DerivedInspectorsDrawVisibleFieldsOnceAndRespectEditability()
        {
            yield return Check(typeof(SkillTable), typeof(SkillsConfigInspector));
            yield return Check(typeof(BuffTable), typeof(BuffsConfigInspector));
            yield return Check(typeof(MissionTable), typeof(MissionConfigInspector));
            yield return Check(typeof(EquipmentTable), typeof(YLFramework.Editor.Equipment.EquipmentsConfigInspector));
            yield return Check(typeof(EquipmentTable), typeof(YLFramework.Editor.Equipment.EquipmentsConfigInspector),
                locked: true);
            yield return Check(typeof(ExtraEffect), typeof(EffectDataInspector));
        }

        [UnityTest, Category("YL.Window")]
        public IEnumerator EquipmentIconKeepsTheFollowingFieldEditableAndBorrowsThePreview()
        {
            const string IconPath = "UI/Inventory/Seasons/Autumn/Equipment/ExpeditionSatchel";
            var item = ScriptableObject.CreateInstance<EquipmentEntry>();
            var borrowed = new Texture2D(2, 2);
            var previous = EditorAssetTool.PreviewResolver;
            try
            {
                item.icon.projectName = "ui";
                item.icon.iconName = IconPath;
                item.projectName = "gear";
                item.assetName = "Prefabs/Satchel";
                bool requested = false;
                EditorAssetTool.PreviewResolver = (project, path) =>
                {
                    if (project == "ui" && path == IconPath)
                    {
                        requested = true;
                        return borrowed;
                    }
                    return previous?.Invoke(project, path);
                };

                // 临时纹理不可定位。禁用范围应只包住预览按钮，不影响后面的业务字段。
                yield return InspectorFieldProbe.Check(item,
                    typeof(YLFramework.Editor.Equipment.EquipmentConfigDataInspector),
                    nameof(EquipmentEntry.durability), editable: true);
                Assert.That(requested, Is.True);
                Assert.That(borrowed != null, Is.True);
                Assert.That(item.icon.iconName, Is.EqualTo(IconPath));
                Assert.That(item.assetName, Is.EqualTo("Prefabs/Satchel"));
            }
            finally
            {
                EditorAssetTool.PreviewResolver = previous;
                UnityEngine.Object.DestroyImmediate(borrowed);
                UnityEngine.Object.DestroyImmediate(item);
            }
        }

        private static IEnumerator Check(Type targetType, Type inspectorType, bool locked = false)
        {
            var asset = ScriptableObject.CreateInstance(targetType);
            try
            {
                if (locked)
                {
                    asset.hideFlags |= HideFlags.NotEditable;
                }
                bool editable = !locked && asset is not EffectData;
                yield return InspectorFieldProbe.Check(asset, inspectorType, "bonus", editable);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }
    }

    internal static class DomainTestAssets
    {
        internal static void ConfirmEntryRemoval(object tree, object target)
        {
            int prompts = 0;
            bool Confirm(string title, string message, string accept, string cancel)
            {
                prompts++;
                Assert.That(message, Does.Contain("删除文件无法撤销"));
                Assert.That(accept, Is.EqualTo("删除"));
                Assert.That(cancel, Is.EqualTo("取消"));
                return true;
            }

            switch (tree, target)
            {
                case (SkillListTree skills, SkillConfigData skill):
                    skills.ConfirmDelete(new[] { skill }, Confirm);
                    break;
                case (BuffListTree buffs, BuffConfigData buff):
                    buffs.ConfirmDelete(new[] { buff }, Confirm);
                    break;
                case (MissionListTree missions, MissionConfigData mission):
                    missions.ConfirmDelete(new[] { mission }, Confirm);
                    break;
                default:
                    Assert.Fail("测试传入的树与条目类型不匹配。");
                    break;
            }
            Assert.That(prompts, Is.EqualTo(1));
        }

        internal static string[] CaptureAbsentParents() => new[]
        {
            "Assets/YLFrameworkData/Skill/Skills", "Assets/YLFrameworkData/Buff/Buffs", "Assets/YLFrameworkData/Skill",
            "Assets/YLFrameworkData/Buff", "Assets/YLFrameworkData/Mission", "Assets/YLFrameworkData"
        }.Where(path => !Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)) && !File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)) && !File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta"))).ToArray();

        internal static void DeleteFolder(string folder, string[] absentParents)
        {
            if (TestContext.CurrentContext.Result.Outcome.Status == NUnit.Framework.Interfaces.TestStatus.Failed)
            {
                Console.WriteLine("Preserved failed domain fixture: " + folder);
                return;
            }

            if (AssetDatabase.IsValidFolder(folder))
            {
                // Unity删除父目录不会逐个调用子资产的OnWillDeleteAsset，先删除自己的配表根。
                foreach (var guid in AssetDatabase.FindAssets("t:ScriptableObject", new[] { folder }))
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    var root = AssetDatabase.LoadMainAssetAtPath(path);
                    if (root is SkillsConfig || root is BuffsConfig || root is MissionsConfig)
                    {
                        AssetDatabase.DeleteAsset(path);
                    }
                }
                AssetDatabase.DeleteAsset(folder);
            }

            foreach (var path in absentParents)
            {
                if (Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)) && Directory.GetFileSystemEntries(global::YLFramework.Testing.PackageTestPaths.Physical(path)).Length == 0)
                {
                    Assert.That(AssetDatabase.DeleteAsset(path), Is.True, path);
                }
            }
        }
    }
}
