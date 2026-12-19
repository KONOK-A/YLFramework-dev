using System;
using System.Collections;
using System.Globalization;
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
using YLFramework.Editor.Common;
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
        private static bool _shouldFailProbe;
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
        public IEnumerator DeliveryPathRowsKeepControlsTogetherAndHelpStartsClosed()
        {
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            var preflight = root.Q("workbench-delivery-preflight");
            var passed = preflight.Q<Foldout>("workbench-delivery-passed-checks");
            Assert.That(passed.value, Is.False);
            Assert.That(preflight.parent[0], Is.SameAs(preflight));
            var constantsForm = root.Q("workbench-reference-settings");
            Assert.That(constantsForm.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Submit(root.Q<Button>("workbench-reference-section-toggle"));
            yield return WaitFor(() => constantsForm.layout.height > 0);
            var bar = root.Q("workbench-reference-bar");
            var preview = root.Q<Button>("workbench-reference-preview");
            var write = root.Q<Button>("workbench-reference-write");
            Assert.That(preview.parent, Is.SameAs(write.parent));
            Assert.That(preview.parent.parent, Is.SameAs(bar));
            Assert.That(write.ClassListContains("yl-primary"), Is.True);
            var codeSummary = root.Q<Label>("workbench-reference-summary");
            Assert.That(codeSummary.text, Is.EqualTo("尚未预览"));
            Assert.That(codeSummary.tooltip, Is.Null.Or.Empty);
            AssertCodeReviewUnavailable(bar, "请先预览代码");

            var directory = root.Q<TextField>("workbench-reference-directory");
            var browse = root.Q<Button>("workbench-reference-browse");
            var locate = root.Q<Button>("workbench-reference-locate");
            var full = root.Q<TextField>("workbench-full-path");
            var chooseFull = root.Q<Button>("workbench-full-browse");
            var update = root.Q<TextField>("workbench-update-path");
            var chooseUpdate = root.Q<Button>("workbench-update-browse");
            var fullBuild = root.Q<Button>("workbench-full-build");
            var updateBuild = root.Q<Button>("workbench-update-build");
            Assert.That(browse.text, Is.EqualTo("浏览…"));
            Assert.That(locate.text, Is.EqualTo("定位"));
            Assert.That(chooseFull.text, Is.EqualTo("选择…"));
            Assert.That(chooseUpdate.text, Is.EqualTo("选择…"));
            Assert.That(fullBuild.parent.parent, Is.SameAs(full.parent.parent));
            Assert.That(updateBuild.parent.parent, Is.SameAs(update.parent.parent));
            Assert.That(directory.tooltip, Does.Contain("Assets"));
            Assert.That(full.tooltip, Does.Contain("新建").And.Contain(".bin"));
            Assert.That(update.tooltip, Does.Contain("历史").And.Contain(".bin"));
            Assert.That(browse.tooltip, Is.Null.Or.Empty);
            Assert.That(chooseFull.tooltip, Is.Null.Or.Empty);
            Assert.That(chooseUpdate.tooltip, Is.Null.Or.Empty);
            Assert.That(root.Q("workbench-delivery-controlled").tooltip, Does.Contain("签名与信任"));
            Assert.That(root.Q("workbench-build-check-Profile").tooltip, Does.Contain("构建和加载路径"));

#if UNITY_6000_0_OR_NEWER
            var pixelsPerPoint = bar.scaledPixelsPerPoint;
#else
            var pixelsPerPoint = EditorGUIUtility.pixelsPerPoint;
#endif
            var tolerance = 1f / pixelsPerPoint;
            // 使用同一面板上的独立 1px 边框作为参考，跟随 Unity 的物理像素取整。
            var borderReference = new VisualElement { pickingMode = PickingMode.Ignore };
            borderReference.style.position = Position.Absolute;
            borderReference.style.visibility = Visibility.Hidden;
            borderReference.style.width = 12;
            borderReference.style.height = 12;
            borderReference.style.borderTopWidth = 1;
            bar.parent.Add(borderReference);
            yield return WaitFor(() => borderReference.resolvedStyle.borderTopWidth > 0);
            var expectedBorderPixels = borderReference.resolvedStyle.borderTopWidth * pixelsPerPoint;
            borderReference.RemoveFromHierarchy();

            var previousInputWidth = float.PositiveInfinity;
            foreach (var width in new[] { 1280, 540 })
            {
                root.style.width = width;
                yield return WaitFor(() => Mathf.Abs(root.layout.width - width) <= tolerance && write.layout.width > 0);
                var input = AssertPathRow(directory, browse);
                Assert.That(locate.parent, Is.SameAs(directory.parent));
                Assert.That(locate.layout.xMin, Is.GreaterThanOrEqualTo(browse.layout.xMax - tolerance));
                Assert.That(locate.layout.xMax, Is.LessThanOrEqualTo(directory.parent.contentRect.xMax + tolerance));
                Assert.That(input.layout.width, Is.LessThan(previousInputWidth));
                previousInputWidth = input.layout.width;
                var fullInput = AssertPathRow(full, chooseFull);
                var updateInput = AssertPathRow(update, chooseUpdate);
                Assert.That(fullInput.worldBound.xMin, Is.EqualTo(input.worldBound.xMin).Within(1));
                Assert.That(updateInput.worldBound.xMin, Is.EqualTo(input.worldBound.xMin).Within(1));
                Assert.That(fullBuild.parent.layout.yMin, Is.GreaterThanOrEqualTo(full.parent.layout.yMax - tolerance));
                Assert.That(updateBuild.parent.layout.yMin, Is.GreaterThanOrEqualTo(update.parent.layout.yMax - tolerance));
                var style = bar.resolvedStyle;
                Assert.That(style.flexWrap, Is.EqualTo(Wrap.Wrap));
                var borders = new[] { style.borderTopWidth, style.borderRightWidth, style.borderBottomWidth, style.borderLeftWidth };
                Assert.That(borders.Select(border => border * pixelsPerPoint),
                    Is.All.EqualTo(expectedBorderPixels).Within(0.01f), $"状态操作条宽度 {width}，面板缩放 {pixelsPerPoint}");
                Assert.That(preview.parent.layout.xMax, Is.LessThanOrEqualTo(bar.contentRect.xMax + tolerance));
            }

            AssertHelp("workbench-delivery-constants", "workbench-help-code", "生成 ResourceNames 类",
                "YLFramework.Generated.ResourceNames（.asmdef）", "独立输出目录", "未知或手写文件可能属于项目", "预览只读取数据");
            AssertHelp("workbench-delivery-full", "workbench-help-build", "新的 .bin 路径", "覆盖旧归档", "制作更新的基线",
                "可信历史归档", "远端 Catalog");
            Assert.That(root.Q("workbench-delivery-update").Q<Button>(className: "yl-help-button"), Is.Null);

            VisualElement AssertPathRow(TextField field, Button chooser)
            {
                Assert.That(chooser.parent, Is.SameAs(field.parent));
                var input = field.Q(className: "unity-base-field__input");
                Assert.That(input.layout.width, Is.GreaterThan(0));
                Assert.That(input.layout.xMin, Is.GreaterThanOrEqualTo(field.labelElement.layout.xMax - tolerance));
                Assert.That(chooser.layout.xMin - field.layout.xMax, Is.InRange(-tolerance, 6f + tolerance));
                Assert.That(chooser.worldBound.height, Is.EqualTo(input.worldBound.height).Within(1));
                Assert.That(chooser.layout.center.y, Is.EqualTo(field.layout.center.y).Within(tolerance));
                return input;
            }

            void AssertHelp(string cardName, string helpName, params string[] explanations)
            {
                var card = root.Q(cardName);
                var help = card.Q<Button>(helpName);
                var note = card.Q<Label>(helpName + "-note");
                Assert.That(help.text, Is.EqualTo("?"));
                Assert.That(help.parent, Is.SameAs(card.Q(className: "yl-help-heading-content").parent));
                Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.None));
                Submit(help);
                Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                foreach (var explanation in explanations)
                {
                    Assert.That(note.text, Does.Contain(explanation));
                }
                Submit(help);
                Assert.That(note.style.display.value, Is.EqualTo(DisplayStyle.None));
            }
        }

        [UnityTest]
        public IEnumerator CodePreviewPreservesDiskAndRequiresAReviewAfterInputsChange()
        {
            const string Address = @"delivery/<color=red>literal</color></noparse><br>/\u0000after";
            const string EscapedAddressSuffix = @"\\u0000after";
            const string LabelName = "delivery-label";
            var path = _root + "/entry.txt";
            File.WriteAllText(path, Address);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var entry = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), _settings.DefaultGroup, postEvent: false);
            entry.SetAddress(Address, false);
            _settings.AddLabel(LabelName, false);
            entry.SetLabel(LabelName, true, false, false);
            SaveConfiguration();

            yield return OpenDelivery(openConstants: true);
            var root = _window.rootVisualElement;
            root.style.width = 1280;
            var preflight = root.Q("workbench-delivery-preflight");
            preflight.Q<Foldout>("workbench-delivery-passed-checks").value = true;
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
            var toggle = root.Q<Button>("workbench-reference-toggle-code");
            var bar = root.Q("workbench-reference-bar");
            var codePanel = root.Q<ScrollView>("workbench-reference-code");
            Assert.That(toggle.enabledSelf, Is.True);
            Assert.That(toggle.parent, Is.SameAs(summary.parent));
            Assert.That(toggle.parent.parent, Is.SameAs(bar));
            Assert.That(codePanel.parent.parent, Is.SameAs(bar.parent));
            Assert.That(codePanel.style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(toggle.text, Is.EqualTo("查看代码 ▾"));
            Assert.That(bar.Q<Foldout>(), Is.Null);
            var code = codePanel.Q<Label>(className: "yl-delivery-code-text");
            var highlight = codePanel.Q<Label>("workbench-reference-code-highlight");
            var generatedCode = ResourceCodeGenerator.PreviewReferences(_settings, output).Source;
            Assert.That(code.enableRichText, Is.False);
            Assert.That(code.selection.isSelectable, Is.True);
            Assert.That(generatedCode, Does.Contain(EscapedAddressSuffix).And.Contain(LabelName));
            Assert.That(code.text, Is.EqualTo(generatedCode.Replace(@"\", @"\\")));
            Assert.That(highlight.enableRichText, Is.True);
            Assert.That(highlight.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(highlight.selection.isSelectable, Is.False);
            Assert.That(highlight.focusable, Is.False);
            Assert.That(Directory.Exists(output) || File.Exists(output + ".meta"), Is.False);

            var copy = bar.Q<Button>("workbench-reference-copy");
            Assert.That(copy.enabledSelf, Is.True);
            var previewAction = bar.Q<Button>("workbench-reference-preview");
            var writeAction = bar.Q<Button>("workbench-reference-write");
            yield return WaitFor(() => copy.layout.width > 0 && previewAction.layout.width > 0 && writeAction.layout.width > 0);
            Assert.That(writeAction.worldBound.center.y, Is.EqualTo(previewAction.worldBound.center.y).Within(layoutTolerance),
                () => $"右侧操作组 {writeAction.parent.worldBound}，预览 {previewAction.worldBound}，写入 {writeAction.worldBound}。");
            Assert.That(writeAction.worldBound.center.y, Is.EqualTo(copy.worldBound.center.y).Within(layoutTolerance),
                () => $"状态条 {bar.worldBound}，左组 {copy.parent.worldBound}，右组 {writeAction.parent.worldBound}，" +
                    $"复制 {copy.worldBound}，写入 {writeAction.worldBound}。");
            Assert.That(writeAction.worldBound.xMin, Is.GreaterThan(copy.worldBound.xMax));
            root.style.width = 540;
            yield return WaitFor(() => Mathf.Abs(root.layout.width - 540f) <= layoutTolerance);
            Assert.That(writeAction.worldBound.center.y, Is.EqualTo(previewAction.worldBound.center.y).Within(layoutTolerance));
            foreach (var action in bar.Query<Button>().ToList())
            {
                Assert.That(action.worldBound.xMin, Is.GreaterThanOrEqualTo(bar.worldBound.xMin - layoutTolerance));
                Assert.That(action.worldBound.xMax, Is.LessThanOrEqualTo(bar.worldBound.xMax + layoutTolerance));
            }

            var copyBounds = copy.worldBound;
            yield return AssertClipboardCopy(generatedCode, () => Submit(copy));
            var copyFeedback = root.Q<Label>("workbench-copy-feedback");
            Assert.That(copyFeedback.text, Is.EqualTo("已复制代码到剪贴板"));
            Assert.That(copyFeedback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(copyFeedback.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(bar.Contains(copyFeedback), Is.False);
            yield return null;
            Assert.That(Vector2.Distance(copy.worldBound.position, copyBounds.position), Is.LessThanOrEqualTo(layoutTolerance));
            Assert.That(Vector2.Distance(copy.worldBound.size, copyBounds.size), Is.LessThanOrEqualTo(layoutTolerance));
            Assert.That(codePanel.style.display.value, Is.EqualTo(DisplayStyle.None));
            yield return AssertClipboardCopy(generatedCode, () => Submit(copy));
            Assert.That(root.Q<Label>("workbench-copy-feedback"), Is.SameAs(copyFeedback));

            Submit(toggle);
            Assert.That(toggle.text, Is.EqualTo("收起代码 ▴"));
            Assert.That(codePanel.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            yield return WaitFor(() => code.contentRect.width > 0 && highlight.contentRect.width > 0);
            Assert.That(highlight.contentRect.width, Is.EqualTo(code.contentRect.width).Within(layoutTolerance));
            Assert.That(highlight.worldBound.position, Is.EqualTo(code.worldBound.position));
            yield return FocusForInput(code);
            yield return AssertEscapedCodeCopy(code, generatedCode, EscapedAddressSuffix);
            foreach (var width in new[] { 140f, 320f })
            {
                var originalSize = code.MeasureTextSize(code.text, width, VisualElement.MeasureMode.Exactly,
                    0, VisualElement.MeasureMode.Undefined);
                var highlightedSize = highlight.MeasureTextSize(highlight.text, width, VisualElement.MeasureMode.Exactly,
                    0, VisualElement.MeasureMode.Undefined);
                Assert.That(highlightedSize.y, Is.EqualTo(originalSize.y).Within(layoutTolerance));
            }
            yield return VerifySelectionColors(root, field, code, highlight);
            Assert.That(codePanel.parent.layout.yMin, Is.GreaterThanOrEqualTo(bar.layout.yMax - layoutTolerance));
            Submit(toggle);
            Assert.That(codePanel.style.display.value, Is.EqualTo(DisplayStyle.None));

            entry.SetAddress("delivery/changed", false);
            field.value = _root + "/OtherOutput";
            Assert.That(root.Q<Label>("workbench-reference-summary").text, Is.EqualTo("尚未预览"));
            AssertCodeReviewUnavailable(bar, "请先预览代码");
            field.value = Path.GetFullPath(output) + Path.DirectorySeparatorChar;
            Assert.That(root.Q<Label>("workbench-reference-summary").text, Does.Contain("将新建文件"));
            Assert.That(bar.Q<Button>("workbench-reference-toggle-code").enabledSelf, Is.True);
            Assert.That(bar.Q<Button>("workbench-reference-copy").enabledSelf, Is.True);
            Submit(root.Q<Button>("workbench-reference-write"));
            Assert.That(root.Q<Label>(className: "yl-delivery-code-text").text, Does.Contain("delivery/changed"));
            Assert.That(root.Q<Label>("workbench-reference-message").text,
                Does.Contain("待生成的常量代码已变化").And.Contain("已更新预览"));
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
            var conflictToggle = bar.Q<Button>("workbench-reference-toggle-code");
            var conflictCopy = bar.Q<Button>("workbench-reference-copy");
            Assert.That(conflictToggle.enabledSelf, Is.True);
            Assert.That(conflictCopy.enabledSelf, Is.True);
            var conflictCode = root.Q<ScrollView>("workbench-reference-code");
            Assert.That(conflictCode.style.display.value, Is.EqualTo(DisplayStyle.None));
            Submit(conflictToggle);
            Assert.That(conflictCode.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            var conflictSource = conflictCode.Q<Label>(className: "yl-delivery-code-text").text;
            Assert.That(conflictSource, Does.Contain("delivery/changed"));
            yield return AssertClipboardCopy(conflictSource, () => Submit(conflictCopy));
            Assert.That(root.Q<Label>("workbench-copy-feedback").style.display.value, Is.EqualTo(DisplayStyle.Flex));

            var write = root.Q<Button>("workbench-reference-write");
            Assert.That(write.enabledSelf, Is.True);
            Submit(write);
            Assert.That(message.text, Does.Contain("author.txt"));
            Assert.That(bar.Q<Button>("workbench-reference-copy").enabledSelf, Is.True);
            Assert.That(File.ReadAllBytes(foreign), Is.EqualTo(original));
            Assert.That(Directory.GetFiles(occupied).Select(Path.GetFileName), Is.EqualTo(new[] { "author.txt" }));

            entry.SetAddress(" ", false);
            field.value = output;
            Submit(root.Q<Button>("workbench-reference-preview"));
            Assert.That(message.ClassListContains("yl-delivery-message-error"), Is.True);
            Assert.That(message.text, Does.Contain($"条目「{path}」需要非空地址"));
            AssertCodeReviewUnavailable(bar, "处理受阻项后再预览代码");
            Assert.That(Directory.Exists(output) || File.Exists(output + ".meta"), Is.False);
        }

        [UnityTest]
        public IEnumerator RepreviewingTheSameDirectoryKeepsTheExpandedCodeAndScrollPosition()
        {
            var entries = Enumerable.Range(0, 70).Select(index =>
            {
                var asset = _root + $"/preview-{index}.txt";
                File.WriteAllText(asset, "preview");
                AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceSynchronousImport);
                var entry = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(asset), _settings.DefaultGroup, postEvent: false);
                entry.SetAddress($"preview/original-{index}", false);
                return entry;
            }).ToArray();
            SaveConfiguration();
            yield return OpenDelivery(openConstants: true);

            var root = _window.rootVisualElement;
            var directory = root.Q<TextField>("workbench-reference-directory");
            var output = _root + "/References";
            directory.value = output;
            var preview = root.Q<Button>("workbench-reference-preview");
            Submit(preview);
            var toggle = root.Q<Button>("workbench-reference-toggle-code");
            Submit(toggle);
            var code = root.Q<ScrollView>("workbench-reference-code");
            var source = code.Q<Label>(className: "yl-delivery-code-text");
            var highlight = code.Q<Label>("workbench-reference-code-highlight");
            yield return WaitFor(() => code.verticalScroller.highValue > 100);
            code.scrollOffset = new Vector2(0, 75);
            yield return WaitFor(() => Mathf.Abs(code.scrollOffset.y - 75) < 1);

            directory.value = Path.GetFullPath(output) + Path.DirectorySeparatorChar;
            entries[25].SetAddress("preview/current-25", false);
            Submit(preview);
            Assert.That(root.Q<ScrollView>("workbench-reference-code"), Is.SameAs(code));
            Assert.That(root.Q<Label>(className: "yl-delivery-code-text"), Is.SameAs(source));
            Assert.That(root.Q<Label>("workbench-reference-code-highlight"), Is.SameAs(highlight));
            Assert.That(root.Q<Button>("workbench-reference-toggle-code"), Is.SameAs(toggle));
            Assert.That(toggle.text, Is.EqualTo("收起代码 ▴"));
            Assert.That(code.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(source.text, Does.Contain("preview/current-25").And.Not.Contain("preview/original-25"));
            Assert.That(highlight.text, Does.Contain("preview/current-25").And.Not.Contain("preview/original-25"));
            yield return null;
            Assert.That(code.scrollOffset.y, Is.EqualTo(75f).Within(1f));

            yield return AssertClipboardCopy(source.text, () => Submit(root.Q<Button>("workbench-reference-copy")));

            directory.value = _root + "/OtherReferences";
            Assert.That(root.Q<ScrollView>("workbench-reference-code"), Is.Null);
            Submit(preview);
            Assert.That(root.Q<ScrollView>("workbench-reference-code"), Is.Not.SameAs(code));
            Assert.That(toggle.text, Is.EqualTo("查看代码 ▾"));
            Assert.That(Directory.Exists(output), Is.False);
        }

        [UnityTest]
        public IEnumerator GenerateWritesOnFirstClickAndReconfirmsChangesToOwnedOutput()
        {
            yield return OpenDelivery(openConstants: true);
            var root = _window.rootVisualElement;
            var output = Path.GetFullPath(_root + "/FirstGeneratedReferences");
            var source = Path.Combine(output, ResourceReferenceOutput.SourceName);
            var assembly = Path.Combine(output, ResourceReferenceOutput.AssemblyName + ".asmdef");
            root.Q<TextField>("workbench-reference-directory").value = output;
            Assert.That(root.Q<Label>("workbench-reference-summary").text, Is.EqualTo("尚未预览"));
            Assert.That(Directory.Exists(output), Is.False);

            var foreign = Path.Combine(output, "author.txt");
            // 在返回编辑器并执行延迟导入前核对生成文件，清理本用例的输出。
            try
            {
                Directory.CreateDirectory(output);
                File.WriteAllText(foreign, "作者文件");
                var write = root.Q<Button>("workbench-reference-write");
                Submit(write);
                Assert.That(root.Q<Label>("workbench-reference-message").text, Does.Contain("author.txt"));
                Assert.That(File.Exists(source), Is.False);
                Assert.That(write.enabledSelf, Is.True);

                File.Delete(foreign);
                Directory.Delete(output);
                Submit(write);
                Assert.That(root.Q<Label>("workbench-reference-message").text, Does.Contain("已写入常量代码"));
                Assert.That(File.Exists(source), Is.True);
                Assert.That(File.ReadAllText(assembly), Is.EqualTo(ResourceReferenceOutput.AssemblyDefinition));
                var sourceBefore = File.ReadAllBytes(source);
                Submit(root.Q<Button>("workbench-reference-preview"));
                var prior = ResourceCodeGenerator.PreviewReferences(_settings, output);
                File.WriteAllText(source + ".meta", "fileFormatVersion: 2\nguid: " + Guid.NewGuid().ToString("N") + "\n");
                var metaBefore = File.ReadAllBytes(source + ".meta");
                Assert.Throws<ResourceReferenceOutput.OutputChangedException>(
                    () => ResourceCodeGenerator.GenerateReviewedReferences(output, prior));

                Submit(root.Q<Button>("workbench-reference-write"));
                Assert.That(root.Q<Label>("workbench-reference-message").text,
                    Does.Contain("受管输出已变化").And.Contain("已更新预览"));
                Assert.That(File.ReadAllBytes(source), Is.EqualTo(sourceBefore));
                Assert.That(File.ReadAllBytes(source + ".meta"), Is.EqualTo(metaBefore));
                Submit(root.Q<Button>("workbench-reference-write"));
                Assert.That(root.Q<Label>("workbench-reference-message").text, Does.Contain("常量与现有文件一致"));
                Assert.That(File.ReadAllBytes(source), Is.EqualTo(sourceBefore));
            }
            finally
            {
                File.Delete(foreign);
                File.Delete(source);
                File.Delete(source + ".meta");
                File.Delete(assembly);
                File.Delete(assembly + ".meta");
                if (Directory.Exists(output) && !Directory.EnumerateFileSystemEntries(output).Any())
                {
                    Directory.Delete(output);
                    File.Delete(output + ".meta");
                }
            }
        }

        [UnityTest]
        public IEnumerator ReferenceDirectoryLocationTracksProjectChangesAndRejectsAssetsRoot()
        {
            const string FolderName = "ExternalReferences";
            var path = _root + "/" + FolderName;
            yield return OpenDelivery(openConstants: true);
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
            Assert.That(root.Q("workbench-delivery-preflight"), Is.Not.Null);
            Assert.That(root.Q<Label>("workbench-result-message").text, Is.EqualTo("配置检查发现 1 个错误"));
            var issue = root.Q<Foldout>("workbench-issue");
            Assert.That(issue.text, Does.Contain("启动时仍会自动检查 Catalog 更新"));
            issue.value = true;
            Assert.That(issue.Q<Label>(className: "yl-issue-detail").text, Does.Contain("Only update catalogs manually"));
            Selection.activeObject = fallback;
            Submit(issue.Query<Button>().ToList().Single(button => button.text == "在项目中选中 Settings"));
            Assert.That(Selection.activeObject, Is.SameAs(_settings));
            Assert.That(root.Q("workbench-problems").style.display.value, Is.EqualTo(DisplayStyle.None));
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
                AssertDeliveryOrder(root, hasExtension: false);
                Assert.That(root.Q("workbench-delivery-build-notices"), Is.Null);
                var status = root.Q("workbench-delivery-controlled").Q<Label>(className: "yl-delivery-check-detail");
                Assert.That(status.text, Is.EqualTo("仅手动检查 · 远端 Catalog 关闭"));

                _settings.BuildRemoteCatalog = true;
                EditorUtility.SetDirty(_settings);
                SaveConfiguration();
                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
                _probeSettingsPath = AssetDatabase.GetAssetPath(_settings);
                var settingsBytes = File.ReadAllBytes(_probeSettingsPath);
                var settingsMetaBytes = File.ReadAllBytes(_probeSettingsPath + ".meta");
                Submit(root.Q<Button>("workbench-delivery-recheck"));
                AssertDeliveryOrder(root, hasExtension: true);
                Assert.That(status.text, Is.EqualTo("仅手动检查 · 远端 Catalog 开启"));

                var card = root.Q("workbench-delivery-extension");
                Assert.That(card.Q<Label>(className: "yl-card-title").text, Is.EqualTo("工作台测试扩展"));
                var rows = card.Query("workbench-delivery-extension-row").ToList();
                Assert.That(rows.Count, Is.EqualTo(3));
                Assert.That(rows[0].Q(className: "yl-delivery-dot-blocked"), Is.Not.Null);
                Assert.That(rows[0].Q<Label>(className: "yl-delivery-check-detail").text, Is.EqualTo("只读定位探针"));
                Assert.That(rows[1].Q<Button>("workbench-delivery-extension-locate"), Is.Null);

                var locate = rows[0].Q<Button>("workbench-delivery-extension-locate");
                var detail = rows[0].Q<Label>(className: "yl-delivery-check-detail");
                var peer = rows[1].Q<Label>(className: "yl-delivery-check-detail");
                var originalText = detail.text;
                var originalWidth = root.style.width;
                detail.text = "第一行检查结果\n第二行说明\n第三行处理建议";
                root.style.width = 1280;
                yield return WaitFor(() => root.layout.width >= 1279 && detail.layout.height > locate.layout.height);
                Assert.That(detail.worldBound.xMin, Is.EqualTo(peer.worldBound.xMin).Within(1));
                Assert.That(locate.worldBound.center.y, Is.EqualTo(detail.worldBound.center.y).Within(1));
                root.style.width = 540;
                yield return WaitFor(() => root.layout.width <= 541 && locate.worldBound.yMin >= detail.worldBound.yMax);
                Assert.That(detail.worldBound.xMin, Is.EqualTo(peer.worldBound.xMin).Within(1));
                Assert.That(locate.worldBound.xMax, Is.EqualTo(detail.worldBound.xMax).Within(1));
                detail.text = originalText;
                root.style.width = originalWidth;

                var expectedGroup = _settings.DefaultGroup;
                Submit(locate);
                Assert.That(Selection.activeObject, Is.SameAs(expectedGroup));
                var ordinaryNotice = root.Q("workbench-delivery-full").Q("workbench-delivery-build-notice");
                Assert.That(ordinaryNotice.Q<Label>().text, Does.Contain(ProbeWarning));
                var updateNotice = root.Q("workbench-delivery-update").Q("workbench-delivery-build-notice");
                Assert.That(updateNotice.Q<Label>().text, Is.EqualTo(ordinaryNotice.Q<Label>().text));

                var archive = Path.GetFullPath(_root + "/UnwrittenState.bin");
                root.Q<TextField>("workbench-full-path").value = archive;
                var build = root.Q<Button>("workbench-full-build");
                Assert.That(build.enabledInHierarchy, Is.True, Rows(root));
                Submit(build);
                var dialog = root.Q("workbench-build-confirmation");
                Assert.That(dialog, Is.Not.Null, Rows(root));
                var dialogNotice = dialog.Q("workbench-delivery-build-notice");
                Assert.That(dialogNotice.Q<Label>().text, Is.EqualTo(ordinaryNotice.Q<Label>().text));
                var values = dialog.Query<Label>(className: "yl-delivery-fact-value").ToList();
                yield return WaitFor(() => values.Count == 4 && values.All(value => value.layout.width > 0));
                Assert.That(values.Max(value => value.worldBound.xMin) - values.Min(value => value.worldBound.xMin),
                    Is.LessThanOrEqualTo(1));
                Submit(dialog.Q<Button>("workbench-build-cancel"));

                _shouldFailProbe = true;
                Submit(root.Q<Button>("workbench-delivery-recheck"));
                AssertDeliveryOrder(root, hasExtension: true);
                var failedCard = root.Q("workbench-delivery-extension");
                Assert.That(failedCard.Q<Label>(className: "yl-card-title").text, Is.EqualTo("扩展报告暂不可用"));
                Assert.That(failedCard.Q("workbench-delivery-extension-row"), Is.Null);
                Assert.That(root.Q("workbench-delivery-build-notices"), Is.Null);
                Assert.That(build.enabledInHierarchy, Is.True, Rows(root));

                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
                Assert.That(File.ReadAllBytes(_probeSettingsPath), Is.EqualTo(settingsBytes));
                Assert.That(File.ReadAllBytes(_probeSettingsPath + ".meta"), Is.EqualTo(settingsMetaBytes));
                Assert.That(File.Exists(archive), Is.False);

                _probeSettingsPath = null;
                Submit(root.Q<Button>("workbench-delivery-recheck"));
                AssertDeliveryOrder(root, hasExtension: false);
            }
            finally
            {
                _shouldFailProbe = false;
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

        private static void AssertDeliveryOrder(VisualElement root, bool hasExtension)
        {
            var constants = root.Q("workbench-delivery-constants");
            Assert.That(constants.parent.Children().Select(child => child.name), Is.EqualTo(new[]
            {
                "workbench-delivery-preflight",
                "workbench-delivery-extension-slot",
                "workbench-delivery-content",
                "workbench-delivery-receipt",
                "workbench-delivery-constants"
            }));
            var extension = root.Q("workbench-delivery-extension-slot");
            Assert.That(extension.style.display.value, Is.EqualTo(hasExtension ? DisplayStyle.Flex : DisplayStyle.None));
            Assert.That(extension.childCount, Is.EqualTo(hasExtension ? 1 : 0));
            Assert.That(root.Q("workbench-delivery-content").Children().Select(child => child.name), Is.EqualTo(new[]
            {
                "workbench-delivery-full",
                "workbench-delivery-update"
            }));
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
        public IEnumerator EscapeAfterClickingTheBuildBackdropCancelsAndRestoresTheTrigger()
        {
            yield return OpenDelivery();
            _window.position = new Rect(40, 40, 1100, 740);
            _window.Focus();
            var root = _window.rootVisualElement;
            var archive = Path.GetFullPath(Path.Combine(_root, "EscapeConfirmation.bin"));
            var field = root.Q<TextField>("workbench-full-path");
            field.value = archive;
            var trigger = root.Q<Button>("workbench-full-build");
            var settingsBytes = File.ReadAllBytes(AssetDatabase.GetAssetPath(_settings));
            yield return WaitFor(() => trigger.enabledInHierarchy, () => Rows(root));
            Submit(trigger);
            var dialog = root.Q("workbench-build-confirmation");
            Assert.That(dialog, Is.Not.Null);
            var cancel = dialog.Q<Button>("workbench-build-cancel");
            yield return WaitFor(() => dialog.layout.width > 0 && root.focusController.focusedElement == cancel);

            var overlay = dialog.parent;
            var point = overlay.worldBound.min + new Vector2(2f, 2f);
            Assert.That(dialog.worldBound.Contains(point), Is.False);
            var hit = root.panel.Pick(point);
            Assert.That(hit == overlay || overlay.Contains(hit), Is.True);
            _window.SendEvent(new Event { type = EventType.MouseDown, button = 0, clickCount = 1, mousePosition = point });
            _window.SendEvent(new Event { type = EventType.MouseUp, button = 0, clickCount = 1, mousePosition = point });
            Assert.That(root.Q("workbench-build-confirmation"), Is.SameAs(dialog));
            Assert.That(ResourceWorkbenchInteraction.IsPointer(overlay), Is.True);
            _window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Escape, character = '\u001b' });
            yield return WaitFor(() => root.Q("workbench-build-confirmation") == null && root.focusController.focusedElement == trigger);
            Assert.That(ResourceWorkbenchInteraction.IsKeyboard(trigger), Is.True);
            Assert.That(root.Q<Label>("workbench-full-message").text, Does.Contain("已取消"));
            Assert.That(field.value, Is.EqualTo(archive));
            Assert.That(File.Exists(archive), Is.False);
            Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(_settings)), Is.EqualTo(settingsBytes));
        }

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
                _window.RecordBuildReceipt(_settings, CreateReceipt(archive), DateTimeOffset.Now);
                var history = root.Q("workbench-delivery-report");
                Assert.That(history, Is.Not.Null);
                Submit(validate);
                Assert.That(CheckDetail(root, "Configuration"), Does.Contain("配置检查通过"));
                _settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, false);
                yield return WaitFor(() => CheckDetail(root, "Configuration").Contains("已过期"));

                root.AddToClassList("yl-focus-keyboard");
                Submit(start);
                var dialog = root.Q("workbench-build-confirmation");
                Assert.That(dialog, Is.Not.Null, Rows(root));
                Assert.That(dialog.Query<Label>().ToList().Any(label => label.text == archive), Is.True);
                Submit(dialog.Q<Button>("workbench-build-cancel"));
                Assert.That(root.Q("workbench-build-confirmation"), Is.Null);
                Assert.That(root.focusController.focusedElement, Is.SameAs(start));
                Assert.That(field.value, Is.EqualTo(archive));
                Assert.That(File.Exists(archive), Is.False);
                Assert.That(root.Q<Label>("workbench-full-message").text, Does.Contain("已取消"));
                Assert.That(root.Q("workbench-delivery-report"), Is.SameAs(history));

                Submit(start);
                dialog = root.Q("workbench-build-confirmation");
                Assert.That(dialog, Is.Not.Null, Rows(root));
                var confirm = dialog.Q<Button>("workbench-build-confirm");
                yield return FocusForInput(confirm);
                Submit(confirm);
                var buildStatus = root.Q<Label>("workbench-full-message");
                var heading = root.Q<Label>("workbench-full-build-heading");
                Assert.That(buildStatus.text, Does.Contain("正在构建"));
                Assert.That(start.enabledSelf, Is.False);
                Assert.That(heading.tabIndex, Is.EqualTo(-1));
                Assert.That(root.focusController.focusedElement, Is.SameAs(heading));
                Assert.That(root.Q("workbench-build-confirmation"), Is.Null);
                EditorSceneManager.MarkSceneDirty(scene);
                yield return WaitFor(() => buildStatus.text.Contains("构建条件已变化"));
                Assert.That(root.focusController.focusedElement, Is.SameAs(heading));
                Assert.That(CheckDetail(root, "ScenesSaved"), Does.Contain("受阻").And.Contain("Authoring"));
                Assert.That(root.Q<Label>("workbench-update-message").text, Is.Empty);
                Assert.That(root.Q("workbench-delivery-report"), Is.SameAs(history));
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
            var archive = Path.GetFullPath(Path.Combine("Temp", Path.GetFileName(_root) + "-UpdateState.bin"));
            File.WriteAllBytes(archive, new byte[] { 1, 2, 3, 4 });
            try
            {
                var time = File.GetLastWriteTimeUtc(archive);
                root.Q<TextField>("workbench-full-path").value = Path.GetFullPath(_root + "/NewState.bin");
                root.Q<TextField>("workbench-update-path").value = archive;
                var full = root.Q<Button>("workbench-full-build");
                var update = root.Q<Button>("workbench-update-build");
                Assert.That(full.enabledSelf, Is.True, Rows(root));
                Assert.That(update.enabledSelf, Is.True, Rows(root));
                Submit(update);
                var dialog = root.Q("workbench-build-confirmation");
                Assert.That(dialog, Is.Not.Null, Rows(root));
                Assert.That(dialog.Query<Label>().ToList().Any(label => label.text == archive), Is.True);

                var replacement = new byte[] { 1, 2, 3, 5 };
                root.AddToClassList("yl-focus-keyboard");
                var confirm = dialog.Q<Button>("workbench-build-confirm");
                yield return FocusForInput(confirm);
                Submit(confirm);

                var buildStatus = root.Q<Label>("workbench-update-message");
                Assert.That(buildStatus.text, Does.Contain("正在构建"));
                Assert.That(full.enabledSelf, Is.False);
                Assert.That(update.enabledSelf, Is.False);
                Assert.That(root.focusController.focusedElement, Is.SameAs(root.Q<Label>("workbench-update-build-heading")));
                File.WriteAllBytes(archive, replacement);
                File.SetLastWriteTimeUtc(archive, time);
                Assert.That(root.Q("workbench-build-confirmation"), Is.Null);
                yield return WaitFor(() => buildStatus.text.Contains("确认后归档内容已变化"), () => buildStatus.text);
                Assert.That(full.enabledSelf, Is.True, Rows(root));
                Assert.That(update.enabledSelf, Is.True, Rows(root));
                Assert.That(root.focusController.focusedElement, Is.SameAs(update));
                Assert.That(root.Q<Label>("workbench-full-message").text, Is.Empty);
                Assert.That(root.Q("workbench-delivery-report"), Is.Null);
                Assert.That(File.ReadAllBytes(archive), Is.EqualTo(replacement));
            }
            finally
            {
                File.Delete(archive);
            }
        }

        [UnityTest]
        public IEnumerator SameNameBuilderReplacementInTheConfirmedSlotRequiresNewConfirmation() =>
            RejectChangedConfirmation(replaceBuilder: true);

        [UnityTest]
        public IEnumerator ModificationBeforeDeferredRefreshRequiresNewConfirmation() =>
            RejectChangedConfirmation(replaceBuilder: false);

        [UnityTest]
        public IEnumerator SavedAddressChangeBeforeDeferredBuildRequiresNewConfirmationWithoutAnEvent() =>
            RejectChangedConfirmation(replaceBuilder: false, silentChange: true);

        private IEnumerator RejectChangedConfirmation(bool replaceBuilder, bool silentChange = false)
        {
            var asset = _root + "/confirmed-entry.txt";
            File.WriteAllText(asset, "confirmed build");
            AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceSynchronousImport);
            var entry = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(asset), _settings.DefaultGroup, postEvent: false);
            entry.SetAddress("before-confirmation", false);
            _settings.BuildRemoteCatalog = false;
            SaveConfiguration();
            var index = _settings.ActivePlayerDataBuilderIndex;
            var original = _settings.DataBuilders[index];
            var replacement = Object.Instantiate(original);
            replacement.name = original.name;
            AssetDatabase.CreateFolder(_root, "Replacement");
            AssetDatabase.CreateAsset(replacement, _root + "/Replacement/" + original.name + ".asset");
            Assert.That(replacement.name, Is.EqualTo(original.name));
            Assert.That(replacement, Is.Not.SameAs(original));
            yield return OpenDelivery();
            yield return null;

            var root = _window.rootVisualElement;
            var archive = Path.GetFullPath(_root + "/StaleConfirmation.bin");
            root.Q<TextField>("workbench-full-path").value = archive;
            var completed = 0;
            BuildScript.buildCompleted += CountBuild;
            try
            {
                Submit(root.Q<Button>("workbench-full-build"));
                if (silentChange)
                {
                    // 与 RunBuild 进入同一轮 delayCall，先保存合法的不同地址，来不及收到项目变更通知。
                    EditorApplication.delayCall += QueueAddressChange;
                }
                Submit(root.Q<Button>("workbench-build-confirm"));
                var status = root.Q<Label>("workbench-full-message");
                Assert.That(status.text, Does.Contain("正在构建"), Rows(root));
                if (replaceBuilder)
                {
                    _settings.DataBuilders[index] = replacement;
                    Assert.That(_settings.ActivePlayerDataBuilderIndex, Is.EqualTo(index));
                    Assert.That(ResourceEditorOperations.InspectBuild(_settings).Builder, Is.SameAs(replacement));
                }
                else if (!silentChange)
                {
                    // 让构建回调先排队，配置通知触发的下一轮界面刷新排在它之后。
                    EditorApplication.delayCall += ChangeConfiguration;
                }
                yield return WaitForDeferredBuild();
                if (!replaceBuilder)
                {
                    Assert.That(entry.address, Is.EqualTo("after-confirmation"));
                }
                Assert.That(completed, Is.Zero, status.text);
                Assert.That(File.Exists(archive), Is.False);
                Assert.That(status.text, Does.Contain("重新确认"), status.text);
                Assert.That(root.Q("workbench-delivery-report"), Is.Null);
            }
            finally
            {
                EditorApplication.delayCall -= QueueAddressChange;
                EditorApplication.delayCall -= ChangeConfiguration;
                BuildScript.buildCompleted -= CountBuild;
                _settings.DataBuilders[index] = original;
            }

            void QueueAddressChange() => EditorApplication.delayCall += ChangeConfiguration;

            void ChangeConfiguration()
            {
                entry.SetAddress("after-confirmation", false);
                SaveConfiguration();
                if (!silentChange)
                {
                    _settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, false);
                }
            }

            void CountBuild(AddressableAssetBuildResult result)
            {
                if (result is AddressablesPlayerBuildResult)
                {
                    completed++;
                }
            }
        }

        [UnityTest]
        public IEnumerator ConfirmedBuildRunsOnceWhenNavigatingAwayAndLeavesAReceipt()
        {
            var asset = _root + "/build-entry.txt";
            File.WriteAllText(asset, "workbench build");
            AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceSynchronousImport);
            var entry = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(asset), _settings.DefaultGroup, postEvent: false);
            entry.SetAddress("workbench/build-entry", false);
            _settings.BuildRemoteCatalog = false;
            SaveConfiguration();
            yield return OpenDelivery();
            yield return null;

            var root = _window.rootVisualElement;
            var archive = Path.GetFullPath(_root + "/ContentState.bin");
            root.Q<TextField>("workbench-full-path").value = archive;
            var full = root.Q<Button>("workbench-full-build");
            Assert.That(full.enabledSelf, Is.True, Rows(root));
            int buildsCompleted = 0;
            BuildScript.buildCompleted += CountBuild;
            try
            {
                Submit(full);
                Submit(root.Q<Button>("workbench-build-confirm"));
                Assert.That(root.Q<Label>("workbench-full-message").text, Does.Contain("正在构建"));
                Assert.That(full.enabledSelf, Is.False);
                Submit(full);
                Assert.That(root.Q("workbench-build-confirmation"), Is.Null);
                Assert.That(buildsCompleted, Is.Zero);
                SelectPage(root, "diagnostics");
                Assert.That(root.Q("workbench-diagnostics"), Is.Not.Null);
                Assert.That(root.Q("workbench-delivery-preflight"), Is.Null);
                yield return WaitFor(() => File.Exists(archive),
                    () => "The build did not archive its state after leaving Delivery.");
                Assert.That(root.Q("workbench-diagnostics"), Is.Not.Null);

                SelectPage(root, "delivery");
                yield return WaitFor(() => root.Q("workbench-delivery-report") != null);
                var receipt = root.Q("workbench-delivery-report");
                Assert.That(receipt.Query<Label>().ToList().Select(label => label.text),
                    Does.Contain("普通全量构建").And.Contain(archive));
                var status = root.Q<Label>("workbench-full-message");
                Assert.That(status.text, Is.EqualTo("已完成全量构建并归档状态。"));
                Assert.That(status.ClassListContains("yl-delivery-message-success"), Is.True);
                yield return WaitForDeferredBuild();
                Assert.That(buildsCompleted, Is.EqualTo(1));
            }
            finally
            {
                BuildScript.buildCompleted -= CountBuild;
            }

            void CountBuild(AddressableAssetBuildResult result)
            {
                if (result is AddressablesPlayerBuildResult)
                {
                    buildsCompleted++;
                }
            }
        }

        [UnityTest]
        public IEnumerator ReturningToDeliveryShowsWhyTheConfirmedBuildWasBlocked()
        {
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            var archive = Path.GetFullPath(Path.Combine("Temp", Path.GetFileName(_root) + "-BlockedState.bin"));
            var existingState = new byte[] { 2, 4, 6 };
            try
            {
                root.Q<TextField>("workbench-full-path").value = archive;
                Submit(root.Q<Button>("workbench-full-build"));
                Submit(root.Q<Button>("workbench-build-confirm"));
                Assert.That(root.Q<Label>("workbench-full-message").text, Does.Contain("正在构建"));

                SelectPage(root, "diagnostics");
                Assert.That(root.Q("workbench-delivery-preflight"), Is.Null);
                File.WriteAllBytes(archive, existingState);
                yield return WaitForDeferredBuild();

                SelectPage(root, "delivery");
                var status = root.Q<Label>("workbench-full-message");
                Assert.That(status.text, Does.Contain("内容状态归档路径已占用，请选择新的路径").And.Contain(archive));
                Assert.That(status.ClassListContains("yl-delivery-message-error"), Is.True);
                Assert.That(root.Q<Label>("workbench-update-message").text, Is.Empty);
                Assert.That(root.Q("workbench-delivery-report"), Is.Null);
                Assert.That(File.ReadAllBytes(archive), Is.EqualTo(existingState));

                root.Q<TextField>("workbench-full-path").value = archive + "-new.bin";
                SelectPage(root, "overview");
                SelectPage(root, "delivery");
                Assert.That(root.Q<Label>("workbench-full-message").text, Is.Empty);
            }
            finally
            {
                File.Delete(archive);
            }
        }

        [UnityTest]
        public IEnumerator RebuildingTheWindowCancelsAConfirmedBuildBeforeItCanStart()
        {
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            var archive = Path.GetFullPath(_root + "/ContentState.bin");
            root.Q<TextField>("workbench-full-path").value = archive;
            Submit(root.Q<Button>("workbench-full-build"));
            Submit(root.Q<Button>("workbench-build-confirm"));
            Assert.That(root.Q<Label>("workbench-full-message").text, Does.Contain("正在构建"));

            _window.CreateGUI();
            yield return WaitForDeferredBuild();
            Assert.That(root.Q<TextField>("workbench-full-path").value, Is.EqualTo(archive));
            Assert.That(root.Q<Button>("workbench-full-build").enabledSelf, Is.True, Rows(root));
            Assert.That(root.Q<Label>("workbench-full-message").text, Is.Empty);
            Assert.That(root.Q("workbench-delivery-report"), Is.Null);
            Assert.That(File.Exists(archive), Is.False);
        }

        private static IEnumerator WaitForDeferredBuild()
        {
            int callbacks = 0;
            EditorApplication.delayCall += Advance;
            try
            {
                yield return WaitFor(() => callbacks == 3);
            }
            finally
            {
                EditorApplication.delayCall -= Advance;
            }
            void Advance()
            {
                callbacks++;
                if (callbacks < 3)
                {
                    EditorApplication.delayCall += Advance;
                }
            }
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
                var completedAt = DateTimeOffset.Now;
                ResourceWorkbenchWindow.AddBuildReceipt(target, report, completedAt, value => error = value,
                    value => opened = value, value => copied = value);
                var receipt = target.Q("workbench-delivery-report");
                Assert.That(receipt, Is.Not.Null);
                Assert.That(receipt.Query<Label>().ToList().Select(label => label.text),
                    Does.Contain(isUpdate ? "使用的输入归档" : "本次新建归档"));
                var outputLabel = receipt.Query<Label>(className: "yl-delivery-fact-value").ToList()
                    .Single(label => label.text == output);
                Assert.That(outputLabel.selection.isSelectable, Is.True);
                Assert.That(outputLabel.tooltip, Is.Null.Or.Empty);
                Submit(receipt.Q<Button>("workbench-delivery-open-output"));
                Assert.That(opened, Is.EqualTo(Path.GetDirectoryName(output)));
                Submit(receipt.Q<Button>("workbench-delivery-copy-report"));
                var copyFeedback = _window.rootVisualElement.Q<Label>("workbench-copy-feedback");
                Assert.That(copyFeedback.text, Is.EqualTo("已复制构建回执摘要"));
                Assert.That(copyFeedback.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(receipt.Contains(copyFeedback), Is.False);
                Assert.That(copied, Does.Contain(isUpdate ? "普通内容更新" : "普通全量构建")
                    .And.Contain(completedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture))
                    .And.Contain("构建时环境").And.Contain("frozen-profile-id").And.Contain("frozen-settings-guid")
                    .And.Contain(output).And.Contain(archive).And.Contain("未执行上传、部署或 Player 验证"));
                Assert.That(error, Is.Null);
            }
            File.Delete(output);
            Submit(target.Q<Button>("workbench-delivery-open-output"));
            Assert.That(error, Does.Contain("输出已移动或删除"));
        }

        [UnityTest]
        public IEnumerator BuildActionsAndDraftsTrackEachCardAndTheSelectedSettings()
        {
            _settings.BuildRemoteCatalog = false;
            SaveConfiguration();
            yield return OpenDelivery();
            var root = _window.rootVisualElement;
            var full = Path.GetFullPath(_root + "/NewState.bin");
            var update = Path.GetFullPath(_root + "/PreviousState.bin");
            File.WriteAllBytes(update, new byte[] { 1, 2, 3 });
            Assert.That(root.Q<Button>("workbench-full-build").enabledSelf, Is.False);
            root.Q<TextField>("workbench-update-path").value = update;
            Assert.That(root.Q<Button>("workbench-update-build").enabledSelf, Is.False);
            Assert.That(root.Q<Label>("workbench-update-availability").text, Does.Contain("开启并保存远端 Catalog"));

            root.Q<TextField>("workbench-full-path").value = full;
            Assert.That(root.Q<Button>("workbench-full-build").enabledSelf, Is.True, Rows(root));
            Assert.That(root.Q<Label>("workbench-full-availability").text, Is.Empty);
            Assert.That(root.Q<Button>("workbench-update-build").enabledSelf, Is.False);
            _settings.BuildRemoteCatalog = true;
            EditorUtility.SetDirty(_settings);
            SaveConfiguration();
            yield return WaitFor(() => root.Q<Button>("workbench-update-build").enabledSelf, () => Rows(root));
            var fullField = root.Q<TextField>("workbench-full-path");
            fullField.value = "";
            Assert.That(root.Q<Button>("workbench-full-build").enabledSelf, Is.False);
            Assert.That(root.Q<Button>("workbench-update-build").enabledSelf, Is.True);
            fullField.value = full;

            var completedAt = DateTimeOffset.Now.AddHours(-1);
            _window.RecordBuildReceipt(_settings, CreateReceipt(full), completedAt);
            SelectPage(root, "overview");
            yield return WaitFor(() => root.Q("workbench-delivery-receipt") == null);
            SelectPage(root, "delivery");
            yield return WaitFor(() => root.Q("workbench-delivery-report") != null);
            AssertDraftsAndHistory();
            _window.CreateGUI();
            yield return WaitFor(() => root.Q("workbench-delivery-report") != null);
            AssertDraftsAndHistory();

            AssetDatabase.CreateFolder(_root, "OtherSettings");
            var other = AddressableAssetSettings.Create(_root + "/OtherSettings", "Settings", true, true);
            Assert.That(other.name, Is.EqualTo(_settings.name), "Settings display names cannot identify delivery sessions.");
            Selection.activeObject = other;
            ResourceWorkbenchWindow.OpenWorkbench();
            SelectPage(root, "delivery");
            Assert.That(root.Q<TextField>("workbench-full-path").value, Is.Empty);
            Assert.That(root.Q<TextField>("workbench-update-path").value, Is.Empty);
            Assert.That(root.Q("workbench-delivery-report"), Is.Null);
            root.Q<TextField>("workbench-update-path").value = Path.GetFullPath(_root + "/OtherState.bin");

            yield return OpenDelivery();
            AssertDraftsAndHistory();

            void AssertDraftsAndHistory()
            {
                Assert.That(root.Q<TextField>("workbench-full-path").value, Is.EqualTo(full));
                Assert.That(root.Q<TextField>("workbench-update-path").value, Is.EqualTo(update));
                var receipt = root.Q("workbench-delivery-report");
                Assert.That(receipt.Q<Label>(className: "yl-card-title").text, Does.Contain("历史回执"));
                Assert.That(receipt.Query<Label>().ToList().Select(label => label.text),
                    Does.Contain(completedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)));
            }
        }

        [UnityTest]
        public IEnumerator ArchiveBrowsePreferenceOnlyRecordsAValidatedSelectionDirectory()
        {
            var project = Path.GetDirectoryName(Application.dataPath);
            var key = ResourceWorkbenchWindow.ArchiveDirectoryPreferenceKey(project);
            Assert.That(key, Is.Not.EqualTo(ResourceWorkbenchWindow.ArchiveDirectoryPreferenceKey(project + "-other")));
            Assert.That(key, Does.Not.Contain(project));
            var hadPrevious = EditorPrefs.HasKey(key);
            var previous = EditorPrefs.GetString(key);
            try
            {
                EditorPrefs.DeleteKey(key);
                yield return OpenDelivery();
                var root = _window.rootVisualElement;
                var archive = Path.GetFullPath(_root + "/NewState.bin");
                root.Q<TextField>("workbench-full-path").value = archive;
                Assert.That(ResourceWorkbenchWindow.ReadArchiveBrowseDirectory(), Is.Empty);
                Assert.That(ResourceWorkbenchWindow.AcceptArchiveBrowseSelection(_settings, "", false), Is.Null);
                Assert.Throws<ArgumentException>(() =>
                    ResourceWorkbenchWindow.AcceptArchiveBrowseSelection(_settings, _root + "/Wrong.txt", false));
                Assert.That(EditorPrefs.HasKey(key), Is.False);
                Assert.That(ResourceWorkbenchWindow.AcceptArchiveBrowseSelection(_settings, archive, false), Is.EqualTo(archive));
                Assert.That(ResourceWorkbenchWindow.ReadArchiveBrowseDirectory(), Is.EqualTo(Path.GetDirectoryName(archive)));
                Assert.That(EditorPrefs.GetString(key), Is.EqualTo(Path.GetDirectoryName(archive)));

                var archived = Directory.CreateDirectory(Path.GetFullPath(_root + "/Archived")).FullName;
                var update = Path.Combine(archived, "PreviousState.bin");
                Assert.Throws<FileNotFoundException>(() =>
                    ResourceWorkbenchWindow.AcceptArchiveBrowseSelection(_settings, update, true));
                Assert.That(EditorPrefs.GetString(key), Is.EqualTo(Path.GetDirectoryName(archive)));
                File.WriteAllBytes(update, new byte[] { 1, 2, 3 });
                Assert.That(ResourceWorkbenchWindow.AcceptArchiveBrowseSelection(_settings, update, true), Is.EqualTo(update));
                Assert.That(EditorPrefs.GetString(key), Is.EqualTo(archived));

                var missing = Path.GetFullPath(_root + "/MissingDirectory");
                EditorPrefs.SetString(key, missing);
                Assert.That(ResourceWorkbenchWindow.ReadArchiveBrowseDirectory(), Is.Empty);
                Assert.That(EditorPrefs.GetString(key), Is.EqualTo(missing));
            }
            finally
            {
                if (hadPrevious)
                {
                    EditorPrefs.SetString(key, previous);
                }
                else
                {
                    EditorPrefs.DeleteKey(key);
                }
            }
        }

        [UnityTest]
        public IEnumerator PreflightSaveOnlyTouchesTheExplicitResourceConfigurationScope()
        {
            var previousScene = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            var scenePath = _root + "/DirtyAuthoring.unity";
            try
            {
                Assert.That(EditorSceneManager.SaveScene(scene, scenePath), Is.True);
                var peer = _settings.CreateGroup("Peer", false, false, false, null, typeof(BundledAssetGroupSchema));
                var peerSchema = peer.GetSchema<BundledAssetGroupSchema>();
                SaveConfiguration();
                yield return OpenDelivery();
                var root = _window.rootVisualElement;
                var settingsPath = AssetDatabase.GetAssetPath(_settings);
                var schema = _settings.DefaultGroup.GetSchema<BundledAssetGroupSchema>();
                var schemaPath = AssetDatabase.GetAssetPath(schema);
                var settingsBefore = File.ReadAllBytes(settingsPath);
                var schemaBefore = File.ReadAllBytes(schemaPath);
                var sceneBefore = File.ReadAllBytes(scenePath);
                _settings.BuildRemoteCatalog = !_settings.BuildRemoteCatalog;
                EditorUtility.SetDirty(_settings);
                using var data = new SerializedObject(schema);
                var compression = data.FindProperty("m_Compression");
                compression.intValue = (compression.intValue + 1) % 3;
                Assert.That(data.ApplyModifiedProperties(), Is.True);
                EditorSceneManager.MarkSceneDirty(scene);

                const string SettingsSave = "workbench-build-save-SettingsSaved";
                const string GroupsSave = "workbench-build-save-GroupsAndSchemasSaved";
                yield return WaitFor(() => root.Q<Button>(SettingsSave) != null && root.Q<Button>(GroupsSave) != null);
                Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(settingsBefore));
                Assert.That(File.ReadAllBytes(schemaPath), Is.EqualTo(schemaBefore));

                var settingsSave = root.Q<Button>(SettingsSave);
                yield return FocusForInput(settingsSave);
                Submit(settingsSave);
                Assert.That(root.focusController.focusedElement, Is.SameAs(root.Q<Button>("workbench-delivery-recheck")));
                Assert.That(CheckDetail(root, "SettingsSaved"), Does.Contain("已保存"));
                Assert.That(CheckDetail(root, "Configuration"), Does.Contain("配置检查通过"));
                Assert.That(File.ReadAllBytes(settingsPath), Is.Not.EqualTo(settingsBefore));
                Assert.That(File.ReadAllBytes(schemaPath), Is.EqualTo(schemaBefore));
                Assert.That(EditorUtility.IsDirty(schema), Is.True);
                Assert.That(scene.isDirty, Is.True);

                var groupsSave = root.Q<Button>(GroupsSave);
                var peerPath = AssetDatabase.GetAssetPath(peerSchema);
                var peerBefore = File.ReadAllBytes(peerPath);
                Assert.That(groupsSave.text, Is.EqualTo("保存资源配置"));
                Assert.That(groupsSave.tooltip, Does.Contain(schemaPath).And.Not.Contain(peerPath));
                using (var peerData = new SerializedObject(peerSchema))
                {
                    var peerCompression = peerData.FindProperty("m_Compression");
                    peerCompression.intValue = (peerCompression.intValue + 1) % 3;
                    Assert.That(peerData.ApplyModifiedProperties(), Is.True);
                }

                Submit(groupsSave);
                Assert.That(EditorUtility.IsDirty(peerSchema), Is.True);
                Assert.That(File.ReadAllBytes(peerPath), Is.EqualTo(peerBefore));
                Assert.That(File.ReadAllBytes(schemaPath), Is.Not.EqualTo(schemaBefore));
                var refreshed = root.Q<Button>(GroupsSave);
                Assert.That(refreshed.tooltip, Does.Contain(peerPath).And.Not.Contain(schemaPath));
                Submit(refreshed);
                Assert.That(EditorUtility.IsDirty(peerSchema), Is.False);
                Assert.That(File.ReadAllBytes(peerPath), Is.Not.EqualTo(peerBefore));
                Assert.That(CheckDetail(root, "GroupsAndSchemasSaved"), Does.Contain("已保存"));
                Assert.That(File.ReadAllBytes(schemaPath), Is.Not.EqualTo(schemaBefore));
                Assert.That(root.Q<Label>("workbench-delivery-preflight-message").text, Does.Contain("已保存资源配置"));
                Assert.That(CheckDetail(root, "ScenesSaved"), Does.Contain("受阻"));
                Assert.That(scene.isDirty, Is.True);
                Assert.That(File.ReadAllBytes(scenePath), Is.EqualTo(sceneBefore));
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

        private ResourceEditorBuildReport CreateReceipt(string archive) => new()
        {
            Result = new AddressablesPlayerBuildResult { OutputPath = Path.GetFullPath(_root + "/runtime-settings.json") },
            Target = BuildTarget.StandaloneWindows64,
            ProfileId = "historical-profile",
            ProfileName = "历史构建环境",
            SettingsGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(_settings)),
            ContentStatePath = archive
        };

        private IEnumerator FocusForInput(VisualElement control)
        {
            _window.Focus();
            yield return WaitFor(() => EditorWindow.focusedWindow == _window && control.panel != null &&
                control.enabledInHierarchy && control.layout.width > 0 && control.layout.height > 0,
                () => $"控件尚未就绪 {control.name}，工作台焦点 {EditorWindow.focusedWindow == _window}，" +
                    $"已挂载 {control.panel != null}，启用 {control.enabledInHierarchy}，布局 {control.layout}。");
            control.Focus();
            yield return WaitFor(() => control.focusController?.focusedElement == control,
                () => $"控件未取得焦点 {control.name}，当前焦点 {control.focusController?.focusedElement?.GetType().Name}。");
        }

        private static IEnumerator AssertClipboardCopy(string expected, Action copy)
        {
            var previous = EditorGUIUtility.systemCopyBuffer;
            try
            {
                copy();
                // 系统剪贴板由桌面共享。空读时只复核读取，不再次复制或覆盖其他输入。
                var deadline = EditorApplication.timeSinceStartup + 0.25d;
                string actual = EditorGUIUtility.systemCopyBuffer;
                while (string.IsNullOrEmpty(actual) && EditorApplication.timeSinceStartup < deadline)
                {
                    yield return null;
                    actual = EditorGUIUtility.systemCopyBuffer;
                }

                // 失败时不能把用户在测试期间复制的内容写入 NUnit 回执。
                Assert.That(string.Equals(actual, expected, StringComparison.Ordinal), Is.True,
                    string.IsNullOrEmpty(actual) ? "未读到工作台复制的内容。" : "剪贴板内容与预期不符。");
            }
            finally
            {
                if (EditorGUIUtility.systemCopyBuffer == expected)
                {
                    EditorGUIUtility.systemCopyBuffer = previous;
                }
            }
        }

        private static IEnumerator AssertEscapedCodeCopy(Label code, string generatedCode, string suffix)
        {
            var start = generatedCode.IndexOf(suffix, StringComparison.Ordinal);
            yield return AssertClipboardCopy(suffix, () => SelectAndCopy(false));
            // 复现两次命令之间焦点离开预览的情形。
            code.Blur();
            yield return AssertClipboardCopy(generatedCode, () => SelectAndCopy(true));

            void SelectAndCopy(bool selectAll)
            {
                // 两次复制之间可能丢失焦点，在发送原生命令的同一帧建立选区。
                code.Focus();
                Assert.That(code.focusController.focusedElement, Is.SameAs(code));
                if (selectAll)
                {
                    code.selection.SelectAll();
                }
                else
                {
                    code.selection.SelectRange(start, start + suffix.Length);
                }
                Assert.That(code.selection.cursorIndex, Is.Not.EqualTo(code.selection.selectIndex));

                using var copy = ExecuteCommandEvent.GetPooled("Copy");
                copy.target = code;
                code.SendEvent(copy);
            }
        }

        private static IEnumerator VerifySelectionColors(VisualElement root, TextField field, Label code, Label highlight)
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
                    var keywordColor = ColorUtility.ToHtmlStringRGB(CSharpCodePalette.ColorFor(CSharpTokenKind.Keyword, isDarkTheme));

                    // 读取绘制实际使用的颜色，同时验证输入框和可选中的只读文本。
#pragma warning disable CS0618
                    yield return WaitFor(() =>
                            Mathf.Abs(field.textSelection.selectionColor.a - expectedAlpha) <= ColorTolerance &&
                            Mathf.Abs(code.selection.selectionColor.a - expectedAlpha) <= ColorTolerance &&
                            highlight.text.Contains($"<color=#{keywordColor}>", StringComparison.Ordinal),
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

        private IEnumerator OpenDelivery(bool openConstants = false)
        {
            Selection.activeObject = _settings;
            ResourceWorkbenchWindow.OpenWorkbench();
            _window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
            var root = _window.rootVisualElement;
            yield return WaitFor(() => root.Q("workbench-tab-delivery") != null, () => "交付页签未挂载。");
            SelectPage(root, "delivery");
            yield return WaitFor(() => root.Q("workbench-delivery-preflight") != null, () => "交付预检未挂载。");
            if (openConstants && root.Q("workbench-reference-settings").style.display.value == DisplayStyle.None)
            {
                Submit(root.Q<Button>("workbench-reference-section-toggle"));
            }
        }

        private static void SelectPage(VisualElement root, string name)
        {
#if UNITY_6000_0_OR_NEWER
            root.Q<TabView>("workbench-pages").activeTab = root.Q<Tab>("workbench-tab-" + name);
#else
            Submit(root.Q<Button>("workbench-tab-" + name));
#endif
        }

        private static void AssertCodeReviewUnavailable(VisualElement bar, string hint)
        {
            var summary = bar.Q<Label>("workbench-reference-summary");
            var toggle = bar.Q<Button>("workbench-reference-toggle-code");
            var copy = bar.Q<Button>("workbench-reference-copy");
            Assert.That(toggle.parent, Is.SameAs(summary.parent));
            Assert.That(copy.parent, Is.SameAs(summary.parent));
            Assert.That(toggle.text, Is.EqualTo("查看代码 ▾"));
            Assert.That(copy.text, Is.EqualTo("复制代码"));
            Assert.That(toggle.enabledSelf, Is.False);
            Assert.That(copy.enabledSelf, Is.False);
            Assert.That(toggle.tooltip, Does.Contain(hint));
            Assert.That(copy.tooltip, Does.Contain(hint));
            Assert.That(bar.parent.Q("workbench-reference-code"), Is.Null);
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
                if (_shouldFailProbe)
                {
                    throw new InvalidOperationException();
                }
            }
        }
    }
}
