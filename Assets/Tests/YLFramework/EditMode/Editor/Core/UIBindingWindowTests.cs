using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Core.Tests;
using YLFramework.Editor.Common;
using YLFramework.Editor.Core;
using YLFramework.Testing.Editor;
using Button = UnityEngine.UI.Button;

namespace YLFramework.Core.Editor.Tests
{
    public sealed class UIBindingWindowTests
    {
        [UnityTest]
        [Category("YL.Window")]
        public IEnumerator PreviewSelectsOnlyLocalReferencesAndKeepsTheOriginalTarget()
        {
            var previous = Selection.objects;
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/YLBindingWindow.prefab");
            UIBindingWindow window = null;
            try
            {
                var prefab = CreatePreviewPrefab(path);
                var root = prefab.transform.Find("背包").gameObject;
                var other = prefab.transform.Find("商店").gameObject;
                var target = root.GetComponent<UIBindingTarget>();
                var unrelated = other.GetComponent<UIBindingTarget>();
                var foreign = other.GetComponentInChildren<Button>();
                var close = root.transform.Find("Close").GetComponent<Button>();
                var first = root.transform.Find("金币商店/Buy").GetComponent<Button>();
                var second = root.transform.Find("限时商店/本周推荐/兑换道具/每周限购/物品详情/Buy").GetComponent<Button>();
                Selection.activeObject = root;
                window = UIBindingWindow.Open(root);
                window.position = new Rect(60, 60, 540, 520);
                var content = window.rootVisualElement;
                for (int frame = 0; frame < 90 && !(content.Q("details-buyButton")?.worldBound.height > 0); frame++)
                {
                    window.Repaint();
                    yield return null;
                }

                var details = content.Q<Foldout>("details-buyButton");
                Assert.That(details.value, Is.False);
                Assert.That(content.Q<Foldout>("binding-scope").value, Is.False);
                Assert.That(content.Q<Label>("summary-closeButton").text, Is.EqualTo("Close"));
                var summary = content.Q<Label>("summary-buyButton");
                Assert.That(summary.text, Is.EqualTo("3 个候选"));
                Assert.That(content.Q<Label>("form-status").text, Does.Contain("写入 1 个字段"));
                var kept = content.Q<Foldout>("binding-kept");
                Assert.That(kept.value, Is.False);
                Assert.That(kept.text, Does.Contain("1"));
                Assert.That(content.Q<Toggle>("bind-closeButton").value, Is.True);
                Assert.That(content.Q<Toggle>("bind-buyButton").value, Is.False);
                YLEditorTheme.SetDark(content, true);
                yield return null;
                Assert.That(details.contentContainer.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Assert.That(summary.worldBound.width, Is.Positive);
                var header = details.Q<Toggle>();
                var hit = content.panel.Pick(summary.worldBound.center);
                Assert.That(hit == header || header.Contains(hit), Is.True, "短值与字段名共用同一个展开入口。");
                yield return YLTestEntry.CaptureSettledWindow(window, "binding-summary-dark", summary);

                var shortcuts = content.Q<Foldout>("collect-shortcuts");
                Assert.That(shortcuts.value, Is.False);
                shortcuts.value = true;
                var all = shortcuts.Q<Toggle>("all-shortcuts");
                all.value = true;
                Assert.That(content.Q<Label>("summary-shortcuts").text, Does.Contain("替换").And.Contain("3"));
                shortcuts.value = false;
                Assert.That(content.Q<Toggle>("bind-shortcuts").value, Is.True);
                shortcuts.value = true;
                Assert.That(all.value, Is.True);
                all.value = false;
                shortcuts.value = false;
                Assert.That(content.Q<Toggle>("bind-shortcuts").value, Is.False);

                details.value = true;
                var picker = content.Q<ObjectField>("pick-buyButton");
                var options = content.Q<DropdownField>("options-buyButton");
                Assert.That(picker, Is.Not.Null);
                Assert.That(picker.value, Is.Null);
                Assert.That(content.Q<Toggle>("bind-closeButton").value, Is.True);
                Assert.That(content.Q<Toggle>("bind-buyButton").value, Is.False);
                Assert.That(options.choices, Has.Some.Contains("金币商店"));
                Assert.That(options.choices, Has.Some.Contains("物品详情"));
                picker.value = first;
                Assert.That(content.Q<Toggle>("bind-buyButton").value, Is.True);
                picker.value = foreign;
                Assert.That(picker.value, Is.Null);
                Assert.That(content.Q<Toggle>("bind-buyButton").value, Is.False);
                Assert.That(content.Q<Label>("form-status").text, Does.Contain("写入 1 个字段"));
                Assert.That(content.Q<Label>("path-buyButton").text, Does.Contain("超出扫描范围"));
                options.index = options.choices.FindIndex(path => path.Contains("物品详情"));
                Assert.That(picker.value, Is.SameAs(second));
                Assert.That(content.Q<Label>("path-buyButton").text, Does.Contain("物品详情/Buy"));
                details.value = false;
                Assert.That(summary.text, Is.EqualTo("Buy"));
                Assert.That(content.Q<Toggle>("bind-buyButton").value, Is.True);
                Assert.That(content.Q<Label>("form-status").text, Does.Contain("写入 2 个字段"));
                details.value = true;
                Assert.That(picker.value, Is.SameAs(second));
                window.position = new Rect(60, 60, 390, 430);
                YLEditorTheme.SetDark(content, false);
                // 等待切换主题时按钮的背景色过渡结束，几何稳定不代表颜色已就绪。
                var refresh = content.Q("binding-refresh");
                var card = content.Q("form-preview");
                for (int frame = 0; frame < 90; frame++)
                {
                    yield return null;
                    if (content.worldBound.width <= 400 &&
                        refresh.resolvedStyle.backgroundColor == card.resolvedStyle.backgroundColor)
                    {
                        break;
                    }
                }
                var scroll = content.Q<ScrollView>("form-scroll");
                scroll.ScrollTo(picker);
                yield return null;
                Assert.That(scroll.contentViewport.worldBound.Overlaps(picker.worldBound), Is.True);
                Assert.That(picker.worldBound.width, Is.GreaterThan(60));
                Assert.That(options.worldBound.xMax, Is.LessThanOrEqualTo(scroll.contentViewport.worldBound.xMax + 1));
                Assert.That(scroll.verticalScroller.highValue, Is.Positive);
                yield return YLTestEntry.CaptureSettledWindow(window, "binding-choice-light-compact", picker);
                Assert.That(target.closeButton, Is.Null);
                SendKey(content, KeyCode.Escape);
                yield return null;
                Assert.That(!window, Is.True);
                Assert.That(target.buyButton, Is.Null);
                Assert.That(target.shortcuts.Single(), Is.SameAs(close));

                window = UIBindingWindow.Open(root, target);
                content = window.rootVisualElement;
                for (int frame = 0; frame < 60 && content.Q("details-buyButton") == null; frame++)
                {
                    yield return null;
                }
                content.Q<Foldout>("details-buyButton").value = true;
                content.Q<ObjectField>("pick-buyButton").value = first;
                content.Q<Foldout>("details-buyButton").value = false;
                Selection.activeObject = other;
                Assert.That(Selection.activeObject, Is.SameAs(other));
                SendKey(content, KeyCode.Return, EventModifiers.Control);
                yield return null;
                Assert.That(!window, Is.True);
                Assert.That(target.closeButton, Is.SameAs(close));
                Assert.That(target.buyButton, Is.SameAs(first));
                Assert.That(unrelated.buyButton, Is.Null);
                Assert.That(target.presentButton, Is.SameAs(second));
                Assert.That(target.shortcuts.Single(), Is.SameAs(close));
                Undo.ClearUndo(target);

                window = UIBindingWindow.Open(other, unrelated);
                content = window.rootVisualElement;
                for (int frame = 0; frame < 60 && content.Q("binding-scope") == null; frame++)
                {
                    yield return null;
                }
                content.Q<Foldout>("binding-scope").value = true;
                var exclude = content.Query<ObjectField>().ToList().Single(field => field.label == "跳过子树");
                exclude.value = foreign.transform;
                var unmatched = content.Q<Foldout>("binding-unmatched");
                Assert.That(unmatched.value, Is.False);
                Assert.That(unmatched.text, Does.Contain("5"));
                unmatched.value = true;
                Assert.That(unmatched.Query<Label>().ToList().Any(label => label.text.Contains("buyButton")), Is.True);
                Assert.That(content.Q<UnityEngine.UIElements.Button>("binding-apply").enabledSelf, Is.False);
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previous;
                if (AssetDatabase.LoadAssetAtPath<GameObject>(path))
                {
                    Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                }
            }
        }

        [UnityTest]
        [Category("YL.Window")]
        public IEnumerator RejectedSubmissionRequiresAnExplicitChoiceBeforeRetry()
        {
            var previous = Selection.objects;
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/YLBindingRetry.prefab");
            UIBindingWindow window = null;
            UIBindingTarget target = null;
            try
            {
                var prefab = CreatePreviewPrefab(path);
                var root = prefab.transform.Find("背包").gameObject;
                target = root.GetComponent<UIBindingTarget>();
                window = UIBindingWindow.Open(root, target);
                var content = window.rootVisualElement;
                for (int frame = 0; frame < 90 && !(content.Q("details-buyButton")?.worldBound.height > 0); frame++)
                {
                    window.Repaint();
                    yield return null;
                }

                var close = content.Q<Toggle>("bind-closeButton");
                Assert.That(close.value, Is.True);
                close.value = false;
                content.Q<Foldout>("details-buyButton").value = true;
                content.Q<ObjectField>("pick-buyButton").value = root.transform.Find("金币商店/Buy").GetComponent<Button>();
                Assert.That(content.Q<Toggle>("bind-buyButton").value, Is.True);

                // 另一处先提交不同的购买按钮。过期提交不能把原本取消的关闭按钮变成下一次提交的目标。
                var current = new UIBindingPreview(target);
                current.Fields.Single(field => field.Name == "closeButton").IsSelected = false;
                var buy = current.Fields.Single(field => field.Name == "buyButton");
                buy.Proposed = new UnityEngine.Object[] { target.presentButton };
                buy.IsSelected = true;
                Assert.That(UIBindingWriter.Apply(current), Is.EqualTo(1));
                SendKey(content, KeyCode.Return, EventModifiers.Control);
                yield return null;
                Assert.That(window, Is.Not.Null);
                close = content.Q<Toggle>("bind-closeButton");
                Assert.That(close.value, Is.False);
                Assert.That(close.enabledInHierarchy, Is.True);
                Assert.That(content.Q<Label>("binding-notice").text, Does.Contain("buyButton").And.Contain("重新勾选"));
                Assert.That(content.Q("binding-apply").enabledInHierarchy, Is.False);
                SendKey(content, KeyCode.Return, EventModifiers.Control);
                yield return null;
                Assert.That(target.closeButton, Is.Null);
                Assert.That(target.buyButton, Is.SameAs(target.presentButton));
                yield return YLTestEntry.CaptureSettledWindow(window, "binding-retry", close);

                close.value = true;
                SendKey(content, KeyCode.Return, EventModifiers.Control);
                yield return null;
                Assert.That(!window, Is.True);
                Assert.That(target.closeButton, Is.SameAs(root.transform.Find("Close").GetComponent<Button>()));
                Assert.That(target.buyButton, Is.SameAs(target.presentButton));
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                if (target)
                {
                    Undo.ClearUndo(target);
                }
                Selection.objects = previous;
                if (AssetDatabase.LoadAssetAtPath<GameObject>(path))
                {
                    Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                }
            }
        }

        [UnityTest]
        [Category("YL.Window")]
        public IEnumerator DuplicateCandidateLabelsSelectTheRequestedObject() => CheckWindow(collidingPaths: true);

        [UnityTest]
        [Category("YL.Window")]
        public IEnumerator InvalidBoundaryKeepsThePreviousExclusionAndManualChoice() => CheckWindow(collidingPaths: false);

        private static IEnumerator CheckWindow(bool collidingPaths)
        {
            var previous = Selection.objects;
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/YLBindingChoices.prefab");
            UIBindingWindow window = null;
            try
            {
                var prefab = CreatePreviewPrefab(path, collidingPaths);
                var root = prefab.transform.Find("背包").gameObject;
                var target = root.GetComponent<UIBindingTarget>();
                window = UIBindingWindow.Open(root, target);
                var content = window.rootVisualElement;
                for (int frame = 0; frame < 90 && !(content.Q("details-buyButton")?.worldBound.height > 0); frame++)
                {
                    window.Repaint();
                    yield return null;
                }

                Button chosen;
                if (collidingPaths)
                {
                    // 两个 Close 中第一个的自动序号与第三个节点的原名完全相同。
                    content.Q<Foldout>("details-buyButton").value = true;
                    var options = content.Q<DropdownField>("options-buyButton");
                    chosen = root.transform.Find("Close [1]").GetComponent<Button>();
                    Assert.That(options.choices.Count, Is.EqualTo(root.GetComponentsInChildren<Button>().Length + 1));
                    options.value = options.choices.Last();
                    Assert.That(content.Q<ObjectField>("pick-buyButton").value, Is.SameAs(chosen));
                    Assert.That(options.choices, Is.Unique);
                }
                else
                {
                    content.Q<Foldout>("binding-scope").value = true;
                    var excluded = content.Query<ObjectField>().ToList().Single(field => field.label == "跳过子树");
                    var close = root.transform.Find("Close");
                    excluded.value = close;
                    Assert.That(content.Q<Toggle>("bind-closeButton").value, Is.False);
                    content.Q<Foldout>("details-buyButton").value = true;
                    chosen = root.transform.Find("金币商店/Buy").GetComponent<Button>();
                    content.Q<ObjectField>("pick-buyButton").value = chosen;
                    excluded.value = prefab.transform.Find("商店");
                    Assert.That(excluded.value, Is.SameAs(close));
                    Assert.That(content.Q<Label>("binding-notice").text, Does.Contain("子节点"));
                    Assert.That(content.Q<Toggle>("bind-closeButton").value, Is.False);
                    Assert.That(content.Q<ObjectField>("pick-buyButton").value, Is.SameAs(chosen));
                }

                var picker = content.Q<ObjectField>("pick-buyButton");
                yield return null;
                content.Q<ScrollView>("form-scroll").ScrollTo(picker);
                yield return YLTestEntry.CaptureSettledWindow(window,
                    collidingPaths ? "binding-distinct-labels" : "binding-rejected-scope", picker);
                SendKey(content, KeyCode.Return, EventModifiers.Control);
                yield return null;
                Assert.That(!window, Is.True);
                Assert.That(target.buyButton, Is.SameAs(chosen));
                Assert.That(target.closeButton, Is.Null);
                Undo.ClearUndo(target);
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Selection.objects = previous;
                if (AssetDatabase.LoadAssetAtPath<GameObject>(path))
                {
                    Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                }
            }
        }

        // 独立窗口宿主可处于未保存的空场景。只在自有预览场景中搭建对象，绑定写入自有 Prefab。
        private static GameObject CreatePreviewPrefab(string path, bool collidingPaths = false)
        {
            var preview = EditorSceneManager.NewPreviewScene();
            try
            {
                var owner = new GameObject("UI", typeof(RectTransform));
                SceneManager.MoveGameObjectToScene(owner, preview);
                var root = UIBindingTests.Child(owner, "背包");
                var other = UIBindingTests.Child(owner, "商店");
                var target = root.AddComponent<UIBindingTarget>();
                other.AddComponent<UIBindingTarget>();
                UIBindingTests.Child(other, "Buy").AddComponent<Button>();
                target.shortcuts.Add(UIBindingTests.Child(root, "Close").AddComponent<Button>());
                var shop = UIBindingTests.Child(root, "金币商店");
                UIBindingTests.Child(shop, "Buy").AddComponent<Button>();
                var details = root;
                foreach (string name in new[] { "限时商店", "本周推荐", "兑换道具", "每周限购", "物品详情" })
                {
                    details = UIBindingTests.Child(details, name);
                }
                target.presentButton = UIBindingTests.Child(details, "Buy").AddComponent<Button>();
                if (collidingPaths)
                {
                    UIBindingTests.Child(root, "Close").AddComponent<Button>();
                    UIBindingTests.Child(root, "Close [1]").AddComponent<Button>();
                }
                var asset = PrefabUtility.SaveAsPrefabAsset(owner, path);
                Assert.That(asset, Is.Not.Null);
                return asset;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        private static void SendKey(VisualElement content, KeyCode key, EventModifiers modifiers = EventModifiers.None)
        {
            var target = content.Q<Toggle>("bind-closeButton");
            if (!target.enabledInHierarchy)
            {
                target = content.Q<Toggle>("bind-buyButton");
            }
            Assert.That(target.enabledInHierarchy, Is.True);
            target.Focus();
            using var evt = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = key, modifiers = modifiers });
            evt.target = target;
            target.SendEvent(evt);
            Assert.That(evt.isPropagationStopped, Is.True, $"窗口应处理 {key} 事件。");
        }
    }
}
