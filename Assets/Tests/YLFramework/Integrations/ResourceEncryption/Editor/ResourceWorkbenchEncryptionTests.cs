using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Resource;
using YLFramework.Resource.Encryption.Editor;
using Object = UnityEngine.Object;

namespace YLFramework.Resource.Encryption.Tests
{
    [Category("YL.Resource.WorkbenchEncryption")]
    public sealed class ResourceWorkbenchEncryptionTests
    {
        private const string EncryptionPackage = "com.kano.ylframework.resource-encryption";
        private const string DefaultRegistration = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
        private const string LegacyRegistration = AddressableAssetSettingsDefaultObject.kDefaultConfigAssetName;
        private const string EmbeddedLoadPath = "{UnityEngine.AddressableAssets.Addressables.RuntimePath}/yl-encrypted";
        private const string ValidKeyId = "fixture-key-identifier";
        private const string InvalidKeyId = "invalid fixture identifier";

        private Object[] _previousSelection;
        private FieldInfo _defaultCache;
        private object _previousCache;
        private Object _previousRegistration;
        private Object _previousLegacyRegistration;
        private string _fixturePath;
        private AddressableAssetSettings _settings;
        private ResourceWorkbenchWindow _window;
        private int _profileEvaluations;

        [SetUp]
        public void SetUp()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            _previousSelection = Selection.objects;
            _defaultCache = typeof(AddressableAssetSettingsDefaultObject).GetField("s_DefaultSettingsObject",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(_defaultCache, Is.Not.Null);
            _previousCache = _defaultCache.GetValue(null);
            EditorBuildSettings.TryGetConfigObject(DefaultRegistration, out _previousRegistration);
            EditorBuildSettings.TryGetConfigObject(LegacyRegistration, out _previousLegacyRegistration);

            var folder = "YLWorkbenchEncryption-" + Guid.NewGuid().ToString("N");
            _fixturePath = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", folder));
            Assert.That(_fixturePath, Is.Not.Empty);
            _settings = AddressableAssetSettings.Create(_fixturePath, "Settings", true, true);
            _settings.DisableCatalogUpdateOnStartup = true;
            SaveSettings();

            var registration = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
            using var data = new SerializedObject(registration);
            data.FindProperty("m_AddressableAssetSettingsGuid").stringValue =
                AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings));
            data.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.CreateAsset(registration, _fixturePath + "/DefaultObject.asset");
            EditorBuildSettings.RemoveConfigObject(LegacyRegistration);
            EditorBuildSettings.AddConfigObject(DefaultRegistration, registration, true);
            _defaultCache.SetValue(null, null);
        }

        [TearDown]
        public void TearDown()
        {
            if (_window)
            {
                _window.Close();
            }
            if (_defaultCache == null)
            {
                return;
            }

            try
            {
                Selection.objects = _previousSelection;
                EditorBuildSettings.RemoveConfigObject(DefaultRegistration);
                RestoreRegistration(DefaultRegistration, _previousRegistration);
                RestoreRegistration(LegacyRegistration, _previousLegacyRegistration);
                if (!string.IsNullOrEmpty(_fixturePath))
                {
                    AssetDatabase.DeleteAsset(_fixturePath);
                }
            }
            finally
            {
                _defaultCache.SetValue(null, _previousCache);
            }
        }

        [UnityTest]
        public IEnumerator RealOptionalAssemblyHasNoEmptyWorkbenchEntryOrReverseDependency()
        {
            var extension = typeof(EncryptedDeliveryWorkbenchExtension).Assembly;
            Assert.That(UnityEditor.PackageManager.PackageInfo.FindForAssembly(extension)?.name, Is.EqualTo(EncryptionPackage));
            Assert.That(TypeCache.GetTypesDerivedFrom<IResourceWorkbenchExtension>(),
                Does.Contain(typeof(EncryptedDeliveryWorkbenchExtension)));
            var mainEditor = typeof(ResourceWorkbenchWindow).Assembly;
            Assert.That(extension.GetReferencedAssemblies().Select(assembly => assembly.Name),
                Does.Contain(mainEditor.GetName().Name));
            Assert.That(mainEditor.GetReferencedAssemblies().Any(assembly =>
                assembly.Name.StartsWith("YLFramework.Resource.Encryption", StringComparison.Ordinal)), Is.False);
            Assert.That(UnityEditor.Compilation.CompilationPipeline.GetAssemblies(UnityEditor.Compilation.AssembliesType.Player)
                .Select(assembly => assembly.name), Does.Not.Contain(extension.GetName().Name));

            yield return OpenDelivery(_settings);
            var root = _window.rootVisualElement;
            Assert.That(root.Q("workbench-delivery-extensions"), Is.Null);
            Assert.That(root.Q("workbench-delivery-build-notices"), Is.Null);
        }

        [Test]
        public void SharedExtractionRejectsProtectionOrCustomProvidersOnEitherSide()
        {
            var protectedGroup = CreateProtected("Protected", EncryptedBundleDeliveryMode.Embedded,
                ValidKeyId, EmbeddedLoadPath);
            var custom = _settings.CreateGroup("Custom", false, false, false, null, typeof(BundledAssetGroupSchema));
            SetBundleProvider(custom.GetSchema<BundledAssetGroupSchema>(), typeof(EncryptedAssetBundleProvider));
            var ordinary = _settings.DefaultGroup;
            SaveSettings();

            // 选装测试程序集没有主包内部访问权。直接核对来源和目标共用的判定，主包不引用选装程序集。
            var type = typeof(ResourceWorkbenchWindow).Assembly.GetType("YLFramework.Editor.Resource.ResourceBuildAnalysis", true);
            var validate = type.GetMethod("GroupIssue", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(validate, Is.Not.Null);
            Assert.That(Issue(ordinary), Is.Null);
            Assert.That(Issue(protectedGroup), Does.Contain("交付保护"));
            Assert.That(Issue(custom), Does.Contain("交付保护"));
            SetBundleProvider(protectedGroup.GetSchema<BundledAssetGroupSchema>(), typeof(AssetBundleProvider));
            Assert.That(Issue(protectedGroup), Does.Contain("交付保护"),
                "The protection schema alone must also prevent extraction.");
            Assert.That(protectedGroup.entries, Is.Empty);
            Assert.That(custom.entries, Is.Empty);

            string Issue(AddressableAssetGroup group) => (string)validate.Invoke(null, new object[] { group, null });
        }

        [UnityTest]
        public IEnumerator MatchedProviderShowsOneCompactBoundaryInEachOrdinaryBuildArea()
        {
            var group = CreateProtected("Shared", EncryptedBundleDeliveryMode.Embedded, ValidKeyId, EmbeddedLoadPath);
            SaveSettings();
            yield return OpenDelivery(_settings);
            var root = _window.rootVisualElement;
            var card = root.Q("workbench-delivery-extension");
            Assert.That(FindRow(card, group.name).Q(className: "yl-delivery-dot-ready"), Is.Not.Null);
            Assert.That(RowText(card, "保护组"), Does.Contain("共 1 个").And.Contain("参与构建 1 个"));
            Assert.That(RowText(card, group.name), Does.Contain("随包").And.Contain("公有依赖豁免 0 项"));
            Assert.That(TextIn(card), Does.Not.Contain("EncryptedBundleExporter").And.Not.Contain("BuildVersioned"));
            Assert.That(card.Query("workbench-delivery-extension-row").ToList(), Has.Count.EqualTo(2));
            AssertBuildBoundary(root.Q("workbench-delivery-full"));
            AssertBuildBoundary(root.Q("workbench-delivery-update"));
        }

        [UnityTest]
        public IEnumerator RealConfigurationsReportModesParticipationAndBothProviderMismatches()
        {
            var embedded = CreateProtected("Embedded protected", EncryptedBundleDeliveryMode.Embedded,
                ValidKeyId, EmbeddedLoadPath);
            var remote = CreateProtected("Remote protected", EncryptedBundleDeliveryMode.RemoteHttps,
                ValidKeyId, "https://example.invalid/releases/a/");
            var excluded = CreateProtected("Excluded protected", EncryptedBundleDeliveryMode.RemoteHttps,
                "", "http://example.invalid/releases/a/");
#if YL_ADDRESSABLES_5
            excluded.IncludeInBuild = false;
#else
            excluded.GetSchema<BundledAssetGroupSchema>().IncludeInBuild = false;
#endif
            var noPacked = _settings.CreateGroup("No Bundled schema", false, false, false,
                null, typeof(EncryptedBundleGroupSchema));
            SetProtection(noPacked.GetSchema<EncryptedBundleGroupSchema>(), EncryptedBundleDeliveryMode.Embedded,
                InvalidKeyId, new string('a', 32), new string('a', 32), "fixture-invalid-guid");
            var wrongProvider = CreateProtected("Wrong Bundle provider", EncryptedBundleDeliveryMode.Embedded,
                ValidKeyId, EmbeddedLoadPath);
            var stockBundled = wrongProvider.GetSchema<BundledAssetGroupSchema>();
            SetBundleProvider(stockBundled, typeof(AssetBundleProvider));
            stockBundled.Compression = BundledAssetGroupSchema.BundleCompressionMode.LZMA;
            stockBundled.UseAssetBundleCache = true;
            var reverse = _settings.CreateGroup("Missing protection schema", false, false, false,
                null, typeof(BundledAssetGroupSchema));
            SetBundleProvider(reverse.GetSchema<BundledAssetGroupSchema>(), typeof(EncryptedAssetBundleProvider));
            var originalDefault = _settings.DefaultGroup;
            var defaultSchema = originalDefault.AddSchema<EncryptedBundleGroupSchema>();
            SetProtection(defaultSchema, EncryptedBundleDeliveryMode.Embedded, ValidKeyId);
            SaveSettings();

            yield return OpenDelivery(_settings);
            var root = _window.rootVisualElement;
            var card = root.Q("workbench-delivery-extension");
            Assert.That(card, Is.Not.Null);
            Assert.That(TextIn(card), Does.Contain("加密交付概览"));
            Assert.That(RowText(card, "保护组"), Does.Contain("共 6 个").And.Contain("参与构建 4 个"));
            Assert.That(RowText(card, embedded.name), Does.StartWith("随包 · "));
            Assert.That(RowText(card, embedded.name), Does.Contain("keyId 格式有效").And.Contain("公有依赖豁免 0 项"));
            Assert.That(RowText(card, remote.name), Does.StartWith("远端 HTTPS · ").And.Contain("keyId 格式有效"));
            var excludedDetail = RowText(card, excluded.name);
            Assert.That(excludedDetail,
                Does.Contain("未参与构建").And.Contain("keyId 缺失").And.Contain("HTTPS 发布子目录"));
#if YL_ADDRESSABLES_5
            Assert.That(excludedDetail, Does.Contain("请在分组上启用参与构建（Include in Build）")
                .And.Not.Contain("请启用 BundledAssetGroupSchema").And.Not.Contain("请启用 EncryptedBundleGroupSchema"));
#else
            Assert.That(excludedDetail, Does.Contain("请在 BundledAssetGroupSchema 中启用参与构建（Include in Build）"));
#endif
            Assert.That(RowText(card, noPacked.name),
                Does.Contain("缺少 BundledAssetGroupSchema").And.Contain("keyId 格式无效")
                    .And.Contain("公有依赖豁免 3 项").And.Contain("无效或重复"));
            Assert.That(RowText(card, wrongProvider.name),
                Does.Contain("需要配套的加密 Bundle Provider").And.Contain("请使用 LZ4"));
            Assert.That(RowText(card, reverse.name), Does.Contain("缺少 EncryptedBundleGroupSchema"));
            Assert.That(FindRow(card, wrongProvider.name).Q(className: "yl-delivery-dot-warning"), Is.Not.Null);
            Assert.That(FindRow(card, reverse.name).Q(className: "yl-delivery-dot-warning"), Is.Not.Null);
            Assert.That(RowText(card, originalDefault.name), Does.Contain("请保留普通默认分组"));
            Assert.That(TextIn(card), Does.Not.Contain(ValidKeyId).And.Not.Contain(InvalidKeyId)
                .And.Not.Contain("fixture-invalid-guid").And.Not.Contain("example.invalid"));

            var locate = FindRow(card, reverse.name).Q<Button>("workbench-delivery-extension-locate");
            Submit(locate);
            Assert.That(Selection.activeObject, Is.SameAs(reverse));
        }

#if YL_ADDRESSABLES_5
        [UnityTest]
        public IEnumerator EffectiveParticipationRequiresEnabledBundleAndProtectionSchemas()
        {
            var disabledBundle = CreateProtected("Disabled Bundle schema", EncryptedBundleDeliveryMode.Embedded,
                ValidKeyId, EmbeddedLoadPath);
            disabledBundle.GetSchema<BundledAssetGroupSchema>().IsEnabled = false;
            Assert.That(disabledBundle.IncludeInBuild, Is.True);

            var disabledProtection = CreateProtected("Disabled protection schema", EncryptedBundleDeliveryMode.Embedded,
                ValidKeyId, EmbeddedLoadPath);
            disabledProtection.GetSchema<EncryptedBundleGroupSchema>().IsEnabled = false;
            Assert.That(disabledProtection.IncludeInBuild, Is.True);
            Assert.That(disabledProtection.GetSchema<BundledAssetGroupSchema>().IsEnabled, Is.True);

            var enabled = CreateProtected("Enabled protected group", EncryptedBundleDeliveryMode.Embedded,
                ValidKeyId, EmbeddedLoadPath);
            SaveSettings();

            yield return OpenDelivery(_settings);
            var card = _window.rootVisualElement.Q("workbench-delivery-extension");
            Assert.That(RowText(card, "保护组"), Does.Contain("共 3 个").And.Contain("参与构建 1 个"));
            Assert.That(RowText(card, disabledBundle.Name), Does.Contain("未参与构建")
                .And.Contain("请启用 BundledAssetGroupSchema").And.Not.Contain("请在分组上启用参与构建")
                .And.Not.Contain("请启用 EncryptedBundleGroupSchema"));
            Assert.That(RowText(card, disabledProtection.Name), Does.Contain("未参与构建")
                .And.Contain("请启用 EncryptedBundleGroupSchema").And.Not.Contain("请在分组上启用参与构建")
                .And.Not.Contain("请启用 BundledAssetGroupSchema"));
            Assert.That(RowText(card, enabled.Name), Does.Contain("参与构建").And.Not.Contain("未参与构建")
                .And.Not.Contain("请启用").And.Not.Contain("请在分组上启用参与构建"));
        }
#endif

        [UnityTest]
        public IEnumerator MalformedProviderIdentityAndInvalidKeyIdAreReportedIndependently()
        {
            var malformed = CreateProtected("Malformed provider identity", EncryptedBundleDeliveryMode.Embedded,
                ValidKeyId, EmbeddedLoadPath);
            var badKey = CreateProtected("Invalid identifier only", EncryptedBundleDeliveryMode.Embedded,
                InvalidKeyId, EmbeddedLoadPath);
            var shortName = CreateProtected("Short provider identity", EncryptedBundleDeliveryMode.Embedded,
                ValidKeyId, EmbeddedLoadPath);
            var provider = typeof(EncryptedAssetBundleProvider);
            const string InvalidQualifier = "invalid-fixture-qualifier";
            SetBundleProvider(malformed.GetSchema<BundledAssetGroupSchema>(), provider,
                provider.Assembly.GetName().Name + ", " + InvalidQualifier);
            SetBundleProvider(shortName.GetSchema<BundledAssetGroupSchema>(), provider, provider.Assembly.GetName().Name);
            SaveSettings();

            yield return OpenDelivery(_settings);
            var root = _window.rootVisualElement;
            var malformedRow = FindRow(root, malformed.name);
            var keyRow = FindRow(root, badKey.name);
            var shortNameRow = FindRow(root, shortName.name);
            Assert.That(malformedRow.Q(className: "yl-delivery-dot-warning"), Is.Not.Null);
            Assert.That(RowText(root, malformed.name), Does.Contain("需要配套的加密 Bundle Provider").And.Contain("keyId 格式有效"));
            Assert.That(keyRow.Q(className: "yl-delivery-dot-warning"), Is.Not.Null);
            Assert.That(RowText(root, badKey.name), Does.Contain("keyId 格式无效").And.Contain("请修正 keyId 格式"));
            Assert.That(shortNameRow.Q(className: "yl-delivery-dot-ready"), Is.Not.Null);
            Assert.That(TextIn(root.Q("workbench-delivery-extension")), Does.Not.Contain(InvalidKeyId)
                .And.Not.Contain(InvalidQualifier));
        }

        [UnityTest]
        public IEnumerator OpeningAndRefreshingKeepAssetsReadOnlyAndLeaveOrdinaryBuildAdvisory()
        {
            var group = CreateProtected("Protected group", EncryptedBundleDeliveryMode.Embedded,
                ValidKeyId, EmbeddedLoadPath);
            var packed = group.GetSchema<BundledAssetGroupSchema>();
            ConfigureLoadPath(packed, "[Phase3ExternalProfileProperty]");
            var evaluator = typeof(AddressableAssetProfileSettings).GetField("onProfileStringEvaluation",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(evaluator, Is.Not.Null);
            var callback = typeof(ResourceWorkbenchEncryptionTests).GetMethod(nameof(EvaluateProfile),
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(callback, Is.Not.Null);
            var previousEvaluator = (Delegate)evaluator.GetValue(_settings.profileSettings);
            evaluator.SetValue(_settings.profileSettings,
                Delegate.Combine(previousEvaluator, Delegate.CreateDelegate(evaluator.FieldType, this, callback)));
            var config = group.GetSchema<EncryptedBundleGroupSchema>();
            SaveSettings();
            SetProtection(config, EncryptedBundleDeliveryMode.Embedded, "locally-edited-fixture-identifier");

            try
            {
                var tracked = new Object[] { _settings, group, packed, config };
                var paths = tracked.Select(AssetDatabase.GetAssetPath)
                    .SelectMany(path => new[] { path, path + ".meta" }).ToArray();
                var before = paths.ToDictionary(path => path, File.ReadAllBytes, StringComparer.Ordinal);
                var dirty = tracked.Select(EditorUtility.IsDirty).ToArray();
                Assert.That(dirty, Is.EqualTo(new[] { false, false, false, true }));
                _profileEvaluations = 0;
                yield return OpenDelivery(_settings);
                var root = _window.rootVisualElement;
                Assert.That(RowText(root, group.name), Does.Contain("需正式预检"));
                Assert.That(TextIn(root.Q("workbench-delivery-extension")), Does.Not.Contain("Phase3ExternalProfileProperty"));
                Submit(root.Q<Button>("workbench-delivery-recheck"));
                Assert.That(RowText(root, group.name), Does.Contain("需正式预检"));
                Assert.That(_profileEvaluations, Is.Zero);
                Assert.That(tracked.Select(EditorUtility.IsDirty), Is.EqualTo(dirty));
                foreach (var path in paths)
                {
                    Assert.That(File.ReadAllBytes(path), Is.EqualTo(before[path]), path);
                }

                AssertBuildBoundary(root.Q("workbench-delivery-full"));
                AssertBuildBoundary(root.Q("workbench-delivery-update"));
                Assert.That(TextIn(root.Q("workbench-build-check-GroupsAndSchemasSaved")), Does.Contain("受阻"));
                AssetDatabase.SaveAssetIfDirty(config);
                yield return WaitFor(() => !EditorUtility.IsDirty(config) &&
                    TextIn(root.Q("workbench-build-check-GroupsAndSchemasSaved")).Contains("通过 · 已保存"));
                var configPath = AssetDatabase.GetAssetPath(config);
                Assert.That(File.ReadAllBytes(configPath), Is.Not.EqualTo(before[configPath]));
                Submit(root.Q<Button>("workbench-delivery-recheck"));

                var archive = Path.GetFullPath(_fixturePath + "/OrdinaryContentState.bin");
                root.Q<TextField>("workbench-full-path").value = archive;
                Submit(root.Q<Button>("workbench-full-build"));
                var dialog = root.Q("workbench-build-confirmation");
                Assert.That(dialog, Is.Not.Null, TextIn(root.Q("workbench-delivery-preflight")));
                AssertBuildBoundary(dialog);
                Submit(dialog.Q<Button>("workbench-build-cancel"));
                Assert.That(root.Q("workbench-build-confirmation"), Is.Null);
                Assert.That(File.Exists(archive) || File.Exists(archive + ".meta"), Is.False);
                Assert.That(_profileEvaluations, Is.Zero);
            }
            finally
            {
                evaluator.SetValue(_settings.profileSettings, previousEvaluator);
            }
        }

        [UnityTest]
        public IEnumerator LegacyProfileAndInheritedSchemaStayUnresolvedWithoutChangingSettings()
        {
            var group = CreateProtected("Inherited schema", EncryptedBundleDeliveryMode.Embedded,
                ValidKeyId, EmbeddedLoadPath);
            var packed = group.GetSchema<BundledAssetGroupSchema>();
            using var schemaData = new SerializedObject(packed);
            var inherits = schemaData.FindProperty("m_UseDefaultSchemaSettings");
            if (inherits != null)
            {
                inherits.boolValue = true;
                schemaData.ApplyModifiedPropertiesWithoutUndo();
            }
            const string LegacyValue = "phase3-preserved-legacy-profile-variable";
            var profiles = _settings.profileSettings;
            profiles.CreateValue(AddressableAssetProfileSettings.customEntryString, LegacyValue);
            SaveSettings();

            var settingsPath = AssetDatabase.GetAssetPath(_settings);
            var before = File.ReadAllBytes(settingsPath);
            var metadata = File.ReadAllBytes(settingsPath + ".meta");
            var isSettingsDirty = EditorUtility.IsDirty(_settings);
            var versionField = typeof(AddressableAssetProfileSettings).GetField("m_ProfileVersion",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(versionField, Is.Not.Null);
            var originalVersion = (int)versionField.GetValue(profiles);
            Assert.That(originalVersion, Is.GreaterThanOrEqualTo(1));
            Selection.objects = Array.Empty<Object>();

            try
            {
                // 在导入和保存之后构造旧表，从工程默认入口打开以免触发官方 Inspector 的自动迁移。
                versionField.SetValue(profiles, 0);
                using var settingsData = new SerializedObject(_settings);
                Assert.That(settingsData.FindProperty("m_ProfileSettings.m_ProfileVersion").intValue, Is.Zero);
                var serializedBefore = EditorJsonUtility.ToJson(_settings);
                Assert.That(serializedBefore, Does.Contain(LegacyValue));

                yield return OpenDelivery(null);
                var root = _window.rootVisualElement;
                var row = RowText(root, group.name);
                Assert.That(row, Does.Contain("LoadPath").And.Contain("需正式预检"));
                if (inherits != null)
                {
                    Assert.That(row, Does.Contain("继承了默认 Schema 设置"));
                }
                Assert.That(TextIn(root.Q("workbench-build-check-Profile")), Does.Contain("受阻"));

                Submit(root.Q<Button>("workbench-delivery-recheck"));
                Assert.That(RowText(root, group.name), Is.EqualTo(row));
#if !UNITY_6000_0_OR_NEWER
                Assert.That(TextIn(root.Q("workbench-build-check-Configuration")), Does.Contain("受阻"));
                Assert.That(ResourceAddressablesAuthoring.Validate(_settings),
                    Does.Contain("Addressables 1.29 Catalog key validation requires a confirmed current Profile format."));
#endif
                settingsData.Update();
                Assert.That(settingsData.FindProperty("m_ProfileSettings.m_ProfileVersion").intValue, Is.Zero);
                Assert.That(versionField.GetValue(profiles), Is.Zero);
                Assert.That(EditorJsonUtility.ToJson(_settings), Is.EqualTo(serializedBefore));
                Assert.That(EditorUtility.IsDirty(_settings), Is.EqualTo(isSettingsDirty));
                Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(before));
                Assert.That(File.ReadAllBytes(settingsPath + ".meta"), Is.EqualTo(metadata));
            }
            finally
            {
                versionField.SetValue(profiles, originalVersion);
            }
        }

        private static void RestoreRegistration(string name, Object value)
        {
            if (value)
            {
                EditorBuildSettings.AddConfigObject(name, value, true);
            }
        }

        private AddressableAssetGroup CreateProtected(string groupName, EncryptedBundleDeliveryMode mode, string keyId, string loadPath)
        {
            var group = _settings.CreateGroup(groupName, false, false, false, null,
                typeof(BundledAssetGroupSchema), typeof(EncryptedBundleGroupSchema));
            SetProtection(group.GetSchema<EncryptedBundleGroupSchema>(), mode, keyId);
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            SetBundleProvider(schema, typeof(EncryptedAssetBundleProvider));
            schema.Compression = BundledAssetGroupSchema.BundleCompressionMode.LZ4;
            schema.UseAssetBundleCache = false;
            schema.BundleNaming = BundledAssetGroupSchema.BundleNamingStyle.AppendHash;
            ConfigureLoadPath(schema, loadPath);
            return group;
        }

        private void ConfigureLoadPath(BundledAssetGroupSchema schema, string loadPath)
        {
            var variableName = "Phase3Fixture" + Guid.NewGuid().ToString("N");
            var id = _settings.profileSettings.CreateValue(variableName, loadPath);
            Assert.That(schema.LoadPath.SetVariableById(_settings, id), Is.True);
        }

        private static void SetBundleProvider(BundledAssetGroupSchema schema, Type provider, string assemblyName = null)
        {
            using var data = new SerializedObject(schema);
            data.FindProperty("m_AssetBundleProviderType.m_AssemblyName").stringValue = assemblyName ?? provider.Assembly.FullName;
            data.FindProperty("m_AssetBundleProviderType.m_ClassName").stringValue = provider.FullName;
            data.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void SetProtection(EncryptedBundleGroupSchema schema, EncryptedBundleDeliveryMode mode,
            string keyId, params string[] exemptions)
        {
            using var data = new SerializedObject(schema);
            data.FindProperty("keyId").stringValue = keyId;
            data.FindProperty("deliveryMode").intValue = (int)mode;
            var guids = data.FindProperty("publicDependencyGuids");
            guids.arraySize = exemptions.Length;
            for (var i = 0; i < exemptions.Length; i++)
            {
                guids.GetArrayElementAtIndex(i).stringValue = exemptions[i];
            }
            data.ApplyModifiedPropertiesWithoutUndo();
        }

        private string EvaluateProfile(string key)
        {
            if (key == "Phase3ExternalProfileProperty")
            {
                _profileEvaluations++;
            }
            return null;
        }

        private void SaveSettings()
        {
            foreach (var group in _settings.groups.Where(group => group))
            {
                foreach (var schema in group.Schemas.Where(schema => schema))
                {
                    AssetDatabase.SaveAssetIfDirty(schema);
                }
                AssetDatabase.SaveAssetIfDirty(group);
            }
            AssetDatabase.SaveAssetIfDirty(_settings);
        }

        private IEnumerator OpenDelivery(Object selection)
        {
            Selection.objects = selection ? new[] { selection } : Array.Empty<Object>();
            ResourceWorkbenchWindow.OpenWorkbench();
            _window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
            var root = _window.rootVisualElement;
            yield return WaitFor(() => root.Q("workbench-tab-delivery")?.panel != null);
#if UNITY_6000_0_OR_NEWER
            root.Q<TabView>("workbench-pages").activeTab = root.Q<Tab>("workbench-tab-delivery");
#else
            Submit(root.Q<Button>("workbench-tab-delivery"));
#endif
            Assert.That(root.Q("workbench-delivery-preflight"), Is.Not.Null);
        }

        private static IEnumerator WaitFor(Func<bool> predicate)
        {
            var until = EditorApplication.timeSinceStartup + 10d;
            while (!predicate() && EditorApplication.timeSinceStartup < until)
            {
                yield return null;
            }
            Assert.That(predicate(), Is.True);
        }

        private static VisualElement FindRow(VisualElement root, string caption) =>
            root.Query<VisualElement>("workbench-delivery-extension-row").ToList().Single(row =>
                row.Q<Label>(className: "yl-delivery-check-title")?.text == caption);

        private static string RowText(VisualElement root, string caption) =>
            FindRow(root, caption).Q<Label>(className: "yl-delivery-check-detail").text;

        private static void AssertBuildBoundary(VisualElement area)
        {
            var notices = area.Query("workbench-delivery-build-notice").ToList();
            Assert.That(notices, Has.Count.EqualTo(1));
            Assert.That(notices[0].ClassListContains("yl-delivery-notice-warning"), Is.True);
            Assert.That(TextIn(notices[0]), Does.Contain("普通构建").And.Contain("不生成加密或签名")
                .And.Contain("发布流程").And.Not.Contain("错配").And.Not.Contain("EncryptedBundleExporter"));
        }

        private static string TextIn(VisualElement root)
        {
            Assert.That(root, Is.Not.Null);
            return string.Join("\n", root.Query<Label>().ToList().Select(label => label.text + "\n" + label.tooltip));
        }

        private static void Submit(Button button)
        {
            Assert.That(button, Is.Not.Null);
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }
    }
}
