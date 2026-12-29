using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Core;
using YLFramework.Testing.Editor;
using Button = UnityEngine.UI.Button;

namespace YLFramework.Core.Editor.Tests
{
    public class UICreationWindowTests
    {
        [UnityTest]
        [Category("YL.Window")]
        public IEnumerator PinnedTargetAndOptionalEventsInWideAndNarrowForms()
        {
            var selection = Selection.objects;
            var active = SceneManager.GetActiveScene();
            bool wasDirty = active.isDirty;
            // 未保存的空场景不允许新建附加场景。仅借用当前测试宿主，临时层级不参与保存。
            var root = new GameObject("ShopWindow", typeof(RectTransform)) { hideFlags = HideFlags.DontSave };
            UICreationWindow window = null;
            try
            {
                Assert.That(root.scene, Is.EqualTo(active));
                var first = AddButton(root, "Buy");
                var group = new GameObject("AdditionalPurchaseConfirmationWithLongName", typeof(RectTransform));
                group.hideFlags = HideFlags.DontSave;
                group.transform.SetParent(root.transform, false);
                var second = AddButton(group, "Confirm");
                AddButton(root, "Cancel");
                AddButton(root, "Close");
                UnityEventTools.AddPersistentListener(second.onClick, second.Select);
                Selection.activeGameObject = root;
                window = UICreationWindow.ShowFor(root);
                window.position = new Rect(40, 40, 560, 560);
                var content = window.rootVisualElement;
                for (int frame = 0; frame < 90 && content.Q<TextField>("creation-name") == null; frame++)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(content.Q<TextField>("creation-name"), Is.Not.Null);
                YLEditorTheme.SetDark(content, true);
                var settings = content.Q<Foldout>("creation-settings");
                var other = content.Q<Foldout>("creation-other");
                var preview = content.Q<Foldout>("creation-preview");
                var create = content.Q<UnityEngine.UIElements.Button>("creation-create");
                var scroll = content.Q<ScrollView>("form-scroll");
                Assert.That(settings, Is.Not.Null);
                Assert.That(settings.value || other.value || preview.value, Is.False);
                Assert.That(content.Q<Label>("creation-highlight"), Is.Null);
                Assert.That(content.Query<Toggle>("creation-include").ToList().Count,
                    Is.EqualTo(UIComponentScanner.Scan(root).Count));

                Assert.That(content.Q<Label>("creation-counts").text, Is.EqualTo("0 个字段 · 0 个事件"));
                yield return YLTestEntry.CaptureSettledWindow(window, "ui-script-initial", preview);
                Assert.That(preview.worldBound.yMax, Is.LessThanOrEqualTo(scroll.contentViewport.worldBound.yMax));
                content.Q<TextField>("creation-name").value = "ShopPanel";
                Selection.activeGameObject = second.gameObject;
                Assert.That(content.Q<ObjectField>("creation-root").value, Is.SameAs(root));
                var buy = content.Q<Foldout>("creation-component");
                Assert.That(buy.text, Is.EqualTo(first.name));
                var confirm = content.Query<Foldout>("creation-component").ToList()[1];
                Assert.That(confirm.text, Is.EqualTo(second.name));
                Assert.That(buy.value || confirm.value, Is.False);
                buy.parent.Q<Toggle>("creation-include").value = true;
                confirm.parent.Q<Toggle>("creation-include").value = true;
                Assert.That(buy.Q<TextField>("creation-field"), Is.Null);
                Assert.That(confirm.Q<TextField>("creation-field"), Is.Null);
                Assert.That(create.enabledSelf, Is.True, content.Q<Label>("creation-issue").text);
                yield return YLTestEntry.CaptureSettledWindow(window, "ui-script-panel-dark", create);
                Assert.That(preview.worldBound.yMax, Is.LessThanOrEqualTo(scroll.contentViewport.worldBound.yMax));
                Assert.That(settings.contentContainer.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Assert.That(confirm.contentContainer.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));

                other.value = true;
                var extra = other.Q<Toggle>("creation-include");
                extra.value = true;
                other.value = false;
                Assert.That(content.Q<Label>("creation-counts").text, Does.Contain("3 个字段"));
                other.value = true;
                Assert.That(extra.value, Is.True);
                extra.value = false;
                other.value = false;
                buy.value = true;
                Assert.That(buy.Q<Toggle>("creation-listener").value, Is.True);
                buy.value = false;
                settings.value = true;
                var scope = content.Q<TextField>("creation-namespace");
                scope.value = "Game.Shop";
                yield return YLTestEntry.CaptureSettledWindow(window, "ui-script-settings", scope);
                settings.value = false;
                confirm.value = true;
                Assert.That(confirm.Q<Toggle>("creation-listener").value, Is.False);
                var field = confirm.Q<TextField>("creation-field");
                field.value = "buyButton";
                Assert.That(create.enabledSelf, Is.False);
                Assert.That(content.Q<Label>("creation-issue").text, Does.Contain("buyButton"));
                field.value = "confirmButton";
                Assert.That(create.enabledSelf, Is.True);
                yield return YLTestEntry.CaptureSettledWindow(window, "ui-script-field", field);
                confirm.value = false;
                Assert.That(content.Q<Label>("creation-highlight"), Is.Null);

                window.position = new Rect(40, 40, 916, 470);
                preview.value = true;
                var source = content.Q<Label>("creation-source");
                var highlight = content.Q<Label>("creation-highlight");
                Assert.That(source.text, Does.Contain("Button confirmButton;").And.Contain("HandleBuyButton")
                    .And.Not.Contain("HandleConfirmButton"), content.Q<Label>("creation-issue").text);
                Assert.That(source.text, Does.Contain("namespace Game.Shop").And.Not.Contain("<color="));
                Assert.That(source.selection.isSelectable, Is.True);
                var path = content.Q<Label>("creation-path");
                var code = content.Q<ScrollView>("creation-code");
                yield return ShowPreview(window, scroll, path, source);
                Assert.That(code.contentViewport.worldBound.height, Is.GreaterThan(100));
                Assert.That(code.contentViewport.worldBound.Overlaps(source.worldBound), Is.True);
                yield return YLTestEntry.CaptureSettledWindow(window, "ui-source-dark", code);
                AssertCode(source, highlight, dark: true);
                CheckCopy(source);
                preview.value = false;
                settings.value = true;
                var bind = content.Q<Toggle>("creation-bind");
                var issue = content.Q<Label>("creation-issue");
                bind.value = false;
                Assert.That(issue.text, Does.Contain("Inspector"));
                Assert.That(create.enabledSelf, Is.True);
                Assert.That(issue.ClassListContains("yl-error"), Is.False);
                settings.value = false;
                Assert.That(issue.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                settings.value = true;
                bind.value = true;
                Assert.That(issue.text, Is.Empty);
                content.Q<Toggle>("creation-attach").value = false;
                Assert.That(issue.text, Is.Empty);
                Assert.That(bind.enabledSelf || bind.value, Is.False);
                Assert.That(content.Q<Label>("creation-action").text, Does.Contain("仅创建文件"));
                scope.value = "Game.Inventory";
                settings.value = false;
                window.position = new Rect(40, 40, 410, 500);
                YLEditorTheme.SetDark(content, false);
                preview.value = true;
                yield return ShowPreview(window, scroll, path, source);
                Assert.That(source.text, Does.Contain("namespace Game.Inventory"));
                AssertCode(source, highlight, dark: false);
                Assert.That(scroll.contentViewport.worldBound.Overlaps(source.worldBound), Is.True);
                Assert.That(scroll.contentViewport.worldBound.Overlaps(path.worldBound), Is.True);
                yield return YLTestEntry.CaptureSettledWindow(window, "ui-script-file-only-light", path);
                Assert.That(code.worldBound.xMax, Is.LessThanOrEqualTo(content.worldBound.xMax));
                Assert.That(code.horizontalScroller.highValue, Is.Positive);
                code.horizontalScroller.value = code.horizontalScroller.highValue;
                yield return null;
                Assert.That(code.scrollOffset.x, Is.Positive);
                Assert.That(scroll.scrollOffset.x, Is.Zero);
                CheckCopy(source, "confirmButton");
                var copy = content.Q<UnityEngine.UIElements.Button>("creation-copy");
                CheckCopyButton(copy, source.text);
                content.Q<TextField>("creation-name").value = "bad name";
                Assert.That(source.text, Is.Empty);
                Assert.That(highlight.text, Is.Empty);
                Assert.That(issue.ClassListContains("yl-error"), Is.True);
                Assert.That(copy.enabledSelf, Is.False);
                Assert.That(create.enabledSelf, Is.False);
                content.Q<TextField>("creation-name").value = "ShopPanel";
                Assert.That(create.enabledSelf, Is.True);
                Assert.That(second.onClick.GetPersistentEventCount(), Is.EqualTo(1));
                Assert.That(root.GetComponent<View>(), Is.Null);
                Assert.That(System.IO.File.Exists(content.Q<Label>("creation-path").text), Is.False);
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = selection;
                UnityEngine.Object.DestroyImmediate(root);
            }
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(active));
            Assert.That(active.isDirty, Is.EqualTo(wasDirty));
        }

        private static IEnumerator ShowPreview(UICreationWindow window, ScrollView scroll, Label path, Label source)
        {
            for (int frame = 0; frame < 90 && !(source.worldBound.height > 100); frame++)
            {
                window.Repaint();
                yield return null;
            }
            Assert.That(source.worldBound.width, Is.Positive);
            yield return null;
            scroll.scrollOffset += Vector2.up * (path.worldBound.yMin - scroll.contentViewport.worldBound.yMin);
            yield return null;
        }

        private static void AssertCode(Label source, Label highlight, bool dark)
        {
            string color = ColorUtility.ToHtmlStringRGB(CSharpCodePalette.ColorFor(CSharpTokenKind.Keyword, dark));
            Assert.That(highlight.text, Does.Contain($"<color=#{color}>").And.Contain("HandleBuyButton"));
            Assert.That(highlight.worldBound.position, Is.EqualTo(source.worldBound.position));
            Assert.That(highlight.worldBound.height, Is.GreaterThan(100));
            float Width(string text) => source.MeasureTextSize(text, 0, VisualElement.MeasureMode.Undefined,
                0, VisualElement.MeasureMode.Undefined).x;
            Assert.That(Width("iiii"), Is.Positive.And.EqualTo(Width("WWWW")).Within(1f), "代码应使用等宽字体。");
            Assert.That(source.text, Does.Contain("\n    public sealed class"));
        }

        private static void CheckCopy(Label source, string fieldName = null)
        {
            using var clipboard = new TestClipboard();
            source.Focus();
            Assert.That(source.focusController.focusedElement, Is.SameAs(source));
            if (fieldName == null)
            {
                source.selection.SelectAll();
            }
            else
            {
                int start = source.text.IndexOf(fieldName, System.StringComparison.Ordinal);
                Assert.That(start, Is.GreaterThanOrEqualTo(0));
                source.selection.SelectRange(start, start + fieldName.Length);
            }
            string expected = fieldName ?? source.text;
            Assert.That(source.selection.cursorIndex, Is.Not.EqualTo(source.selection.selectIndex));
            clipboard.Write(() =>
            {
                using var copy = ExecuteCommandEvent.GetPooled("Copy");
                copy.target = source;
                source.SendEvent(copy);
            }, expected);
            Assert.That(clipboard.ReadText() == expected, Is.True, "复制应只含当前选区的原文，保留缩进且不含高亮标记。");
            source.Blur();
        }

        private static void CheckCopyButton(UnityEngine.UIElements.Button button, string expected)
        {
            using var clipboard = new TestClipboard();
            clipboard.Write(() =>
            {
                using var submit = NavigationSubmitEvent.GetPooled();
                submit.target = button;
                button.SendEvent(submit);
            }, expected);
            Assert.That(clipboard.ReadText() == expected, Is.True, "复制源码应使用当前版本的完整原文。");
        }

        private static Button AddButton(GameObject root, string name)
        {
            var button = new GameObject(name, typeof(RectTransform), typeof(Button)).GetComponent<Button>();
            button.gameObject.hideFlags = HideFlags.DontSave;
            button.transform.SetParent(root.transform, false);
            return button;
        }
    }
}
