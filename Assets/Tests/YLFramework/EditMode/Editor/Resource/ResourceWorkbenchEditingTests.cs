using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.GUI;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Resource;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchEditingTests
    {
        private const BindingFlags GroupsTreeFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private string _root;
        private string _assetFolder;
        private AddressableAssetSettings _settings;
        private AddressableAssetGroup _source;
        private AddressableAssetGroup _destination;

        [SetUp]
        public void SetUp()
        {
            string name = "YLWorkbenchEdits-" + Guid.NewGuid().ToString("N");
            Assert.That(AssetDatabase.CreateFolder("Assets", name), Has.Length.EqualTo(32));
            _root = "Assets/" + name;
            Assert.That(AssetDatabase.CreateFolder(_root, "Content"), Has.Length.EqualTo(32));
            _assetFolder = _root + "/Content";
            _settings = AddressableAssetSettings.Create(_root + "/Config", "Settings", true, true);
            _source = _settings.CreateGroup("Source", false, false, false, null, typeof(BundledAssetGroupSchema));
            _destination = _settings.CreateGroup("Destination", false, false, false, null, typeof(BundledAssetGroupSchema));
        }

        [TearDown]
        public void TearDown()
        {
            if (_settings)
            {
                Undo.ClearUndo(_settings);
                foreach (var group in _settings.groups.Where(group => group))
                {
                    Undo.ClearUndo(group);
                }
            }
            if (AssetDatabase.IsValidFolder(_root))
            {
                Assert.That(AssetDatabase.DeleteAsset(_root), Is.True);
            }
        }

        [Test]
        public void AddMoveLabelAndUnregisterOperateOnOfficialGroupsWithoutDeletingTheAsset()
        {
            var guid = Asset("texture");
            var path = AssetDatabase.GUIDToAssetPath(guid);
            var register = new ResourceEntryEdits.Edit { TargetGroup = _source };
            var draft = Capture(guid);
            Assert.That(draft.Preview(register).Errors, Is.Empty);
            Assert.That(draft.Apply(register), Is.EqualTo(1));
            Assert.That(_source.GetAssetEntry(guid).address, Is.EqualTo(path));

            var moveAndLabel = new ResourceEntryEdits.Edit
            {
                TargetGroup = _destination,
                Addresses = Addresses((guid, "assets/texture")),
                NewLabel = "stage",
                AddLabels = new[] { "stage" }
            };
            draft = Capture(guid);
            var preview = draft.Preview(moveAndLabel);
            Assert.That(preview.Errors, Is.Empty);
            Assert.That(preview.NewLabel, Is.EqualTo("stage"));
            var row = preview.Rows.Single();
            Assert.That(row.OldGroup, Is.SameAs(_source));
            Assert.That(row.NewGroup, Is.SameAs(_destination));
            Assert.That(row.OldAddress, Is.EqualTo(path));
            Assert.That(row.NewAddress, Is.EqualTo("assets/texture"));
            Assert.That(row.NewLabels, Is.EqualTo(new[] { "stage" }));
            Assert.That(draft.Apply(moveAndLabel), Is.EqualTo(1));
            Assert.That(_source.GetAssetEntry(guid), Is.Null);
            Assert.That(_destination.GetAssetEntry(guid).labels, Does.Contain("stage"));
            Assert.That(_settings.FindAssetEntry(guid).parentGroup, Is.SameAs(_destination));

            Undo.PerformUndo();
            Assert.That(_settings.FindAssetEntry(guid).parentGroup, Is.SameAs(_source));
            Assert.That(_source.GetAssetEntry(guid).address, Is.EqualTo(path));
            Assert.That(_source.GetAssetEntry(guid).labels, Does.Not.Contain("stage"));
            Assert.That(_destination.GetAssetEntry(guid), Is.Null);
            Assert.That(_settings.GetLabels(), Does.Not.Contain("stage"));
            Undo.PerformRedo();
            Assert.That(_settings.FindAssetEntry(guid).parentGroup, Is.SameAs(_destination));
            Assert.That(_source.GetAssetEntry(guid), Is.Null);
            Assert.That(_destination.GetAssetEntry(guid).address, Is.EqualTo("assets/texture"));
            Assert.That(_destination.GetAssetEntry(guid).labels, Does.Contain("stage"));
            Assert.That(_settings.GetLabels(), Does.Contain("stage"));

            Assert.That(Capture(guid).Apply(new ResourceEntryEdits.Edit { Remove = true }), Is.EqualTo(1));
            Assert.That(_destination.GetAssetEntry(guid), Is.Null);
            Assert.That(AssetDatabase.GUIDToAssetPath(guid), Is.EqualTo(path));
            Assert.That(File.Exists(path), Is.True);
            Undo.PerformUndo();
            Assert.That(_destination.GetAssetEntry(guid).guid, Is.EqualTo(guid));
        }

        [Test]
        public void FinalBatchStateAllowsAddressSwapAndReportsBothOwnersOfNewConflict()
        {
            var first = Asset("first");
            var second = Asset("second");
            Register(first, _source, "swap/one");
            Register(second, _destination, "swap/two");
            var swap = new ResourceEntryEdits.Edit { Addresses = Addresses((first, "swap/two"), (second, "swap/one")) };
            var draft = Capture(first, second);
            Assert.That(draft.Preview(swap).Errors, Is.Empty);
            Assert.That(draft.Apply(swap), Is.EqualTo(2));
            Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo("swap/two"));
            Assert.That(_destination.GetAssetEntry(second).address, Is.EqualTo("swap/one"));
            Undo.PerformUndo();
            Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo("swap/one"));
            Assert.That(_destination.GetAssetEntry(second).address, Is.EqualTo("swap/two"));
            Undo.PerformRedo();

            var duplicate = new ResourceEntryEdits.Edit { Addresses = Addresses((first, "swap/one")) };
            draft = Capture(first);
            string issue = draft.Preview(duplicate).Errors.Single();
            Assert.That(issue, Does.Contain("swap/one").And.Contain("first.txt").And.Contain("second.txt"));
            Assert.That(() => draft.Apply(duplicate), Throws.InvalidOperationException);
            Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo("swap/two"));
            Assert.That(_destination.GetAssetEntry(second).address, Is.EqualTo("swap/one"));
        }

        [UnityTest]
        public IEnumerator OpenOfficialGroupsRefreshesAfterBatchUndoAndRedoWithoutSavingUnrelatedAssets()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var first = Asset("groups-first");
            var second = Asset("groups-second");
            var observed = Asset("groups-observed");
            Register(first, _source, "groups/first");
            Register(second, _source, "groups/second");
            Register(observed, _source, "groups/observed");
            var foreign = AddressableAssetSettings.Create(_root + "/ForeignConfig", "Settings", true, true);
            var foreignSource = foreign.DefaultGroup;
            var foreignDestination = foreign.CreateGroup("Foreign Destination", false, false, false, null, typeof(BundledAssetGroupSchema));
            var foreignGuid = Asset("foreign");
            foreign.CreateOrMoveEntry(foreignGuid, foreignSource, postEvent: false).SetAddress("groups/foreign", postEvent: false);
            var authoring = new Object[] { _settings, _source, _destination };
            var foreignAuthoring = new Object[] { foreign, foreignSource, foreignDestination };
            foreach (var edited in authoring.Concat(foreignAuthoring))
            {
                AssetDatabase.SaveAssetIfDirty(edited);
            }

            var sentinelPath = _root + "/Unrelated.asset";
            var undoPath = _root + "/UnrelatedUndo.asset";
            var sentinel = new AnimationClip { frameRate = 30 };
            var undoAsset = new AnimationClip { frameRate = 30 };
            AssetDatabase.CreateAsset(sentinel, sentinelPath);
            AssetDatabase.CreateAsset(undoAsset, undoPath);
            AssetDatabase.SaveAssetIfDirty(sentinel);
            AssetDatabase.SaveAssetIfDirty(undoAsset);

            const string registrationKey = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
            EditorBuildSettings.TryGetConfigObject(registrationKey, out Object previousRegistration);
            var cachedSettings = typeof(AddressableAssetSettingsDefaultObject)
                .GetField("s_DefaultSettingsObject", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(cachedSettings, Is.Not.Null);
            var previousCache = cachedSettings.GetValue(null);
            var previousSelection = Selection.objects;
            var groupsWindowType = typeof(AddressableAssetSettings).Assembly.GetType("UnityEditor.AddressableAssets.GUI.AddressableAssetsWindow");
            Assert.That(groupsWindowType, Is.Not.Null);
            Assert.That(Resources.FindObjectsOfTypeAll(groupsWindowType), Is.Empty);
            EditorWindow groupsWindow = null;
            ResourceWorkbenchWindow workbench = null;
            try
            {
                var registration = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
                AssetDatabase.CreateAsset(registration, _root + "/Registration.asset");
                using (var serialized = new SerializedObject(registration))
                {
                    serialized.FindProperty("m_AddressableAssetSettingsGuid").stringValue =
                        AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings));
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
                AssetDatabase.SaveAssetIfDirty(registration);
                EditorBuildSettings.AddConfigObject(registrationKey, registration, true);
                cachedSettings.SetValue(null, null);
                Assert.That(AddressableAssetSettingsDefaultObject.GetSettings(false), Is.SameAs(_settings));
                Assert.That(EditorApplication.ExecuteMenuItem("Window/Asset Management/Addressables/Groups"), Is.True);
                groupsWindow = (EditorWindow)Resources.FindObjectsOfTypeAll(groupsWindowType).Single();
                yield return WaitForGroups(groupsWindow, _source, first, second);
                Selection.activeObject = _settings;
                ResourceWorkbenchWindow.OpenWorkbench();
                workbench = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                yield return null;

                var savedBytes = File.ReadAllBytes(sentinelPath);
                sentinel.frameRate = 41;
                EditorUtility.SetDirty(sentinel);
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);

                // The open Groups window still shows the default settings while the workbench edits another asset.
                ResourceWorkbenchWindow.OpenForSelection(foreign);
                var groupsEditor = GetGroupsEditor(groupsWindow);
                var defaultSubscriptions = _settings.OnModification;
                Assert.That(defaultSubscriptions.GetInvocationList().Any(callback => ReferenceEquals(callback.Target, groupsEditor)), Is.True);
                var foreignBytes = foreignAuthoring.ToDictionary(asset => asset, asset => File.ReadAllBytes(AssetDatabase.GetAssetPath(asset)));
                var crossSettingsEntry = _source.GetAssetEntry(observed);
                var crossSettingsNotifications = 0;
                var foreignRejection = new InvalidOperationException("Fixture rejected the non-default settings batch.");
                Undo.IncrementCurrentGroup();
                Undo.RegisterCompleteObjectUndo(undoAsset, "Undo before the non-default batch");
                undoAsset.frameRate = 43;
                Undo.IncrementCurrentGroup();
                _settings.OnModification += ObserveCrossSettings;
                foreign.OnModification += RejectAfterCrossSettingsNotification;
                try
                {
                    var foreignEdit = new ResourceEntryEdits.Edit { TargetGroup = foreignDestination };
                    var error = Assert.Throws<InvalidOperationException>(() => ResourceEntryEdits.Capture(foreign, new[] { foreignGuid }).Apply(foreignEdit));
                    Assert.That(error, Is.SameAs(foreignRejection));
                    Assert.That(crossSettingsNotifications, Is.EqualTo(1));
                }
                finally
                {
                    foreign.OnModification -= RejectAfterCrossSettingsNotification;
                    _settings.OnModification -= ObserveCrossSettings;
                }
                Assert.That(_settings.OnModification, Is.EqualTo(defaultSubscriptions));
                Assert.That(foreignDestination.GetAssetEntry(foreignGuid), Is.Null);
                Assert.That(foreign.FindAssetEntry(foreignGuid), Is.SameAs(foreignSource.GetAssetEntry(foreignGuid)));
                foreach (var asset in foreignAuthoring)
                {
                    Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(asset)), Is.EqualTo(foreignBytes[asset]), asset.name);
                }
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                Undo.PerformUndo();
                yield return null;
                Assert.That(undoAsset.frameRate, Is.EqualTo(30));
                Assert.That(GroupsTreeContains(groupsWindow, _source, first, second, observed), Is.True);
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                ResourceWorkbenchWindow.OpenForSelection(_settings);

                var edit = new ResourceEntryEdits.Edit
                {
                    TargetGroup = _destination,
                    NewLabel = "workbench-groups-test",
                    AddLabels = new[] { "workbench-groups-test" }
                };
                var authoringBytes = authoring.ToDictionary(asset => asset, asset => File.ReadAllBytes(AssetDatabase.GetAssetPath(asset)));
                var nestedEntry = _source.GetAssetEntry(observed);
                var nestedGlobalCount = 0;
                var nestedInstanceCount = 0;
                var rejectBatch = true;
                var rejection = new InvalidOperationException("Fixture rejected the batch after the nested notification.");
                AddressableAssetSettings.OnModificationGlobal += ObserveNestedGlobally;
                _settings.OnModification += NotifyEntryDuringBatch;
                _settings.OnModification += ObserveNestedOnInstance;
                try
                {
                    var error = Assert.Throws<InvalidOperationException>(() => Capture(first, second).Apply(edit));
                    Assert.That(error, Is.SameAs(rejection));
                    Assert.That(nestedGlobalCount, Is.EqualTo(1));
                    Assert.That(nestedInstanceCount, Is.EqualTo(1));
                    Assert.That(_settings.FindAssetEntry(first), Is.SameAs(_source.GetAssetEntry(first)));
                    Assert.That(_settings.FindAssetEntry(second), Is.SameAs(_source.GetAssetEntry(second)));
                    Assert.That(_destination.GetAssetEntry(first), Is.Null);
                    Assert.That(_destination.GetAssetEntry(second), Is.Null);
                    Assert.That(_settings.GetLabels(), Does.Not.Contain(edit.NewLabel));
                    AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                    foreach (var asset in authoring)
                    {
                        Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(asset)), Is.EqualTo(authoringBytes[asset]), asset.name);
                    }
                    yield return WaitForGroups(groupsWindow, _source, first, second, observed);
                    AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);

                    rejectBatch = false;
                    Assert.That(Capture(first, second).Apply(edit), Is.EqualTo(2));
                    Assert.That(nestedGlobalCount, Is.EqualTo(2));
                    Assert.That(nestedInstanceCount, Is.EqualTo(2));
                }
                finally
                {
                    _settings.OnModification -= ObserveNestedOnInstance;
                    _settings.OnModification -= NotifyEntryDuringBatch;
                    AddressableAssetSettings.OnModificationGlobal -= ObserveNestedGlobally;
                }
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                yield return WaitForGroups(groupsWindow, _destination, first, second);
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                Assert.That(_settings.GetLabels(), Does.Contain(edit.NewLabel));
                Assert.That(_destination.GetAssetEntry(first).labels, Does.Contain(edit.NewLabel));
                Assert.That(_destination.GetAssetEntry(second).labels, Does.Contain(edit.NewLabel));

                Undo.PerformUndo();
                yield return WaitForGroups(groupsWindow, _source, first, second);
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                Assert.That(_settings.GetLabels(), Does.Not.Contain(edit.NewLabel));
                Assert.That(_source.GetAssetEntry(first).labels, Does.Not.Contain(edit.NewLabel));
                Assert.That(_source.GetAssetEntry(second).labels, Does.Not.Contain(edit.NewLabel));

                Undo.PerformRedo();
                yield return WaitForGroups(groupsWindow, _destination, first, second);
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                Assert.That(_settings.GetLabels(), Does.Contain(edit.NewLabel));
                Assert.That(_destination.GetAssetEntry(first).labels, Does.Contain(edit.NewLabel));
                Assert.That(_destination.GetAssetEntry(second).labels, Does.Contain(edit.NewLabel));

                workbench.Close();
                yield return null;
                Undo.IncrementCurrentGroup();
                Undo.RegisterCompleteObjectUndo(undoAsset, "Undo independent fixture");
                undoAsset.frameRate = 42;
                Undo.IncrementCurrentGroup();
                var unrelatedNotifications = 0;
                AddressableAssetSettings.OnModificationGlobal += CountUnrelatedNotifications;
                try
                {
                    Undo.PerformUndo();
                    yield return null;
                }
                finally
                {
                    AddressableAssetSettings.OnModificationGlobal -= CountUnrelatedNotifications;
                }
                Assert.That(undoAsset.frameRate, Is.EqualTo(30));
                Assert.That(unrelatedNotifications, Is.Zero, "An independent undo must not notify Addressables listeners.");
                Assert.That(GroupsTreeContains(groupsWindow, _destination, first, second), Is.True);
                AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);

                var treeState = (AddressableAssetEntryTreeViewState)groupsEditor.GetType()
                    .GetField("m_TreeState", GroupsTreeFields).GetValue(groupsEditor);
                var originalOrder = treeState.sortOrderList;
                var staleOrder = originalOrder.Where(guid => guid != _destination.Guid).ToList();
                Assert.That(staleOrder.Count, Is.EqualTo(originalOrder.Count - 1));
                try
                {
                    // The SDK saves all dirty assets if a reload detects incomplete sorting data.
                    treeState.sortOrderList = staleOrder;
                    var rename = new ResourceEntryEdits.Edit { Addresses = Addresses((first, "groups/renamed")) };
                    Assert.That(Capture(first).Apply(rename), Is.EqualTo(1));
                    yield return null;
                    Assert.That(_destination.GetAssetEntry(first).address, Is.EqualTo("groups/renamed"));
                    AssertUnrelatedAssetIsUnsaved(sentinel, sentinelPath, savedBytes);
                }
                finally
                {
                    treeState.sortOrderList = originalOrder;
                }

                AssetDatabase.SaveAssetIfDirty(sentinel);
                Assert.That(File.ReadAllBytes(sentinelPath), Is.Not.EqualTo(savedBytes));

                void CountUnrelatedNotifications(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent _, object data)
                {
                    if (settings == _settings)
                    {
                        unrelatedNotifications++;
                    }
                }

                void ObserveCrossSettings(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
                {
                    if (settings == _settings && change == AddressableAssetSettings.ModificationEvent.EntryModified)
                    {
                        Assert.That(data, Is.SameAs(crossSettingsEntry));
                        crossSettingsNotifications++;
                    }
                }

                void RejectAfterCrossSettingsNotification(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
                {
                    if (settings == foreign && change == AddressableAssetSettings.ModificationEvent.BatchModification)
                    {
                        Assert.That(foreign.FindAssetEntry(foreignGuid), Is.SameAs(foreignDestination.GetAssetEntry(foreignGuid)));
                        _settings.SetDirty(AddressableAssetSettings.ModificationEvent.EntryModified,
                            crossSettingsEntry, postEvent: true, settingsModified: false);
                        throw foreignRejection;
                    }
                }

                void NotifyEntryDuringBatch(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
                {
                    if (settings == _settings && change == AddressableAssetSettings.ModificationEvent.BatchModification)
                    {
                        settings.SetDirty(AddressableAssetSettings.ModificationEvent.EntryModified,
                            nestedEntry, postEvent: true, settingsModified: false);
                        if (rejectBatch)
                        {
                            throw rejection;
                        }
                    }
                }

                void ObserveNestedGlobally(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
                {
                    if (settings == _settings && change == AddressableAssetSettings.ModificationEvent.EntryModified)
                    {
                        Assert.That(data, Is.SameAs(nestedEntry));
                        nestedGlobalCount++;
                    }
                }

                void ObserveNestedOnInstance(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
                {
                    if (settings == _settings && change == AddressableAssetSettings.ModificationEvent.EntryModified)
                    {
                        Assert.That(data, Is.SameAs(nestedEntry));
                        nestedInstanceCount++;
                    }
                }
            }
            finally
            {
                if (workbench)
                {
                    workbench.Close();
                }
                if (groupsWindow)
                {
                    groupsWindow.Close();
                }
                Selection.objects = previousSelection;
                EditorBuildSettings.RemoveConfigObject(registrationKey);
                if (previousRegistration)
                {
                    EditorBuildSettings.AddConfigObject(registrationKey, previousRegistration, true);
                }
                cachedSettings.SetValue(null, previousCache);
                Undo.ClearUndo(undoAsset);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FirstFailedBatchRestoresOfficialLookupAndEveryAffectedAsset(bool addLabel) =>
            VerifyFirstFailedBatch(addLabel, reopenExistingSettings: true);

        [Test]
        public void FailedLabelEditOnFreshSettingsPreservesProviderConfigurationThroughUndoAndRedo() =>
            VerifyFirstFailedBatch(addLabel: true, reopenExistingSettings: false);

        private void VerifyFirstFailedBatch(bool addLabel, bool reopenExistingSettings)
        {
            const string Label = "rollback-label";
            var first = Asset("rollback-first");
            var guids = new List<string> { first };
            Register(first, _source, "rollback/first");
            if (reopenExistingSettings)
            {
                var second = Asset("rollback-second");
                Register(second, _source, "rollback/second");
                guids.Add(second);
            }
            var edited = new Object[] { _settings, _source, _destination };
            foreach (var asset in edited)
            {
                AssetDatabase.SaveAssetIfDirty(asset);
            }
            if (reopenExistingSettings)
            {
                // Reopen actual authoring assets so the saved configuration and Undo restore use the SDK's same entry order.
                var firstEntry = _source.GetAssetEntry(first);
                var paths = edited.Select(AssetDatabase.GetAssetPath).ToArray();
                foreach (var asset in edited.Reverse())
                {
                    Resources.UnloadAsset(asset);
                }
                foreach (var path in paths.Reverse())
                {
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                }
                _settings = AssetDatabase.LoadAssetAtPath<AddressableAssetSettings>(paths[0]);
                _source = AssetDatabase.LoadAssetAtPath<AddressableAssetGroup>(paths[1]);
                _destination = AssetDatabase.LoadAssetAtPath<AddressableAssetGroup>(paths[2]);
                Assert.That(_settings.groups, Has.Member(_source));
                Assert.That(_settings.groups, Has.Member(_destination));
                Assert.That(_source.GetAssetEntry(first), Is.Not.SameAs(firstEntry));
                edited = new Object[] { _settings, _source, _destination };
            }
            var savedBytes = edited.ToDictionary(asset => asset, asset => File.ReadAllBytes(AssetDatabase.GetAssetPath(asset)));
            var draft = Capture(guids.ToArray());
            var edit = new ResourceEntryEdits.Edit
            {
                TargetGroup = _destination,
                NewLabel = addLabel ? Label : null,
                AddLabels = addLabel ? new[] { Label } : Array.Empty<string>()
            };
            Assert.That(draft.Preview(edit).Errors, Is.Empty);
            AssertLookupsMatch(_source, hasLabel: false);
            var savedJson = edited.ToDictionary(asset => asset, EditorJsonUtility.ToJson);
            if (!reopenExistingSettings)
            {
                var version = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(AddressableAssetSettings).Assembly).version;
                if (version == "2.10.3")
                {
                    var rawSettings = ParseSerializedObject(savedJson[_settings]);
                    Assert.That((string)rawSettings["m_AssetBundleProviderType"]["m_ClassName"], Is.Null.Or.Empty);
                    Assert.That((string)rawSettings["m_BundledAssetProviderType"]["m_ClassName"], Is.Null.Or.Empty);
                }
            }
            var fault = new InvalidOperationException("Fixture rejected the completed batch.");
            bool observedAttempt = false;
            AddressableAssetSettings.OnModificationGlobal += RejectBatch;
            try
            {
                Assert.That(Assert.Throws<InvalidOperationException>(() => draft.Apply(edit)), Is.SameAs(fault));
            }
            finally
            {
                AddressableAssetSettings.OnModificationGlobal -= RejectBatch;
            }

            Assert.That(observedAttempt, Is.True);
            AssertLookupsMatch(_source, hasLabel: false);
            Assert.That(_destination.entries, Is.Empty);
            Assert.That(_settings.GetLabels(), Does.Not.Contain(Label));
            foreach (var asset in edited)
            {
                var before = savedJson[asset];
                var after = EditorJsonUtility.ToJson(asset);
                Assert.That(after, Is.EqualTo(before), DescribeSerializationDifference(asset, before, after));
                Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(asset)), Is.EqualTo(savedBytes[asset]));
                Assert.That(EditorUtility.IsDirty(asset), Is.False, asset.name);
            }

            // Retry in the order provided by the reloaded official source group.
            var retrySelection = _source.entries.Select(entry => entry.guid).ToArray();
            Assert.That(retrySelection, Is.EquivalentTo(guids));
            Assert.That(Capture(retrySelection).Apply(edit), Is.EqualTo(guids.Count));
            AssertLookupsMatch(_destination, hasLabel: addLabel);
            Assert.That(_settings.GetLabels().Contains(Label), Is.EqualTo(addLabel));
            var committedSettingsJson = EditorJsonUtility.ToJson(_settings);
            Undo.PerformUndo();
            AssertLookupsMatch(_source, hasLabel: false);
            Assert.That(_settings.GetLabels(), Does.Not.Contain(Label));
            var undoneSettingsJson = EditorJsonUtility.ToJson(_settings);
            Assert.That(undoneSettingsJson, Is.EqualTo(savedJson[_settings]),
                DescribeSerializationDifference(_settings, savedJson[_settings], undoneSettingsJson));
            Undo.PerformRedo();
            AssertLookupsMatch(_destination, hasLabel: addLabel);
            var redoneSettingsJson = EditorJsonUtility.ToJson(_settings);
            Assert.That(redoneSettingsJson, Is.EqualTo(committedSettingsJson),
                DescribeSerializationDifference(_settings, committedSettingsJson, redoneSettingsJson));

            void RejectBatch(AddressableAssetSettings sender, AddressableAssetSettings.ModificationEvent change, object _)
            {
                if (sender == _settings && change == AddressableAssetSettings.ModificationEvent.BatchModification)
                {
                    AssertLookupsMatch(_destination, hasLabel: addLabel);
                    observedAttempt = true;
                    throw fault;
                }
            }

            void AssertLookupsMatch(AddressableAssetGroup owner, bool hasLabel)
            {
                foreach (var guid in guids)
                {
                    var mappedEntry = owner.GetAssetEntry(guid);
                    Assert.That(mappedEntry, Is.Not.Null);
                    Assert.That(_settings.FindAssetEntry(guid), Is.SameAs(mappedEntry));
                    Assert.That(mappedEntry.parentGroup, Is.SameAs(owner));
                    Assert.That(mappedEntry.labels.Contains(Label), Is.EqualTo(hasLabel));
                }
            }
        }

        [Test]
        public void AStaleDraftAndAnInvalidMixedBatchLeaveAllEntriesUnchanged()
        {
            var first = Asset("first");
            var second = Asset("second");
            Register(first, _source, "first");
            Register(second, _source, "second");
            var draft = Capture(first, second);
            var move = new ResourceEntryEdits.Edit { TargetGroup = _destination };
            Assert.That(draft.Preview(move).Errors, Is.Empty);
            _source.GetAssetEntry(second).SetAddress("other-editor");
            Assert.That(draft.Preview(move).Errors.Single(), Does.Contain("已变化").And.Contain("second.txt"));
            Assert.That(() => draft.Apply(move), Throws.InvalidOperationException);
            Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo("first"));
            Assert.That(_source.GetAssetEntry(second).address, Is.EqualTo("other-editor"));
            Assert.That(_destination.entries, Is.Empty);

            var readOnly = _settings.CreateGroup("Read only", false, true, false, null, typeof(BundledAssetGroupSchema));
            Assert.That(Capture(first).Preview(new ResourceEntryEdits.Edit { TargetGroup = readOnly }).Errors,
                Has.Some.Contains("可写"));
            var invalid = new ResourceEntryEdits.Edit { Addresses = Addresses((first, "okay"), (second, "bad[key]")) };
            Assert.That(() => Capture(first, second).Apply(invalid), Throws.InvalidOperationException);
            Assert.That(_source.GetAssetEntry(first).address, Is.EqualTo("first"));
            Assert.That(_source.GetAssetEntry(second).address, Is.EqualTo("other-editor"));
        }

        [Test]
        public void FolderMembersAreReadOnlyAndProjectedAddressesIncludeInheritedMembers()
        {
            Assert.That(AssetDatabase.CreateFolder(_assetFolder, "Folder"), Has.Length.EqualTo(32));
            var folderPath = _assetFolder + "/Folder";
            var folder = AssetDatabase.AssetPathToGUID(folderPath);
            var inherited = Asset("inherited", folderPath);
            var outside = Asset("outside");
            Register(folder, _source, "old-folder");
            Register(outside, _destination, "new-folder/inherited.txt");
            AssetDatabase.SaveAssetIfDirty(_source);
            AssetDatabase.SaveAssetIfDirty(_destination);
            var groupJson = EditorJsonUtility.ToJson(_source);
            var groupBytes = File.ReadAllBytes(AssetDatabase.GetAssetPath(_source));
            var rename = new ResourceEntryEdits.Edit { Addresses = Addresses((folder, "new-folder")) };

            Assert.That(Capture(folder).Preview(rename).Errors.Single(),
                Does.Contain("new-folder/inherited.txt").And.Contain("outside.txt"));
            Assert.That(Capture(inherited).Preview(new ResourceEntryEdits.Edit { TargetGroup = _destination }).Errors.Single(),
                Does.Contain("继承").And.Contain("Folder"));
            Assert.That(_source.GetAssetEntry(inherited), Is.Null);
            Assert.That(_source.GetAssetEntry(folder).address, Is.EqualTo("old-folder"));
            Assert.That(EditorJsonUtility.ToJson(_source), Is.EqualTo(groupJson));
            Assert.That(EditorUtility.IsDirty(_source), Is.False);
            Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(_source)), Is.EqualTo(groupBytes));

            Register(inherited, _destination, "explicit/inherited");
            _destination.GetAssetEntry(outside).SetAddress("old-folder/inherited.txt");
            var removal = new ResourceEntryEdits.Edit { Remove = true };
            Assert.That(Capture(inherited).Preview(removal).Errors.Single(),
                Does.Contain("old-folder/inherited.txt").And.Contain("outside.txt"));
            Assert.That(_destination.GetAssetEntry(inherited), Is.Not.Null);
        }

        [Test]
        public void SharedTagsAreLegalAndOnlyEmittedKeysConflict()
        {
            var first = Asset("first");
            var second = Asset("second");
            Register(first, _source, "lookup");
            Register(second, _destination, "second");
            var tag = new ResourceEntryEdits.Edit { NewLabel = "shared", AddLabels = new[] { "shared" } };
            Assert.That(Capture(first, second).Apply(tag), Is.EqualTo(2));
            Assert.That(_source.GetAssetEntry(first).labels, Does.Contain("shared"));
            Assert.That(_destination.GetAssetEntry(second).labels, Does.Contain("shared"));

            tag = new ResourceEntryEdits.Edit { NewLabel = "lookup", AddLabels = new[] { "lookup" } };
            Assert.That(Capture(first).Apply(tag), Is.EqualTo(1));
            Assert.That(Capture(second).Preview(tag).Errors.Single(), Does.Contain("lookup"));
            _destination.GetSchema<BundledAssetGroupSchema>().IncludeLabelsInCatalog = false;
            Assert.That(Capture(second).Apply(tag), Is.EqualTo(1));
            Assert.That(_destination.GetAssetEntry(second).labels, Does.Contain("lookup"));
        }

        [Test]
        public void UnchangedEditKeepsOwnersCleanAndDoesNotNotifyTheOfficialSettings()
        {
            var guid = Asset("same");
            Register(guid, _source, "same");
            _settings.AddLabel("shared", postEvent: false);
            _source.GetAssetEntry(guid).SetLabel("shared", true, postEvent: false);
            AssetDatabase.SaveAssetIfDirty(_settings);
            AssetDatabase.SaveAssetIfDirty(_source);
            var edit = new ResourceEntryEdits.Edit
            {
                TargetGroup = _source,
                Addresses = Addresses((guid, "same")),
                NewLabel = "shared",
                AddLabels = new[] { "shared" }
            };

            var changes = 0;
            AddressableAssetSettings.OnModificationGlobal += OnModification;
            try
            {
                Assert.That(Capture(guid).Preview(edit).Rows.Single().Changed, Is.False);
                Assert.That(Capture(guid).Apply(edit), Is.Zero);
                Assert.That(changes, Is.Zero);
                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
                Assert.That(EditorUtility.IsDirty(_source), Is.False);

                var removal = new ResourceEntryEdits.Edit { RemoveLabels = new[] { "shared" } };
                Assert.That(Capture(guid).Apply(removal), Is.EqualTo(1));
                Assert.That(changes, Is.EqualTo(1));
                Assert.That(_source.GetAssetEntry(guid).labels, Does.Not.Contain("shared"));
                Assert.That(_settings.GetLabels(), Does.Contain("shared"));
            }
            finally
            {
                AddressableAssetSettings.OnModificationGlobal -= OnModification;
            }

            void OnModification(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent change, object data)
            {
                if (settings == _settings)
                {
                    changes++;
                }
            }
        }

        [UnityTest]
        public IEnumerator EditDialogsFitShortFormsAndKeepActionsReachableForLargePreviews()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var previousSelection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                const string FirstAddress = "dialog/00";
                var guids = Enumerable.Range(0, 12).Select(index =>
                {
                    string address = $"dialog/{index:00}";
                    var guid = Asset($"item-{index:00}");
                    Register(guid, _source, address);
                    return guid;
                }).ToArray();
                _settings.AddLabel("dialog-label-a");
                _settings.AddLabel("dialog-label-b");
                Selection.activeObject = _source;
                ResourceWorkbenchAssetsMenu.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var root = window.rootVisualElement;
                window.position = new Rect(10, 10, 1280, 730);
                root.style.width = 1280;
                root.style.height = 700;
                yield return WaitForDialogLayout(() => root.Q<MultiColumnListView>("workbench-entries")?.itemsSource?.Count == guids.Length,
                    "workbench authoring rows");
                var table = root.Q<MultiColumnListView>("workbench-entries");
                table.SetSelection(0);
                var editAddress = root.Q<Button>("workbench-edit-addresses");
                var actions = new[]
                {
                    editAddress,
                    root.Q<Button>("workbench-edit-labels"),
                    root.Q<Button>("workbench-move-assets"),
                    root.Query<Button>().ToList().Single(button => button.text == "新建标签")
                };

                foreach (var action in actions)
                {
                    PressEditButton(action);
                    var dialog = root.Q("workbench-edit-preview");
                    Assert.That(dialog, Is.Not.Null, action.text);
                    var body = dialog.Q<ScrollView>("workbench-edit-scroll");
                    var apply = dialog.Q<Button>("workbench-apply-edit");
                    yield return WaitForDialogLayout(() => apply.layout.width > 0 && body.contentViewport.layout.height > 0,
                        action.text);
                    Assert.That(dialog.layout.height, Is.LessThan(270f), action.text);
                    Assert.That(body.verticalScroller.resolvedStyle.display, Is.EqualTo(DisplayStyle.None), action.text);
                    CheckDialogActions(dialog);

                    if (action == editAddress)
                    {
                        var list = dialog.Q<ListView>("workbench-edit-address-list");
                        yield return WaitForDialogLayout(() => list.Q<TextField>() != null, "single address input");
                        var viewport = list.Q<ScrollView>();
                        Assert.That(viewport.verticalScroller.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                        Assert.That(viewport.contentViewport.worldBound.height, Is.GreaterThanOrEqualTo(list.fixedItemHeight));
                        var field = list.Q<TextField>();
                        Assert.That(field.value, Is.EqualTo(FirstAddress));
                        field.value = "dialog/changed";
                        PressEditButton(dialog.Q<Button>("workbench-preview-edit"));
                        Assert.That(apply.enabledInHierarchy, Is.True);
                    }

                    PressEditButton(dialog.Q<Button>("workbench-cancel-edit"));
                    Assert.That(root.Q("workbench-edit-preview"), Is.Null);
                }
                Assert.That(_source.GetAssetEntry(guids[0]).address, Is.EqualTo(FirstAddress));

                root.style.height = 360;
                table.SetSelection(Enumerable.Range(0, guids.Length));
                PressEditButton(editAddress);
                var batchDialog = root.Q("workbench-edit-preview");
                var batchBody = batchDialog.Q<ScrollView>("workbench-edit-scroll");
                var addressList = batchDialog.Q<ListView>("workbench-edit-address-list");
                PressEditButton(batchDialog.Q<Button>("workbench-preview-edit"));
                var preview = batchDialog.Q<ListView>("workbench-edit-changes");
                yield return WaitForDialogLayout(() => preview.itemsSource?.Count == guids.Length &&
                    preview.Q<ScrollView>().verticalScroller.highValue > 0 &&
                    batchBody.verticalScroller.highValue > 0 &&
                    batchDialog.layout.height < root.layout.height, "scrolling batch preview");
                Assert.That(addressList.Q<ScrollView>().verticalScroller.highValue, Is.GreaterThan(0));
                CheckDialogActions(batchDialog);
                PressEditButton(batchDialog.Q<Button>("workbench-cancel-edit"));
                Assert.That(root.Q("workbench-edit-preview"), Is.Null);
            }
            finally
            {
                if (window)
                    window.Close();
                Selection.objects = previousSelection;
            }
        }

        private static void CheckDialogActions(VisualElement dialog)
        {
            var footer = dialog.Q("workbench-edit-actions");
            var cancel = footer.Q<Button>("workbench-cancel-edit");
            var preview = footer.Q<Button>("workbench-preview-edit");
            var apply = footer.Q<Button>("workbench-apply-edit");
            Assert.That(footer.resolvedStyle.borderTopWidth, Is.EqualTo(1).Within(0.5));
            Assert.That(cancel.worldBound.xMax, Is.LessThan(preview.worldBound.xMin));
            Assert.That(preview.worldBound.xMax, Is.LessThan(apply.worldBound.xMin));
            Assert.That(footer.worldBound.xMax - apply.worldBound.xMax, Is.InRange(8f, 16f));
            Assert.That(apply.worldBound.yMax, Is.LessThanOrEqualTo(dialog.worldBound.yMax));
        }

        private static void PressEditButton(Button button)
        {
            Assert.That(button, Is.Not.Null);
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        private static IEnumerator WaitForDialogLayout(Func<bool> condition, string target)
        {
            var timeout = EditorApplication.timeSinceStartup + 10d;
            while (!condition() && EditorApplication.timeSinceStartup < timeout)
                yield return null;
            Assert.That(condition(), Is.True, $"Workbench did not lay out {target}.");
        }

        private ResourceEntryEdits.Draft Capture(params string[] guids) => ResourceEntryEdits.Capture(_settings, guids);

        private static string DescribeSerializationDifference(Object asset, string before, string after)
        {
            if (string.Equals(before, after, StringComparison.Ordinal))
            {
                return asset.name;
            }

            var previous = ParseSerializedObject(before);
            var current = ParseSerializedObject(after);
            var changes = previous.Properties().Select(property => property.Name)
                .Union(current.Properties().Select(property => property.Name), StringComparer.Ordinal)
                .Where(name => !JToken.DeepEquals(previous[name], current[name]))
                .Take(12)
                .Select(name => DescribeField(name, previous[name], current[name]))
                .ToArray();
            return changes.Length == 0
                ? asset.name + " serialized property order or formatting changed."
                : asset.name + " changed top-level serialized fields:\n" + string.Join("\n", changes);

            static string DescribeField(string name, JToken previousValue, JToken currentValue)
            {
                var oldText = previousValue?.ToString(Formatting.None) ?? "<missing>";
                var newText = currentValue?.ToString(Formatting.None) ?? "<missing>";
                var index = 0;
                while (index < oldText.Length && index < newText.Length && oldText[index] == newText[index])
                {
                    index++;
                }
                return $"{name} at offset {index} ({oldText.Length} to {newText.Length} chars): " +
                    $"{Window(oldText, index)} -> {Window(newText, index)}";
            }

            static string Window(string value, int offset)
            {
                const int Limit = 144;
                var start = value.Length <= Limit ? 0 : Math.Max(0, offset - 48);
                var length = Math.Min(Limit, value.Length - start);
                return (start > 0 ? "…" : "") + value.Substring(start, length) +
                    (start + length < value.Length ? "…" : "");
            }
        }

        private static JObject ParseSerializedObject(string json)
        {
            var root = JObject.Parse(json);
            return root["MonoBehaviour"] as JObject ?? root;
        }

        private static void AssertUnrelatedAssetIsUnsaved(AnimationClip asset, string path, byte[] savedBytes)
        {
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(savedBytes), "The official Groups window must not save unrelated assets.");
            Assert.That(EditorUtility.IsDirty(asset), Is.True);
            Assert.That(asset.frameRate, Is.EqualTo(41));
        }

        private static IEnumerator WaitForGroups(EditorWindow window, AddressableAssetGroup group, params string[] entries)
        {
            var deadline = EditorApplication.timeSinceStartup + 10;
            while (!GroupsTreeContains(window, group, entries) && EditorApplication.timeSinceStartup < deadline)
            {
                window.Repaint();
                yield return null;
            }
            Assert.That(GroupsTreeContains(window, group, entries), Is.True, "The actual Groups tree must reflect the batch or undo.");
        }

        private static bool GroupsTreeContains(EditorWindow window, AddressableAssetGroup group, params string[] entries)
        {
            var editor = GetGroupsEditor(window);
            var tree = editor?.GetType().GetField("m_EntryTree", GroupsTreeFields).GetValue(editor);
            if (tree == null)
            {
                return false;
            }
            var rootProperty = tree.GetType().GetProperty("Root", GroupsTreeFields) ??
                tree.GetType().GetProperty("rootItem", GroupsTreeFields);
            var root = rootProperty?.GetValue(tree);
            var groupItem = Descendants(root).SingleOrDefault(item =>
                item.GetType().GetField("group", GroupsTreeFields)?.GetValue(item) is AddressableAssetGroup candidate && candidate == group);
            if (groupItem == null)
            {
                return false;
            }
            var guids = Descendants(groupItem).Select(item => item.GetType().GetField("entry", GroupsTreeFields)?.GetValue(item))
                .OfType<AddressableAssetEntry>().Select(entry => entry.guid).ToHashSet(StringComparer.Ordinal);
            return entries.All(guids.Contains);

            static IEnumerable<object> Descendants(object item)
            {
                if (item?.GetType().GetProperty("children", GroupsTreeFields)?.GetValue(item) is IEnumerable children)
                {
                    foreach (var child in children)
                    {
                        if (child != null)
                        {
                            yield return child;
                            foreach (var descendant in Descendants(child))
                            {
                                yield return descendant;
                            }
                        }
                    }
                }
            }
        }

        private static object GetGroupsEditor(EditorWindow window) =>
            window.GetType().GetField("m_GroupEditor", GroupsTreeFields).GetValue(window);

        private string Asset(string leaf, string folder = null)
        {
            var path = (folder ?? _assetFolder) + "/" + leaf + ".txt";
            File.WriteAllText(path, leaf);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var guid = AssetDatabase.AssetPathToGUID(path);
            Assert.That(guid, Has.Length.EqualTo(32));
            return guid;
        }

        private void Register(string guid, AddressableAssetGroup group, string address)
        {
            var entry = _settings.CreateOrMoveEntry(guid, group, postEvent: false);
            Assert.That(entry, Is.Not.Null);
            entry.SetAddress(address, postEvent: false);
        }

        private static Dictionary<string, string> Addresses(params (string Guid, string Address)[] pairs) =>
            pairs.ToDictionary(pair => pair.Guid, pair => pair.Address, StringComparer.Ordinal);
    }
}

