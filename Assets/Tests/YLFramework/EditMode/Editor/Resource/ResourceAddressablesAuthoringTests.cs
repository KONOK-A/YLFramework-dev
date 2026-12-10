using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.TestTools;
using UnityEngine.U2D;
using UnityEngine.UIElements;
using YLFramework.Editor.Resource;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Resource
{
    [Category("YL.Resource.Addressables.Authoring")]
    [Category("YL.Resource.Addressables")]
    public sealed class ResourceAddressablesAuthoringTests
    {
        private string _root;
        private string _rootGuid;
        private AddressableAssetSettings _settings;
        private string _spritePath;
        private ResourceWorkbenchWindow _batchWindow;
        private Object[] _batchSelection;
        private string AtlasDirectory => _root + "/Atlases";

        [SetUp]
        public void SetUp()
        {
            string folder = "YLAddressablesAuthoring-" + Guid.NewGuid().ToString("N");
            Assert.That(Directory.Exists("Assets/" + folder) || File.Exists("Assets/" + folder) || File.Exists("Assets/" + folder + ".meta"), Is.False);
            _rootGuid = AssetDatabase.CreateFolder("Assets", folder);
            Assert.That(_rootGuid, Has.Length.EqualTo(32));
            _root = "Assets/" + folder;
            _settings = AddressableAssetSettings.Create(_root, "Settings", true, true);
            _settings.DisableCatalogUpdateOnStartup = true;
        }

        private void RestoreBatchWindow()
        {
            if (_batchWindow)
            {
                _batchWindow.Close();
            }
            _batchWindow = null;
            if (_batchSelection != null)
            {
                Selection.objects = _batchSelection;
                _batchSelection = null;
            }
        }

        [TearDown]
        public void TearDown()
        {
            // 嵌套的 UnityTest 等待失败时，外层迭代器可能没有执行 finally。
            RestoreBatchWindow();
            if (_settings)
            {
                Undo.ClearUndo(_settings);
                foreach (var group in _settings.groups.Where(group => group))
                    Undo.ClearUndo(group);
            }
            if (AssetDatabase.IsValidFolder(_root))
            {
                Assert.That(AssetDatabase.AssetPathToGUID(_root), Is.EqualTo(_rootGuid), "Do not delete a replaced test root.");
                Assert.That(AssetDatabase.DeleteAsset(_root), Is.True);
            }
        }

        [Test]
        public void ValidationAndLookupUseOfficialEntriesWithoutChangingThem()
        {
            var entry = Add("greeting", "app/text/greeting");
            var before = EditorJsonUtility.ToJson(_settings);

            var errors = (string[])Invoke("Validate", _settings);
            var found = Invoke("FindUniqueEntry", _settings, "app/text/greeting");

            Assert.That(errors, Is.Empty);
            Assert.That(found, Is.SameAs(entry));
            Assert.That(Invoke("FindUniqueEntry", _settings, entry.guid), Is.SameAs(entry));
            Assert.That(EditorJsonUtility.ToJson(_settings), Is.EqualTo(before));
        }

        [Test]
        public void BatchLabelsRespectTheInstalledAddressablesEntryComparer()
        {
            const string composed = "\u00e9";
            const string decomposed = "e\u0301";
            var first = Add("composed-label", "labels/one");
            var second = Add("empty-label", "labels/two");
            var firstGuid = first.guid;
            var secondGuid = second.guid;
            var group = _settings.DefaultGroup;
            _settings.AddLabel(composed, postEvent: false);
            Assert.That(first.SetLabel(composed, true, postEvent: false), Is.True);
            AssetDatabase.SaveAssetIfDirty(_settings);
            AssetDatabase.SaveAssetIfDirty(group);
            var settingsPath = AssetDatabase.GetAssetPath(_settings);
            var groupPath = AssetDatabase.GetAssetPath(group);
            var originalSettings = File.ReadAllBytes(settingsPath);
            var originalGroup = File.ReadAllBytes(groupPath);

            var edit = new ResourceEntryEdits.Edit { NewLabel = decomposed, AddLabels = new[] { decomposed } };
            var draft = ResourceEntryEdits.Capture(_settings, new[] { firstGuid, secondGuid });
            var preview = draft.Preview(edit);
            var addressablesVersion = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(AddressableAssetSettings).Assembly).version;
            if (addressablesVersion == "1.29.0")
            {
                Assert.That(preview.Errors, Is.Empty);
                Assert.That(draft.Apply(edit), Is.EqualTo(2));
                Assert.That(group.GetAssetEntry(firstGuid).labels, Is.EquivalentTo(new[] { composed, decomposed }));
                Assert.That(group.GetAssetEntry(secondGuid).labels, Is.EquivalentTo(new[] { decomposed }));
                Undo.PerformUndo();
            }
            else
            {
                Assert.That(preview.Errors.Count, Is.GreaterThan(0));
                Assert.Throws<InvalidOperationException>(() => draft.Apply(edit));
                Assert.That(EditorUtility.IsDirty(_settings), Is.False);
                Assert.That(EditorUtility.IsDirty(group), Is.False);

                edit.RemoveLabels = new[] { composed };
                Assert.That(draft.Preview(edit).Errors, Is.Empty);
                Assert.That(draft.Apply(edit), Is.EqualTo(2));
                Assert.That(group.GetAssetEntry(firstGuid).labels, Is.EquivalentTo(new[] { decomposed }));
                Assert.That(group.GetAssetEntry(secondGuid).labels, Is.EquivalentTo(new[] { decomposed }));
                Undo.PerformUndo();
            }

            Assert.That(_settings.GetLabels(), Does.Not.Contain(decomposed));
            Assert.That(group.GetAssetEntry(firstGuid).labels, Is.EquivalentTo(new[] { composed }));
            Assert.That(group.GetAssetEntry(secondGuid).labels, Is.Empty);
            Assert.That(File.ReadAllBytes(settingsPath), Is.EqualTo(originalSettings));
            Assert.That(File.ReadAllBytes(groupPath), Is.EqualTo(originalGroup));
        }

        [UnityTest]
        public IEnumerator EntryLabelDialogRequiresNewPreviewAfterExternalLabelCreation()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            const string label = "introduced-externally";
            var guid = Add("external-label", "labels/external").guid;
            var group = _settings.DefaultGroup;
            var previousSelection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                Assert.That(Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>(), Is.Empty);
                Selection.objects = new Object[] { _settings };
                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var deadline = EditorApplication.timeSinceStartup + 30;
                while (window.rootVisualElement.Q("workbench-shell")?.panel == null)
                {
                    Assert.That(EditorApplication.timeSinceStartup, Is.LessThan(deadline), "The workbench did not attach.");
                    yield return null;
                }
                var applied = 0;
                var view = ResourceEntryEditView.Create(_settings, ResourceEntryEditView.Operation.Labels, new[] { guid },
                    Array.Empty<ResourceWorkbenchQuery.Group>(), _settings.GetLabels().ToArray(), null, null,
                    (changed, _) =>
                    {
                        Assert.That(changed, Is.EqualTo(new[] { guid }));
                        applied++;
                    }, () => { });
                window.rootVisualElement.Q("workbench-shell").Add(ResourceWorkbenchAuthoringView.CreateModal(view, () => { }));
                Assert.That(view.panel, Is.Not.Null);
                var field = view.Q<TextField>();
                window.Focus();
                yield return WaitForLivePreview(() => EditorWindow.focusedWindow == window && field.layout.width > 0);
                field.Focus();
                yield return WaitForLivePreview(() => IsFocused(field));
                var apply = view.Q<Button>("workbench-apply-edit");
                var messages = view.Q("workbench-edit-messages");
                Assert.That(view.Q<Button>("workbench-preview-edit"), Is.Null);
                field.value = label;
                Assert.That(applied, Is.Zero);
                Assert.That(apply.enabledInHierarchy, Is.False);
                Assert.That(_settings.GetLabels(), Does.Not.Contain(label));
                Assert.That(group.GetAssetEntry(guid).labels, Is.Empty);
                yield return WaitForLivePreview(() => apply.enabledInHierarchy);
                Assert.That(messages.Query<Label>().ToList().Select(item => item.text), Has.Some.Contains("新建标签"));

                _settings.AddLabel(label, postEvent: false);
                Assert.That(_settings.GetLabels(), Does.Contain(label));
                SendReturn(field, EventType.KeyDown);
                Assert.That(applied, Is.Zero);
                Assert.That(group.GetAssetEntry(guid).labels, Is.Empty);
                Assert.That(apply.enabledInHierarchy, Is.False);
                Assert.That(messages.Query<Label>().ToList().Select(item => item.text), Has.Some.Contains("预览"));

                yield return WaitForLivePreview(() => apply.enabledInHierarchy);
                Assert.That(messages.Query<Label>().ToList().Select(item => item.text), Has.None.Contains("新建标签"));
                SendReturn(field, EventType.KeyDown);
                Assert.That(applied, Is.Zero, "A held Return must not confirm the refreshed preview.");
                SendReturn(field, EventType.KeyUp);
                SendReturn(field, EventType.KeyDown);
                SendReturn(field, EventType.KeyUp);
                SendReturn(field, EventType.KeyDown);
                SendReturn(field, EventType.KeyUp);
                Assert.That(applied, Is.EqualTo(1));
                Assert.That(group.GetAssetEntry(guid).labels, Is.EquivalentTo(new[] { label }));

                Undo.PerformUndo();
                Assert.That(group.GetAssetEntry(guid).labels, Is.Empty);
                Assert.That(_settings.GetLabels(), Does.Contain(label));
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
            }
        }

        [UnityTest]
        public IEnumerator EntryLabelDialogDiscardsDeletedLabelsAndKeepsTheRestOfTheDraft()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            const string DeletedAddition = "draft-add-deleted";
            const string DeletedRemoval = "draft-remove-deleted";
            const string Retained = "draft-keep";
            const string NewLabel = "draft-new";
            const string External = "draft-external";
            var entry = Add("label-catalog", "labels/catalog");
            var guid = entry.guid;
            _settings.AddLabel(DeletedAddition, postEvent: false);
            _settings.AddLabel(DeletedRemoval, postEvent: false);
            _settings.AddLabel(Retained, postEvent: false);
            Assert.That(entry.SetLabel(DeletedRemoval, true, postEvent: false), Is.True);
            _batchSelection = Selection.objects;
            try
            {
                Assert.That(Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>(), Is.Empty);
                Selection.objects = new Object[] { _settings };
                ResourceWorkbenchWindow.OpenWorkbench();
                var window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                _batchWindow = window;
                window.ShowTab();
                window.Focus();
                var root = window.rootVisualElement;
                yield return WaitForLivePreview(() => EditorWindow.focusedWindow == window &&
                    root.Q("workbench-shell")?.panel != null);
                var applied = 0;
                var view = ResourceEntryEditView.Create(_settings, ResourceEntryEditView.Operation.Labels, new[] { guid },
                    Array.Empty<ResourceWorkbenchQuery.Group>(), _settings.GetLabels().ToArray(), null, null,
                    (_, _) => applied++, () => { });
                // 使用与实际弹窗相同的样式作用域，按布局完成后的输入框派发键盘事件。
                root.Q("workbench-shell").Add(ResourceWorkbenchAuthoringView.CreateModal(view, () => { }));
                var field = view.Q<TextField>();
                var apply = view.Q<Button>("workbench-apply-edit");
                var labelList = view.Q<ListView>("workbench-edit-label-list");
                var messages = view.Q("workbench-edit-messages");
                yield return WaitForLivePreview(() => field.layout.width > 0 && FindToggle(DeletedRemoval)?.value == true &&
                    FindToggle(DeletedAddition) != null && FindToggle(Retained) != null);
                var box = field.Q(className: "unity-base-field__input");
                Assert.That(box.worldBound.height, Is.EqualTo(26).Within(1));
                Assert.That(box.worldBound.xMin - field.worldBound.xMin, Is.EqualTo(96).Within(1));
                FindToggle(DeletedAddition).value = true;
                FindToggle(DeletedRemoval).value = false;
                FindToggle(Retained).value = true;
                field.value = NewLabel;
                // 先让初始弹窗和标签列表完成布局，再模拟用户聚焦并用回车确认。
                yield return WaitForLivePreview(() => apply.enabledInHierarchy && field.worldBound.height > 0);
                field.Focus();
                yield return WaitForLivePreview(() => EditorWindow.focusedWindow == window &&
                    apply.enabledInHierarchy && IsFocused(field));

                _settings.RemoveLabel(DeletedAddition, postEvent: false);
                _settings.RemoveLabel(DeletedRemoval, postEvent: false);
                _settings.AddLabel(External, postEvent: false);
                var group = _settings.DefaultGroup;
                var before = group.GetAssetEntry(guid).labels.ToArray();
                SendReturn(field, EventType.KeyDown);
                Assert.That(applied, Is.Zero);
                Assert.That(apply.enabledInHierarchy, Is.False);
                Assert.That(group.GetAssetEntry(guid).labels, Is.EquivalentTo(before));

                yield return WaitForLivePreview(() => apply.enabledInHierarchy && FindToggle(External) != null);
                Assert.That(labelList.itemsSource, Does.Not.Contain(DeletedAddition).And.Not.Contain(DeletedRemoval));
                Assert.That(FindToggle(Retained)?.value, Is.True);
                Assert.That(field.value, Is.EqualTo(NewLabel));
                Assert.That(messages.Query<Label>().ToList().Any(item => item.text.Contains(DeletedAddition) &&
                    item.text.Contains(DeletedRemoval) && item.text.Contains("核对更新后的预览")), Is.True);
                SendReturn(field, EventType.KeyDown);
                Assert.That(applied, Is.Zero);
                SendReturn(field, EventType.KeyUp);
                SendReturn(field, EventType.KeyDown);
                SendReturn(field, EventType.KeyUp);
                Assert.That(applied, Is.EqualTo(1));
                Assert.That(group.GetAssetEntry(guid).labels, Is.EquivalentTo(before.Append(Retained).Append(NewLabel)));

                Undo.PerformUndo();
                Assert.That(group.GetAssetEntry(guid).labels, Is.EquivalentTo(before));
                Assert.That(_settings.GetLabels(), Does.Contain(Retained).And.Contain(External));
                Assert.That(_settings.GetLabels(), Does.Not.Contain(DeletedAddition).And.Not.Contain(DeletedRemoval)
                    .And.Not.Contain(NewLabel));

                Toggle FindToggle(string label) => labelList.Query<Toggle>().ToList()
                    .FirstOrDefault(toggle => toggle.text == label);
            }
            finally
            {
                RestoreBatchWindow();
            }
        }

        [UnityTest]
        public IEnumerator BatchAddressDialogReturnCommitsFromTheFocusedRow()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var firstGuid = Add("batch-first", "batch/first").guid;
            var secondGuid = Add("batch-second", "batch/second").guid;
            var group = _settings.DefaultGroup;
            _batchSelection = Selection.objects;
            try
            {
                Assert.That(Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>(), Is.Empty);
                Selection.objects = new Object[] { _settings };
                ResourceWorkbenchWindow.OpenWorkbench();
                var window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                _batchWindow = window;
                window.ShowTab();
                window.Focus();
                var root = window.rootVisualElement;
                yield return WaitForLivePreview(() => root.Q("workbench-shell")?.panel != null);

                var applied = 0;
                var view = ResourceEntryEditView.Create(_settings, ResourceEntryEditView.Operation.Address,
                    new[] { firstGuid, secondGuid }, Array.Empty<ResourceWorkbenchQuery.Group>(), Array.Empty<string>(),
                    null, null, (changed, _) =>
                    {
                        Assert.That(changed, Is.EqualTo(new[] { firstGuid }));
                        applied++;
                    }, () => { });
                root.Q("workbench-shell").Add(ResourceWorkbenchAuthoringView.CreateModal(view, () => { }));
                var mode = view.Q<ResourceWorkbenchMenu.SelectField<string>>("workbench-edit-address-mode");
                Assert.That(mode.choices, Is.EqualTo(new[] { "逐项编辑", "添加前缀", "替换文字", "简化为文件名" }));
                Assert.That(mode.index, Is.Zero);
                var keepExtension = view.Q<Toggle>("workbench-keep-extension");
                Assert.That(keepExtension.style.display.value, Is.EqualTo(DisplayStyle.None));
                mode.index = 3;
                var apply = view.Q<Button>("workbench-apply-edit");
                var preview = view.Q<ListView>("workbench-edit-changes");
                yield return WaitForLivePreview(() => apply.enabledInHierarchy);
                Assert.That(keepExtension.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(keepExtension.value, Is.False);
                Assert.That(preview.itemsSource.Cast<string>(), Has.Some.EndsWith("batch/first → batch-first"));
                keepExtension.value = true;
                yield return WaitForLivePreview(() => apply.enabledInHierarchy);
                Assert.That(preview.itemsSource.Cast<string>(), Has.Some.EndsWith("batch/first → batch-first.txt"));
                apply.Focus();
                yield return WaitForLivePreview(() => IsFocused(apply));
                mode.index = 0;
                var list = view.Q<ListView>("workbench-edit-address-list");
                // 切换模式会重新布局虚拟列表。等窗口和行均就绪后再取得仍绑定第一条的输入框。
                TextField field = null;
                yield return WaitForLivePreview(() =>
                {
                    field = list.Query<TextField>().ToList().FirstOrDefault(input => Equals(input.userData, firstGuid) &&
                        input.panel == root.panel && input.enabledInHierarchy && input.worldBound.width > 0 &&
                        input.worldBound.height > 0);
                    return field != null;
                }, () => $"列表已挂载 {list.panel != null}，宽度 {list.layout.width}，已绑定目标行 {field != null}。");
                // 原生窗口可能在布局切换时暂时失焦。输入前显式激活测试窗口，再核对实际行焦点。
                window.ShowTab();
                window.Focus();
                yield return WaitForLivePreview(() => EditorWindow.focusedWindow == window);
                // 面板会把复合控件内的焦点重定向为 ListView。跟踪实际输入框的进入和离开事件。
                bool hasRowFocus = false;
                field.RegisterCallback<FocusInEvent>(_ => hasRowFocus = true, TrickleDown.TrickleDown);
                field.RegisterCallback<FocusOutEvent>(_ => hasRowFocus = false, TrickleDown.TrickleDown);
                field.Focus();
                yield return WaitForLivePreview(() => EditorWindow.focusedWindow == window && hasRowFocus,
                    () => $"输入框已挂载 {field.panel != null}，焦点 {root.focusController.focusedElement}。");
                field.value = "batch/updated";
                yield return WaitForLivePreview(() => apply.enabledInHierarchy);

                Assert.That(hasRowFocus && IsFocused(list), Is.True);
                Assert.That(field.userData, Is.EqualTo(firstGuid));
                var native = new Event { type = EventType.KeyDown, keyCode = KeyCode.Return, character = '\n' };
                using (var press = KeyDownEvent.GetPooled(native))
                using (var repeat = KeyDownEvent.GetPooled(native))
                {
                    // 让面板自行派发到实际焦点，不为事件设置目标。
                    root.SendEvent(press);
                    root.SendEvent(repeat);
                }
                Assert.That(applied, Is.EqualTo(1));
                Assert.That(group.GetAssetEntry(firstGuid).address, Is.EqualTo("batch/updated"));
                Assert.That(group.GetAssetEntry(secondGuid).address, Is.EqualTo("batch/second"));
                Undo.PerformUndo();
                Assert.That(group.GetAssetEntry(firstGuid).address, Is.EqualTo("batch/first"));
            }
            finally
            {
                RestoreBatchWindow();
            }
        }

        [UnityTest]
        public IEnumerator SimplifyAddressPreviewBlocksConflictsAndReturnUsesTheFocusedControl()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            const string OriginalAddress = "virtual/first";
            var firstGuid = Add("physical.name", OriginalAddress).guid;
            var secondGuid = Add("other", "physical.name").guid;
            var group = _settings.DefaultGroup;
            var path = AssetDatabase.GUIDToAssetPath(firstGuid);
            var contents = File.ReadAllBytes(path);
            var previousSelection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                Assert.That(Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>(), Is.Empty);
                Selection.objects = new Object[] { _settings };
                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var root = window.rootVisualElement;
                yield return WaitForLivePreview(() => root.Q("workbench-shell")?.panel != null);
                window.Focus();

                var applied = 0;
                var dialog = ResourceEntryEditView.Create(_settings, ResourceEntryEditView.Operation.SimplifyAddress,
                    new[] { firstGuid }, Array.Empty<ResourceWorkbenchQuery.Group>(), Array.Empty<string>(), null, null,
                    (changed, _) =>
                    {
                        Assert.That(changed, Is.EqualTo(new[] { firstGuid }));
                        applied++;
                    }, () => { });
                root.Q("workbench-shell").Add(ResourceWorkbenchAuthoringView.CreateModal(dialog, () => { }));
                var keepExtension = dialog.Q<Toggle>("workbench-keep-extension");
                var apply = dialog.Q<Button>("workbench-apply-edit");
                var changes = dialog.Q<ListView>("workbench-edit-changes");
                Assert.That(keepExtension.value, Is.False);
                yield return WaitForLivePreview(() => changes.itemsSource?.Count == 1);
                Assert.That(dialog.Q<Label>(className: "yl-error")?.text, Does.Contain("physical.name"));
                Assert.That(changes.itemsSource.Cast<string>().Single(), Does.EndWith("virtual/first → physical.name"));
                Assert.That(apply.enabledInHierarchy, Is.False);

                keepExtension.value = true;
                yield return WaitForLivePreview(() => apply.enabledInHierarchy);
                Assert.That(dialog.Q<Label>(className: "yl-error"), Is.Null);
                Assert.That(changes.itemsSource.Cast<string>().Single(), Does.EndWith("virtual/first → physical.name.txt"));
                keepExtension.Focus();
                yield return WaitForLivePreview(() => IsFocused(keepExtension));
                SendReturn(keepExtension, EventType.KeyDown);
                SendReturn(keepExtension, EventType.KeyUp);
                Assert.That(applied, Is.Zero);
                Assert.That(group.GetAssetEntry(firstGuid).address, Is.EqualTo(OriginalAddress));

                keepExtension.value = true;
                yield return WaitForLivePreview(() => apply.enabledInHierarchy);
                apply.Focus();
                yield return WaitForLivePreview(() => IsFocused(apply));
                SendReturn(apply, EventType.KeyDown);
                Assert.That(applied, Is.EqualTo(1));
                Assert.That(group.GetAssetEntry(firstGuid).address, Is.EqualTo("physical.name.txt"));
                Assert.That(group.GetAssetEntry(secondGuid).address, Is.EqualTo("physical.name"));
                Assert.That(AssetDatabase.GUIDToAssetPath(firstGuid), Is.EqualTo(path));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(contents));
                Undo.PerformUndo();
                Assert.That(group.GetAssetEntry(firstGuid).address, Is.EqualTo(OriginalAddress));
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
            }
        }

        [UnityTest]
        public IEnumerator RemoveDialogReturnUsesTheFocusedButton()
        {
            Assert.That(File.Exists(".yl-owner.json"), Is.True, "Run in an isolated YL test host.");
            var guid = Add("remove-keyboard", "remove/keyboard").guid;
            var group = _settings.DefaultGroup;
            var previousSelection = Selection.objects;
            ResourceWorkbenchWindow window = null;
            try
            {
                Assert.That(Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>(), Is.Empty);
                Selection.objects = new Object[] { _settings };
                ResourceWorkbenchWindow.OpenWorkbench();
                window = Resources.FindObjectsOfTypeAll<ResourceWorkbenchWindow>().Single();
                var root = window.rootVisualElement;
                yield return WaitForLivePreview(() => root.Q("workbench-shell")?.panel != null);
                window.Focus();

                var applied = 0;
                var cancelled = 0;
                var dialog = OpenRemoveDialog();
                var cancelButton = dialog.Q<Button>("workbench-cancel-edit");
                var confirmButton = dialog.Q<Button>("workbench-apply-edit");
                yield return WaitForLivePreview(() => IsFocused(cancelButton) && confirmButton.enabledInHierarchy);
                SendReturn(cancelButton, EventType.KeyDown);
                Assert.That(cancelled, Is.EqualTo(1));
                Assert.That(applied, Is.Zero);
                Assert.That(dialog.panel, Is.Null);
                Assert.That(group.GetAssetEntry(guid), Is.Not.Null);

                dialog = OpenRemoveDialog();
                confirmButton = dialog.Q<Button>("workbench-apply-edit");
                yield return WaitForLivePreview(() => confirmButton.enabledInHierarchy);
                confirmButton.SetEnabled(false);
                dialog.Focus();
                yield return WaitForLivePreview(() => IsFocused(dialog));
                SendReturn(dialog, EventType.KeyDown);
                confirmButton.SetEnabled(true);
                SendReturn(dialog, EventType.KeyDown);
                Assert.That(applied, Is.Zero);
                Assert.That(group.GetAssetEntry(guid), Is.Not.Null);
                SendReturn(dialog, EventType.KeyUp);
                confirmButton.Focus();
                yield return WaitForLivePreview(() => IsFocused(confirmButton));
                SendReturn(confirmButton, EventType.KeyDown, modifiers: EventModifiers.Shift);
                SendReturn(confirmButton, EventType.KeyUp, modifiers: EventModifiers.Shift);
                Assert.That(applied, Is.Zero);
                Assert.That(group.GetAssetEntry(guid), Is.Not.Null);
                SendReturn(confirmButton, EventType.KeyDown, KeyCode.KeypadEnter);
                Assert.That(cancelled, Is.EqualTo(1));
                Assert.That(applied, Is.EqualTo(1));
                Assert.That(group.GetAssetEntry(guid), Is.Null);
                Undo.PerformUndo();
                Assert.That(group.GetAssetEntry(guid), Is.Not.Null);

                VisualElement OpenRemoveDialog()
                {
                    VisualElement overlay = null;
                    var view = ResourceEntryEditView.Create(_settings, ResourceEntryEditView.Operation.Remove,
                        new[] { guid }, Array.Empty<ResourceWorkbenchQuery.Group>(), Array.Empty<string>(), null, null,
                        (_, _) =>
                        {
                            applied++;
                            overlay.RemoveFromHierarchy();
                        }, Cancel);
                    overlay = ResourceWorkbenchAuthoringView.CreateModal(view, Cancel);
                    root.Q("workbench-shell").Add(overlay);
                    return view;

                    void Cancel()
                    {
                        cancelled++;
                        overlay.RemoveFromHierarchy();
                    }
                }
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previousSelection;
            }
        }

        private static bool IsFocused(VisualElement field) =>
            field.focusController?.focusedElement is VisualElement focused && (focused == field || field.Contains(focused));

        private static void SendReturn(VisualElement field, EventType eventType, KeyCode keyCode = KeyCode.Return,
            EventModifiers modifiers = EventModifiers.None)
        {
            Assert.That(IsFocused(field), Is.True,
                $"回车应由弹窗中已聚焦的控件接收。当前窗口 {EditorWindow.focusedWindow?.GetType().Name}，" +
                $"焦点控件 {field.focusController?.focusedElement}。");
            var native = new Event
            {
                type = eventType,
                keyCode = keyCode,
                character = keyCode == KeyCode.KeypadEnter ? '\u0003' : '\n',
                modifiers = modifiers
            };
            using EventBase key = eventType == EventType.KeyDown
                ? KeyDownEvent.GetPooled(native)
                : KeyUpEvent.GetPooled(native);
            field.SendEvent(key);
        }

        private static IEnumerator WaitForLivePreview(Func<bool> condition, Func<string> describe = null,
            [CallerLineNumber] int line = 0)
        {
            var deadline = EditorApplication.timeSinceStartup + 10;
            while (!condition() && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.That(condition(), Is.True,
                $"等待工作台交互状态超时（第 {line} 行），当前窗口 {EditorWindow.focusedWindow?.GetType().Name}。{describe?.Invoke()}");
        }

        [Test]
        public void AmbiguousAddressesAreRejectedRatherThanTakingTheFirstEntry()
        {
            Add("one", "ambiguous");
            Add("two", "ambiguous");

            Assert.That((string[])Invoke("Validate", _settings), Has.Some.Contains("ambiguous"));
            Assert.Throws<InvalidOperationException>(() => Invoke("FindUniqueEntry", _settings, "ambiguous"));
        }

        [Test]
        public void AutomaticStartupUpdatesAreReportedButNeverSilentlyDisabled()
        {
            _settings.DisableCatalogUpdateOnStartup = false;

            Assert.That((string[])Invoke("Validate", _settings), Has.Some.Contains("Catalog"));
            Assert.That(_settings.DisableCatalogUpdateOnStartup, Is.False);
        }

        [Test]
        public void MissingKeysFailAndMissingSettingsDoNotCreateConfiguration()
        {
            Assert.Throws<InvalidOperationException>(() => Invoke("FindUniqueEntry", _settings, "missing"));
            Assert.That((string[])Invoke("Validate", new object[] { null }), Has.Some.Contains("settings"));
        }

        [Test]
        public void InspectionLocatesBothConflictingEntriesAndTheExplicitFolderSource()
        {
            var group = _settings.DefaultGroup;
            AssetDatabase.CreateFolder(_root, "Expanded");
            var child = _root + "/Expanded/child.txt";
            File.WriteAllText(child, "implicit");
            AssetDatabase.ImportAsset(child);
            var folder = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(_root + "/Expanded"), group);
            folder.SetAddress("expanded", false);
            var explicitEntry = Add("explicit", "expanded/child.txt");
            var schema = group.GetSchema<BundledAssetGroupSchema>();
            schema.IncludeGUIDInCatalog = false;
            var json = EditorJsonUtility.ToJson(group);
            var dirty = EditorUtility.IsDirty(group);
            var childGuid = AssetDatabase.AssetPathToGUID(child);

            var result = ResourceAddressablesAuthoring.Inspect(_settings, validateStartup: true);

            var error = result.Issues.Single(issue => issue.IsError);
            Assert.That(error.Code, Is.EqualTo(ResourceAuthoringIssueCode.AmbiguousKey));
            Assert.That(error.Title, Does.Contain(explicitEntry.address));
            Assert.That(error.Detail, Does.StartWith("Ambiguous Addressables key 'expanded/child.txt'"));
            Assert.That(error.DisplayDetail, Does.Contain("分组").And.Contain(child).And.Contain(explicitEntry.AssetPath));
            CollectionAssert.AreEqual(new[] { error.Detail }, ResourceAddressablesAuthoring.Validate(_settings));
            CollectionAssert.AreEquivalent(new[] { explicitEntry.guid, childGuid }, error.Targets.Select(target => target.AssetGuid));
            Assert.That(error.Targets.All(target => target.GroupGuid == group.Guid), Is.True);
            Assert.That(error.Targets.Single(target => target.AssetGuid == childGuid).SourceAssetGuid, Is.EqualTo(folder.guid));
            Assert.That(error.Targets.Single(target => target.AssetGuid == explicitEntry.guid).SourceAssetGuid, Is.Null);

            var warning = result.Issues.Single(issue => !issue.IsError);
            Assert.That(warning.Code, Is.EqualTo(ResourceAuthoringIssueCode.CatalogKeysDisabled));
            Assert.That(warning.Targets.Single().Field, Is.EqualTo(nameof(schema.IncludeGUIDInCatalog)));
            Assert.That(warning.Detail, Is.EqualTo($"Group '{group.Name}' omits keys disabled by IncludeGUIDInCatalog."));
            Assert.That(warning.DisplayDetail, Does.Contain("关闭的 Catalog 发布项").And.Contain(nameof(schema.IncludeGUIDInCatalog)));
            Assert.That(EditorJsonUtility.ToJson(group), Is.EqualTo(json));
            Assert.That(EditorUtility.IsDirty(group), Is.EqualTo(dirty));
        }

        [Test]
        public void ReadingIncompleteGroupIdentityDoesNotCreateAGroupGuidOrName()
        {
            var group = _settings.DefaultGroup;
            var assetGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(group));
            using (var serialized = new SerializedObject(group))
            {
                serialized.FindProperty("m_GUID").stringValue = "";
                serialized.FindProperty("m_GroupName").stringValue = "";
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            var json = EditorJsonUtility.ToJson(group);
            var dirty = EditorUtility.IsDirty(group);

            var identity = ResourceAddressablesAuthoring.ReadGroupIdentity(group);

            Assert.That(identity.Guid, Is.EqualTo(assetGuid));
            Assert.That(identity.Name, Is.EqualTo(group.name));
            Assert.That(EditorJsonUtility.ToJson(group), Is.EqualTo(json));
            Assert.That(EditorUtility.IsDirty(group), Is.EqualTo(dirty));
        }

        [UnityTest]
        public IEnumerator ExplicitAtlasUsesPersistedTextureSpriteOrFolderAndRegistersExactOfficialReferences()
        {
            yield return PrepareAtlasInputs();
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(_spritePath);
            var sprite = AssetDatabase.LoadAllAssetsAtPath(_spritePath).OfType<Sprite>().Single();
            var folder = AssetDatabase.LoadMainAssetAtPath(_root + "/Sprites");
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(sprite, out string sourceGuid, out long sourceLocalId), Is.True);
            Assert.That(sourceGuid, Is.EqualTo(AssetDatabase.AssetPathToGUID(_spritePath)));
            Assert.That(sourceLocalId, Is.Not.Zero);

            foreach (var source in new Object[] { texture, sprite, folder })
            {
                SaveOwnedSettings();
                var before = Capture();
                string kind = source is Sprite ? "Sprite" : source is Texture2D ? "Texture" : "Folder";
                string path = AtlasDirectory + "/" + kind + ".spriteatlasv2";
                string address = "atlas/Explicit." + kind;
                var atlas = CreateAtlas(path, new[] { source }, _settings.DefaultGroup, address);
                Assert.That(atlas, Is.Not.Null);
                Assert.That(AssetDatabase.LoadMainAssetAtPath(path), Is.SameAs(atlas));
                Assert.That(AssetImporter.GetAtPath(path), Is.TypeOf<SpriteAtlasImporter>());
                Assert.That(atlas.IsIncludeInBuild(), Is.False);
                CollectionAssert.AreEquivalent(new[] { source }, atlas.GetPackables());

                string guid = AssetDatabase.AssetPathToGUID(path);
                Assert.That(guid, Has.Length.EqualTo(32));
                Assert.That(AssetDatabase.GUIDToAssetPath(guid), Is.EqualTo(path));
                var entry = _settings.FindAssetEntry(guid);
                Assert.That(entry, Is.Not.Null);
                Assert.That(entry.address, Is.EqualTo(address));
                Assert.That(entry.parentGroup, Is.SameAs(_settings.DefaultGroup));
                Assert.That(entry.MainAssetType, Is.EqualTo(typeof(SpriteAtlas)));
                Assert.That(Invoke("FindUniqueEntry", _settings, address), Is.SameAs(entry));
                Assert.That(Invoke("FindUniqueEntry", _settings, guid), Is.SameAs(entry));
                var reference = new AssetReferenceT<SpriteAtlas>(guid);
                Assert.That(reference.ValidateAsset(atlas), Is.True);
                Assert.That(reference.editorAsset, Is.SameAs(atlas));
                Assert.That(reference.RuntimeKey.ToString(), Is.EqualTo(guid));

                // Labels are an explicit official authoring action, not an automatic Create promise.
                string label = "atlas.label." + kind;
                _settings.AddLabel(label, false);
                Assert.That(entry.SetLabel(label, true, false, false), Is.True);
                var entries = new List<AddressableAssetEntry>();
                _settings.GetAllAssets(entries, false);
                Assert.That(entries.Single(value => value.labels.Contains(label)), Is.SameAs(entry));
                SaveOwnedSettings();
                AssertProtected(before, new[] { AssetDatabase.GetAssetPath(_settings), AssetDatabase.GetAssetPath(_settings.DefaultGroup) },
                    new[] { path, path + ".meta" });
                Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(sprite, out string currentGuid, out long currentLocalId), Is.True);
                Assert.That(currentGuid, Is.EqualTo(sourceGuid));
                Assert.That(currentLocalId, Is.EqualTo(sourceLocalId));
                yield return Settled("import explicit " + kind + " atlas");
            }
        }

        [UnityTest]
        public IEnumerator ExistingAtlasIsNeverAdoptedAndItsBytesAndGuidRemainUnchanged()
        {
            yield return PrepareAtlasInputs();
            string path = AtlasDirectory + "/Existing.spriteatlasv2";
            SaveNativeAtlas(path);
            yield return Settled("import the independently authored atlas");
            string guid = AssetDatabase.AssetPathToGUID(path);
            Assert.That(guid, Has.Length.EqualTo(32));
            Assert.That(AssetDatabase.LoadAssetAtPath<SpriteAtlas>(path), Is.Not.Null);
            Assert.That(_settings.FindAssetEntry(guid), Is.Null);
            var before = Capture();
            Assert.Throws<IOException>(() => CreateAtlas(path, SpriteSources(), _settings.DefaultGroup, "atlas/do-not-adopt"));
            AssertProtected(before);
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
            Assert.That(_settings.FindAssetEntry(guid), Is.Null);
        }

        [UnityTest]
        public IEnumerator ExistingSameNameDirectoryIsNeverAdoptedOrEmptied()
        {
            yield return PrepareAtlasInputs();
            string path = AtlasDirectory + "/Directory.spriteatlasv2";
            string guid = AssetDatabase.CreateFolder(AtlasDirectory, "Directory.spriteatlasv2");
            Assert.That(guid, Has.Length.EqualTo(32));
            File.WriteAllText(Physical(path + "/Keep.txt"), "independent directory payload");
            AssetDatabase.ImportAsset(path + "/Keep.txt", ImportAssetOptions.ForceSynchronousImport);
            yield return Settled("import the occupied output directory");
            var before = Capture();
            Assert.Throws<IOException>(() => CreateAtlas(path, SpriteSources(), _settings.DefaultGroup, "atlas/directory"));
            AssertProtected(before);
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
            Assert.That(AssetDatabase.IsValidFolder(path), Is.True);
        }

        [UnityTest]
        public IEnumerator OrphanAtlasMetaIsNeverAdoptedAndRetainsItsActualOriginalGuidBytes()
        {
            yield return PrepareAtlasInputs();
            string path = AtlasDirectory + "/Orphan.spriteatlasv2";
            SaveNativeAtlas(path);
            yield return Settled("import the atlas before making its meta orphaned");
            string guid = AssetDatabase.AssetPathToGUID(path);
            Assert.That(guid, Has.Length.EqualTo(32));
            Assert.That(AssetDatabase.LoadAssetAtPath<SpriteAtlas>(path), Is.Not.Null);
            var atlasBytes = File.ReadAllBytes(Physical(path));
            var metaBytes = File.ReadAllBytes(Physical(path + ".meta"));
            File.Delete(Physical(path));
            try
            {
                var before = Capture();
                Assert.Throws<IOException>(() => CreateAtlas(path, SpriteSources(), _settings.DefaultGroup, "atlas/orphan"));
                AssertProtected(before);
                Assert.That(File.Exists(Physical(path)), Is.False);
                CollectionAssert.AreEqual(metaBytes, File.ReadAllBytes(Physical(path + ".meta")));
            }
            finally
            {
                // Restore only the file this test deliberately removed, without replacing a late writer.
                CollectionAssert.AreEqual(metaBytes, File.ReadAllBytes(Physical(path + ".meta")));
                using var restore = new FileStream(Physical(path), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                restore.Write(atlasBytes, 0, atlasBytes.Length);
            }
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
        }

        [UnityTest]
        public IEnumerator NullAndReadOnlyGroupsAreRejectedBeforeCreatingAnyOutput()
        {
            yield return PrepareAtlasInputs();
            var locked = _settings.CreateGroup("ReadOnlyAtlasTarget", false, true, false, null);
            SaveOwnedSettings();
            yield return Settled("save the read-only official group");
            Assert.That(locked.ReadOnly, Is.True);
            foreach (var group in new[] { null, locked })
            {
                var before = Capture();
                Assert.Throws<InvalidOperationException>(() => CreateAtlas(AtlasDirectory + "/InvalidGroup.spriteatlasv2", SpriteSources(), group, "atlas/invalid-group"));
                AssertProtected(before);
            }
        }

        [UnityTest]
        public IEnumerator InvalidPathsEmptyAddressesAndOccupiedOfficialKeysAreRejectedBeforeWrites()
        {
            yield return PrepareAtlasInputs();
            var occupied = Add("Occupied", "atlas/occupied");
            SaveOwnedSettings();
            yield return Settled("save the occupied official keys");
            foreach (string path in new[] { AtlasDirectory + "/Wrong.spriteatlas", AtlasDirectory + "/Missing/New.spriteatlasv2" })
            {
                var before = Capture();
                Assert.Throws<IOException>(() => CreateAtlas(path, SpriteSources(), _settings.DefaultGroup, "atlas/valid"));
                AssertProtected(before);
            }
            var boundary = Capture();
            string outside = "Packages/Unowned-" + _rootGuid + ".spriteatlasv2";
            Assert.That(File.Exists(Physical(outside)) || Directory.Exists(Physical(outside)) || File.Exists(Physical(outside + ".meta")), Is.False);
            Assert.Throws<InvalidOperationException>(() => CreateAtlas(outside, SpriteSources(), _settings.DefaultGroup, "atlas/outside"));
            AssertProtected(boundary);
            Assert.That(File.Exists(Physical(outside)) || Directory.Exists(Physical(outside)) || File.Exists(Physical(outside + ".meta")), Is.False);
            foreach (string address in new[] { null, "", " " })
            {
                var before = Capture();
                Assert.Throws<ArgumentException>(() => CreateAtlas(AtlasDirectory + "/EmptyKey.spriteatlasv2", SpriteSources(), _settings.DefaultGroup, address));
                AssertProtected(before);
            }
            foreach (string key in new[] { occupied.address, occupied.guid })
            {
                var before = Capture();
                Assert.That(Assert.Throws<InvalidOperationException>(() => CreateAtlas(AtlasDirectory + "/Duplicate.spriteatlasv2", SpriteSources(), _settings.DefaultGroup, key)).Message,
                    Does.Contain(key));
                AssertProtected(before);
            }
        }

        [UnityTest]
        public IEnumerator NonPersistentEmptyNullAndUnsupportedSourcesAreRejectedBeforeWrites()
        {
            yield return PrepareAtlasInputs();
            var unsupported = Add("NotASprite", "text/not-a-sprite");
            SaveOwnedSettings();
            yield return Settled("import the unsupported persistent source");
            var transientTexture = new Texture2D(2, 2);
            var transientSprite = Sprite.Create(transientTexture, new Rect(0, 0, 2, 2), Vector2.zero);
            try
            {
                var beforeNull = Capture();
                Assert.Throws<ArgumentNullException>(() => CreateAtlas(AtlasDirectory + "/NullSources.spriteatlasv2", null, _settings.DefaultGroup, "atlas/null"));
                AssertProtected(beforeNull);
                foreach (var sources in new[] { Array.Empty<Object>(), new Object[] { null }, new Object[] { transientTexture },
                    new Object[] { transientSprite }, new[] { AssetDatabase.LoadMainAssetAtPath(unsupported.AssetPath) } })
                {
                    var before = Capture();
                    Assert.Throws<ArgumentException>(() => CreateAtlas(AtlasDirectory + "/InvalidSources.spriteatlasv2", sources, _settings.DefaultGroup, "atlas/invalid-source"));
                    AssertProtected(before);
                }
            }
            finally
            {
                Object.DestroyImmediate(transientSprite);
                Object.DestroyImmediate(transientTexture);
            }
        }

        [UnityTest]
        public IEnumerator UndoAndRedoAffectRegistrationButNeverDeleteTheCreatedAtlas()
        {
            yield return PrepareAtlasInputs();
            string path = AtlasDirectory + "/Undo.spriteatlasv2";
            string address = "atlas/undo-registration";
            var before = Capture();
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            var atlas = CreateAtlas(path, SpriteSources(), _settings.DefaultGroup, address);
            string guid = AssetDatabase.AssetPathToGUID(path);
            var atlasBytes = File.ReadAllBytes(Physical(path));
            var metaBytes = File.ReadAllBytes(Physical(path + ".meta"));
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(undoGroup);
            Assert.That(_settings.DefaultGroup.entries.Single(entry => entry.guid == guid).address, Is.EqualTo(address));
            Undo.PerformUndo();
            Assert.That(_settings.DefaultGroup.entries.Any(entry => entry.guid == guid), Is.False, "Create records the official registration for Undo, not the atlas file's lifetime.");
            Assert.That(_settings.FindAssetEntry(guid), Is.Null);
            Assert.That(atlas && AssetDatabase.LoadAssetAtPath<SpriteAtlas>(path), Is.True);
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
            CollectionAssert.AreEqual(atlasBytes, File.ReadAllBytes(Physical(path)));
            CollectionAssert.AreEqual(metaBytes, File.ReadAllBytes(Physical(path + ".meta")));
            Undo.PerformRedo();
            Assert.That(_settings.DefaultGroup.entries.Single(entry => entry.guid == guid).address, Is.EqualTo(address));
            Assert.That(_settings.FindAssetEntry(guid).MainAssetType, Is.EqualTo(typeof(SpriteAtlas)));
            AssertProtected(before, new[] { AssetDatabase.GetAssetPath(_settings), AssetDatabase.GetAssetPath(_settings.DefaultGroup) }, new[] { path, path + ".meta" });
            CollectionAssert.AreEqual(atlasBytes, File.ReadAllBytes(Physical(path)));
            CollectionAssert.AreEqual(metaBytes, File.ReadAllBytes(Physical(path + ".meta")));
        }

        private IEnumerator PrepareAtlasInputs()
        {
            Assert.That(EditorSettings.spritePackerMode, Is.EqualTo(SpritePackerMode.SpriteAtlasV2), "The owned test host must explicitly enable V2; this fixture never changes global packer settings.");
            Assert.That(AssetDatabase.CreateFolder(_root, "Sprites"), Is.Not.Empty);
            Assert.That(AssetDatabase.CreateFolder(_root, "Atlases"), Is.Not.Empty);
            _spritePath = _root + "/Sprites/Source.png";
            var pixels = new Texture2D(4, 4);
            try
            {
                pixels.SetPixels(Enumerable.Repeat(Color.cyan, 16).ToArray());
                pixels.Apply();
                File.WriteAllBytes(Physical(_spritePath), pixels.EncodeToPNG());
            }
            finally
            {
                Object.DestroyImmediate(pixels);
            }
            AssetDatabase.ImportAsset(_spritePath, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(_spritePath);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.SaveAndReimport();
            Assert.That(AssetDatabase.LoadAllAssetsAtPath(_spritePath).OfType<Sprite>().Count(), Is.EqualTo(1));
            SaveOwnedSettings();
            yield return Settled("import the real persisted sprite inputs");
        }

        [UnityTest]
        public IEnumerator DistinctSpritesWithTheSameNameCannotCreateAnAmbiguousAtlas()
        {
            yield return PrepareAtlasInputs();
            var folder = _root + "/OtherSprites";
            Assert.That(AssetDatabase.CreateFolder(_root, "OtherSprites"), Is.Not.Empty);
            var other = folder + "/Source.png";
            Assert.That(AssetDatabase.CopyAsset(_spritePath, other), Is.True);
            yield return Settled("import both distinct same-name sprites");
            var first = AssetDatabase.LoadAllAssetsAtPath(_spritePath).OfType<Sprite>().Single();
            var second = AssetDatabase.LoadAllAssetsAtPath(other).OfType<Sprite>().Single();
            Assert.That(first.name, Is.EqualTo(second.name));
            Assert.That(AssetDatabase.AssetPathToGUID(other), Is.Not.EqualTo(AssetDatabase.AssetPathToGUID(_spritePath)));

            string output = AtlasDirectory + "/Ambiguous.spriteatlasv2";
            var before = Capture();
            var sourceFolder = AssetDatabase.LoadMainAssetAtPath(folder);
            Assert.That(Assert.Throws<InvalidOperationException>(() => CreateAtlas(output, new[] { first, sourceFolder }, _settings.DefaultGroup, "atlas/ambiguous")).Message,
                Does.Contain("图集中存在同名 Sprite「Source」"));
            AssertProtected(before);
            Assert.That(File.Exists(Physical(output)) || File.Exists(Physical(output + ".meta")), Is.False);
        }

        private Object[] SpriteSources() => new Object[] { AssetDatabase.LoadAssetAtPath<Texture2D>(_spritePath) };

        private void SaveNativeAtlas(string path)
        {
            var authoring = new SpriteAtlasAsset();
            try
            {
                authoring.Add(SpriteSources());
                SpriteAtlasAsset.Save(authoring, path);
            }
            finally
            {
                Object.DestroyImmediate(authoring);
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        }

        private void SaveOwnedSettings()
        {
            foreach (var group in _settings.groups.Where(group => group))
            {
                EditorUtility.SetDirty(group);
                AssetDatabase.SaveAssetIfDirty(group);
            }
            EditorUtility.SetDirty(_settings);
            AssetDatabase.SaveAssetIfDirty(_settings);
        }

        private static IEnumerator Settled(string stage)
        {
            double deadline = EditorApplication.timeSinceStartup + 60;
            int idle = 0;
            while (idle < 2)
            {
                Assert.That(EditorApplication.timeSinceStartup, Is.LessThan(deadline), stage);
                Assert.That(EditorApplication.isPlayingOrWillChangePlaymode, Is.False);
                idle = EditorApplication.isCompiling || EditorApplication.isUpdating || BuildPipeline.isBuildingPlayer ? 0 : idle + 1;
                yield return null;
            }
        }

        private static string Physical(string path) => Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));

        private string[] ProtectedFilePaths() => Directory.GetFiles(Physical(_root), "*", SearchOption.AllDirectories)
            .Concat(new[] { Physical(_root + ".meta"), Physical("Packages/manifest.json"), Physical("Packages/packages-lock.json"),
                Physical("ProjectSettings/ProjectSettings.asset"), Physical("ProjectSettings/EditorSettings.asset") })
            .Select(Path.GetFullPath).OrderBy(path => path, StringComparer.Ordinal).ToArray();

        private sealed class Protection
        {
            internal Dictionary<string, byte[]> Files;
            internal string[] Directories;
            internal Dictionary<string, string> Guids;
            internal Dictionary<Object, string> Objects;
            internal SpritePackerMode PackerMode;
        }

        private Protection Capture() => new()
        {
            Files = ProtectedFilePaths().ToDictionary(path => path, File.ReadAllBytes, StringComparer.Ordinal),
            Directories = Directory.GetDirectories(Physical(_root), "*", SearchOption.AllDirectories).Select(Path.GetFullPath).ToArray(),
            Guids = AssetDatabase.GetAllAssetPaths().Where(path => path == _root || path.StartsWith(_root + "/", StringComparison.Ordinal))
                .Select(path => (Path: path, Guid: AssetDatabase.AssetPathToGUID(path))).Where(value => !string.IsNullOrEmpty(value.Guid))
                .ToDictionary(value => value.Path, value => value.Guid, StringComparer.Ordinal),
            Objects = _settings.groups.Where(group => group).SelectMany(group => group.Schemas.Cast<Object>()).Concat(_settings.groups.Cast<Object>())
                .Append(_settings).Where(value => value).Distinct().ToDictionary(value => value, value => EditorJsonUtility.ToJson(value)),
            PackerMode = EditorSettings.spritePackerMode
        };

        private void AssertProtected(Protection before, string[] mutable = null, string[] added = null)
        {
            var mutableFiles = (mutable ?? Array.Empty<string>()).Select(Physical).ToHashSet(StringComparer.Ordinal);
            foreach (string path in mutableFiles)
                Assert.That(before.Files.ContainsKey(path), Is.True, "Only existing owned authoring assets may be mutable.");
            CollectionAssert.AreEquivalent(before.Files.Keys.Concat((added ?? Array.Empty<string>()).Select(Physical)), ProtectedFilePaths(), "Unexpected output or input disappearance.");
            CollectionAssert.AreEquivalent(before.Directories, Directory.GetDirectories(Physical(_root), "*", SearchOption.AllDirectories).Select(Path.GetFullPath), "Creation may not add or take over an output directory.");
            foreach (var pair in before.Files)
            {
                if (!mutableFiles.Contains(pair.Key))
                    CollectionAssert.AreEqual(pair.Value, File.ReadAllBytes(pair.Key), pair.Key);
            }
            foreach (var pair in before.Guids)
            {
                Assert.That(AssetDatabase.AssetPathToGUID(pair.Key), Is.EqualTo(pair.Value), pair.Key);
                Assert.That(AssetDatabase.GUIDToAssetPath(pair.Value), Is.EqualTo(pair.Key), pair.Key);
            }
            foreach (var pair in before.Objects)
            {
                if (!mutableFiles.Contains(Physical(AssetDatabase.GetAssetPath(pair.Key))))
                    Assert.That(EditorJsonUtility.ToJson(pair.Key), Is.EqualTo(pair.Value));
            }
            Assert.That(EditorSettings.spritePackerMode, Is.EqualTo(before.PackerMode));
        }

        private static SpriteAtlas CreateAtlas(string path, IEnumerable<Object> sources, AddressableAssetGroup group, string address) =>
            (SpriteAtlas)InvokeTool("ResourceAtlasGenerator", "Create", path, sources, group, address);

        private AddressableAssetEntry Add(string file, string address)
        {
            string path = _root + "/" + file + ".txt";
            File.WriteAllText(path, file);
            AssetDatabase.ImportAsset(path);
            var entry = _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), _settings.DefaultGroup);
            entry.SetAddress(address);
            return entry;
        }

        private static object Invoke(string name, params object[] arguments)
            => InvokeTool("ResourceAddressablesAuthoring", name, arguments);

        private static object InvokeTool(string tool, string name, params object[] arguments)
        {
            Type authoring = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType("YLFramework.Editor.Resource." + tool, false))
                .SingleOrDefault(type => type != null);
            Assert.That(authoring, Is.Not.Null, "Official authoring API is not implemented: " + tool);
            try
            {
                return authoring.GetMethod(name, BindingFlags.Static | BindingFlags.Public).Invoke(null, arguments);
            }
            catch (TargetInvocationException exception) when (exception.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
        }
    }
}
