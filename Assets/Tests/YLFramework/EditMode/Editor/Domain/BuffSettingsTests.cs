using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Buff;
using YLFramework.Editor.Buff;
using YLFramework.Editor.Common;
using BuffSettings = YLFramework.Editor.Buff.BuffSystemSettings;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Extensions.Domain
{
    public class BuffSettingsTests
    {
        private const string SettingsDirectory = "ProjectSettings/YLFramework/Core";
        private const string LegacyPath = SettingsDirectory + "/YLFramework.BuffSystem.BuffSystemSettings.asset";
        private const string CurrentPath = SettingsDirectory + "/YLFramework.Editor.Buff.BuffSystemSettings.asset";
        private const string ForeignPath = "ProjectSettings/Unrelated.BuffSystem.BuffSystemSettings.asset";
        private const string ScriptGuid = "fa93ecda799c52b4fab6e3d7efc0d510";
        private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        private const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;
        private static readonly FieldInfo SettingsInstance = typeof(ProjectSettingsScriptableObject<BuffSettings>)
            .GetField("_instance", PrivateStatic);
        private static readonly FieldInfo ProviderInstance = typeof(BuffSettingsProvider)
            .GetField("_instance", PrivateStatic);
        private static readonly string[] ProviderCaches =
            { "_serializedObject", "_reorderableListType" };

        private readonly Dictionary<string, (byte[] Bytes, DateTime Written)> _ownedFiles =
            new Dictionary<string, (byte[], DateTime)>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Object> _ownedObjects = new List<Object>();
        private readonly List<SerializedObject> _ownedSerializedObjects = new List<SerializedObject>();
        private BuffSettings _previousSettings;
        private BuffSettingsProvider _previousProvider;
        private bool _ownsScope;
        private string _owner;
        private string[] _initialEntries;
        private string[] _missingDirectories;
        private (byte[] Bytes, DateTime Written)? _foreignBefore;
        private string _assetFolder;
        private string _assetFolderGuid;
        private EffectData _effect;
        private string _effectGuid;
        private (byte[] Bytes, DateTime Written) _effectBefore;
        private (byte[] Bytes, DateTime Written) _effectMetaBefore;

        [SetUp]
        public void SetUp()
        {
            // The coordinator selects an owned receiver or an empty Source. Never adopt existing settings.
            Assert.That(EditorApplication.isPlayingOrWillChangePlaymode, Is.False);
            Assert.That(EditorApplication.isCompiling || EditorApplication.isUpdating, Is.False);
            Assert.That(Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical("Assets")), Is.EqualTo(Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical(Application.dataPath))).IgnoreCase);
            Assert.That(Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical("ProjectSettings")), Is.True);
            foreach (string path in new[] { LegacyPath, CurrentPath })
            {
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)) || Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)), Is.False,
                    "Pre-existing Buff settings are not owned by this test: " + path);
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta")) || Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path + ".meta")), Is.False,
                    "Pre-existing metadata is not owned by this test: " + path);
            }

            for (string path = Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical(SettingsDirectory)); path != null; path = Path.GetDirectoryName(path))
            {
                if (Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)) || File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)))
                {
                    Assert.That((File.GetAttributes(global::YLFramework.Testing.PackageTestPaths.Physical(path)) & FileAttributes.ReparsePoint) != 0, Is.False,
                        "Refusing linked settings paths: " + path);
                }
            }

            Assert.That(SettingsInstance, Is.Not.Null);
            Assert.That(ProviderInstance, Is.Not.Null);
            _ownedFiles.Clear();
            _ownedObjects.Clear();
            _ownedSerializedObjects.Clear();
            _owner = "BuffSettingsCurrent-" + Guid.NewGuid().ToString("N");
            _initialEntries = SettingsEntries();
            _missingDirectories = new[] { SettingsDirectory, "ProjectSettings/YLFramework" }
                .Where(path => !Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path))).ToArray();
            _foreignBefore = File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(ForeignPath)) ? Snapshot(ForeignPath) : null;
            _assetFolder = null;
            _assetFolderGuid = null;
            _effect = null;
            _effectGuid = null;
            _previousSettings = (BuffSettings)SettingsInstance.GetValue(null);
            _previousProvider = (BuffSettingsProvider)ProviderInstance.GetValue(null);
            _ownsScope = true;
            SettingsInstance.SetValue(null, null);
            ProviderInstance.SetValue(null, null);
        }

        [TearDown]
        public void TearDown()
        {
            if (!_ownsScope)
            {
                return;
            }

            TrackCachedSettings();
            SettingsInstance.SetValue(null, _previousSettings);
            ProviderInstance.SetValue(null, _previousProvider);
            try
            {
                foreach (var serialized in _ownedSerializedObjects)
                {
                    serialized.Dispose();
                }

                foreach (var instance in _ownedObjects)
                {
                    if (instance && !EditorUtility.IsPersistent(instance))
                    {
                        Object.DestroyImmediate(instance);
                    }
                }

                var errors = new List<string>();
                foreach (var file in _ownedFiles)
                {
                    if (!File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(file.Key)))
                    {
                        continue;
                    }

                    if (!Matches(file.Key, file.Value))
                    {
                        errors.Add("Refusing to delete changed test output: " + file.Key);
                        continue;
                    }

                    File.Delete(global::YLFramework.Testing.PackageTestPaths.Physical(file.Key));
                }

                if (_effectGuid != null && File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(_assetFolder + "/Effect.asset")))
                {
                    string path = _assetFolder + "/Effect.asset";
                    bool owned = AssetDatabase.AssetPathToGUID(path) == _effectGuid &&
                        Matches(path, _effectBefore) && Matches(path + ".meta", _effectMetaBefore);
                    if (!owned)
                    {
                        errors.Add("Refusing to delete changed EffectData fixture: " + path);
                    }
                    else if (!AssetDatabase.DeleteAsset(path))
                    {
                        errors.Add("Could not delete the owned EffectData fixture: " + path);
                    }
                }

                if (_assetFolderGuid != null && Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(_assetFolder)))
                {
                    bool owned = AssetDatabase.AssetPathToGUID(_assetFolder) == _assetFolderGuid &&
                        Directory.GetFileSystemEntries(global::YLFramework.Testing.PackageTestPaths.Physical(_assetFolder)).Length == 0;
                    if (!owned)
                    {
                        errors.Add("Refusing to delete a changed fixture folder: " + _assetFolder);
                    }
                    else if (!AssetDatabase.DeleteAsset(_assetFolder))
                    {
                        errors.Add("Could not delete the owned fixture folder: " + _assetFolder);
                    }
                }

                foreach (string directory in _missingDirectories)
                {
                    if (Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(directory)) && Directory.GetFileSystemEntries(global::YLFramework.Testing.PackageTestPaths.Physical(directory)).Length == 0)
                    {
                        Directory.Delete(global::YLFramework.Testing.PackageTestPaths.Physical(directory), false);
                    }
                }

                if (!SettingsEntries().OrderBy(path => path, StringComparer.Ordinal)
                    .SequenceEqual(_initialEntries.OrderBy(path => path, StringComparer.Ordinal)))
                {
                    errors.Add("Unexpected outputs are left intact rather than claimed by cleanup.");
                }
                if (File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(LegacyPath + ".meta")) || File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(CurrentPath + ".meta")))
                {
                    errors.Add("Unexpected settings metadata is left intact.");
                }
                if (_foreignBefore.HasValue ? !Matches(ForeignPath, _foreignBefore.Value) : File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(ForeignPath)))
                {
                    errors.Add("Foreign settings must remain byte-for-byte unchanged; never restore or delete them.");
                }

                Assert.That(errors, Is.Empty, string.Join(Environment.NewLine, errors));
            }
            finally
            {
                SettingsInstance.SetValue(null, _previousSettings);
                ProviderInstance.SetValue(null, _previousProvider);
                _ownsScope = false;
            }
        }

        [Test]
        public void CurrentSettingsHaveNoOneTimeMigrationSurface()
        {
            Assert.That(typeof(BuffSettings).Assembly.GetType("YLFramework.Editor.Buff.BuffSettingsMigration"), Is.Null);
            Assert.That(typeof(ProjectSettingsScriptableObject<BuffSettings>).Assembly.GetType("YLFramework.Editor.Common.PreviousProjectSettingsNameAttribute"), Is.Null);
            Assert.That(typeof(ProjectSettingsScriptableObject<BuffSettings>).GetProperty("PreviousFilePath", PrivateStatic), Is.Null);
        }

        [Test]
        public void CurrentSettingsDoNotReadOrMoveAnUnrelatedFormerNameFile()
        {
            WriteSettings(LegacyPath, CreatePayload());
            var before = Snapshot(LegacyPath);
            ObserveWrites(BuffSettings.LoadOrCreate);
            Assert.That(BuffSettings.Instance, Is.Not.Null);
            Assert.That(Matches(LegacyPath, before), Is.True);
            AssertFiles(LegacyPath, CurrentPath);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CurrentLoadAndSaveRejectIncompatibleOrMultipleObjectsWithoutRewriting(bool multipleObjects)
        {
            if (multipleObjects)
            {
                WriteSettings(CurrentPath, CreatePayload(), CreatePayload("-extra"));
            }
            else
            {
                var wrongType = ScriptableObject.CreateInstance<EffectData>();
                wrongType.name = _owner;
                _ownedObjects.Add(wrongType);
                WriteSettings(CurrentPath, wrongType);
            }
            var before = Snapshot(CurrentPath);
            ObserveWrites(() => Assert.Throws<IOException>(BuffSettings.LoadOrCreate));
            Assert.That(SettingsInstance.GetValue(null), Is.Null);
            var cached = CreatePayload("-cached");
            SettingsInstance.SetValue(null, cached);
            ObserveWrites(() => Assert.Throws<IOException>(() => BuffSettings.Save()));
            Assert.That(SettingsInstance.GetValue(null), Is.SameAs(cached));
            Assert.That(Matches(CurrentPath, before), Is.True);
            AssertFiles(CurrentPath);
        }

        [Test]
        public void CurrentSaveAndLoadRoundTripAllFieldsAndPreserveAssetReferences()
        {
            SettingsInstance.SetValue(null, CreatePayload());
            ObserveWrites(() => BuffSettings.Save());
            var before = Snapshot(CurrentPath);
            SettingsInstance.SetValue(null, null);
            BuffSettings loaded = null;
            ObserveWrites(() => loaded = BuffSettings.Instance);
            AssertPayload(loaded);
            ObserveWrites(() => BuffSettings.LoadOrCreate());
            Assert.That(BuffSettings.Instance, Is.Not.SameAs(loaded), "Verify disk reload, not just the cached payload.");
            AssertPayload(BuffSettings.Instance);
            Assert.That(Matches(CurrentPath, before), Is.True);
            AssertFiles(CurrentPath);
            Assert.That(Matches(_assetFolder + "/Effect.asset", _effectBefore), Is.True);
            Assert.That(Matches(_assetFolder + "/Effect.asset.meta", _effectMetaBefore), Is.True);
        }

        [Test]
        public void AddingAfterMiddleRemovalReservesAnUnregisteredEffectId()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            var provider = CacheProviderBindings(settings);
            var serialized = (SerializedObject)ProviderField("_serializedObject").GetValue(provider);
            var categories = serialized.FindProperty("allEffectTypes");
            categories.arraySize = 3;
            for (int index = 0; index < 3; index++)
            {
                var category = categories.GetArrayElementAtIndex(index);
                category.FindPropertyRelative("type").intValue = index + 1;
                category.FindPropertyRelative("name").stringValue = "Fixture " + index;
            }
            categories.DeleteArrayElementAtIndex(1);
            serialized.FindProperty("allEffectDatas").ClearArray();
            serialized.FindProperty("allEffectDataWithType").ClearArray();
            serialized.ApplyModifiedPropertiesWithoutUndo();

            var list = (ReorderableList)ProviderField("_reorderableListType").GetValue(provider);
            var add = typeof(BuffSettingsProvider).GetMethod("AddCategory", PrivateInstance);
            Assert.That(add, Is.Not.Null);
            var maximumUsedId = AssetDatabase.FindAssets("t:" + typeof(EffectData).FullName)
                .Select(AssetDatabase.GUIDToAssetPath)
                .SelectMany(AssetDatabase.LoadAllAssetsAtPath)
                .OfType<EffectData>()
                .Max(effect => effect.type);
            Assert.That(maximumUsedId, Is.GreaterThanOrEqualTo(_effect.type));
            ObserveWrites(() => add.Invoke(provider, new object[] { list }));

            Assert.That(categories.arraySize, Is.EqualTo(3));
            Assert.That(categories.GetArrayElementAtIndex(0).FindPropertyRelative("type").intValue, Is.EqualTo(1));
            Assert.That(categories.GetArrayElementAtIndex(1).FindPropertyRelative("type").intValue, Is.EqualTo(3));
            var added = categories.GetArrayElementAtIndex(2);
            Assert.That(added.FindPropertyRelative("type").intValue, Is.EqualTo(maximumUsedId + 1));
            Assert.That(added.FindPropertyRelative("name").stringValue, Is.Empty);
            Assert.That(Matches(_assetFolder + "/Effect.asset", _effectBefore), Is.True);
            AssertFiles();
        }

        [UnityTest]
        public IEnumerator CategoryListAllowsReorderingWithoutRenumberingRegisteredEffects()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            var provider = BuffSettingsProvider.Instance;
            var host = ScriptableObject.CreateInstance<YLFramework.Tests.Extensions.Shared.E0ReorderableTestWindow>();
            try
            {
                host.ShowUtility();
                host.rootVisualElement.Add(new IMGUIContainer(() => provider.OnGUI("")));
                var field = ProviderField("_reorderableListType");
                double deadline = EditorApplication.timeSinceStartup + 5;
                while (field.GetValue(provider) == null && EditorApplication.timeSinceStartup < deadline)
                {
                    host.Repaint();
                    yield return null;
                }
                var list = (ReorderableList)field.GetValue(provider);
                Assert.That(list, Is.Not.Null);
                Assert.That(list.draggable, Is.True);
                Assert.That(list.serializedProperty.MoveArrayElement(1, 0), Is.True);
                Assert.That(list.serializedProperty.serializedObject.ApplyModifiedProperties(), Is.True);
                Assert.That(settings.AllEffectType.Select(item => item.type), Is.EqualTo(new[] { 0, 37 }));
                Assert.That(settings.AllEffectType[1].name, Is.EqualTo(_owner));
                Assert.That(_effect.type, Is.EqualTo(37));
            }
            finally
            {
                host.Close();
                provider.OnDeactivate();
                Undo.ClearUndo(settings);
            }
            AssertProviderCachesCleared(provider);
        }

        [Test]
        public void CategoryAllocatorSkipsGapsAndStopsAtTheIntegerLimit()
        {
            Assert.That(BuffSettingsProvider.NextCategoryId(Array.Empty<int>(), new[] { 0 }), Is.EqualTo(1));
            Assert.That(BuffSettingsProvider.NextCategoryId(new[] { 1, 3, 3 }, new[] { 2 }), Is.EqualTo(4));
            Assert.Throws<InvalidOperationException>(
                () => BuffSettingsProvider.NextCategoryId(new[] { 1 }, new[] { int.MaxValue }));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RegistrationChecksTheFileBeforeAnEmptyOrBrokenListCanRescan(bool add)
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            var entries = settings.AllEffectDatas;
            entries.Clear();
            if (!add)
            {
                entries.Add(null);
            }
            ObserveWrites(() => BuffSettings.Save());
            typeof(BuffSettings).GetField("_lastUpdateTime", PrivateInstance).SetValue(settings, -10f);
            var foreign = ReplaceSettingsFile();
            Assert.That(AssetDatabase.Contains(_effect), Is.True);
            ObserveWrites(() => Assert.Throws<IOException>(() =>
            {
                if (add)
                {
                    settings.AddEffectData(_effect);
                }
                else
                {
                    settings.RemoveEffectData(_effect);
                }
            }));
            Assert.That(entries.Count, Is.EqualTo(add ? 0 : 1));
            Assert.That(entries.Any(item => item), Is.False);
            Assert.That(Matches(CurrentPath, foreign), Is.True);
        }

        [Test]
        public void CategoryAssignmentRejectsTheStaleCategoryWithoutChangingTheEffect()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            settings.AllEffectType.Add(new EffectType { type = 91, name = "旧分类" });
            ObserveWrites(() => BuffSettings.Save());
            var foreign = ReplaceSettingsFile();
            var file = _assetFolder + "/Effect.asset";
            var before = _effectBefore;
            int calls = 0;
            try
            {
                Assert.Throws<IOException>(() => EffectAuthoring.SetCategory(_effect, 91, () => calls++));
                Assert.That(_effect.type, Is.EqualTo(37));
                Assert.That(calls, Is.Zero);
                Assert.That(Matches(file, before), Is.True);
                Assert.That(Matches(CurrentPath, foreign), Is.True);
            }
            finally
            {
                Undo.ClearUndo(_effect);
                if (_effect && AssetDatabase.GetAssetPath(_effect) == file && AssetDatabase.AssetPathToGUID(file) == _effectGuid)
                {
                    _effectBefore = Snapshot(file);
                }
            }
        }

        [Test]
        public void OpenCategoryMenuRejectsAReusedIdAfterAnotherLocalSave()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            settings.AllEffectType.Add(new EffectType { type = 91, name = "原分类" });
            ObserveWrites(() => BuffSettings.Save());
            string caption = EffectGroups.CategoryName(91);

            settings.AllEffectType.RemoveAll(item => item.type == 91);
            settings.AllEffectType.Add(new EffectType { type = 91, name = "另一分类" });
            ObserveWrites(() => BuffSettings.Save());
            var saved = Snapshot(CurrentPath);
            Assert.Throws<InvalidOperationException>(() =>
                EffectAuthoring.SetCategory(_effect, 91, () => Assert.Fail("不能使用原菜单提交新分类"), caption));
            Assert.That(_effect.type, Is.EqualTo(37));
            Assert.That(Matches(_assetFolder + "/Effect.asset", _effectBefore), Is.True);
            Assert.That(Matches(CurrentPath, saved), Is.True);
        }

        [Test]
        public void ClearingCategoryAllowsZeroAndDoesNotRewriteAnUnchangedValue()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            settings.AllEffectType.RemoveAll(item => item.type == 0);
            ObserveWrites(() => BuffSettings.Save());
            var saved = Snapshot(CurrentPath);
            int calls = 0;
            string file = _assetFolder + "/Effect.asset";
            try
            {
                EffectAuthoring.SetCategory(_effect, 0, () => calls++);
                Assert.That(_effect.type, Is.Zero);
                var first = Snapshot(file);
                EffectAuthoring.SetCategory(_effect, 0, () => calls++);
                Assert.That(calls, Is.EqualTo(1));
                Assert.That(Matches(file, first), Is.True);
                Assert.That(Matches(CurrentPath, saved), Is.True);
            }
            finally
            {
                Undo.ClearUndo(_effect);
                if (_effect && AssetDatabase.GetAssetPath(_effect) == file && AssetDatabase.AssetPathToGUID(file) == _effectGuid)
                {
                    _effectBefore = Snapshot(file);
                }
            }
        }

        [UnityTest]
        public IEnumerator ExternalConflictWithoutCategoryChangesOffersReloadWithoutInventingADraft() =>
            ReloadExternalSettings(false);

        [UnityTest]
        public IEnumerator ReloadingAnEmptyRegistryAndSearchingDoesNotRescanOrSaveExistingAssets() =>
            ReloadExternalSettings(true);

        private IEnumerator ReloadExternalSettings(bool emptyRegistry)
        {
            WriteSettings(CurrentPath, CreatePayload());
            ObserveWrites(BuffSettings.LoadOrCreate);
            var settings = BuffSettings.Instance;
            var foreign = ReplaceSettingsFile(emptyRegistry);
            Assert.Throws<IOException>(() => settings.VerifyFileVersion());
            var provider = BuffSettingsProvider.Instance;
            var host = ScriptableObject.CreateInstance<YLFramework.Tests.Extensions.Shared.E0ReorderableTestWindow>();
            var effects = ScriptableObject.CreateInstance<EffectConfigsWindow>();
            try
            {
                effects.ShowUtility();
                var bound = typeof(EffectConfigsWindow).GetField("_settings", PrivateInstance);
                double drawnBy = EditorApplication.timeSinceStartup + 5;
                while (bound.GetValue(effects) == null && EditorApplication.timeSinceStartup < drawnBy)
                {
                    effects.Repaint();
                    yield return null;
                }
                Assert.That(bound.GetValue(effects), Is.SameAs(settings));
                var status = effects.rootVisualElement.Q<Label>("gameplay-status");
                Assert.That(status.text, Does.Contain("分类设置").And.Contain("重新读取"));
                host.ShowUtility();
                bool painted = false;
                host.rootVisualElement.Add(new IMGUIContainer(() =>
                {
                    provider.OnGUI("");
                    painted |= Event.current.type == EventType.Repaint;
                }));
                double deadline = EditorApplication.timeSinceStartup + 5;
                while (!painted && EditorApplication.timeSinceStartup < deadline)
                {
                    host.Repaint();
                    yield return null;
                }
                Assert.That(painted, Is.True);
                Assert.That(ProviderField("_pendingSave").GetValue(provider), Is.Null);
                Assert.That(ProviderField("_saveError").GetValue(provider), Is.Null);
                bool prompted = false;
                Func<string, string, string, string, bool> confirm = (_, _, _, _) => prompted = true;
                typeof(BuffSettingsProvider).GetMethod("DiscardAndReload", PrivateInstance)
                    .Invoke(provider, new object[] { confirm });
                Assert.That(prompted, Is.False);
                ObserveWrites(() => typeof(BuffSettingsProvider).GetMethod("ReadSettingsFromDisk", PrivateInstance)
                    .Invoke(provider, null));
                Assert.That(BuffSettings.Instance.AllEffectType[0].name, Is.EqualTo("外部分类"));
                deadline = EditorApplication.timeSinceStartup + 5;
                while (!ReferenceEquals(bound.GetValue(effects), BuffSettings.Instance) && EditorApplication.timeSinceStartup < deadline)
                {
                    effects.Repaint();
                    yield return null;
                }
                Assert.That(bound.GetValue(effects), Is.SameAs(BuffSettings.Instance));
                Assert.That(status.text, Does.Not.Contain("重新读取"));
                Assert.That(Matches(CurrentPath, foreign), Is.True, "已打开的效果窗口重绑时不能改写磁盘登记。");
                if (emptyRegistry)
                {
                    var search = effects.rootVisualElement.Q<ToolbarSearchField>("gameplay-search");
                    search.value = _effect.effectName;
                    search.value = string.Empty;
                    yield return null;
                    Assert.That(BuffSettings.Instance.RegisteredEffects, Is.Empty);
                    Assert.That(Matches(CurrentPath, foreign), Is.True, "筛选不应将已移除的效果重新登记。");

                    // 保留既有同步入口的扫描与保存行为，证明项目中确实有可被重新发现的资产。
                    ObserveWrites(() => Assert.That(BuffSettings.Instance.AllEffectDatas, Does.Contain(_effect)));
                    Assert.That(Matches(CurrentPath, foreign), Is.False);
                }
            }
            finally
            {
                effects.Close();
                host.Close();
                provider.OnDeactivate();
            }
        }

        [Test]
        public void FirstCategoryEditRejectsAReplacementAfterTheSettingsWereLoaded()
        {
            WriteSettings(CurrentPath, CreatePayload());
            ObserveWrites(BuffSettings.LoadOrCreate);
            var settings = BuffSettings.Instance;
            var provider = CacheProviderBindings(settings);
            var foreign = ReplaceSettingsFile();
            settings.AllEffectType[0].name = "本地分类";
            SaveCategories(provider, settings);
            Assert.That(ProviderField("_hasSaveConflict").GetValue(provider), Is.EqualTo(true));
            Assert.That(ProviderField("_pendingSave").GetValue(provider), Is.SameAs(settings));
            Assert.That(settings.AllEffectType[0].name, Is.EqualTo("本地分类"));
            Assert.That(Matches(CurrentPath, foreign), Is.True);
            Assert.That(BuffSettings.Instance, Is.SameAs(settings));
        }

        [UnityTest]
        public IEnumerator ReopeningCategoriesDoesNotAdoptExternalBytesAsTheCachedObjectsBaseline()
        {
            WriteSettings(CurrentPath, CreatePayload());
            ObserveWrites(BuffSettings.LoadOrCreate);
            var settings = BuffSettings.Instance;
            var provider = CacheProviderBindings(settings);
            provider.OnDeactivate();
            var foreign = ReplaceSettingsFile();
            var host = ScriptableObject.CreateInstance<YLFramework.Tests.Extensions.Shared.E0ReorderableTestWindow>();
            try
            {
                host.ShowUtility();
                host.rootVisualElement.Add(new IMGUIContainer(() => provider.OnGUI("")));
                var listField = ProviderField("_reorderableListType");
                double deadline = EditorApplication.timeSinceStartup + 5;
                while (listField.GetValue(provider) == null && EditorApplication.timeSinceStartup < deadline)
                {
                    host.Repaint();
                    yield return null;
                }
                var list = (ReorderableList)listField.GetValue(provider);
                Assert.That(list, Is.Not.Null);
                Assert.That(list.serializedProperty.serializedObject.targetObject, Is.SameAs(settings));
                Assert.That(list.serializedProperty.MoveArrayElement(1, 0), Is.True);
                Assert.That(list.serializedProperty.serializedObject.ApplyModifiedProperties(), Is.True);
                SaveCategories(provider, settings);
                Assert.That(ProviderField("_hasSaveConflict").GetValue(provider), Is.EqualTo(true));
                Assert.That(settings.AllEffectType.Select(item => item.type), Is.EqualTo(new[] { 0, 37 }));
                Assert.That(Matches(CurrentPath, foreign), Is.True);
            }
            finally
            {
                host.Close();
                provider.OnDeactivate();
                Undo.ClearUndo(settings);
            }
        }

        [Test]
        public void CancelledCategoryDiscardCannotBeBypassedByOrderingEffects()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            AddEffect(settings, 702, 0);
            var provider = CacheProviderBindings(settings);
            SaveCategories(provider, settings);
            var foreign = ReplaceSettingsFile();
            settings.AllEffectType[0].name = "待保留";
            SaveCategories(provider, settings);
            Func<string, string, string, string, bool> cancel = (_, _, _, _) => false;
            typeof(BuffSettingsProvider).GetMethod("DiscardAndReload", PrivateInstance)
                .Invoke(provider, new object[] { cancel });
            var tree = CreateEffectTree();
            try
            {
                tree.Reload();
                var group = settings.AllEffectDataWithType.Single();
                ObserveWrites(() => Assert.Throws<IOException>(() => tree.SortEffects(1, false)));
                AssertEffectOrder(settings, 701, 702);
                ObserveWrites(() => Assert.Throws<IOException>(() => tree.MoveEffects(group, new[] { 0 }, 2)));
                AssertEffectOrder(settings, 701, 702);
                ObserveWrites(() => Assert.Throws<IOException>(() => BuffSettings.Save()));
                SaveCategories(provider, settings);
                Assert.That(ProviderField("_pendingSave").GetValue(provider), Is.SameAs(settings));
                Assert.That(settings.AllEffectType[0].name, Is.EqualTo("待保留"));
                Assert.That(Matches(CurrentPath, foreign), Is.True);
            }
            finally
            {
                tree.Dispose();
                Undo.ClearUndo(settings);
            }
        }

        [Test]
        public void LegitimateEffectRegistrationAdvancesTheSameCategoryEditorsBaseline()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            var provider = CacheProviderBindings(settings);
            SaveCategories(provider, settings);
            AddEffect(settings, 702, 0);
            var other = settings.AllEffectDatas.Last();
            ObserveWrites(() => settings.RemoveEffectData(other));
            ObserveWrites(() => settings.AddEffectData(other));
            settings.AllEffectType[0].name = "最新分类";
            SaveCategories(provider, settings);
            Assert.That(ProviderField("_saveError").GetValue(provider), Is.Null);
            ObserveWrites(BuffSettings.LoadOrCreate);
            Assert.That(BuffSettings.Instance.AllEffectType[0].name, Is.EqualTo("最新分类"));
            AssertEffectOrder(BuffSettings.Instance, 701, 702);
        }

        [Test]
        public void ReplacingSettingsDuringConfirmationKeepsTheAssetAndRejectsNewRegistrations()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            ObserveWrites(() => BuffSettings.Save());
            Assert.That(EffectAuthoring.CanDeleteFile(_effect), Is.True);
            bool confirmed = false;
            (byte[] Bytes, DateTime Written) foreign = default;
            Assert.Throws<IOException>(() => EffectAuthoring.ConfirmDelete(new[] { _effect }, _ => true, (_, _, _, _) =>
            {
                confirmed = true;
                foreign = ReplaceSettingsFile();
                return true;
            }));
            Assert.That(confirmed, Is.True);
            Assert.That(Matches(_assetFolder + "/Effect.asset", _effectBefore), Is.True);
            Assert.That(settings.AllEffectDatas.Single(), Is.SameAs(_effect));

            var fresh = ScriptableObject.CreateInstance<EffectData>();
            _ownedObjects.Add(fresh);
            var files = Directory.GetFiles(_assetFolder);
            Assert.Throws<IOException>(() => EffectsDataController.CreateAsset(fresh, _assetFolder, false, "Copy"));
            Assert.That(AssetDatabase.Contains(fresh), Is.False);
            Assert.That(Directory.GetFiles(_assetFolder), Is.EquivalentTo(files));
            Assert.Throws<IOException>(() => settings.AddEffectData(fresh));
            Assert.Throws<IOException>(() => settings.RemoveEffectData(_effect));
            Assert.That(settings.AllEffectDatas.Single(), Is.SameAs(_effect));
            Assert.That(Matches(CurrentPath, foreign), Is.True);
        }

        private void SaveCategories(BuffSettingsProvider provider, BuffSettings settings)
        {
            var save = typeof(BuffSettingsProvider).GetMethod("Save", PrivateInstance);
            ObserveWrites(() => save.Invoke(provider, new object[] { settings }));
        }

        private (byte[] Bytes, DateTime Written) ReplaceSettingsFile(bool emptyRegistry = false)
        {
            var replacement = CreatePayload("-replacement");
            replacement.AllEffectType[0].name = "外部分类";
            if (emptyRegistry)
            {
                replacement.AllEffectDataWithType.Clear();
                replacement.AllEffectDatas.Clear();
            }
            string path = global::YLFramework.Testing.PackageTestPaths.Physical(CurrentPath);
            ObserveWrites(() => InternalEditorUtility.SaveToSerializedFileAndForget(new Object[] { replacement }, path, true));
            return Snapshot(CurrentPath);
        }

        [Test]
        public void RetryingCategorySaveProtectsNewerCompatibleSettings()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            var provider = CacheProviderBindings(settings);
            var save = typeof(BuffSettingsProvider).GetMethod("Save", PrivateInstance);
            string path = global::YLFramework.Testing.PackageTestPaths.Physical(CurrentPath);
            ObserveWrites(() => save.Invoke(provider, new object[] { settings }));
            Assert.That(ProviderField("_saveError").GetValue(provider), Is.Null);

            settings.AllEffectType[0].name = "待保存";
            var wrongType = ScriptableObject.CreateInstance<EffectData>();
            _ownedObjects.Add(wrongType);
            ObserveWrites(() => InternalEditorUtility.SaveToSerializedFileAndForget(new Object[] { wrongType }, path, true));
            ObserveWrites(() => save.Invoke(provider, new object[] { settings }));
            Assert.That(ProviderField("_saveError").GetValue(provider), Is.Not.Null);

            provider.OnDeactivate();
            AssertProviderCachesCleared(provider);
            Assert.That(ProviderField("_pendingSave").GetValue(provider), Is.SameAs(settings));
            Assert.That(ProviderField("_saveError").GetValue(provider), Is.Not.Null);

            var replacement = CreatePayload("-replacement");
            replacement.AllEffectType[0].name = "磁盘上的分类";
            ObserveWrites(() => InternalEditorUtility.SaveToSerializedFileAndForget(new Object[] { replacement }, path, true));
            var persisted = Snapshot(CurrentPath);
            ObserveWrites(() => save.Invoke(provider, new object[] { settings }));

            Assert.That(ProviderField("_hasSaveConflict").GetValue(provider), Is.EqualTo(true));
            Assert.That(settings.AllEffectType[0].name, Is.EqualTo("待保存"));
            Assert.That(Matches(CurrentPath, persisted), Is.True);

            var discard = typeof(BuffSettingsProvider).GetMethod("DiscardAndReload", PrivateInstance);
            Assert.That(discard, Is.Not.Null);
            int prompts = 0;
            Func<string, string, string, string, bool> cancel = (title, message, yes, no) =>
            {
                prompts++;
                Assert.That(message, Does.Contain("未保存"));
                Assert.That(yes, Does.Contain("放弃"));
                Assert.That(no, Is.EqualTo("取消"));
                return false;
            };
            ObserveWrites(() => discard.Invoke(provider, new object[] { cancel }));
            Assert.That(prompts, Is.EqualTo(1));
            Assert.That(ProviderField("_pendingSave").GetValue(provider), Is.SameAs(settings));
            Assert.That(settings.AllEffectType[0].name, Is.EqualTo("待保存"));
            Assert.That(Matches(CurrentPath, persisted), Is.True);

            Func<string, string, string, string, bool> approve = (title, message, yes, no) => true;
            ObserveWrites(() => discard.Invoke(provider, new object[] { approve }));
            Assert.That(BuffSettings.Instance.AllEffectType[0].name, Is.EqualTo("磁盘上的分类"));
            Assert.That(ProviderField("_pendingSave").GetValue(provider), Is.Null);
            Assert.That(ProviderField("_saveError").GetValue(provider), Is.Null);
            AssertFiles(CurrentPath);
        }

        [Test]
        public void ProviderReloadDropsAllSerializedBindingsWithoutLoadingOrWritingSettings()
        {
            var cached = CreatePayload();
            SettingsInstance.SetValue(null, cached);
            var provider = CacheProviderBindings(cached);
            var reload = typeof(BuffSettingsProvider).GetMethod("Reload", PrivateInstance, null, Type.EmptyTypes, null);
            Assert.That(reload, Is.Not.Null, "Missing API: internal void BuffSettingsProvider.Reload().");
            Assert.That(reload.IsAssembly, Is.True);
            Assert.That(reload.ReturnType, Is.EqualTo(typeof(void)));

            ObserveWrites(() => reload.Invoke(provider, null));

            AssertProviderCachesCleared(provider);
            Assert.That(BuffSettingsProvider.Instance, Is.SameAs(provider));
            Assert.That(SettingsInstance.GetValue(null), Is.SameAs(cached));
            AssertFiles();
        }

        [Test]
        public void EffectFiltersCombineTextAndCategoryWithoutWritingSettingsOrDeletingTheAsset()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
#if UNITY_6000_2_OR_NEWER
            var state = new UnityEditor.IMGUI.Controls.TreeViewState<int>();
#else
            var state = new UnityEditor.IMGUI.Controls.TreeViewState();
#endif
            var tree = new EffectListTree(state, EffectListTree.CreateDefaultMultiColumnHeaderState());
            try
            {
                tree.Reload();
                Assert.That(tree.TotalCount, Is.EqualTo(1));
                tree.SetFilters("701", 37);
                Assert.That(tree.MatchCount, Is.EqualTo(1));
                Assert.That(tree.SelectEffect(_effect), Is.True);
                tree.SetFilters("701", 0);
                Assert.That(tree.MatchCount, Is.Zero);
                Assert.That(tree.GetEffectData(_effect.id), Is.SameAs(_effect));
                Assert.That(tree.GetVisibleEffectData(_effect.id), Is.Null);
                Assert.That(tree.SelectEffect(_effect), Is.False);
                tree.ConfirmDelete(new[] { _effect }, (_, _, _, _) =>
                {
                    Assert.Fail("A filtered-out effect must not be offered for deletion.");
                    return false;
                });
                tree.SetFilters(typeof(EffectData).FullName, 37);
                Assert.That(tree.GetVisibleEffectData(_effect.id), Is.SameAs(_effect));
                tree.ClearFilters();
                Assert.That(tree.IsFiltered, Is.False);
                Assert.That(tree.SelectEffect(_effect), Is.True);
                int prompts = 0;
                tree.ConfirmDelete(new[] { _effect }, (_, message, _, _) =>
                {
                    prompts++;
                    Assert.That(message, Does.Contain(_effect.effectName).And.Contain(AssetDatabase.GetAssetPath(_effect)));
                    return false;
                });
                Assert.That(prompts, Is.EqualTo(1));
                Assert.That(settings.AllEffectDatas, Does.Contain(_effect));
                Assert.That(AssetDatabase.LoadMainAssetAtPath(_assetFolder + "/Effect.asset"), Is.SameAs(_effect));
                AssertFiles();
            }
            finally
            {
                tree.Dispose();
            }
        }

        [Test]
        public void EffectSortPreservesHiddenSlotsAndDescendingTies()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            bool dirty = scene.isDirty;
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            AddEffect(settings, 702, 0);
            AddEffect(settings, 703, 37);
            AddEffect(settings, 704, 0);
            var tree = CreateEffectTree();
            try
            {
                tree.Reload();
                tree.SetFilters(string.Empty, 37);
                ObserveWrites(() => tree.SortEffects(1, false));
                Assert.That(scene.isDirty, Is.EqualTo(dirty), "Sorting effects must not dirty the active scene.");
                AssertEffectOrder(settings, 703, 702, 701, 704);
                AssertSavedEffectOrder(703, 702, 701, 704);

                tree.ClearFilters();
                ObserveWrites(() => tree.SortEffects(2, false));
                AssertEffectOrder(settings, 703, 701, 702, 704);
                AssertSavedEffectOrder(703, 701, 702, 704);
            }
            finally
            {
                tree.Dispose();
                Undo.ClearUndo(settings);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EffectOrderUndoAndRedoSaveAfterTreeDisposal(bool useDragOrder)
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            bool dirty = scene.isDirty;
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            AddEffect(settings, 702, 37);
            AddEffect(settings, 703, 0);
            ObserveWrites(() => BuffSettings.Save());
            var tree = CreateEffectTree();
            var sorted = useDragOrder ? new[] { 702, 703, 701 } : new[] { 703, 702, 701 };
            try
            {
                tree.Reload();
                try
                {
                    if (useDragOrder)
                    {
                        var group = settings.AllEffectDataWithType.Single();
                        ObserveWrites(() => tree.MoveEffects(group, new[] { 0 }, group.effectDatas.Count));
                    }
                    else
                    {
                        ObserveWrites(() => tree.SortEffects(1, false));
                    }
                }
                finally
                {
                    tree.Dispose();
                }

                Assert.That(scene.isDirty, Is.EqualTo(dirty), "Changing effect order must preserve the active scene.");
                AssertSavedEffectOrder(sorted);
                ObserveWrites(Undo.PerformUndo);
                Assert.That(scene.isDirty, Is.EqualTo(dirty), "Undo must preserve the active scene.");
                AssertEffectOrder(settings, 701, 702, 703);
                AssertSavedEffectOrder(701, 702, 703);
                ObserveWrites(Undo.PerformRedo);
                Assert.That(scene.isDirty, Is.EqualTo(dirty), "Redo must preserve the active scene.");
                AssertEffectOrder(settings, sorted);
                AssertSavedEffectOrder(sorted);

                var saved = Snapshot(CurrentPath);
                settings.name += "-unsaved";
                // 对已保存的效果资产做同名编辑，不能触发项目设置写盘或初始化。
                int originalId = _effect.id;
                Undo.IncrementCurrentGroup();
                Undo.SetCurrentGroupName(BuffSettings.SortEffectUndoName);
                Undo.RegisterCompleteObjectUndo(_effect, BuffSettings.SortEffectUndoName);
                _effect.id = 41;
                Undo.IncrementCurrentGroup();
                ObserveWrites(Undo.PerformUndo);
                Assert.That(_effect.id, Is.EqualTo(originalId));
                Assert.That(Matches(CurrentPath, saved), Is.True);
                SettingsInstance.SetValue(null, null);
                ObserveWrites(Undo.PerformRedo);
                Assert.That(_effect.id, Is.EqualTo(41));
                Assert.That(SettingsInstance.GetValue(null), Is.Null);
                Assert.That(Matches(CurrentPath, saved), Is.True);
                Undo.PerformUndo();
                Assert.That(_effect.id, Is.EqualTo(originalId));
            }
            finally
            {
                SettingsInstance.SetValue(null, settings);
                Undo.ClearUndo(_effect);
                Undo.ClearUndo(settings);
            }
        }

        [UnityTest]
        public IEnumerator EffectWindowKeepsItsTargetAcrossFilteringAndUsesOnlyExpandedRows()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            const string Description = "恢复宽窗后显示的描述";
            AddEffect(settings, 702, 0, Description);
            AddEffect(settings, 703, 37);
            var describedEffect = settings.AllEffectDatas[1];
            var window = ScriptableObject.CreateInstance<EffectConfigsWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(100, 100, 975, 540);
                window.Focus();
                window.CurrentEffectData = _effect;
                window.RefreshList();
                var root = window.rootVisualElement;
                for (int i = 0; i < 90 && !(root.Q("effect-item")?.worldBound.height > 0); i++)
                {
                    window.Repaint();
                    yield return null;
                }

                var tree = root.Q<MultiColumnTreeView>("effect-tree");
                var search = root.Q<ToolbarSearchField>("gameplay-search");
                Assert.That(tree, Is.Not.Null);
                Assert.That(tree.itemsSource.Count, Is.EqualTo(4));
                Assert.That(tree.GetRootElementForIndex(1)?.worldBound.height, Is.GreaterThan(0));
                Assert.That(window.CurrentEffectData, Is.SameAs(_effect));
                // 2022 在切换分栏时可能暂时保留上一帧的按钮坐标。先等整页就位，再点击真实页签。
                var details = root.Q<ScrollView>("gameplay-details");
                var back = root.Q<Button>("gameplay-list-tab");
                var detailTab = root.Q<Button>("gameplay-detail-tab");
                yield return WaitFor(() => tree.worldBound.width >= 400 && tree.columns["description"].visible,
                    "宽窗显示描述");
                var group = tree.GetRootElementForIndex(0);
                var groupLabel = group.Q<Label>("effect-item");
                var idCell = group.Q<Label>("effect-cell-id");
                Assert.That(groupLabel.ClassListContains("effect-group-title"), Is.True);
                Assert.That(groupLabel.text, Is.EqualTo("基础效果（3）"));
                Assert.That(groupLabel.tooltip, Does.Contain(typeof(EffectData).FullName));
                var firstCategory = tree.GetRootElementForIndex(1).Q<Button>("effect-category");
                var secondCategory = tree.GetRootElementForIndex(2).Q<Button>("effect-category");
                Assert.That(firstCategory.worldBound.width, Is.Positive);
                var arrow = firstCategory.Q<YLEditorIcon>();
                Assert.That(arrow.ClassListContains("yl-icon-down"), Is.True);
                Assert.That(arrow.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(firstCategory.worldBound.Contains(arrow.worldBound.center), Is.True);
                Assert.That(firstCategory.worldBound.xMin, Is.EqualTo(secondCategory.worldBound.xMin).Within(1f));
                Assert.That(firstCategory.worldBound.width, Is.EqualTo(secondCategory.worldBound.width).Within(1f));
                Assert.That(groupLabel.worldBound.xMax, Is.LessThanOrEqualTo(idCell.worldBound.xMin + 1f),
                    "带数量的组名应受名称列约束，避免在相邻列被裁掉。");
                var split = root.Q("yl-editor-split");
                var left = root.Q("yl-split-left");
                float originalRatio = window.HorizontalSplitPercent;
                window.HorizontalSplitPercent = 0.34f;
                yield return WaitFor(() => Mathf.Abs(left.layout.width - split.layout.width * 0.34f) <= 2,
                    "保持宽窗尺寸，重绘后同步外部设置的分栏比例");
                window.HorizontalSplitPercent = originalRatio;
                yield return WaitFor(() => Mathf.Abs(left.layout.width - split.layout.width * originalRatio) <= 2,
                    "恢复原始分栏比例");
                window.position = new Rect(window.position.position, window.minSize);
                yield return WaitFor(() => root.worldBound.width < 400 && details.worldBound.width > 280 &&
                    tree.worldBound.width == 0 && back.worldBound.width > 10, "窄窗进入详情");
                ClickTab(back);
                yield return WaitFor(() => tree.worldBound.width > 280 && tree.worldBound.width < 400 &&
                    !tree.columns["description"].visible && detailTab.worldBound.width > 10, "窄窗列表折叠描述");
                Assert.That(tree.columns["description"].visible, Is.False);
                Assert.That(tree.layout.width, Is.GreaterThan(280));
                ClickTab(detailTab);
                yield return WaitFor(() => details.worldBound.width > 280 && tree.worldBound.width == 0 &&
                    root.Q<IntegerField>("effect-id")?.worldBound.width > 0, "窄窗返回详情");
                Assert.That(root.Q<IntegerField>("effect-id")?.worldBound.width, Is.GreaterThan(0));
                window.position = new Rect(100, 100, 975, 540);
                Label description = null;
                for (int frame = 0; frame < 60; frame++)
                {
                    window.Repaint();
                    yield return null;
                    description = tree.Query<Label>("effect-cell-description").ToList()
                        .FirstOrDefault(cell => ReferenceEquals(cell.userData, describedEffect));
                    if (description?.worldBound.width > 0 && description.worldBound.Overlaps(tree.worldBound))
                    {
                        break;
                    }
                }
                string layout = $"tree={tree.worldBound}, rows={tree.itemsSource.Count}, " +
                    $"description cells={tree.Query<Label>("effect-cell-description").ToList().Count}, " +
                    $"row={tree.GetRootElementForIndex(2)?.worldBound}, target={description?.worldBound}";
                Assert.That(tree.columns["description"].visible, Is.True, layout);
                Assert.That(description, Is.Not.Null, layout);
                Assert.That(description.text, Is.EqualTo(Description), layout);
                Assert.That(description.resolvedStyle.unityTextOverflowPosition, Is.EqualTo(TextOverflowPosition.Middle), layout);
                Assert.That(description.worldBound.width, Is.GreaterThan(0), layout);
                Assert.That(description.worldBound.Overlaps(tree.worldBound), Is.True, layout);
                Assert.That(window.CurrentEffectData, Is.SameAs(_effect));

                IEnumerator WaitFor(Func<bool> ready, string stage)
                {
                    for (int frame = 0; frame < 90; frame++)
                    {
                        window.Repaint();
                        yield return null;
                        if (ready())
                        {
                            yield break;
                        }
                    }
                    Assert.Fail($"{stage}，窗口 {window.position}，内容 {root.worldBound}，树 {tree.worldBound}，" +
                        $"详情 {details.worldBound}，列表页签 {back.worldBound}，详情页签 {detailTab.worldBound}，" +
                        $"描述列可见 {tree.columns["description"].visible}");
                }

                void ClickTab(Button button)
                {
                    var point = button.worldBound.center;
                    Assert.That(button.enabledInHierarchy && root.worldBound.Contains(point), Is.True, button.name);
                    Mouse(EventType.MouseDown, point);
                    Mouse(EventType.MouseUp, point);
                }

                var id = root.Q<IntegerField>("effect-id");
                id.value = 702;
                Assert.That(_effect.id, Is.EqualTo(701));
                Assert.That(root.Q<Label>("effect-id-error").text, Does.Contain("702"));
                tree.CollapseAll();
                yield return null;
                Assert.That(tree.itemsSource.Count, Is.EqualTo(1));
                tree.ExpandAll();
                yield return null;
                Assert.That(tree.itemsSource.Count, Is.EqualTo(4));
                tree.selectedIndex = 1;
                search.value = "703";
                Assert.That(tree.itemsSource.Count, Is.EqualTo(2));
                Assert.That(window.CurrentEffectData, Is.Null);
                Assert.That(root.Q<IntegerField>("effect-id"), Is.Null);
                search.value = string.Empty;
                Assert.That(tree.itemsSource.Count, Is.EqualTo(4));
                Assert.That(window.CurrentEffectData, Is.SameAs(_effect));

                yield return WaitFor(() => tree.GetRootElementForIndex(3)?.worldBound.height > 0 &&
                    tree.GetRootElementForIndex(1)?.worldBound.height > 0, "清除筛选后重排");
                var end = tree.GetRootElementForIndex(3).worldBound;
                var from = tree.GetRootElementForIndex(1).worldBound.center;
                var to = new Vector2(end.xMin + 55, end.yMax - 2);
                from.x = to.x;
                Mouse(EventType.MouseDown, from);
                Mouse(EventType.MouseDrag, to);
                Assert.That(tree.Q(className: "yl-insertion-line").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                settings.AllEffectDatas.Reverse();
                Mouse(EventType.MouseDrag, to);
                var staleMarker = tree.Q(className: "yl-insertion-line").style.display.value;
                Mouse(EventType.MouseUp, to);
                Assert.That(settings.AllEffectDatas.Select(effect => effect.id), Is.EqualTo(new[] { 703, 702, 701 }));
                settings.AllEffectDatas.Reverse();
                AssertEffectOrder(settings, 701, 702, 703);
                AssertFiles();
                Assert.That(staleMarker, Is.EqualTo(DisplayStyle.None), "来源顺序改变时，释放前就应撤下插入线。");

                void Mouse(EventType type, Vector2 point) =>
                    window.SendEvent(new Event { type = type, mousePosition = point, button = 0, clickCount = 1 });
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(settings);
            }
        }

        [UnityTest]
        public IEnumerator EffectWindowClearsTheSortArrowAfterUndoWithoutSortingAgain()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            AddEffect(settings, 702, 0);
            AddEffect(settings, 703, 37);
            ObserveWrites(() => BuffSettings.Save());
            var window = ScriptableObject.CreateInstance<EffectConfigsWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(100, 100, 975, 540);
                window.CurrentEffectData = _effect;
                window.RefreshList();
                var tree = window.rootVisualElement.Q<MultiColumnTreeView>("effect-tree");
                yield return WaitFor(() => tree.GetRootElementForIndex(1)?.worldBound.width > 0);
                ObserveWrites(() => tree.sortColumnDescriptions.Add(new SortColumnDescription("id", SortDirection.Descending)));
                Assert.That(tree.sortedColumns.Single().direction, Is.EqualTo(SortDirection.Descending));
                AssertEffectOrder(settings, 703, 702, 701);
                ObserveWrites(Undo.PerformUndo);
                yield return WaitFor(() => !tree.sortedColumns.Any());
                AssertEffectOrder(settings, 701, 702, 703);
                AssertSavedEffectOrder(701, 702, 703);

                IEnumerator WaitFor(Func<bool> ready)
                {
                    double deadline = EditorApplication.timeSinceStartup + 5;
                    while (!ready() && EditorApplication.timeSinceStartup < deadline)
                    {
                        window.Repaint();
                        yield return null;
                    }
                    Assert.That(ready(), Is.True);
                }
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(settings);
            }
        }

        private static class Wind
        {
            internal sealed class Aura : EffectData
            {
            }
        }

        private static class Frost
        {
            internal sealed class Aura : EffectData
            {
            }
        }

        [EffectName("Wind+Aura")]
        private sealed class NamedSpell : EffectData
        {
        }

        [EffectName("Aura")]
        private sealed class AuraAlias : EffectData
        {
        }

        [EffectName("Aura · AuraAlias")]
        private sealed class CustomCaption : EffectData
        {
        }

        [Test]
        public void EffectGroupLabelsKeepAuthoredNamesDistinctFromShortTypeNames()
        {
            var captions = EffectGroups.TypeLabels(new[] { typeof(Wind.Aura), typeof(Frost.Aura), typeof(NamedSpell) });
            Assert.That(captions[typeof(NamedSpell)], Is.EqualTo("Wind+Aura"));
            Assert.That(captions[typeof(Frost.Aura)], Is.EqualTo("Frost+Aura"));
            Assert.That(captions[typeof(Wind.Aura)], Does.EndWith("+Wind+Aura"));
            Assert.That(captions.Values, Is.Unique);

            var combined = EffectGroups.TypeLabels(new[] { typeof(Wind.Aura), typeof(AuraAlias), typeof(CustomCaption) });
            Assert.That(combined[typeof(CustomCaption)], Is.EqualTo("Aura · AuraAlias"));
            Assert.That(combined[typeof(AuraAlias)], Does.Contain("AuraAlias"));
            Assert.That(combined.Values, Is.Unique);
        }

        [Test]
        public void EffectGroupLabelsUseUnfilteredTypesAndKeepTheOriginalSelection()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            var wind = ScriptableObject.CreateInstance<Wind.Aura>();
            _ownedObjects.Add(wind);
            wind.id = 702;
            var frost = ScriptableObject.CreateInstance<Frost.Aura>();
            _ownedObjects.Add(frost);
            frost.id = 703;
            settings.AllEffectDatas.AddRange(new EffectData[] { wind, frost });
            settings.UpdateAllEffectDataWithType();
            var groups = new EffectGroups();
            groups.Refresh("", null);
            var original = groups.Visible.Single(group => group.Effects.Contains(wind));
            Assert.That(original.DisplayTitle, Is.EqualTo("Wind+Aura（1）"));
            var other = groups.Visible.Single(group => group.Effects.Contains(frost));
            Assert.That(other.DisplayTitle, Is.EqualTo("Frost+Aura（1）"));
            groups.Refresh(typeof(Wind.Aura).FullName, null);
            var filtered = groups.Visible.Single();
            Assert.That(filtered.DisplayTitle, Is.EqualTo(original.DisplayTitle));
            Assert.That(filtered.TypeName, Is.EqualTo(typeof(Wind.Aura).FullName));
            Assert.That(filtered.Id, Is.EqualTo(original.Id));
            Assert.That(filtered.Effects.Single(), Is.SameAs(wind));
            AssertFiles();
        }

        [UnityTest]
        public IEnumerator ReadOnlyEffectKeepsBasicTextSelectableAndRejectsLateWrites()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            var window = ScriptableObject.CreateInstance<EffectConfigsWindow>();
            var flags = _effect.hideFlags;
            try
            {
                _effect.hideFlags |= HideFlags.NotEditable;
                window.ShowUtility();
                window.position = new Rect(100, 100, 975, 540);
                window.Focus();
                window.CurrentEffectData = _effect;
                window.RefreshList();
                var root = window.rootVisualElement;
                yield return WaitForAccess(true);
                var name = root.Q<TextField>("effect-name");
                var id = root.Q<IntegerField>("effect-id");
                var description = root.Q<TextField>("domain-description");
                Assert.That(root.Q<Label>("effect-readonly").text, Does.Contain("只读").And.Contain("创建副本"));
                Assert.That(name.enabledInHierarchy && id.enabledInHierarchy && description.enabledInHierarchy, Is.True);
                Assert.That(name.isReadOnly && id.isReadOnly && description.isReadOnly, Is.True);
                Assert.That(root.Q("effect-type").enabledInHierarchy, Is.False);
                var section = name.GetFirstAncestorOfType<Foldout>();
                Assert.That(section.Q<Toggle>().enabledInHierarchy, Is.True);
                section.value = false;
                section.value = true;
                _effect.hideFlags = flags;
                window.RefreshList();
                yield return WaitForAccess(false);
                Assert.That(root.Q("effect-readonly"), Is.Null);
                name = root.Q<TextField>("effect-name");
                string original = _effect.effectName;
                name.Focus();
                yield return null;
                name.SelectAll();
                window.SendEvent(new Event { type = EventType.KeyDown, character = 'x' });
                window.SendEvent(new Event { type = EventType.KeyUp, character = 'x' });
                Assert.That(name.text, Is.EqualTo("x"));
                Assert.That(name.value, Is.EqualTo(original));
                _effect.hideFlags |= HideFlags.NotEditable;
                int version = EditorUtility.GetDirtyCount(_effect);
                root.Q<ToolbarSearchField>("gameplay-search").Focus();
                yield return null;
                Assert.That(_effect.effectName, Is.EqualTo(original));
                Assert.That(EditorUtility.GetDirtyCount(_effect), Is.EqualTo(version));
                Assert.That(Matches(_assetFolder + "/Effect.asset", _effectBefore), Is.True);
                AssertFiles();

                IEnumerator WaitForAccess(bool readOnly)
                {
                    for (int frame = 0; frame < 90 && root.Q<TextField>("effect-name")?.isReadOnly != readOnly; frame++)
                    {
                        window.Repaint();
                        yield return null;
                    }
                    Assert.That(root.Q<TextField>("effect-name")?.isReadOnly, Is.EqualTo(readOnly));
                }
            }
            finally
            {
                window.Close();
                _effect.hideFlags = flags;
                Undo.ClearUndo(_effect);
            }
        }

        [UnityTest]
        public IEnumerator EffectWindowRechecksRegistrationAndDelayedValuesBeforeWriting()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            AddEffect(settings, 702, 0, "原说明");
            var registered = settings.AllEffectDatas;
            var target = registered[1];
            Assert.That(settings.GetEffectDataById(702), Is.SameAs(target));
            var window = ScriptableObject.CreateInstance<EffectConfigsWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(100, 100, 975, 540);
                window.Focus();
                window.CurrentEffectData = target;
                window.RefreshList();
                var root = window.rootVisualElement;
                for (int frame = 0; frame < 90 && root.Q<IntegerField>("effect-id")?.value != 702; frame++)
                {
                    window.Repaint();
                    yield return null;
                }
                var name = root.Q<TextField>("effect-name");
                var id = root.Q<IntegerField>("effect-id");
                var description = root.Q<TextField>("domain-description");
                Assert.That(id.value, Is.EqualTo(702));
                Assert.That(name.enabledInHierarchy && id.enabledInHierarchy && description.enabledInHierarchy, Is.True);
                string path = _assetFolder + "/Effect.asset";
                var original = _effectBefore;

                // 只从登记移除。分组、旧 ID 缓存和窗口行仍持有同一份资产。
                registered.Remove(target);
                Edit("已移除", 703);
                AssertUnchanged();
                registered.Clear();
                Edit("空登记", 704);
                Assert.That(registered, Is.Empty, "拒绝旧字段时不能触发空表重扫");
                AssertUnchanged();
                registered.AddRange(new[] { _effect, target });

                var replacement = CreatePayload("-replacement");
                replacement.AllEffectDatas.Add(target);
                SettingsInstance.SetValue(null, replacement);
                Edit("设置已替换", 705);
                AssertUnchanged();
                SettingsInstance.SetValue(null, settings);
                settings.hideFlags = HideFlags.NotEditable;
                Edit("设置只读", 706);
                AssertUnchanged();
                settings.hideFlags = HideFlags.None;

                target.effectName = "外部名称";
                name.value = "旧草稿";
                Assert.That(target.effectName, Is.EqualTo("外部名称"));
                Assert.That(name.value, Is.EqualTo("外部名称"));
                target.id = 707;
                id.value = 708;
                Assert.That(target.id, Is.EqualTo(707));
                Assert.That(id.value, Is.EqualTo(707));
                Assert.That(Matches(path, original), Is.True);

                for (int frame = 0; frame < 90 && root.Q<IntegerField>("effect-id") == id; frame++)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(root.Q<IntegerField>("effect-id"), Is.Not.SameAs(id));
                id = root.Q<IntegerField>("effect-id");
                name = root.Q<TextField>("effect-name");
                description = root.Q<TextField>("domain-description");
                Assert.That(id.value, Is.EqualTo(707));
                Assert.That(name.value, Is.EqualTo("外部名称"));
                Assert.That(window.CurrentEffectData, Is.SameAs(target), "1. 刷新后定位原效果");
                Assert.That(name.enabledInHierarchy && id.enabledInHierarchy && description.enabledInHierarchy, Is.True,
                    "1. 刷新后详情仍可编辑");
                Edit("有效编辑", 709, verifyCommit: true);
                Assert.That(target.effectName, Is.EqualTo("有效编辑"));
                Assert.That(target.id, Is.EqualTo(709));
                Assert.That(target.description, Is.EqualTo("有效编辑"));
                Assert.That(settings.GetEffectDataById(709), Is.SameAs(target));
                Assert.That(settings.GetEffectDataById(702), Is.Null);
                Assert.That(settings.GetEffectDataById(707), Is.Null);
                AssertFiles();

                void Edit(string value, int newId, bool verifyCommit = false)
                {
                    Assert.That(Matches(path, _effectBefore), Is.True);
                    try
                    {
                        description.SetValueWithoutNotify(target.description);
                        description.value = value;
                        if (verifyCommit)
                        {
                            Assert.That(target.description, Is.EqualTo(value), "2. 说明写入");
                            Assert.That(target.effectName, Is.EqualTo("外部名称"), "2. 说明保留外部名称");
                            Assert.That(target.id, Is.EqualTo(707), "2. 说明保留外部 ID");
                        }
                        name.value = value;
                        if (verifyCommit)
                        {
                            string error = root.Q<Label>("effect-name-error").text;
                            Assert.That(target.effectName, Is.EqualTo(value), $"3. 名称写入，输入 {name.value}，提示 {error}");
                            Assert.That(target.description, Is.EqualTo(value), "3. 名称保留新说明");
                        }
                        id.value = newId;
                        if (verifyCommit)
                        {
                            string error = root.Q<Label>("effect-id-error").text;
                            Assert.That(target.id, Is.EqualTo(newId), $"4. ID 写入，输入 {id.value}，提示 {error}");
                            Assert.That(target.effectName, Is.EqualTo(value), "4. ID 保留新名称");
                            Assert.That(target.description, Is.EqualTo(value), "4. ID 保留新说明");
                        }
                    }
                    finally
                    {
                        Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(_effectGuid));
                        _effectBefore = Snapshot(path);
                    }
                }

                void AssertUnchanged()
                {
                    Assert.That(target.description, Is.EqualTo("原说明"));
                    Assert.That(target.effectName, Is.EqualTo("效果 702"));
                    Assert.That(target.id, Is.EqualTo(702));
                    Assert.That(Matches(path, original), Is.True);
                    AssertFiles();
                }
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(target);
            }
        }

        [UnityTest]
        public IEnumerator EffectWindowExcludesCollapsedSelectionsFromDeletion()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            var first = ScriptableObject.CreateInstance<EffectData>();
            _ownedObjects.Add(first);
            first.id = 702;
            first.effectName = "第一组";
            settings.AllEffectDatas.Insert(0, first);
            settings.AllEffectDataWithType.Insert(0, new GroupEffectData { effectDatas = { first } });
            var window = ScriptableObject.CreateInstance<EffectConfigsWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(100, 100, 975, 540);
                window.Focus();
                var root = window.rootVisualElement;
                for (int frame = 0; frame < 90 && !(root.Q("effect-item")?.worldBound.height > 0); frame++)
                {
                    window.Repaint();
                    yield return null;
                }

                var tree = root.Q<MultiColumnTreeView>("effect-tree");
                var search = root.Q<ToolbarSearchField>("gameplay-search");
                var status = root.Q<Label>("gameplay-status");
                Assert.That(tree.itemsSource.Count, Is.EqualTo(3));
                Assert.That(window.CurrentEffectData, Is.SameAs(first));
                search.value = "70";
                Assert.That(tree.itemsSource.Count, Is.EqualTo(4));
                tree.SetSelection(new[] { 1, 3 });
                Assert.That(status.text, Does.Contain("已选择 2 项"));
                search.value = string.Empty;
                Assert.That(tree.itemsSource.Count, Is.EqualTo(3));
                Assert.That(tree.selectedIndices, Is.EqualTo(new[] { 1 }));
                Assert.That(status.text, Does.Contain("已选择 1 项"));
                Assert.That(window.CurrentEffectData, Is.SameAs(first));

                var isVisible = (Func<EffectData, bool>)typeof(EffectConfigsWindow).GetMethod("IsVisible", PrivateInstance)
                    .CreateDelegate(typeof(Func<EffectData, bool>), window);
                Assert.That(isVisible(first), Is.True);
                Assert.That(isVisible(_effect), Is.False);
                Assert.That(EffectAuthoring.CanDeleteFile(_effect), Is.True);
                var targets = new[] { _effect };
                Assert.That(EffectAuthoring.ConfirmDelete(targets, isVisible, (_, _, _, _) =>
                {
                    Assert.Fail("折叠行不能进入删除确认");
                    return false;
                }), Is.False);

                tree.ExpandAll();
                Assert.That(tree.selectedIndices, Is.EqualTo(new[] { 1 }));
                tree.SetSelection(new[] { 1, 3 });
                bool confirmed = false;
                Assert.That(EffectAuthoring.ConfirmDelete(targets, isVisible, (_, _, _, _) =>
                {
                    confirmed = true;
                    tree.CollapseItem(tree.viewController.GetIdForIndex(2));
                    return true;
                }), Is.False);
                Assert.That(confirmed, Is.True);
                Assert.That(status.text, Does.Contain("已选择 1 项"));
                Assert.That(window.CurrentEffectData, Is.SameAs(first));
                Assert.That(settings.AllEffectDatas, Is.EqualTo(new[] { first, _effect }));
                Assert.That(Matches(_assetFolder + "/Effect.asset", _effectBefore), Is.True);
                AssertFiles();
            }
            finally
            {
                window.Close();
            }
        }

        [Test]
        public void EffectOrderSaveConflictPreservesBothListsAndTheForeignFile()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            AddEffect(settings, 702, 0);
            var other = ScriptableObject.CreateInstance<EffectData>();
            _ownedObjects.Add(other);
            WriteSettings(CurrentPath, other);
            var foreign = Snapshot(CurrentPath);
            try
            {
                Assert.Throws<IOException>(() => EffectAuthoring.SortEffects(1, false, _ => true));
                AssertEffectOrder(settings, 701, 702);
                Assert.That(Matches(CurrentPath, foreign), Is.True);
            }
            finally
            {
                Undo.ClearUndo(settings);
            }
        }

        [UnityTest]
        public IEnumerator EffectWindowRejectsSortingAfterSettingsHaveChangedOnDisk()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            AddEffect(settings, 702, 0);
            ObserveWrites(() => BuffSettings.Save());
            var window = ScriptableObject.CreateInstance<EffectConfigsWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(100, 100, 975, 540);
                window.CurrentEffectData = _effect;
                window.RefreshList();
                var root = window.rootVisualElement;
                var tree = root.Q<MultiColumnTreeView>("effect-tree");
                double deadline = EditorApplication.timeSinceStartup + 5;
                while (!(tree.GetRootElementForIndex(2)?.worldBound.width > 0) && EditorApplication.timeSinceStartup < deadline)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(tree.GetRootElementForIndex(2)?.worldBound.width, Is.Positive);
                var foreign = ReplaceSettingsFile();
                ObserveWrites(() => tree.sortColumnDescriptions.Add(new SortColumnDescription("id", SortDirection.Descending)));
                Assert.That(settings.HasFileConflict, Is.True);
                Assert.That(root.Q<Label>("gameplay-status").text, Does.Contain("重新读取"));
                Assert.That(root.Q<Button>("effect-settings").enabledInHierarchy, Is.True);
                AssertEffectOrder(settings, 701, 702);
                Assert.That(Matches(CurrentPath, foreign), Is.True);
                Assert.That(window.CurrentEffectData, Is.SameAs(_effect));
                Assert.That(tree.sortedColumns, Is.Empty, "排序被拒绝后不能显示与原顺序相反的箭头。");
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(settings);
            }
        }

        [Test]
        public void RemovingRegistrationOrChangingFilterDuringConfirmationPreservesTheEffectFile()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            var tree = CreateEffectTree();
            try
            {
                tree.Reload();
                int confirmations = 0;
                tree.ConfirmDelete(new[] { _effect }, (_, message, _, _) =>
                {
                    confirmations++;
                    Assert.That(message, Does.Contain("无法通过 Undo").And.Contain("Buff"));
                    tree.SetFilters("no-match", null);
                    return true;
                });
                tree.ClearFilters();
                var registered = settings.AllEffectDatas;
                tree.ConfirmDelete(new[] { _effect }, (_, _, _, _) =>
                {
                    confirmations++;
                    registered.Remove(_effect);
                    return true;
                });
                Assert.That(confirmations, Is.EqualTo(2));
                Assert.That(registered, Is.Empty);
                Assert.That(AssetDatabase.LoadMainAssetAtPath(_assetFolder + "/Effect.asset"), Is.SameAs(_effect));
                AssertFiles();
            }
            finally
            {
                tree.Dispose();
            }
        }

        private sealed class EffectPickerHost : EditorWindow
        {
        }

        [Test]
        public void InspectorChecksTheExactEffectWithoutCreatingOrRescanningSettings()
        {
            var settings = CreatePayload();
            ObserveWrites(() =>
            {
                Assert.That(EffectConfigsWindow.InspectorOpenIssue(_effect), Does.Contain("效果配置"));
            });
            Assert.That(SettingsInstance.GetValue(null), Is.Null);
            AssertFiles();

            WriteSettings(CurrentPath, settings);
            var before = Snapshot(CurrentPath);
            SettingsInstance.SetValue(null, settings);
            var registered = settings.AllEffectDatas;
            var group = settings.AllEffectDataWithType.Single();
            var other = ScriptableObject.CreateInstance<EffectData>();
            _ownedObjects.Add(other);
            other.id = _effect.id;
            registered.Add(other);
            group.effectDatas.Add(other);
            ObserveWrites(() =>
            {
                Assert.That(EffectConfigsWindow.InspectorOpenIssue(_effect), Is.Null);
                Assert.That(EffectConfigsWindow.InspectorOpenIssue(other), Does.Contain("重复").And.Contain("701"));
                registered.Add(null);
                Assert.That(EffectConfigsWindow.InspectorOpenIssue(_effect), Does.Contain("失效引用"));
                Assert.That(registered, Is.EqualTo(new[] { _effect, other, null }));
                registered.RemoveAt(2);
                group.effectDatas.Clear();
                Assert.That(EffectConfigsWindow.InspectorOpenIssue(_effect), Does.Contain("分组"));
                Assert.That(group.effectDatas, Is.Empty);
                Assert.That(registered, Is.EqualTo(new[] { _effect, other }));

                registered.Clear();
                typeof(BuffSettings).GetField("_lastUpdateTime", PrivateInstance).SetValue(settings, -10f);
                Assert.That(EffectConfigsWindow.InspectorOpenIssue(_effect), Does.Contain("未登记"));
                Assert.That(registered, Is.Empty);
            });
            Assert.That(Matches(CurrentPath, before), Is.True);
            AssertFiles(CurrentPath);
        }

        [Test]
        public void OpeningAnEmptyEffectPickerDoesNotRescanOrSaveTheRegistry()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            var registered = settings.AllEffectDatas;
            registered.Clear();
            typeof(BuffSettings).GetField("_lastUpdateTime", PrivateInstance).SetValue(settings, -10f);
            var picker = new SelectEffectPopWindow(_ => Assert.Fail("浏览空登记不应绑定效果。"), null);
            var host = ScriptableObject.CreateInstance<EffectPickerHost>();
            try
            {
                host.ShowUtility();
                ObserveWrites(() => picker.BuildContent(host.rootVisualElement));
                Assert.That(registered, Is.Empty);
                Assert.That(host.rootVisualElement.Q<MultiColumnListView>("effect-list").itemsSource, Is.Empty);
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(CurrentPath)), Is.False);
                AssertFiles();
            }
            finally
            {
                picker.OnClose();
                host.Close();
            }
        }

        [UnityTest]
        public IEnumerator EffectPickerKeepsTheCandidateVisibleAndCannotRestoreRemovedRegistrations()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            var registered = settings.AllEffectDatas;
            for (int id = 702; id <= 732; id++)
            {
                var effect = ScriptableObject.CreateInstance<EffectData>();
                _ownedObjects.Add(effect);
                effect.id = id;
                effect.effectName = $"效果 {id}";
                effect.description = $"移动速度提高 15%，持续 5 秒。\n第 {id} 项的说明。";
                registered.Add(effect);
            }

            EffectData received = null;
            var picker = new SelectEffectPopWindow(value => received = value, _effect);
            var host = ScriptableObject.CreateInstance<EffectPickerHost>();
            try
            {
                host.ShowUtility();
                host.position = new Rect(40, 40, 500, 200);
                host.Focus();
                picker.BuildContent(host.rootVisualElement);
                var list = host.rootVisualElement.Q<MultiColumnListView>("effect-list");
                var search = host.rootVisualElement.Q<ToolbarSearchField>("effect-search");
                yield return WaitFor(() => ReferenceEquals(list.selectedItem, _effect) &&
                    list.GetRootElementForIndex(1)?.Q<Label>("effect-picker-name")?.worldBound.width > 0);
                var first = list.GetRootElementForIndex(0);
                var second = list.GetRootElementForIndex(1);
                var title = first.Q<Label>("effect-picker-name");
                var mark = first.Q<YLEditorIcon>("effect-picker-current");
                Assert.That(title.text, Is.EqualTo(_effect.effectName));
                Assert.That(mark.ClassListContains("yl-icon-check"), Is.True);
                Assert.That(mark.style.visibility.value, Is.EqualTo(Visibility.Visible));
                Assert.That(mark.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(mark.worldBound.xMin, Is.GreaterThanOrEqualTo(title.worldBound.xMax - 1));
                var nextColumn = first.Q<Label>("effect-picker-category");
                Assert.That(mark.worldBound.xMax, Is.LessThanOrEqualTo(nextColumn.worldBound.xMin + 1));
                var description = second.Q<Label>("effect-picker-description");
                var script = second.Q<Label>("effect-picker-script");
                Assert.That(script.text, Is.EqualTo("基础效果"));
                Assert.That(description.worldBound.width, Is.GreaterThan(script.worldBound.width));
                Assert.That(description.text, Does.Not.Contain("\n"));
                Assert.That(description.tooltip, Does.Contain("ID 702").And.Contain(registered[1].description)
                    .And.Contain(typeof(EffectData).FullName));
                var empty = second.Q<YLEditorIcon>("effect-picker-current");
                Assert.That(empty.style.visibility.value, Is.EqualTo(Visibility.Hidden));
                Assert.That(empty.worldBound.width, Is.EqualTo(mark.worldBound.width).Within(1));
                Assert.That(second.Q<Label>("effect-picker-name").worldBound.width, Is.EqualTo(title.worldBound.width).Within(1));
                list.sortColumnDescriptions.Add(new SortColumnDescription("id", SortDirection.Descending));
                yield return WaitFor(() => list.selectedIndex == 31 && list.GetRootElementForIndex(31) is { } row &&
                    list.Q<ScrollView>().contentViewport.worldBound.Contains(row.worldBound.center));
                Assert.That(list.selectedItem, Is.SameAs(_effect));
                Assert.That(registered[0], Is.SameAs(_effect));
                var sorted = list.GetRootElementForIndex(31);
                Assert.That(sorted.Q("effect-picker-description").tooltip, Does.Contain("ID 701").And.Not.Contain("ID 702"));
                var sortedMark = sorted.Q<YLEditorIcon>("effect-picker-current");
                Assert.That(sortedMark.ClassListContains("yl-icon-check"), Is.True);
                Assert.That(sortedMark.style.visibility.value, Is.EqualTo(Visibility.Visible));

                search.Focus();
                yield return null;
                registered.Remove(_effect);
                PressEnter();
                Assert.That(list.selectedItem, Is.SameAs(registered.Last()));
                Assert.That(list.selectedIndex, Is.Zero);
                Assert.That(received, Is.Null);
                PressEnter();
                Assert.That(received, Is.Null, "按住回车不能写入新候选。");
                host.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Return });

                // 排序之前候选被外部移除，列表高度不变，不能等下一次布局才补首项。
                registered.RemoveAt(registered.Count - 1);
                list.sortColumnDescriptions.Clear();
                yield return WaitFor(() => ReferenceEquals(list.selectedItem, registered[0]));
                Assert.That(list.selectedIndex, Is.Zero);
                host.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.DownArrow });
                Assert.That(list.selectedIndex, Is.Zero);
                Assert.That(received, Is.Null);
                registered.Clear();
                PressEnter();
                Assert.That(received, Is.Null);
                Assert.That(list.itemsSource, Is.Empty);
                Assert.That(registered, Is.Empty);
                AssertFiles();
            }
            finally
            {
                picker.OnClose();
                host.Close();
            }

            void PressEnter() => host.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });

            IEnumerator WaitFor(Func<bool> ready)
            {
                for (int i = 0; i < 60 && !ready(); i++)
                {
                    host.Repaint();
                    yield return null;
                }
                Assert.That(ready(), Is.True);
            }
        }

        [Test]
        public void EffectPickerRejectsAClosedOrReorderedSerializedTarget()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            AddEffect(settings, 702, 0);
            var second = settings.AllEffectDatas[1];
            var buff = ScriptableObject.CreateInstance<BuffConfigData>();
            _ownedObjects.Add(buff);
            buff.effects.AddRange(new[] { _effect, _effect, second });
            var original = buff.effects.ToArray();
            using var serialized = new SerializedObject(buff);
            using var effects = serialized.FindProperty(nameof(BuffConfigData.effects));
            using var row = effects.GetArrayElementAtIndex(1);
            var picker = new SelectEffectPopWindow(row);
            buff.effects.Reverse();
            serialized.Update();
            picker.ApplySelection(second);
            Assert.That(buff.effects, Is.EqualTo(original.Reverse()));
            var closed = new SelectEffectPopWindow(row);
            closed.OnClose();
            closed.ApplySelection(second);
            Assert.That(buff.effects, Is.EqualTo(original.Reverse()));
            var active = new SelectEffectPopWindow(row);
            active.ApplySelection(second);
            Assert.That(buff.effects, Is.EqualTo(new[] { second, second, _effect }));
            Undo.ClearUndo(buff);
            AssertFiles();
        }

        [Test]
        public void EffectPickerRequiresEditableRegistrationAtOpenAndCommit()
        {
            var settings = CreatePayload();
            SettingsInstance.SetValue(null, settings);
            var table = ScriptableObject.CreateInstance<BuffsConfig>();
            var buff = ScriptableObject.CreateInstance<BuffConfigData>();
            _ownedObjects.Add(table);
            _ownedObjects.Add(buff);
            buff.parent = table;
            buff.effects.Add(null);
            table.buffs.Add(buff);
            using var serialized = new SerializedObject(buff);
            using var effects = serialized.FindProperty(nameof(BuffConfigData.effects));
            using var row = effects.GetArrayElementAtIndex(0);
            try
            {
                var detached = new SelectEffectPopWindow(row);
                table.buffs.Remove(buff);
                Reject(detached);
                var unregistered = new SelectEffectPopWindow(row);
                table.buffs.Add(buff);
                Reject(unregistered);

                foreach (var target in new Object[] { table, buff })
                {
                    var locked = new SelectEffectPopWindow(row);
                    target.hideFlags = HideFlags.NotEditable;
                    Reject(locked);
                    var readOnly = new SelectEffectPopWindow(row);
                    target.hideFlags = HideFlags.None;
                    Reject(readOnly);
                }

                var active = new SelectEffectPopWindow(row);
                active.ApplySelection(_effect);
                Assert.That(buff.effects.Single(), Is.SameAs(_effect));
                Assert.That(row.objectReferenceValue, Is.SameAs(_effect));
                AssertFiles();
            }
            finally
            {
                Undo.ClearUndo(buff);
            }

            void Reject(SelectEffectPopWindow picker)
            {
                picker.ApplySelection(_effect);
                picker.OnClose();
                Assert.That(buff.effects.Single(), Is.Null);
                Assert.That(row.objectReferenceValue, Is.Null);
                Assert.That(serialized.hasModifiedProperties, Is.False);
            }
        }

        private static EffectListTree CreateEffectTree()
        {
#if UNITY_6000_2_OR_NEWER
            var state = new UnityEditor.IMGUI.Controls.TreeViewState<int>();
#else
            var state = new UnityEditor.IMGUI.Controls.TreeViewState();
#endif
            return new EffectListTree(state, EffectListTree.CreateDefaultMultiColumnHeaderState());
        }

        private void AddEffect(BuffSettings settings, int id, int category, string description = null)
        {
            var effect = ScriptableObject.CreateInstance<EffectData>();
            effect.id = id;
            effect.type = category;
            effect.effectName = $"效果 {id}";
            effect.description = description;
            effect.name = effect.effectName;
            AssetDatabase.AddObjectToAsset(effect, _effect);
            EditorUtility.SetDirty(_effect);
            AssetDatabase.SaveAssetIfDirty(_effect);
            string path = _assetFolder + "/Effect.asset";
            _effectBefore = Snapshot(path);
            _effectMetaBefore = Snapshot(path + ".meta");
            settings.AllEffectDatas.Add(effect);
            settings.UpdateAllEffectDataWithType();
        }

        private static void AssertEffectOrder(BuffSettings settings, params int[] expected)
        {
            using var serialized = new SerializedObject(settings);
            using var all = serialized.FindProperty("allEffectDatas");
            using var groups = serialized.FindProperty("allEffectDataWithType");
            Assert.That(groups.arraySize, Is.EqualTo(1));
            using var group = groups.GetArrayElementAtIndex(0);
            using var effects = group.FindPropertyRelative("effectDatas");
            Assert.That(ReadEffectIds(all), Is.EqualTo(expected));
            Assert.That(ReadEffectIds(effects), Is.EqualTo(expected));
        }

        private static IEnumerable<int> ReadEffectIds(SerializedProperty effects)
        {
            for (int i = 0; i < effects.arraySize; i++)
            {
                using var item = effects.GetArrayElementAtIndex(i);
                Assert.That(item.objectReferenceValue, Is.InstanceOf<EffectData>());
                yield return ((EffectData)item.objectReferenceValue).id;
            }
        }

        private static void AssertSavedEffectOrder(params int[] expected)
        {
            var loaded = InternalEditorUtility.LoadSerializedFileAndForget(
                global::YLFramework.Testing.PackageTestPaths.Physical(CurrentPath));
            try
            {
                Assert.That(loaded.Length, Is.EqualTo(1));
                Assert.That(loaded[0], Is.TypeOf<BuffSettings>());
                AssertEffectOrder((BuffSettings)loaded[0], expected);
            }
            finally
            {
                foreach (var item in loaded)
                {
                    Object.DestroyImmediate(item);
                }
            }
        }

        private BuffSettings CreatePayload(string suffix = "")
        {
            if (!_effect)
            {
                _assetFolder = "Assets/" + _owner;
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(_assetFolder)) || Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(_assetFolder)) ||
                    File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(_assetFolder + ".meta")), Is.False);
                _assetFolderGuid = AssetDatabase.CreateFolder("Assets", _owner);
                Assert.That(_assetFolderGuid, Is.Not.Empty);
                _effect = ScriptableObject.CreateInstance<EffectData>();
                _ownedObjects.Add(_effect);
                _effect.id = 701;
                _effect.type = 37;
                _effect.effectName = _owner + "-effect";
                AssetDatabase.CreateAsset(_effect, _assetFolder + "/Effect.asset");
                _effectGuid = AssetDatabase.AssetPathToGUID(_assetFolder + "/Effect.asset");
                Assert.That(_effectGuid, Is.Not.Empty);
                _effectBefore = Snapshot(_assetFolder + "/Effect.asset");
                _effectMetaBefore = Snapshot(_assetFolder + "/Effect.asset.meta");
            }

            var settings = ScriptableObject.CreateInstance<BuffSettings>();
            _ownedObjects.Add(settings);
            settings.name = _owner + suffix;
            Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(settings))),
                Is.EqualTo(ScriptGuid), "Current Buff settings retain their MonoScript identity.");
            typeof(BuffSettings).GetField("allEffectTypes", PrivateInstance).SetValue(settings,
                new List<EffectType>
                {
                    new EffectType { type = 37, name = _owner },
                    new EffectType { type = 0, name = "secondary" }
                });
            typeof(BuffSettings).GetField("allEffectDatas", PrivateInstance).SetValue(settings,
                new List<EffectData> { _effect });
            typeof(BuffSettings).GetField("allEffectDataWithType", PrivateInstance).SetValue(settings,
                new List<GroupEffectData> { new GroupEffectData { effectDatas = new List<EffectData> { _effect } } });
            return settings;
        }

        private void AssertPayload(BuffSettings settings)
        {
            Assert.That(settings, Is.Not.Null);
            Assert.That(settings.name, Is.EqualTo(_owner));
            using var serialized = new SerializedObject(settings);
            var types = serialized.FindProperty("allEffectTypes");
            Assert.That(types.arraySize, Is.EqualTo(2));
            Assert.That(types.GetArrayElementAtIndex(0).FindPropertyRelative("type").intValue, Is.EqualTo(37));
            Assert.That(types.GetArrayElementAtIndex(0).FindPropertyRelative("name").stringValue, Is.EqualTo(_owner));
            Assert.That(types.GetArrayElementAtIndex(1).FindPropertyRelative("type").intValue, Is.Zero);
            Assert.That(types.GetArrayElementAtIndex(1).FindPropertyRelative("name").stringValue, Is.EqualTo("secondary"));
            var effects = serialized.FindProperty("allEffectDatas");
            var groups = serialized.FindProperty("allEffectDataWithType");
            Assert.That(effects.arraySize, Is.EqualTo(1));
            Assert.That(groups.arraySize, Is.EqualTo(1));
            var groupedEffects = groups.GetArrayElementAtIndex(0).FindPropertyRelative("effectDatas");
            Assert.That(groupedEffects.arraySize, Is.EqualTo(1));
            Assert.That(effects.GetArrayElementAtIndex(0).objectReferenceValue, Is.EqualTo(_effect));
            Assert.That(groupedEffects.GetArrayElementAtIndex(0).objectReferenceValue, Is.EqualTo(_effect));
            Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(
                effects.GetArrayElementAtIndex(0).objectReferenceValue)), Is.EqualTo(_effectGuid));
            Assert.That(_effect.id, Is.EqualTo(701));
            Assert.That(_effect.type, Is.EqualTo(37));
            Assert.That(_effect.effectName, Is.EqualTo(_owner + "-effect"));
            Assert.That(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(CurrentPath)), Does.Contain(_effectGuid));
        }

        private static FieldInfo ProviderField(string name)
        {
            var field = typeof(BuffSettingsProvider).GetField(name, PrivateInstance);
            Assert.That(field, Is.Not.Null, name);
            return field;
        }

        private BuffSettingsProvider CacheProviderBindings(BuffSettings settings)
        {
            var provider = BuffSettingsProvider.Instance;
            var serialized = new SerializedObject(settings);
            _ownedSerializedObjects.Add(serialized);
            var property = serialized.FindProperty("allEffectTypes");
            ProviderField("_serializedObject").SetValue(provider, serialized);
            ProviderField("_reorderableListType").SetValue(provider, new ReorderableList(serialized, property));
            foreach (string name in ProviderCaches)
            {
                Assert.That(ProviderField(name).GetValue(provider), Is.Not.Null, name);
            }
            return provider;
        }

        private static void AssertProviderCachesCleared(BuffSettingsProvider provider)
        {
            foreach (string name in ProviderCaches)
            {
                Assert.That(ProviderField(name).GetValue(provider), Is.Null, name);
            }
        }

        private void WriteSettings(string path, params Object[] objects)
        {
            Assert.That(path == LegacyPath || path == CurrentPath, Is.True);
            Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)) || Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)), Is.False);
            Directory.CreateDirectory(global::YLFramework.Testing.PackageTestPaths.Physical(SettingsDirectory));
            string temporary = Path.Combine(SettingsDirectory, _owner + "-serialized-" + Guid.NewGuid().ToString("N") + ".asset");
            Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(temporary)) || Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(temporary)), Is.False);
            InternalEditorUtility.SaveToSerializedFileAndForget(objects, temporary, true);
            var serialized = Snapshot(temporary);
            _ownedFiles.Add(Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical(temporary)), serialized);
            try
            {
                ObserveWrites(() =>
                {
                    using var output = new FileStream(global::YLFramework.Testing.PackageTestPaths.Physical(path), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    _ownedFiles.Add(Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical(path)), (Array.Empty<byte>(), File.GetLastWriteTimeUtc(path)));
                    output.Write(serialized.Bytes, 0, serialized.Bytes.Length);
                });
            }
            finally
            {
                bool unchanged = Matches(temporary, serialized);
                if (unchanged)
                {
                    File.Delete(global::YLFramework.Testing.PackageTestPaths.Physical(temporary));
                }
                Assert.That(unchanged, Is.True, "Refusing to delete a changed serialization fixture: " + temporary);
            }
        }

        private void ObserveWrites(Action action)
        {
            var before = SettingsEntries();
            TrackCachedSettings();
            try
            {
                action();
            }
            finally
            {
                TrackCachedSettings();
                // Only these two absent-at-SetUp paths can be outputs of the synchronous invocation.
                foreach (string path in new[] { LegacyPath, CurrentPath }.Select(Path.GetFullPath))
                {
                    if (File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)) && (_ownedFiles.ContainsKey(path) || !before.Contains(path)))
                    {
                        _ownedFiles[path] = Snapshot(path);
                    }
                }

            }
        }

        private void TrackCachedSettings()
        {
            var instance = (BuffSettings)SettingsInstance.GetValue(null);
            if (instance && instance != _previousSettings && !_ownedObjects.Contains(instance))
            {
                _ownedObjects.Add(instance);
            }
        }

        private void AssertFiles(params string[] paths)
        {
            Assert.That(SettingsEntries(), Is.EquivalentTo(_initialEntries.Concat(paths.Select(Path.GetFullPath))));
        }

        private static string[] SettingsEntries()
        {
            return Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(SettingsDirectory))
                ? Directory.GetFileSystemEntries(global::YLFramework.Testing.PackageTestPaths.Physical(SettingsDirectory)).Select(Path.GetFullPath).ToArray()
                : Array.Empty<string>();
        }

        private static (byte[] Bytes, DateTime Written) Snapshot(string path)
        {
            return (File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path)), File.GetLastWriteTimeUtc(path));
        }

        private static bool Matches(string path, (byte[] Bytes, DateTime Written) snapshot)
        {
            return File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(path)) && File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(path)).SequenceEqual(snapshot.Bytes) &&
                File.GetLastWriteTimeUtc(path) == snapshot.Written;
        }
    }
}
