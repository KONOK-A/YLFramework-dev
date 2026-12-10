using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Foundation.Tests;
using Object = UnityEngine.Object;

namespace YLFramework.Tests
{
    public class SerializedDictionaryEditorTests
    {
        private static Label Summary(VisualElement drawer) => drawer.Q<Label>("dictionary-summary");

        private static bool HasEditableRows(VisualElement drawer) =>
            drawer.Query<PropertyField>().ToList().Any(field => field.enabledInHierarchy);

        private static void Submit(Button button)
        {
            Assert.That(button, Is.Not.Null);
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        private static void SendLegacyValueEdit(IMGUIContainer container)
        {
            using var key = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = KeyCode.F8 });
            key.target = container;
            container.SendEvent(key);
        }

        private static IEnumerator WaitForBinding(Func<bool> ready, string message, Func<string> diagnostic = null)
        {
            // Unity 2022.3 的绑定按时间间隔轮询，固定帧数不能代表绑定或结构刷新完成。
            var deadline = EditorApplication.timeSinceStartup + 3;
            while (!ready() && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }

            var completed = ready();
            Assert.That(completed, Is.True, message + (!completed && diagnostic != null ? " " + diagnostic() : string.Empty));
        }

        internal static PropertyDrawer GetDrawer(SerializedProperty property)
        {
            var utility = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.ScriptAttributeUtility");
            var handler = utility.GetMethod("GetHandler", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { property });
            return (PropertyDrawer)handler.GetType().GetProperty("propertyDrawer",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(handler);
        }

        [TestCase("Direct")]
        [TestCase("Derived")]
        [TestCase("Nested")]
        [TestCase("ObjectKeys")]
        public void UnityActuallyBindsFormalDrawerAndProvidesBothUiPaths(string field)
        {
            var asset = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            try
            {
                using (var serialized = new SerializedObject(asset))
                {
                    var property = serialized.FindProperty(field);
                    var drawer = GetDrawer(property);
                    Assert.That(drawer, Is.Not.Null, "Unity 未绑定正式容器的 Drawer");
                    Assert.That(drawer.GetType().FullName, Is.EqualTo("YLFramework.Editor.Foundation.SerializedDictionaryDrawer"));
                    Assert.That(drawer.GetType().GetMethod("OnGUI").DeclaringType, Is.EqualTo(drawer.GetType()));
                    var ui = drawer.CreatePropertyGUI(property);
                    Assert.That(ui.Q<PropertyField>(), Is.Not.Null);
                    Assert.That(Summary(ui).text, Is.EqualTo("条目 0 · 有效 0 · 无效 0"));
                    Assert.That(ui.Q<Button>("dictionary-issues-toggle").style.display.value, Is.EqualTo(DisplayStyle.None));
                }
            }
            finally
            {
                Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void DiagnosticsReadPendingSerializedKeysAndNeverDeleteDuplicateRows()
        {
            var asset = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            try
            {
                asset.Direct.Add("a", 1);
                asset.Direct.Add("b", 2);
                Assert.That(asset.Direct.Count, Is.EqualTo(2));
                using (var serialized = new SerializedObject(asset))
                {
                    var property = serialized.FindProperty("Direct");
                    var rows = property.FindPropertyRelative("datas");
                    var row = rows.GetArrayElementAtIndex(1);
                    var rowUi = GetDrawer(row).CreatePropertyGUI(row);
                    Assert.That(rowUi.Q<Foldout>().text, Is.EqualTo("行 [1]"));
                    CollectionAssert.AreEqual(new[] { "键", "值" },
                        rowUi.Query<PropertyField>().ToList().Select(field => field.label));
                    rows.GetArrayElementAtIndex(1).FindPropertyRelative("Key").stringValue = "a";
                    var drawer = GetDrawer(property);
                    Assert.That(drawer, Is.Not.Null);
                    var ui = drawer.CreatePropertyGUI(property);
                    Assert.That(Summary(ui).text, Is.EqualTo("条目 2 · 有效 1 · 无效 1"));
                    Assert.That(ui.Q<Button>("dictionary-issues-toggle").text, Is.EqualTo("查看问题"));
                    Assert.That(rows.arraySize, Is.EqualTo(2));
                    serialized.ApplyModifiedProperties();
                    Assert.That(asset.Direct.Count, Is.EqualTo(1));
                    Assert.That(asset.Direct["a"], Is.EqualTo(1));
                    Assert.That(asset.Direct.InvalidEntryCount, Is.EqualTo(1));
                    rows.GetArrayElementAtIndex(1).FindPropertyRelative("Key").stringValue = "repaired";
                    serialized.ApplyModifiedProperties();
                    Assert.That(asset.Direct["repaired"], Is.EqualTo(2));
                    Assert.That(asset.Direct.InvalidEntryCount, Is.Zero);
                }
            }
            finally
            {
                Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void ListElementAndEnumKeysUseActualGenericDrawerAndTypedComparer()
        {
            var go = new GameObject("DictionaryEditorTest");
            try
            {
                var component = go.AddComponent<SerializedDictionaryEditorComponent>();
                component.Listed.Add(new global::YLFramework.Serialization.SerializedDictionary<string, int> { { "a", 1 } });
                component.EnumKeys.Add(DictionaryEditorKey.First, 1);
                component.EnumKeys.Add(DictionaryEditorKey.Second, 2);
                using (var serialized = new SerializedObject(component))
                {
                    var element = serialized.FindProperty("Listed").GetArrayElementAtIndex(0);
                    Assert.That(Summary(GetDrawer(element).CreatePropertyGUI(element)).text, Does.Contain("有效 1"));
                    var property = serialized.FindProperty("EnumKeys");
                    var key = property.FindPropertyRelative("datas").GetArrayElementAtIndex(1).FindPropertyRelative("Key");
                    key.enumValueIndex = 0;
                    Assert.That(Summary(GetDrawer(property).CreatePropertyGUI(property)).text, Is.EqualTo("条目 2 · 有效 1 · 无效 1"));
                    serialized.ApplyModifiedProperties();
                    Assert.That(component.EnumKeys.Count, Is.EqualTo(1));
                    Assert.That(component.EnumKeys.InvalidEntryCount, Is.EqualTo(1));
                }
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ObjectReferenceNoneNeverClaimsToDistinguishClrNullFromUnityFakeNull()
        {
            var asset = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            try
            {
                JsonUtility.FromJsonOverwrite("{\"ObjectKeys\":{\"datas\":[{\"Key\":{\"instanceID\":0},\"Value\":1}]}}", asset);
                Assert.That(asset.ObjectKeys.Count, Is.EqualTo(1));
                using (var serialized = new SerializedObject(asset))
                {
                    var property = serialized.FindProperty("ObjectKeys");
                    Assert.That(Summary(GetDrawer(property).CreatePropertyGUI(property)).text,
                        Is.EqualTo("条目 1 · 有效 0 · 无效 0 · 待确认 1"));
                }
            }
            finally
            {
                Object.DestroyImmediate(asset);
            }
        }

        [UnityTest]
        public IEnumerator ToolkitIssueEditorEditsOriginalRowAndClosesAfterSameLengthReorder()
        {
            var asset = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            var window = ScriptableObject.CreateInstance<DictionaryInspectorTestWindow>();
            UnityEditor.Editor editor = null;
            try
            {
                JsonUtility.FromJsonOverwrite("{\"Direct\":{\"datas\":[{\"Key\":\"a\",\"Value\":1}," +
                    "{\"Key\":\"a\",\"Value\":2},{\"Key\":\"b\",\"Value\":3}]}}", asset);
                var inspectorType = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.GenericInspector");
                editor = UnityEditor.Editor.CreateEditor(asset, inspectorType);
                var inspector = new InspectorElement(editor);
                window.rootVisualElement.Add(inspector);
                window.Show();
                var before = JsonUtility.ToJson(asset);
                yield return WaitForBinding(() => Summary(inspector)?.text == "条目 3 · 有效 2 · 无效 1",
                    "原生 Inspector 未显示重复键摘要。");
                var drawer = Summary(inspector).parent;
                var issueEditor = drawer.Q<VisualElement>("dictionary-issue-editor");
                var toggle = drawer.Q<Button>("dictionary-issues-toggle");
                Submit(toggle);
                var diagnostics = drawer.Q<ScrollView>("dictionary-issues");
                Assert.That(diagnostics.Query<Label>().ToList().Any(label =>
                    label.text.Contains("行 [1]") && label.text.Contains("重复键") && label.text.Contains("首个有效行是 [0]")),
                    Is.True);
                var issueRow = diagnostics.Q<Button>("dictionary-open-issue-row-1");
                Assert.That(issueRow, Is.Not.Null);
                var unselectedBackground = issueRow.style.backgroundColor.value;
                Submit(issueRow);
                yield return WaitForBinding(() => issueEditor.Q<IntegerField>()?.value == 2,
                    "问题行未绑定到原始 Value。");
                Assert.That(diagnostics.Q<Button>("dictionary-open-issue-row-1"), Is.SameAs(issueRow),
                    "选中问题行时应保留原行控件及其焦点。");
                Assert.That(issueRow.style.backgroundColor.value, Is.Not.EqualTo(unselectedBackground));
                Submit(issueRow);
                Assert.That(issueEditor.childCount, Is.Zero, "再次选中当前行应收起键值编辑区。");
                Assert.That(issueRow.style.backgroundColor.value, Is.EqualTo(unselectedBackground));
                Submit(issueRow);
                yield return WaitForBinding(() => issueEditor.Q<IntegerField>()?.value == 2,
                    "再次展开后应绑定同一原始问题行。");
                CollectionAssert.AreEqual(new[] { "键", "值" },
                    issueEditor.Query<PropertyField>().ToList().Select(field => field.label));
                Assert.That(JsonUtility.ToJson(asset), Is.EqualTo(before), "打开诊断和问题行只更改显示状态。");

                var valueField = issueEditor.Q<IntegerField>();
                SerializedObject detailContext = null;
                issueEditor.Query<PropertyField>().ToList().Single(field => field.label == "值")
                    .RegisterValueChangeCallback(evt => detailContext = evt.changedProperty.serializedObject);
                valueField.value = 6;
                yield return WaitForBinding(() => editor.serializedObject.FindProperty("Direct.datas.Array.data[1].Value")
                    .intValue == 6, "问题行的原生 Value 修改未写入。");
                yield return null;
                Assert.That(issueEditor.Q<IntegerField>(), Is.SameAs(valueField), "详情自己的编辑应保留同一个绑定。");
                Assert.That(detailContext, Is.Not.Null.And.Not.SameAs(editor.serializedObject),
                    "问题详情的真实 Value 字段应通过其独立序列化快照写入。");

                window.Focus();
                var focusedKey = issueEditor.Q<TextField>();
                focusedKey.Focus();
                yield return WaitForBinding(() => focusedKey.focusController?.focusedElement is VisualElement focused &&
                    (focused == focusedKey || focusedKey.Contains(focused)), "替换前未能聚焦详情的原始键字段。");
                using (var external = new SerializedObject(asset))
                {
                    var externalRows = external.FindProperty("Direct.datas");
                    externalRows.DeleteArrayElementAtIndex(1);
                    externalRows.InsertArrayElementAtIndex(1);
                    var replacement = externalRows.GetArrayElementAtIndex(1);
                    replacement.FindPropertyRelative("Key").stringValue = "a";
                    replacement.FindPropertyRelative("Value").intValue = 12;
                    Assert.That(external.ApplyModifiedProperties(), Is.True);
                }

                yield return WaitForBinding(() => issueEditor.childCount == 0,
                    "外部在同一索引替换了仍重复的行，旧详情绑定应关闭。");
                Submit(diagnostics.Q<Button>("dictionary-open-issue-row-1"));
                yield return WaitForBinding(() => issueEditor.Q<IntegerField>()?.value == 12,
                    "重新打开后未绑定到同一索引的新行。");

                var serialized = editor.serializedObject;
                var rows = serialized.FindProperty("Direct.datas");
                rows.MoveArrayElement(1, 2);
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                yield return WaitForBinding(() => issueEditor.childCount == 0 &&
                    diagnostics.Q<Button>("dictionary-open-issue-row-2") != null,
                    "重排未关闭旧索引的编辑器或刷新诊断行号。");
                Submit(diagnostics.Q<Button>("dictionary-open-issue-row-2"));
                yield return WaitForBinding(() => issueEditor.Q<IntegerField>()?.value == 12 &&
                    issueEditor.Q<TextField>()?.value == "a", "重排后未绑定正确的原始问题行。");

                Undo.IncrementCurrentGroup();
                issueEditor.Q<TextField>().value = "repaired";
                yield return WaitForBinding(() => Summary(drawer).text == "条目 3 · 有效 3 · 无效 0",
                    "修复问题行后有效计数未更新。");
                Assert.That(asset.Direct["a"], Is.EqualTo(1));
                Assert.That(asset.Direct["b"], Is.EqualTo(3));
                Assert.That(asset.Direct["repaired"], Is.EqualTo(12));
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                yield return WaitForBinding(() => Summary(drawer).text == "条目 3 · 有效 2 · 无效 1" &&
                    issueEditor.childCount == 0, "撤销后摘要未恢复，或仍保留过时的问题行绑定。");
                Assert.That(asset.Direct.ContainsKey("repaired"), Is.False);
            }
            finally
            {
                window.Release();
                if (editor != null)
                {
                    Object.DestroyImmediate(editor);
                }

                Undo.ClearUndo(asset);
                Object.DestroyImmediate(asset);
            }
        }

        [UnityTest]
        public IEnumerator ToolkitLegacyOnlyIssueFieldPreservesBorrowedPendingEdit()
        {
            var asset = ScriptableObject.CreateInstance<DictionaryLegacyOnlyValueAsset>();
            var window = ScriptableObject.CreateInstance<DictionaryInspectorTestWindow>();
            using var serialized = new SerializedObject(asset);
            try
            {
                JsonUtility.FromJsonOverwrite("{\"dictionary\":{\"datas\":[{\"Key\":\"a\",\"Value\":{\"number\":1}}," +
                    "{\"Key\":\"a\",\"Value\":{\"number\":2}}]}}", asset);
                serialized.Update();
                var property = serialized.FindProperty("dictionary");
                property.FindPropertyRelative("datas").isExpanded = false;
                var ui = GetDrawer(property).CreatePropertyGUI(property);
                // 只测详情自有的回退，原生列表的 Inspector 绑定由其他用例覆盖。
                window.position = new Rect(100, 100, 650, 700);
                window.rootVisualElement.Add(ui);
                window.Show();
                yield return WaitForBinding(() => Summary(ui).text == "条目 2 · 有效 1 · 无效 1",
                    "仅实现 IMGUI 的值夹具没有加载重复键诊断。");

                var pending = serialized.FindProperty("pending");
                pending.intValue = 37;
                Submit(ui.Q<Button>("dictionary-issues-toggle"));
                Submit(ui.Q<Button>("dictionary-open-issue-row-1"));
                var issueEditor = ui.Q<VisualElement>("dictionary-issue-editor");
                Assert.That(issueEditor.Q<Label>("dictionary-issue-pending"), Is.Not.Null);
                Assert.That(issueEditor.Q<PropertyField>(), Is.Null);
                Assert.That(serialized.hasModifiedProperties, Is.True);
                Assert.That(pending.intValue, Is.EqualTo(37));
                Assert.That(asset.pending, Is.Zero);

                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                yield return WaitForBinding(() => issueEditor.Q<IMGUIContainer>() != null,
                    "待提交改动清除后，问题行没有恢复原生 IMGUI 回退。");
                Assert.That(asset.pending, Is.EqualTo(37));

                var valueField = issueEditor.Query<PropertyField>().ToList().Single(field => field.label == "值");
                var fallback = valueField.Q<IMGUIContainer>();
                SendLegacyValueEdit(fallback);
                Assert.That(DictionaryLegacyOnlyValueDrawer.EditContext, Is.Not.Null,
                    "直接送达详情 Value 回退控件的输入必须到达对应 Drawer。");
                Assert.That(DictionaryLegacyOnlyValueDrawer.EditPath, Is.EqualTo("dictionary.datas.Array.data[1].Value"));
                Assert.That(DictionaryLegacyOnlyValueDrawer.EditContext, Is.Not.SameAs(serialized),
                    "详情 Value 回退实际写入时必须使用独立快照。");
                yield return WaitForBinding(() => serialized.FindProperty("dictionary.datas.Array.data[1].Value.number")
                    .intValue == 3, "原生 IMGUI 回退未写入自己绑定的问题行。");
                yield return null;
                Assert.That(issueEditor.Q<IMGUIContainer>(), Is.SameAs(fallback));

                DictionaryLegacyOnlyValueDrawer.BorrowedContext = serialized;
                var borrowedDrawsBeforeInput = DictionaryLegacyOnlyValueDrawer.BorrowedDrawCount;
                pending.intValue = 41;
                SendLegacyValueEdit(fallback);
                Assert.That(serialized.hasModifiedProperties, Is.True, "处理详情回退输入时必须保留调用方的待提交状态。");
                Assert.That(pending.intValue, Is.EqualTo(41));
                using (var observed = new SerializedObject(asset))
                {
                    Assert.That(observed.FindProperty("dictionary.datas.Array.data[1].Value.number").intValue,
                        Is.EqualTo(3), "调用方有待提交改动时，详情回退输入必须保持原始行不变。");
                }

                window.Repaint();
                yield return WaitForBinding(() => issueEditor.Q<Label>("dictionary-issue-pending") != null,
                    "问题行打开后没有暂停编辑以保留新产生的待提交改动。");
                Assert.That(serialized.hasModifiedProperties, Is.True, "重绘前后使用调用方快照的 IMGUI 次数 " +
                    $"{borrowedDrawsBeforeInput}/{DictionaryLegacyOnlyValueDrawer.BorrowedDrawCount}。");
                Assert.That(pending.intValue, Is.EqualTo(41));
                Assert.That(asset.pending, Is.EqualTo(37));

                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                Assert.That(asset.pending, Is.EqualTo(41));
                yield return WaitForBinding(() => issueEditor.Q<IMGUIContainer>() != null, "详情没有恢复回退字段。");
                fallback = issueEditor.Q<IMGUIContainer>();
                using (var external = new SerializedObject(asset))
                {
                    var rows = external.FindProperty("dictionary.datas");
                    rows.DeleteArrayElementAtIndex(1);
                    rows.InsertArrayElementAtIndex(1);
                    var replacement = rows.GetArrayElementAtIndex(1);
                    replacement.FindPropertyRelative("Key").stringValue = "a";
                    replacement.FindPropertyRelative("Value").FindPropertyRelative("number").intValue = 19;
                    Assert.That(external.ApplyModifiedProperties(), Is.True);

                    // 同一个消息轮次直接把原生输入送到旧回退控件，观察回调尚未来得及关闭详情。
                    SendLegacyValueEdit(fallback);
                    external.Update();
                    Assert.That(external.FindProperty("dictionary.datas.Array.data[1].Value.number").intValue,
                        Is.EqualTo(19), "旧回退控件不能编辑占用同一索引的新行。");
                }

                yield return WaitForBinding(() => issueEditor.childCount == 0, "外部替换后旧回退详情没有关闭。");
                pending.intValue = 43;
                ui.RemoveFromHierarchy();
                Assert.That(serialized.ApplyModifiedProperties(), Is.True, "分离详情不能释放调用方快照。");
                Assert.That(asset.pending, Is.EqualTo(43));
            }
            finally
            {
                window.Release();
                DictionaryLegacyOnlyValueDrawer.EditContext = null;
                DictionaryLegacyOnlyValueDrawer.EditPath = null;
                DictionaryLegacyOnlyValueDrawer.BorrowedContext = null;
                DictionaryLegacyOnlyValueDrawer.BorrowedDrawCount = 0;
                Undo.ClearUndo(asset);
                Object.DestroyImmediate(asset);
            }
        }

        [UnityTest]
        public IEnumerator LegacyImguiInspectorDrawsExpandedFieldsWithoutMutatingRawRows()
        {
            var asset = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            var window = ScriptableObject.CreateInstance<DictionaryInspectorTestWindow>();
            DictionaryLegacyTestEditor editor = null;
            try
            {
                asset.Direct.Add("a", 1);
                editor = (DictionaryLegacyTestEditor)UnityEditor.Editor.CreateEditor(asset, typeof(DictionaryLegacyTestEditor));
                var rows = editor.serializedObject.FindProperty("Direct.datas");
                rows.isExpanded = true;
                rows.GetArrayElementAtIndex(0).isExpanded = true;
                var before = JsonUtility.ToJson(asset);
                window.LegacyEditor = editor;
                window.position = new Rect(100, 100, 650, 700);
                window.Show();
                window.SendEvent(new Event { type = EventType.Repaint });
                yield return null;
                yield return null;
                Assert.That(editor.DrawCount, Is.GreaterThan(0));
                Assert.That(editor.DrawnHeight, Is.GreaterThan(EditorGUIUtility.singleLineHeight * 3));
                Assert.That(JsonUtility.ToJson(asset), Is.EqualTo(before));
                editor.serializedObject.FindProperty("Direct.datas.Array.data[0].Key").stringValue = "imgui";
                editor.serializedObject.FindProperty("Direct.datas.Array.data[0].Value").intValue = 5;
                editor.serializedObject.ApplyModifiedProperties();
                window.Repaint();
                yield return null;
                Assert.That(asset.Direct.ContainsKey("a"), Is.False);
                Assert.That(asset.Direct["imgui"], Is.EqualTo(5));
            }
            finally
            {
                window.LegacyEditor = null;
                window.Release();
                if (editor != null)
                {
                    Object.DestroyImmediate(editor);
                }

                Undo.ClearUndo(asset);
                Object.DestroyImmediate(asset);
            }
        }

        [UnityTest]
        public IEnumerator MultiObjectEditableFieldsHaveNoNativeArrayStructureContextCommands()
        {
            var a = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            var b = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            var window = ScriptableObject.CreateInstance<DictionaryInspectorTestWindow>();
            DictionaryLegacyTestEditor editor = null;
            try
            {
                a.Direct.Add("a", 1);
                b.Direct.Add("b", 2);
                editor = (DictionaryLegacyTestEditor)UnityEditor.Editor.CreateEditor(new Object[] { a, b }, typeof(DictionaryLegacyTestEditor));
                var property = editor.serializedObject.FindProperty("Direct");
                var ui = GetDrawer(property).CreatePropertyGUI(property);
                editor.MenuPaths = ui.Query<PropertyField>().ToList().Select(f => f.bindingPath).ToArray();
                window.LegacyEditor = editor;
                window.Show();
                yield return null;
                yield return null;
                Assert.That(editor.MenuLabels, Is.Not.Null);
                Assert.That(editor.MenuLabels.Any(s => s == L10n.Tr("Duplicate Array Element") || s == L10n.Tr("Delete Array Element")), Is.False,
                    string.Join(";", editor.MenuLabels));
                Assert.That(editor.MenuPaths, Does.Contain("Direct.datas.Array.data[0].Key").And.Contain("Direct.datas.Array.data[0].Value"), string.Join(";", editor.MenuLabels));
            }
            finally
            {
                window.LegacyEditor = null;
                window.Release();
                if (editor != null)
                {
                    Object.DestroyImmediate(editor);
                }

                Object.DestroyImmediate(a);
                Object.DestroyImmediate(b);
            }
        }

        [UnityTest]
        public IEnumerator ImguiScrollableDiagnosticsAllocateStableHeightEvenInNarrowRects()
        {
            var asset = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            var window = ScriptableObject.CreateInstance<DictionaryInspectorTestWindow>();
            DictionaryLegacyTestEditor editor = null;
            try
            {
                asset.Direct.Add("a", 1);
                editor = (DictionaryLegacyTestEditor)UnityEditor.Editor.CreateEditor(asset, typeof(DictionaryLegacyTestEditor));
                window.LegacyEditor = editor;
                editor.NarrowWidth = 140;
                window.position = new Rect(100, 100, 650, 500);
                window.Show();
                yield return null;
                yield return null;
                var wideHeight = editor.DrawnHeight;
                Assert.That(wideHeight, Is.GreaterThan(0));
                window.position = new Rect(100, 100, 180, 500);
                window.Repaint();
                yield return null;
                yield return null;
                Assert.That(editor.DrawnHeight, Is.EqualTo(wideHeight), "诊断区应固定高度并滚动，不能因窗口与实际 Rect 宽度不符覆盖后续字段");
                Assert.That(asset.Direct["a"], Is.EqualTo(1));
            }
            finally
            {
                window.LegacyEditor = null;
                window.Release();
                if (editor != null)
                {
                    Object.DestroyImmediate(editor);
                }

                Object.DestroyImmediate(asset);
            }
        }

        [UnityTest]
        public IEnumerator DefaultToolkitInspectorEditsBoundFieldsAndUndoRedoRefreshesProjection()
        {
            var asset = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            var window = ScriptableObject.CreateInstance<DictionaryInspectorTestWindow>();
            UnityEditor.Editor editor = null;
            try
            {
                asset.Direct.Add("a", 1);
                Assert.That(asset.Direct["a"], Is.EqualTo(1));
                // 显式验收 Unity 原生 Inspector，不借用第三方或其他 CustomEditor。
                editor = UnityEditor.Editor.CreateEditor(asset, typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.GenericInspector"));
                var rows = editor.serializedObject.FindProperty("Direct.datas");
                rows.isExpanded = true;
                rows.GetArrayElementAtIndex(0).isExpanded = true;
                window.position = new Rect(100, 100, 650, 700);
                window.rootVisualElement.Add(new InspectorElement(editor));
                window.Show();
                yield return WaitForBinding(() =>
                    window.rootVisualElement.Query<TextField>().ToList().Count(f => f.bindingPath == "Direct.datas.Array.data[0].Key" && f.value == "a") == 1 &&
                    window.rootVisualElement.Query<IntegerField>().ToList().Count(f => f.bindingPath == "Direct.datas.Array.data[0].Value" && f.value == 1) == 1,
                    "默认 Inspector 未在时限内生成唯一绑定的 Key/Value 控件。");
                var key = window.rootVisualElement.Query<TextField>().ToList()
                    .SingleOrDefault(f => f.bindingPath == "Direct.datas.Array.data[0].Key");
                var value = window.rootVisualElement.Query<IntegerField>().ToList()
                    .SingleOrDefault(f => f.bindingPath == "Direct.datas.Array.data[0].Value");
                Assert.That(key, Is.Not.Null, "默认 Inspector 未生成绑定的 Key 控件: " + string.Join(";", window.rootVisualElement.Query<TextField>().ToList().Select(f => f.label + ":" + f.bindingPath)));
                Assert.That(value, Is.Not.Null);
                Undo.IncrementCurrentGroup();
                key.value = "edited";
                value.value = 7;
                yield return null;
                Undo.FlushUndoRecordObjects();
                Assert.That(asset.Direct.ContainsKey("a"), Is.False);
                Assert.That(asset.Direct["edited"], Is.EqualTo(7));
                Undo.PerformUndo();
                yield return WaitForBinding(() => key.value == "a" && value.value == 1, "Undo 后绑定控件未刷新。");
                Assert.That(asset.Direct["a"], Is.EqualTo(1));
                Assert.That(asset.Direct.ContainsKey("edited"), Is.False);
                Undo.PerformRedo();
                yield return WaitForBinding(() => key.value == "edited" && value.value == 7, "Redo 后绑定控件未刷新。");
                Assert.That(asset.Direct["edited"], Is.EqualTo(7));
                rows = editor.serializedObject.FindProperty("Direct.datas");
                rows.arraySize = 2;
                rows.GetArrayElementAtIndex(1).isExpanded = true;
                rows.GetArrayElementAtIndex(1).FindPropertyRelative("Key").stringValue = "added";
                rows.GetArrayElementAtIndex(1).FindPropertyRelative("Value").intValue = 3;
                editor.serializedObject.ApplyModifiedProperties();
                yield return WaitForBinding(() => window.rootVisualElement.Query<IntegerField>().ToList()
                    .Count(f => f.bindingPath == "Direct.datas.Array.data[1].Value" && f.value == 3) == 1,
                    "新增行未在时限内生成唯一绑定的 Value 控件。");
                var addedValue = window.rootVisualElement.Query<IntegerField>().ToList()
                    .Single(f => f.bindingPath == "Direct.datas.Array.data[1].Value");
                addedValue.value = 8;
                yield return null;
                Assert.That(asset.Direct["added"], Is.EqualTo(8));
                rows = editor.serializedObject.FindProperty("Direct.datas");
                rows.MoveArrayElement(1, 0);
                editor.serializedObject.ApplyModifiedProperties();
                yield return null;
                yield return null;
                Assert.That(asset.Direct.Keys, Is.EqualTo(new[] { "added", "edited" }));
                rows = editor.serializedObject.FindProperty("Direct.datas");
                rows.DeleteArrayElementAtIndex(0);
                editor.serializedObject.ApplyModifiedProperties();
                yield return null;
                yield return null;
                Assert.That(asset.Direct.Keys, Is.EqualTo(new[] { "edited" }));
                Assert.That(asset.Direct["edited"], Is.EqualTo(7));
            }
            finally
            {
                window.Release();
                if (editor != null)
                {
                    Object.DestroyImmediate(editor);
                }

                Undo.ClearUndo(asset);
                Object.DestroyImmediate(asset);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MultiObjectRowsAreDiagnosedSeparatelyAndNeverExposeStructuralControls(bool differentLength)
        {
            var a = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            var b = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            a.name = "First target";
            b.name = "Second target";
            try
            {
                a.Direct.Add("a", 1);
                b.Direct.Add("b", 2);
                if (differentLength)
                {
                    b.Direct.Add("extra", 3);
                }

                var beforeA = JsonUtility.ToJson(a);
                var beforeB = JsonUtility.ToJson(b);
                using (var serialized = new SerializedObject(new Object[] { a, b }))
                {
                    var property = serialized.FindProperty("Direct");
                    var ui = GetDrawer(property).CreatePropertyGUI(property);
                    var help = Summary(ui).tooltip;
                    Assert.That(help, Does.Contain("First target").And.Contain("Second target").And.Contain("禁止批量增删/重排"));
                    Assert.That(ui.Query<PropertyField>().ToList().Any(f => f.bindingPath == "Direct.datas"), Is.False);
                    Assert.That(ui.Q<Foldout>().enabledSelf, Is.True);
                    Assert.That(HasEditableRows(ui), Is.EqualTo(!differentLength));
                    Assert.That(ui.Q<Button>("dictionary-issues-toggle").text, Is.EqualTo(differentLength ? "查看问题" : "查看各目标"));
                    Assert.That(JsonUtility.ToJson(a), Is.EqualTo(beforeA));
                    Assert.That(JsonUtility.ToJson(b), Is.EqualTo(beforeB));
                    if (!differentLength)
                    {
                        var value = serialized.FindProperty("Direct.datas.Array.data[0].Value");
                        Assert.That(value.hasMultipleDifferentValues, Is.True);
                        value.intValue = 9;
                        serialized.ApplyModifiedProperties();
                        Assert.That(a.Direct["a"], Is.EqualTo(9));
                        Assert.That(b.Direct["b"], Is.EqualTo(9));
                        Assert.That(a.Direct.ContainsKey("b"), Is.False);
                        Assert.That(b.Direct.ContainsKey("a"), Is.False);
                    }
                }
            }
            finally
            {
                Undo.ClearUndo(a);
                Undo.ClearUndo(b);
                Object.DestroyImmediate(a);
                Object.DestroyImmediate(b);
            }
        }

        [UnityTest]
        public IEnumerator ToolkitMultiObjectMixedFieldEditKeepsIndependentKeysAndDisablesChangedStructure()
        {
            var a = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            var b = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            var window = ScriptableObject.CreateInstance<DictionaryInspectorTestWindow>();
            var serialized = new SerializedObject(new Object[] { a, b });
            a.name = "First target";
            b.name = "Second target";
            try
            {
                a.Direct.Add("a", 1);
                b.Direct.Add("b", 2);
                serialized.Update();
                var property = serialized.FindProperty("Direct");
                property.isExpanded = true;
                property.FindPropertyRelative("datas").GetArrayElementAtIndex(0).isExpanded = true;
                var ui = GetDrawer(property).CreatePropertyGUI(property);
                int notifications = 0;
                ui.TrackSerializedObjectValue(serialized, _ => notifications++);
                string DescribeBinding()
                {
                    using var first = new SerializedObject(a);
                    using var second = new SerializedObject(b);
                    return $"callbacks={notifications}, panel={ui.panel != null}, merged={serialized.FindProperty("Direct.datas").arraySize}, " +
                        $"targets={first.FindProperty("Direct.datas").arraySize}/{second.FindProperty("Direct.datas").arraySize}, " +
                        $"editable={HasEditableRows(ui)}, help={Summary(ui).tooltip}";
                }
                ui.Bind(serialized);
                window.rootVisualElement.Add(ui);
                window.Show();
                yield return WaitForBinding(() => ui.Query<IntegerField>().ToList()
                    .Any(f => f.bindingPath == "Direct.datas.Array.data[0].Value" && f.showMixedValue),
                    "多选 Value 控件未在时限内完成混合值绑定。");
                Submit(ui.Q<Button>("dictionary-issues-toggle"));
                var targetSummaries = ui.Q<ScrollView>("dictionary-issues").Query<Label>().ToList().Select(label => label.text);
                Assert.That(targetSummaries, Does.Contain("First target　条目 1 · 有效 1 · 无效 0")
                    .And.Contain("Second target　条目 1 · 有效 1 · 无效 0"));
                var value = ui.Query<IntegerField>().ToList().Single(f => f.bindingPath == "Direct.datas.Array.data[0].Value");
                Assert.That(value.showMixedValue, Is.True);
                var beforeValue = notifications;
                value.value = 9;
                yield return WaitForBinding(() => notifications > beforeValue && !value.showMixedValue &&
                    serialized.FindProperty("Direct.datas.Array.data[0].Value").intValue == 9,
                    "Value 已写入后，根对象变更通知未在时限内消费。", DescribeBinding);
                Assert.That(a.Direct["a"], Is.EqualTo(9));
                Assert.That(b.Direct["b"], Is.EqualTo(9));
                Assert.That(a.Direct.ContainsKey("b"), Is.False);
                Assert.That(b.Direct.ContainsKey("a"), Is.False);
                var beforeStructure = notifications;
                using (var second = new SerializedObject(b))
                {
                    var rows = second.FindProperty("Direct.datas");
                    rows.arraySize++;
                    rows.GetArrayElementAtIndex(1).FindPropertyRelative("Key").stringValue = "extra";
                    Assert.That(second.ApplyModifiedProperties(), Is.True);
                }
                using (var first = new SerializedObject(a))
                using (var second = new SerializedObject(b))
                {
                    Assert.That(first.FindProperty("Direct.datas").arraySize, Is.EqualTo(1));
                    Assert.That(second.FindProperty("Direct.datas").arraySize, Is.EqualTo(2));
                }
                serialized.Update();
                yield return WaitForBinding(() => !HasEditableRows(ui) && Summary(ui).tooltip.Contains("禁止批量编辑"),
                    "目标结构不一致后，原生变更监听未在时限内禁用多选结构编辑。" + $" beforeStructure={beforeStructure};", DescribeBinding);
                Assert.That(ui.Q<Foldout>().enabledSelf, Is.True);
                Assert.That(Summary(ui).tooltip, Does.Contain("禁止批量编辑"));
                Assert.That(a.Direct.Count, Is.EqualTo(1));
                Assert.That(b.Direct.Count, Is.EqualTo(2));
            }
            finally
            {
                window.Release();
                serialized.Dispose();
                Undo.ClearUndo(a);
                Undo.ClearUndo(b);
                Object.DestroyImmediate(a);
                Object.DestroyImmediate(b);
            }
        }

        [Test]
        public void CreatingToolkitUiDoesNotDiscardOrApplyBorrowedPendingEdits()
        {
            var asset = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            var serialized = new SerializedObject(asset);
            VisualElement ui = null;
            try
            {
                asset.Direct.Add("a", 1);
                serialized.Update();
                var value = serialized.FindProperty("Direct.datas.Array.data[0].Value");
                value.intValue = 7;
                Assert.That(serialized.hasModifiedProperties, Is.True);
                var property = serialized.FindProperty("Direct");
                ui = GetDrawer(property).CreatePropertyGUI(property);
                Assert.That(serialized.hasModifiedProperties, Is.True);
                Assert.That(value.intValue, Is.EqualTo(7));
                Assert.That(asset.Direct["a"], Is.EqualTo(1), "The drawer cannot apply borrowed edits.");
                Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                Assert.That(asset.Direct["a"], Is.EqualTo(7));
            }
            finally
            {
                ui?.Unbind();
                serialized.Dispose();
                Undo.ClearUndo(asset);
                Object.DestroyImmediate(asset);
            }
        }

        [UnityTest]
        public IEnumerator ToolkitMultiObjectObservationReattachesWithoutOwningTheBorrowedObject()
        {
            var a = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            var b = ScriptableObject.CreateInstance<SerializedDictionaryTestAsset>();
            var window = ScriptableObject.CreateInstance<DictionaryInspectorTestWindow>();
            var serialized = new SerializedObject(new Object[] { a, b });
            try
            {
                a.Direct.Add("a", 1);
                b.Direct.Add("b", 2);
                serialized.Update();
                var property = serialized.FindProperty("Direct");
                property.isExpanded = true;
                property.FindPropertyRelative("datas").GetArrayElementAtIndex(0).isExpanded = true;
                var ui = GetDrawer(property).CreatePropertyGUI(property);
                ui.Bind(serialized);
                window.rootVisualElement.Add(ui);
                window.Show();
                yield return WaitForBinding(() => ui.Query<IntegerField>().ToList()
                    .Any(field => field.bindingPath == "Direct.datas.Array.data[0].Value" && field.showMixedValue),
                    "Initial multi-object fields did not bind.");
                ui.RemoveFromHierarchy();
                Assert.That(ui.panel, Is.Null);
                var value = serialized.FindProperty("Direct.datas.Array.data[0].Value");
                value.intValue = 11;
                Assert.That(serialized.ApplyModifiedProperties(), Is.True, "Detaching must not dispose the borrowed object.");
                using (var second = new SerializedObject(b))
                {
                    var rows = second.FindProperty("Direct.datas");
                    rows.arraySize++;
                    rows.GetArrayElementAtIndex(1).FindPropertyRelative("Key").stringValue = "extra";
                    Assert.That(second.ApplyModifiedProperties(), Is.True);
                }
                window.rootVisualElement.Add(ui);
                yield return WaitForBinding(() => !HasEditableRows(ui) && Summary(ui).tooltip.Contains("禁止批量编辑"),
                    "Reattaching did not rebuild per-target observation after a detached structure change.");
                Assert.That(a.Direct["a"], Is.EqualTo(11));
                Assert.That(b.Direct["b"], Is.EqualTo(11));
                Assert.That(a.Direct.Count, Is.EqualTo(1));
                Assert.That(b.Direct.Count, Is.EqualTo(2));
                using (var second = new SerializedObject(b))
                {
                    second.FindProperty("Direct.datas").arraySize = 1;
                    Assert.That(second.ApplyModifiedProperties(), Is.True);
                }
                yield return WaitForBinding(() => HasEditableRows(ui) && ui.Query<IntegerField>().ToList()
                    .Any(field => field.bindingPath == "Direct.datas.Array.data[0].Value" && !field.showMixedValue && field.value == 11),
                    "A target change after reattachment did not notify the rebuilt observer.");
                Assert.That(a.Direct.Count, Is.EqualTo(1));
                Assert.That(b.Direct.Count, Is.EqualTo(1));
            }
            finally
            {
                window.Release();
                serialized.Dispose();
                Undo.ClearUndo(a);
                Undo.ClearUndo(b);
                Object.DestroyImmediate(a);
                Object.DestroyImmediate(b);
            }
        }

        [Test]
        public void PrefabOverrideApplyRevertAndReloadPreserveRowsAndProjection()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var folder = "Assets/Tests/YLFramework/EditMode/DictionaryTemp-" + Guid.NewGuid().ToString("N");
            var path = folder + "/dictionary.prefab";
            GameObject original = null;
            GameObject instance = null;
            GameObject contents = null;
            try
            {
                AssetDatabase.CreateFolder("Assets/Tests/YLFramework/EditMode", folder.Substring(folder.LastIndexOf('/') + 1));
                original = new GameObject("DictionaryPrefab");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(original, scene);
                var originalDictionary = original.AddComponent<SerializedDictionaryEditorComponent>().Direct;
                originalDictionary.Add("a", 1);
                originalDictionary.Add("b", 2);
                var prefab = PrefabUtility.SaveAsPrefabAsset(original, path);
                instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                var component = instance.GetComponent<SerializedDictionaryEditorComponent>();
                Assert.That(component.Direct["a"], Is.EqualTo(1));
                using (var serialized = new SerializedObject(component))
                {
                    var key = serialized.FindProperty("Direct.datas.Array.data[0].Key");
                    var value = serialized.FindProperty("Direct.datas.Array.data[0].Value");
                    Assert.That(GetDrawer(serialized.FindProperty("Direct")), Is.Not.Null);
                    key.stringValue = "applied";
                    value.intValue = 4;
                    serialized.FindProperty("Direct.datas.Array.data[1].Key").stringValue = "applied";
                    serialized.ApplyModifiedProperties();
                    Assert.That(component.Direct.ContainsKey("a"), Is.False);
                    Assert.That(component.Direct["applied"], Is.EqualTo(4));
                    Assert.That(component.Direct.InvalidEntryCount, Is.EqualTo(1));
                    Assert.That(PrefabUtility.HasPrefabInstanceAnyOverrides(instance, false), Is.True);
                    PrefabUtility.ApplyPrefabInstance(instance, InteractionMode.AutomatedAction);
                    serialized.Update();
                    value = serialized.FindProperty("Direct.datas.Array.data[0].Value");
                    value.intValue = 8;
                    serialized.ApplyModifiedProperties();
                    Assert.That(component.Direct["applied"], Is.EqualTo(8));
                    PrefabUtility.RevertPrefabInstance(instance, InteractionMode.AutomatedAction);
                    Assert.That(component.Direct["applied"], Is.EqualTo(4));
                    Assert.That(PrefabUtility.HasPrefabInstanceAnyOverrides(instance, false), Is.False);
                }
                Object.DestroyImmediate(instance);
                instance = null;
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                contents = PrefabUtility.LoadPrefabContents(path);
                Assert.That(contents.GetComponent<SerializedDictionaryEditorComponent>().Direct["applied"], Is.EqualTo(4));
                Assert.That(contents.GetComponent<SerializedDictionaryEditorComponent>().Direct.ContainsKey("a"), Is.False);
                var restored = contents.GetComponent<SerializedDictionaryEditorComponent>();
                Assert.That(restored.Direct.InvalidEntryCount, Is.EqualTo(1));
                using (var serialized = new SerializedObject(restored))
                {
                    var rows = serialized.FindProperty("Direct.datas");
                    Assert.That(rows.arraySize, Is.EqualTo(2));
                    rows.GetArrayElementAtIndex(1).FindPropertyRelative("Key").stringValue = "repaired";
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                    Assert.That(restored.Direct["repaired"], Is.EqualTo(2));
                    Assert.That(restored.Direct.InvalidEntryCount, Is.Zero);
                    PrefabUtility.SaveAsPrefabAsset(contents, path);
                }
                PrefabUtility.UnloadPrefabContents(contents);
                contents = PrefabUtility.LoadPrefabContents(path);
                Assert.That(contents.GetComponent<SerializedDictionaryEditorComponent>().Direct["repaired"], Is.EqualTo(2));
                Assert.That(contents.GetComponent<SerializedDictionaryEditorComponent>().Direct.InvalidEntryCount, Is.Zero);
            }
            finally
            {
                if (contents != null)
                {
                    PrefabUtility.UnloadPrefabContents(contents);
                }

                if (instance != null)
                {
                    Object.DestroyImmediate(instance);
                }

                if (original != null)
                {
                    Object.DestroyImmediate(original);
                }

                EditorSceneManager.ClosePreviewScene(scene);
                AssetDatabase.DeleteAsset(folder);
            }
        }
    }

    [Serializable]
    internal class DictionaryLegacyOnlyValue
    {
        public int number = 0;
    }

    internal class DictionaryLegacyOnlyValueAsset : ScriptableObject
    {
        public global::YLFramework.Serialization.SerializedDictionary<string, DictionaryLegacyOnlyValue> dictionary = new();
        public int pending = 0;
    }

    [CustomPropertyDrawer(typeof(DictionaryLegacyOnlyValue))]
    internal class DictionaryLegacyOnlyValueDrawer : PropertyDrawer
    {
        internal static SerializedObject EditContext;
        internal static string EditPath;
        internal static SerializedObject BorrowedContext;
        internal static int BorrowedDrawCount;

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            if (ReferenceEquals(property.serializedObject, BorrowedContext))
            {
                BorrowedDrawCount++;
            }

            var number = property.FindPropertyRelative("number");
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.F8)
            {
                EditContext = property.serializedObject;
                EditPath = property.propertyPath;
                number.intValue++;
                GUI.changed = true;
                Event.current.Use();
            }

            EditorGUI.PropertyField(position, number, label);
        }
    }

    internal class DictionaryInspectorTestWindow : EditorWindow
    {
        internal UnityEditor.Editor LegacyEditor;
        internal void Release()
        {
            LegacyEditor = null;
            rootVisualElement.Unbind();
            rootVisualElement.Clear();
            Close();
            // 尚未 Show 的窗口没有容器，Close 不会销毁 CreateInstance 创建的对象。
            if (this != null)
            {
                Object.DestroyImmediate(this);
            }
        }

        private void OnGUI()
        {
            if (LegacyEditor != null)
            {
                LegacyEditor.OnInspectorGUI();
            }
        }
    }

    [CanEditMultipleObjects]
    internal class DictionaryLegacyTestEditor : UnityEditor.Editor
    {
        internal int DrawCount;
        internal float DrawnHeight;
        internal float NarrowWidth;
        internal string[] MenuPaths;
        internal string[] MenuLabels;
        public override void OnInspectorGUI()
        {
            serializedObject.UpdateIfRequiredOrScript();
            var property = serializedObject.FindProperty("Direct");
            DrawnHeight = EditorGUI.GetPropertyHeight(property, true);
            if (NarrowWidth > 0)
            {
                EditorGUI.PropertyField(new Rect(0, 0, NarrowWidth, DrawnHeight), property, true);
            }
            else
            {
                EditorGUILayout.PropertyField(property, true);
            }

            if (MenuPaths != null)
            {
                var labels = new List<string>();
#if UNITY_6000_2_OR_NEWER
                var parameterTypes = new[] { typeof(SerializedProperty), typeof(SerializedProperty), typeof(GenericMenu) };
#else
                var parameterTypes = new[] { typeof(SerializedProperty), typeof(SerializedProperty), typeof(GenericMenu), typeof(VisualElement) };
#endif
                var method = typeof(EditorGUI).GetMethod("FillPropertyContextMenu", BindingFlags.Static | BindingFlags.NonPublic,
                    null, parameterTypes, null);
                Assert.That(method, Is.Not.Null, "The expected native property context-menu signature must exist.");
                foreach (var path in MenuPaths)
                {
                    var arguments = new object[parameterTypes.Length];
                    arguments[0] = serializedObject.FindProperty(path);
                    arguments[2] = new GenericMenu();
                    var menu = (GenericMenu)method.Invoke(null, arguments);
                    var items = (IEnumerable)typeof(GenericMenu).GetProperty("menuItems", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(menu);
                    foreach (var item in items)
                    {
                        var content = (GUIContent)item.GetType().GetField("content", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(item);
                        labels.Add(content.text);
                    }
                }
                MenuLabels = labels.ToArray();
            }
            serializedObject.ApplyModifiedProperties();
            DrawCount++;
        }
    }
}
