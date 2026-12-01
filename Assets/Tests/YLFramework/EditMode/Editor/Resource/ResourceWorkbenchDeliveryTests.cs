using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Resource;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceWorkbenchDeliveryTests
    {
        private const string DefaultRegistration = AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName;
        private const string LegacyRegistration = AddressableAssetSettingsDefaultObject.kDefaultConfigAssetName;
        private const string ProbeWarning = "探针仅提醒普通构建";
        private const string ProbeCompression = "测试压缩设置";
        private static string _probeSettingsPath;
        private FieldInfo _defaultCache;
        private object _previousCache;
        private Object _previousRegistration;
        private Object _previousLegacyRegistration;
        private Object[] _previousSelection;
        private string _root;
        private AddressableAssetSettings _settings;
        private ResourceWorkbenchWindow _window;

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

            var name = "YLWorkbenchDelivery-" + Guid.NewGuid().ToString("N");
            _root = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", name));
            Assert.That(_root, Is.Not.Empty);
            AssetDatabase.CreateFolder(_root, "Configuration");
            _settings = AddressableAssetSettings.Create(_root + "/Configuration", "Settings", true, true);
            _settings.DisableCatalogUpdateOnStartup = true;
            SaveConfiguration();

            var registration = ScriptableObject.CreateInstance<AddressableAssetSettingsDefaultObject>();
            using var serialized = new SerializedObject(registration);
            serialized.FindProperty("m_AddressableAssetSettingsGuid").stringValue =
                AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings));
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.CreateAsset(registration, _root + "/Configuration/DefaultObject.asset");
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
                if (_previousRegistration)
                {
                    EditorBuildSettings.AddConfigObject(DefaultRegistration, _previousRegistration, true);
                }
                if (_previousLegacyRegistration)
                {
                    EditorBuildSettings.AddConfigObject(LegacyRegistration, _previousLegacyRegistration, true);
                }
                if (!string.IsNullOrEmpty(_root))
                {
                    AssetDatabase.DeleteAsset(_root);
                }
            }
            finally
            {
                _defaultCache.SetValue(null, _previousCache);
            }
        }

        [UnityTest]
        public IEnumerator CodePreviewPreservesDiskAndRequiresAReviewAfterInputsChange()
        {
            const string Address = "delivery/test";
            const string LabelName = "delivery-label";
            var path = _root + "/entry.txt";
            File.WriteAllText(path, Address);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var entry = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), _settings.DefaultGroup, postEvent: false);
            entry.SetAddress(Address, false);
            _settings.AddLabel(LabelName, false);
            entry.SetLabel(LabelName, true, false, false);
            SaveConfiguration();

            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            root.style.width = 1280;
            var preflight = root.Q("workbench-delivery-preflight");
            var titles = preflight.Query<Label>(className: "yl-delivery-check-title").ToList();
            Assert.That(titles.Select(title => title.text), Does.Contain("分组 / Schema 保存状态"));
            yield return WaitFor(() => root.layout.width >= 1280 && titles.All(title => title.layout.width > 0));
            var layoutTolerance = 1f / EditorGUIUtility.pixelsPerPoint;
            foreach (var title in titles)
            {
                var width = title.MeasureTextSize(title.text, float.NaN, VisualElement.MeasureMode.Undefined,
                    float.NaN, VisualElement.MeasureMode.Undefined).x;
                Assert.That(title.layout.width, Is.EqualTo(144f).Within(layoutTolerance), title.text);
                Assert.That(title.contentRect.width + layoutTolerance, Is.GreaterThanOrEqualTo(width), title.text);
            }

            var field = root.Q<TextField>("workbench-reference-directory");
            var output = _root + "/References";
            field.value = output;
            using (var serialized = new SerializedObject(_window))
            {
                Assert.That(serialized.FindProperty("referenceDirectory").stringValue, Is.EqualTo(output));
            }
            var settingsPath = AssetDatabase.GetAssetPath(_settings);
            var settingsBefore = File.ReadAllBytes(settingsPath);
            Submit(root.Q<Button>("workbench-reference-preview"));
            var summary = root.Q<Label>("workbench-reference-summary");
            Assert.That(summary.text, Does.Contain("地址 1 个").And.Contain("标签 1 个").And.Contain("将新建文件"));
            var foldout = root.Q<Foldout>("workbench-reference-foldout");
            Assert.That(foldout.value, Is.False);
            foldout.value = true;
            var code = root.Q<Label>(className: "yl-delivery-code-text");
            Assert.That(code.enableRichText, Is.False);
            Assert.That(code.selection.isSelectable, Is.True);
            Assert.That(code.text, Does.Contain(Address).And.Contain(LabelName));
            Assert.That(Directory.Exists(output) || File.Exists(output + ".meta"), Is.False);
            yield return VerifySelectionColors(root, field, code);

            var copy = foldout.Q<Button>("workbench-reference-copy");
            var copyFeedback = foldout.Q<Label>("workbench-reference-copy-feedback");
            var previousClipboard = EditorGUIUtility.systemCopyBuffer;
            try
            {
                Assert.That(copyFeedback.style.display.value, Is.EqualTo(DisplayStyle.None));
                Submit(copy);
                Assert.That(EditorGUIUtility.systemCopyBuffer, Is.EqualTo(code.text));
                Assert.That(copyFeedback.text, Is.EqualTo("已复制代码到剪贴板"));
                Assert.That(copyFeedback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            }
            finally
            {
                EditorGUIUtility.systemCopyBuffer = previousClipboard;
            }

            entry.SetAddress("delivery/changed", false);
            Submit(root.Q<Button>("workbench-reference-write"));
            Assert.That(root.Q<Label>(className: "yl-delivery-code-text").text, Does.Contain("delivery/changed"));
            Assert.That(root.Q<Label>("workbench-reference-message").text, Does.Contain("已更新预览"));
            Assert.That(Directory.Exists(output) || File.Exists(output + ".meta"), Is.False);
            Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(settingsBefore));

            var occupied = _root + "/Occupied";
            Directory.CreateDirectory(occupied);
            var foreign = occupied + "/author.txt";
            File.WriteAllText(foreign, "作者文件");
            var original = File.ReadAllBytes(foreign);
            field.value = occupied;
            Submit(root.Q<Button>("workbench-reference-preview"));
            var message = root.Q<Label>("workbench-reference-message");
            Assert.That(message.ClassListContains("yl-delivery-message-error"), Is.True);
            Assert.That(message.text, Does.Contain("author.txt"));
            Assert.That(root.Q<Button>("workbench-reference-write").enabledSelf, Is.False);
            Assert.That(File.ReadAllBytes(foreign), Is.EqualTo(original));
            Assert.That(Directory.GetFiles(occupied).Select(Path.GetFileName), Is.EqualTo(new[] { "author.txt" }));
        }

        [UnityTest]
        public IEnumerator ReferenceDirectoryLocationTracksProjectChangesAndRejectsAssetsRoot()
        {
            const string FolderName = "ExternalReferences";
            var path = _root + "/" + FolderName;
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            var field = root.Q<TextField>("workbench-reference-directory");
            var locate = root.Q<Button>("workbench-reference-locate");

            foreach (var invalid in new[] { "Assets", Application.dataPath, Application.dataPath + "/", path + "/../.." })
            {
                Assert.That(Assert.Throws<InvalidOperationException>(
                    () => ResourceWorkbenchWindow.ReferenceDirectoryAssetPath(invalid)).Message,
                    Does.Contain("Assets 下的子目录"));
                field.value = invalid;
                Assert.That(locate.enabledSelf, Is.False);
            }

            Assert.That(ResourceWorkbenchWindow.ReferenceDirectoryAssetPath(Path.GetFullPath(path)), Is.EqualTo(path));
            field.value = path;
            Assert.That(locate.enabledSelf, Is.False);
            Assert.That(AssetDatabase.CreateFolder(_root, FolderName), Is.Not.Empty);
            yield return WaitFor(() => locate.enabledSelf);
            Assert.That(field.value, Is.EqualTo(path));
            Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
            yield return WaitFor(() => !locate.enabledSelf);
            Assert.That(field.value, Is.EqualTo(path));
        }

        [UnityTest]
        public IEnumerator FallbackDefaultGroupCheckNavigatesToTheGroupInAuthoring()
        {
            var fallback = _settings.DefaultGroup;
            var settingsPath = AssetDatabase.GetAssetPath(_settings);
            var before = File.ReadAllBytes(settingsPath);
            SetDefaultGroupId(string.Empty);
            yield return OpenDelivery();

            var root = _window.rootVisualElement;
            Submit(root.Q<Button>("workbench-delivery-recheck"));
            Assert.That(CheckDetail(root, "DefaultGroup"), Does.Contain("受阻"));
            Assert.That(CheckDetail(root, "Configuration"), Does.Contain("配置检查通过"));
            Assert.That(root.Q<Button>("workbench-build-locate-Configuration"), Is.Null);
            Assert.That(root.Q<Button>("workbench-full-build").enabledSelf, Is.False);
            Submit(root.Q<Button>("workbench-build-locate-DefaultGroup"));
            Assert.That(root.Q("workbench-authoring"), Is.Not.Null);
            Assert.That(root.Q<Label>("group-policy-title").text, Is.EqualTo(fallback.Name));
            Assert.That(root.Q<Button>("group-policy-set-default"), Is.Not.Null);
            var feedback = root.Q<HelpBox>("workbench-feedback");
            Assert.That(feedback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(feedback.text, Does.Contain("设为默认分组"));
            Assert.That(root.Q<Label>("workbench-result-message").text, Is.Not.EqualTo("配置检查通过"));
            Assert.That(ResourceGroupLifecycleEdits.GetDefault(_settings), Is.EqualTo((fallback, true)));
            AssertDefaultGroupId(string.Empty);
            Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(before));
        }

        [UnityTest]
        public IEnumerator MissingDefaultGroupWithoutFallbackOffersCreationGuidance()
        {
            _settings.groups.Clear();
            SetDefaultGroupId(string.Empty);
            yield return OpenDelivery();

            var root = _window.rootVisualElement;
            Assert.That(CheckDetail(root, "DefaultGroup"), Does.Contain("受阻"));
            Submit(root.Q<Button>("workbench-build-locate-DefaultGroup"));
            Assert.That(root.Q("workbench-authoring"), Is.Not.Null);
            var feedback = root.Q<HelpBox>("workbench-feedback");
            Assert.That(feedback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(feedback.text, Does.Contain("新建可写标准分组").And.Contain("设为默认分组"));
            Assert.That(_settings.groups, Is.Empty);
            AssertDefaultGroupId(string.Empty);
        }

        [UnityTest]
        public IEnumerator DefaultGroupBlockAndConfigurationErrorsHaveIndependentActions()
        {
            var fallback = _settings.DefaultGroup;
            _settings.DisableCatalogUpdateOnStartup = false;
            SaveConfiguration();
            var settingsPath = AssetDatabase.GetAssetPath(_settings);
            var before = File.ReadAllBytes(settingsPath);
            SetDefaultGroupId("obsolete-default-group");
            yield return OpenDelivery();

            var root = _window.rootVisualElement;
            Submit(root.Q<Button>("workbench-delivery-recheck"));
            Assert.That(CheckDetail(root, "DefaultGroup"), Does.Contain("受阻"));
            Assert.That(CheckDetail(root, "Configuration"), Does.Contain("发现 1 项错误"));

            var defaultAction = root.Q<Button>("workbench-build-locate-DefaultGroup");
            var configurationAction = root.Q<Button>("workbench-build-locate-Configuration");
            Assert.That(defaultAction.text, Is.EqualTo("前往资源编排"));
            Assert.That(configurationAction.text, Is.EqualTo("查看问题"));
            Submit(defaultAction);
            Assert.That(root.Q<Label>("group-policy-title").text, Is.EqualTo(fallback.Name));

            yield return OpenDelivery();
            Submit(root.Q<Button>("workbench-delivery-recheck"));
            Submit(root.Q<Button>("workbench-build-locate-Configuration"));
            Assert.That(root.Q("workbench-overview-settings"), Is.Not.Null);
            Assert.That(root.Q<Label>("workbench-result-message").text, Is.EqualTo("配置检查发现 1 个错误"));
            Assert.That(root.Q("workbench-issue-list").Query<Label>().ToList().Any(label =>
                label.text.Contains("启动时仍会自动检查资源目录更新")), Is.True);
            Assert.That(ResourceGroupLifecycleEdits.GetDefault(_settings), Is.EqualTo((fallback, true)));
            AssertDefaultGroupId("obsolete-default-group");
            Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(before));
        }

        [UnityTest]
        public IEnumerator ReadOnlyExtensionAdvisoriesAreVisibleInBothBuildAreasAndDoNotBlockConfirmation()
        {
            var previousScene = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                Assert.That(EditorSceneManager.SaveScene(scene, _root + "/ExtensionProbe.unity"), Is.True);
                Assert.That(_settings.DisableCatalogUpdateOnStartup, Is.True);
                _settings.BuildRemoteCatalog = false;
                SaveConfiguration();
                yield return OpenDelivery();
                var root = _window.rootVisualElement;
                Assert.That(root.Q("workbench-delivery-extensions"), Is.Null);
                Assert.That(root.Q("workbench-delivery-build-notices"), Is.Null);
                var status = root.Q("workbench-delivery-controlled").Q<Label>(className: "yl-delivery-check-detail");
                Assert.That(status.text, Is.EqualTo("启动 Catalog 检查 手动 · 远端 Catalog 关闭"));

                _settings.BuildRemoteCatalog = true;
                EditorUtility.SetDirty(_settings);
                SaveConfiguration();
                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
                _probeSettingsPath = AssetDatabase.GetAssetPath(_settings);
                var settingsBytes = File.ReadAllBytes(_probeSettingsPath);
                var settingsMetaBytes = File.ReadAllBytes(_probeSettingsPath + ".meta");
                Submit(root.Q<Button>("workbench-delivery-recheck"));
                Assert.That(status.text, Is.EqualTo("启动 Catalog 检查 手动 · 远端 Catalog 开启"));

                var card = root.Q("workbench-delivery-extension");
                Assert.That(card.Q<Label>(className: "yl-card-title").text, Is.EqualTo("工作台测试扩展"));
                var rows = card.Query("workbench-delivery-extension-row").ToList();
                Assert.That(rows.Count, Is.EqualTo(3));
                Assert.That(rows[0].Q(className: "yl-delivery-dot-blocked"), Is.Not.Null);
                Assert.That(rows[0].Q<Label>(className: "yl-delivery-check-detail").text, Is.EqualTo("只读定位探针"));
                Assert.That(rows[1].Q<Button>("workbench-delivery-extension-locate"), Is.Null);

                var expectedGroup = _settings.DefaultGroup;
                Submit(rows[0].Q<Button>("workbench-delivery-extension-locate"));
                Assert.That(Selection.activeObject, Is.SameAs(expectedGroup));
                var ordinaryNotice = root.Q("workbench-delivery-content").Q("workbench-delivery-build-notice");
                Assert.That(ordinaryNotice.Q<Label>().text, Does.Contain(ProbeWarning));

                var archive = Path.GetFullPath(_root + "/UnwrittenState.bin");
                root.Q<TextField>("workbench-full-path").value = archive;
                var build = root.Q<Button>("workbench-full-build");
                Assert.That(build.enabledInHierarchy, Is.True, Rows(root));
                Submit(build);
                var dialog = root.Q("workbench-build-confirmation");
                Assert.That(dialog, Is.Not.Null, Rows(root));
                var dialogNotice = dialog.Q("workbench-delivery-build-notice");
                Assert.That(dialogNotice.Q<Label>().text, Is.EqualTo(ordinaryNotice.Q<Label>().text));
                Submit(dialog.Q<Button>("workbench-build-cancel"));

                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
                Assert.That(File.ReadAllBytes(_probeSettingsPath), Is.EqualTo(settingsBytes));
                Assert.That(File.ReadAllBytes(_probeSettingsPath + ".meta"), Is.EqualTo(settingsMetaBytes));
                Assert.That(File.Exists(archive), Is.False);
            }
            finally
            {
                _probeSettingsPath = null;
                if (scene.IsValid() && scene.isLoaded)
                {
                    EditorSceneManager.CloseScene(scene, true);
                }
                if (previousScene.IsValid() && previousScene.isLoaded)
                {
                    SceneManager.SetActiveScene(previousScene);
                }
            }
        }

        [UnityTest]
        public IEnumerator ExtensionReportFollowsTwoUnsavedInspectorSchemaEditsWithoutLeavingDelivery()
        {
            var schema = _settings.DefaultGroup.GetSchema<BundledAssetGroupSchema>();
            var path = AssetDatabase.GetAssetPath(schema);
            var assetBytes = File.ReadAllBytes(path);
            var metaBytes = File.ReadAllBytes(path + ".meta");
            _probeSettingsPath = AssetDatabase.GetAssetPath(_settings);
            try
            {
                yield return OpenDelivery();
                var root = _window.rootVisualElement;
                var preflight = root.Q("workbench-delivery-preflight");
                using var data = new SerializedObject(schema);
                var compression = data.FindProperty("m_Compression");
                var original = compression.intValue;
                Assert.That(CompressionReportValue(root), Is.EqualTo(original.ToString()));

                for (var offset = 1; offset <= 2; offset++)
                {
                    data.Update();
                    var next = (original + offset) % 3;
                    compression.intValue = next;
                    // 与 Inspector 的记录路径一致，不发送 Addressables 通知，也不保存资产。
                    Assert.That(data.ApplyModifiedProperties(), Is.True);
                    yield return WaitFor(() => CompressionReportValue(root) == next.ToString());
                    Assert.That(root.Q("workbench-delivery-preflight"), Is.SameAs(preflight));
                    Assert.That(EditorUtility.IsDirty(schema), Is.True);
                    Assert.That(File.ReadAllBytes(path), Is.EqualTo(assetBytes));
                    Assert.That(File.ReadAllBytes(path + ".meta"), Is.EqualTo(metaBytes));
                }
            }
            finally
            {
                _probeSettingsPath = null;
                Undo.ClearUndo(schema);
            }
        }

        private static string CompressionReportValue(VisualElement root) =>
            root.Query("workbench-delivery-extension-row").ToList()
                .FirstOrDefault(row => row.Q<Label>(className: "yl-delivery-check-title")?.text == ProbeCompression)
                ?.Q<Label>(className: "yl-delivery-check-detail").text;

        [UnityTest]
        public IEnumerator BuildConfirmationCanBeCanceledAndRechecksDirtyScenesBeforeWriting()
        {
            var previousScene = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            var scenePath = _root + "/Authoring.unity";
            try
            {
                Assert.That(EditorSceneManager.SaveScene(scene, scenePath), Is.True);
                yield return OpenDelivery();
                var root = _window.rootVisualElement;
                var archive = Path.GetFullPath(_root + "/ContentState.bin");
                var settingsPath = AssetDatabase.GetAssetPath(_settings);
                var settingsBefore = File.ReadAllBytes(settingsPath);
                var before = File.ReadAllBytes(scenePath);
                var validate = root.Q<Button>("workbench-delivery-recheck");
                var field = root.Q<TextField>("workbench-full-path");
                var start = root.Q<Button>("workbench-full-build");
                field.value = archive;
                Submit(validate);
                Assert.That(CheckDetail(root, "Configuration"), Does.Contain("配置检查通过"));
                _settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, false);
                yield return WaitFor(() => CheckDetail(root, "Configuration").Contains("已过期"));

                Submit(start);
                var dialog = root.Q("workbench-build-confirmation");
                Assert.That(dialog, Is.Not.Null, Rows(root));
                Assert.That(dialog.Query<Label>().ToList().Any(label => label.text == archive), Is.True);
                Submit(dialog.Q<Button>("workbench-build-cancel"));
                Assert.That(root.Q("workbench-build-confirmation"), Is.Null);
                Assert.That(field.value, Is.EqualTo(archive));
                Assert.That(File.Exists(archive), Is.False);
                Assert.That(root.Q("workbench-delivery-report"), Is.Null);

                Submit(start);
                dialog = root.Q("workbench-build-confirmation");
                Assert.That(dialog, Is.Not.Null, Rows(root));
                EditorSceneManager.MarkSceneDirty(scene);
                Submit(dialog.Q<Button>("workbench-build-confirm"));
                Assert.That(CheckDetail(root, "ScenesSaved"), Does.Contain("受阻").And.Contain("Authoring"));
                Assert.That(root.Q<Label>("workbench-build-message").text, Does.Contain("构建条件已变化"));
                Assert.That(root.Q("workbench-delivery-report"), Is.Null);
                Assert.That(scene.isDirty, Is.True);
                Assert.That(File.ReadAllBytes(scenePath), Is.EqualTo(before));
                Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(settingsBefore));
                Assert.That(File.Exists(archive) || File.Exists(archive + ".meta"), Is.False);
            }
            finally
            {
                if (scene.IsValid() && scene.isLoaded)
                {
                    EditorSceneManager.CloseScene(scene, true);
                }
                if (previousScene.IsValid() && previousScene.isLoaded && SceneManager.GetActiveScene() != previousScene)
                {
                    SceneManager.SetActiveScene(previousScene);
                }
            }
        }

        [UnityTest]
        public IEnumerator ReplacingAConfirmedArchiveAtTheSamePathRequiresNewConfirmation()
        {
            _settings.BuildRemoteCatalog = true;
            SaveConfiguration();
            yield return OpenDelivery();

            var root = _window.rootVisualElement;
            var archive = Path.GetFullPath(_root + "/UpdateState.bin");
            File.WriteAllBytes(archive, new byte[] { 1, 2, 3, 4 });
            var time = File.GetLastWriteTimeUtc(archive);
            root.Q<TextField>("workbench-update-path").value = archive;
            Submit(root.Q<Button>("workbench-update-build"));
            var dialog = root.Q("workbench-build-confirmation");
            Assert.That(dialog, Is.Not.Null, Rows(root));
            Assert.That(dialog.Query<Label>().ToList().Any(label => label.text == archive), Is.True);

            var replacement = new byte[] { 1, 2, 3, 5 };
            File.WriteAllBytes(archive, replacement);
            File.SetLastWriteTimeUtc(archive, time);
            Submit(dialog.Q<Button>("workbench-build-confirm"));

            Assert.That(root.Q("workbench-build-confirmation"), Is.Null);
            Assert.That(root.Q<Label>("workbench-build-message").text, Does.Contain("确认后归档内容已变化"));
            Assert.That(root.Q("workbench-delivery-report"), Is.Null);
            Assert.That(File.ReadAllBytes(archive), Is.EqualTo(replacement));
        }

        [UnityTest]
        public IEnumerator ReceiptsDistinguishArchiveRolesAndUseTheActualOutputDirectory()
        {
            yield return OpenDelivery();
            var target = _window.rootVisualElement.Q("workbench-delivery-receipt");
            var output = Path.GetFullPath(_root + "/runtime-settings.json");
            File.WriteAllText(output, "{}");
            var archive = Path.GetFullPath(_root + "/ContentState.bin");
            string opened = null;
            string copied = null;
            string error = null;
            foreach (bool isUpdate in new[] { false, true })
            {
                target.Clear();
                var report = new ResourceEditorBuildReport
                {
                    Result = new AddressablesPlayerBuildResult { OutputPath = output },
                    IsContentUpdate = isUpdate,
                    Target = BuildTarget.StandaloneWindows64,
                    ProfileId = "frozen-profile-id",
                    ProfileName = "构建时环境",
                    SettingsGuid = "frozen-settings-guid",
                    ContentStatePath = archive
                };
                ResourceWorkbenchWindow.AddBuildReceipt(target, report, value => error = value,
                    value => opened = value, value => copied = value);
                var receipt = target.Q("workbench-delivery-report");
                Assert.That(receipt, Is.Not.Null);
                Assert.That(receipt.Query<Label>().ToList().Select(label => label.text),
                    Does.Contain(isUpdate ? "使用的输入归档" : "本次新建归档"));
                Submit(receipt.Q<Button>("workbench-delivery-open-output"));
                Assert.That(opened, Is.EqualTo(Path.GetDirectoryName(output)));
                var copyFeedback = receipt.Q<Label>("workbench-delivery-copy-report-feedback");
                Assert.That(copyFeedback.style.display.value, Is.EqualTo(DisplayStyle.None));
                Submit(receipt.Q<Button>("workbench-delivery-copy-report"));
                Assert.That(copyFeedback.text, Is.EqualTo("已复制构建回执摘要"));
                Assert.That(copyFeedback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(copied, Does.Contain(isUpdate ? "普通内容更新" : "普通全量构建")
                    .And.Contain("构建时环境").And.Contain("frozen-profile-id").And.Contain("frozen-settings-guid")
                    .And.Contain(output).And.Contain(archive).And.Contain("未执行上传、部署或 Player 验证"));
                Assert.That(error, Is.Null);
            }
            File.Delete(output);
            Submit(target.Q<Button>("workbench-delivery-open-output"));
            Assert.That(error, Does.Contain("输出已移动或删除"));
        }

        private static IEnumerator VerifySelectionColors(VisualElement root, TextField field, Label code)
        {
            const float ColorTolerance = 1f / 255;
            var originalDarkTheme = root.ClassListContains("yl-dark");
            var originalLightTheme = root.ClassListContains("yl-light");
            Assert.That(originalDarkTheme, Is.EqualTo(EditorGUIUtility.isProSkin));
            Assert.That(originalLightTheme, Is.EqualTo(!EditorGUIUtility.isProSkin));
            try
            {
                foreach (var (isDarkTheme, expectedAlpha) in new[] { (true, 0.36f), (false, 0.26f) })
                {
                    root.EnableInClassList("yl-dark", isDarkTheme);
                    root.EnableInClassList("yl-light", !isDarkTheme);
                    field.SelectAll();
                    code.selection.SelectAll();

                    // 读取绘制实际使用的颜色，同时验证输入框和可选中的只读文本。
#pragma warning disable CS0618
                    yield return WaitFor(() =>
                            Mathf.Abs(field.textSelection.selectionColor.a - expectedAlpha) <= ColorTolerance &&
                            Mathf.Abs(code.selection.selectionColor.a - expectedAlpha) <= ColorTolerance,
                        () => $"Dark theme {isDarkTheme}, input {field.textSelection.selectionColor}, " +
                            $"code preview {code.selection.selectionColor}.");
#pragma warning restore CS0618
                }
            }
            finally
            {
                root.EnableInClassList("yl-dark", originalDarkTheme);
                root.EnableInClassList("yl-light", originalLightTheme);
            }
        }

        private void SetDefaultGroupId(string id)
        {
            // 只改变读取时可见的字段，避免 SDK 在保存夹具时自行补齐默认分组。
            var field = typeof(AddressableAssetSettings).GetField("m_DefaultGroup", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            field.SetValue(_settings, id);
            AssertDefaultGroupId(id);
        }

        private void AssertDefaultGroupId(string id)
        {
            using var serialized = new SerializedObject(_settings);
            Assert.That(serialized.FindProperty("m_DefaultGroup").stringValue, Is.EqualTo(id));
        }

        private void SaveConfiguration()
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

        private IEnumerator OpenDelivery()
        {
            Selection.activeObject = _settings;
            ResourceWorkbenchWindow.OpenWorkbench();
            _window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
            var root = _window.rootVisualElement;
            yield return WaitFor(() => root.Q("workbench-tab-delivery") != null);
#if UNITY_6000_0_OR_NEWER
            root.Q<TabView>("workbench-pages").activeTab = root.Q<Tab>("workbench-tab-delivery");
#else
            Submit(root.Q<Button>("workbench-tab-delivery"));
#endif
            yield return WaitFor(() => root.Q("workbench-delivery-preflight") != null);
        }

        private static string CheckDetail(VisualElement root, string kind) =>
            root.Q("workbench-build-check-" + kind).Q<Label>(className: "yl-delivery-check-detail").text;

        private static string Rows(VisualElement root) => string.Join("\n",
            root.Query<Label>(className: "yl-delivery-check-detail").ToList().Select(label => label.text));

        private static void Submit(Button button)
        {
            Assert.That(button, Is.Not.Null);
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        private static IEnumerator WaitFor(Func<bool> test, Func<string> failureMessage = null)
        {
            var timeout = EditorApplication.timeSinceStartup + 10d;
            while (!test() && EditorApplication.timeSinceStartup < timeout)
            {
                yield return null;
            }
            Assert.That(test(), Is.True, () => failureMessage?.Invoke() ?? "The delivery view did not reach the expected state.");
        }

        public sealed class AdvisoryProbeExtension : IResourceWorkbenchExtension
        {
            public string Title => "工作台测试扩展";

            public void InspectDelivery(ResourceWorkbenchDeliveryContext context, IResourceWorkbenchReport report)
            {
                if (context.SettingsAssetPath != _probeSettingsPath)
                {
                    return;
                }

                report.AddRow("测试分组", "只读定位探针", HelpBoxMessageType.Error, context.ConfirmedDefaultGroupAssetPath);
                report.AddRow("不可定位", "相对路径探针", HelpBoxMessageType.Info, "Assets/../ProjectSettings/ProjectSettings.asset");
                var group = AssetDatabase.LoadAssetAtPath<AddressableAssetGroup>(context.ConfirmedDefaultGroupAssetPath);
                using var data = new SerializedObject(group.GetSchema<BundledAssetGroupSchema>());
                var value = data.FindProperty("m_Compression").intValue;
                report.AddRow(ProbeCompression, value.ToString(), HelpBoxMessageType.None);
                report.AddBuildNotice(ProbeWarning, HelpBoxMessageType.Warning);
            }
        }
    }
}
