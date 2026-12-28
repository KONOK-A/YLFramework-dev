using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Buff;
using YLFramework.Editor.Buff;
using YLFramework.Editor.Skill;
using YLFramework.Skill;
using Object = UnityEngine.Object;
using SkillWindow = YLFramework.Editor.Skill.ConfigsWindow;

namespace YLFramework.Tests.Extensions.Domain
{
    [Category("YL.Module.Domain")]
    public sealed class SkillWindowTests
    {
        [UnityTest]
        public IEnumerator CompactSkillDetailsKeepTheNameAndOneMoreUsableFieldRow()
        {
            var table = ScriptableObject.CreateInstance<SkillsConfig>();
            var owner = Add(table, 1, "疾行");
            var window = ScriptableObject.CreateInstance<SkillWindow>();
            try
            {
                window.SetCurrentConfigs(table);
                window.ShowUtility();
                window.position = new Rect(new Vector2(80, 80), window.minSize);
                window.SetSelection(1);
                var root = window.rootVisualElement;
                var back = root.Q<Button>("gameplay-list-tab");
                var details = root.Q<ScrollView>("gameplay-details");
                for (int frame = 0; frame < 60 && !(back.worldBound.width > 0 && details.worldBound.width > 280); frame++)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(back.worldBound.width, Is.GreaterThan(10));
                var arrow = back.Q(className: "yl-icon-arrow-left");
                Assert.That(arrow.worldBound.width, Is.Positive);
                Assert.That(back.worldBound.Contains(arrow.worldBound.center), Is.True);
                Assert.That(arrow.pickingMode, Is.EqualTo(PickingMode.Ignore));
                var title = root.Q<Label>("gameplay-name");
                Assert.That(title.text, Does.Contain(owner.skillName));
                Assert.That(title.worldBound.width, Is.GreaterThan(20));
                Assert.That(title.worldBound.Overlaps(back.worldBound), Is.False);
                Assert.That(details.worldBound.height, Is.GreaterThanOrEqualTo(124),
                    "300×240 下详情应至少多出一个字段行的高度。");
                Assert.That(root.Q<TextField>("domain-skillName").value, Is.EqualTo(owner.skillName));
            }
            finally
            {
                window.Close();
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator SearchAndRenameKeepTheSelectedObjectAndReleaseItWhenChangingTables()
        {
            var original = ScriptableObject.CreateInstance<SkillsConfig>();
            var other = ScriptableObject.CreateInstance<SkillsConfig>();
            var first = Add(original, 101, "火球");
            var second = Add(original, 102, "治疗");
            var sameId = Add(other, 101, "术法");
            var window = ScriptableObject.CreateInstance<SkillWindow>();
            try
            {
                window.SetCurrentConfigs(original);
                window.SetSelection(first.id);
                window.ShowUtility();
                window.position = new Rect(80, 80, 780, 520);
                yield return null;
                var root = window.rootVisualElement;
                var search = root.Q<ToolbarSearchField>("gameplay-search");
                var list = root.Q<ListView>("gameplay-entries");
                Assert.That(list.selectedItem, Is.EqualTo(0));
                list.SetSelection(new[] { 0, 1 });
                Assert.That(root.Q("domain-skillName"), Is.Null);
                search.value = "火";
                Assert.That(list.itemsSource.Cast<int>(), Is.EqualTo(new[] { 0 }));
                var name = root.Q<TextField>("domain-skillName");
                Assert.That(name.value, Is.EqualTo(first.skillName));
                name.Focus();
                name.value = "火焰";
                Assert.That(search.value, Is.EqualTo("火"));
                name.value = "冰锥";
                Assert.That(first.skillName, Is.EqualTo("冰锥"));
                Assert.That(search.value, Is.Empty);
                Assert.That(list.selectedIndices, Is.EqualTo(new[] { 0 }));
                Assert.That(root.Q("domain-skillName"), Is.SameAs(name));

                window.SetSelection(first.id);
                search.value = "冰";
                name = root.Q<TextField>("domain-skillName");
                name.Focus();
                name.value = "雷";
                Assert.That(root.Q("domain-skillName"), Is.SameAs(name));
                Assert.That(search.value, Is.Empty);
                name.value = "雷击";
                Assert.That(first.skillName, Is.EqualTo("雷击"));
                Assert.That(second.skillName, Is.EqualTo("治疗"));
                window.SetCurrentConfigs(other);
                window.SetSelection(sameId.id);
                name.value = "失效输入";
                Assert.That(first.skillName, Is.EqualTo("雷击"));
                Assert.That(root.Q<TextField>("domain-skillName").value, Is.EqualTo("术法"));
                Assert.That(sameId.skillName, Is.EqualTo("术法"));
                window.SetCurrentConfigs(original);
                Assert.That(root.Q<TextField>("domain-skillName").value, Is.EqualTo("雷击"));
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(first);
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
                Object.DestroyImmediate(sameId);
                Object.DestroyImmediate(original);
                Object.DestroyImmediate(other);
            }
        }

        [UnityTest]
        public IEnumerator ExternalRenameSurvivesLateTypingAndRefreshesWhenLeavingDetails()
        {
            var table = ScriptableObject.CreateInstance<SkillsConfig>();
            var skill = Add(table, 101, "风刃");
            var window = ScriptableObject.CreateInstance<SkillWindow>();
            try
            {
                window.SetCurrentConfigs(table);
                window.SetSelection(skill.id);
                window.ShowUtility();
                window.position = new Rect(80, 80, 780, 520);
                window.Focus();
                yield return null;
                var root = window.rootVisualElement;
                var name = root.Q<TextField>("domain-skillName");
                name.Focus();
                name.value = "风刃术";
                Assert.That(skill.skillName, Is.EqualTo("风刃术"));
                skill.skillName = "外部改名";
                EditorUtility.SetDirty(skill);
                name.value = "风刃术二";
                Assert.That(skill.skillName, Is.EqualTo("外部改名"), "旧文本的下一次键入不能覆盖外部修改。");

                skill.skillName = "外部再次改名";
                EditorUtility.SetDirty(skill);
                // 跨过一次聚焦中的轮询，再把焦点移到同一窗口的列表。
                double until = EditorApplication.timeSinceStartup + 0.7;
                while (EditorApplication.timeSinceStartup < until)
                {
                    window.Repaint();
                    yield return null;
                }
                root.Q<ListView>("gameplay-entries").Focus();
                double deadline = EditorApplication.timeSinceStartup + 5;
                while (root.Q<TextField>("domain-skillName")?.value != skill.skillName &&
                    EditorApplication.timeSinceStartup < deadline)
                {
                    window.Repaint();
                    yield return null;
                }
                var current = root.Q<TextField>("domain-skillName");
                Assert.That(current.value, Is.EqualTo("外部再次改名"));
                current.value += "！";
                Assert.That(skill.skillName, Is.EqualTo("外部再次改名！"));
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(skill);
                Object.DestroyImmediate(skill);
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator DuplicateIdsRequireAnExplicitRowAndCannotBeChosenAsLinks()
        {
            var table = ScriptableObject.CreateInstance<SkillsConfig>();
            var owner = Add(table, 1, "起手");
            var one = Add(table, 7, "冲刺");
            var two = Add(table, 7, "突进");
            table.skills.Insert(1, null);
            var window = ScriptableObject.CreateInstance<SkillWindow>();
            try
            {
                window.SetCurrentConfigs(table);
                window.ShowUtility();
                window.position = new Rect(80, 80, 760, 520);
                yield return null;
                window.SetSelection(7);
                var root = window.rootVisualElement;
                var list = root.Q<ListView>("gameplay-entries");
                Assert.That(list.selectedIndex, Is.EqualTo(-1));
                Assert.That(list.itemsSource.Cast<int>(), Is.EqualTo(new[] { 0, 2, 3 }));
                Assert.That(root.Q("domain-skillName"), Is.Null);
                list.selectedIndex = 2;
                Assert.That(root.Q<TextField>("domain-skillName").value, Is.EqualTo(two.skillName));
                Assert.That(CustomSkillConfigDataSkillGui.ApplyChoice(table, owner, one, -1, null), Is.False);
                Assert.That(CustomSkillConfigDataSkillGui.ApplyChoice(table, owner, two, -1, null), Is.False);
                Assert.That(owner.simultaneousSkillIds, Is.Empty);
                two.id = 8;
                Assert.That(CustomSkillConfigDataSkillGui.ApplyChoice(table, owner, two, -1, null), Is.True);
                Assert.That(owner.simultaneousSkillIds, Is.EqualTo(new[] { 8 }));
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(owner);
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(one);
                Object.DestroyImmediate(two);
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator BuffWindowRestoresTheVisibleSelectionAfterFilteringAndReopeningTheTable()
        {
            var table = ScriptableObject.CreateInstance<BuffsConfig>();
            var other = ScriptableObject.CreateInstance<BuffsConfig>();
            var buff = ScriptableObject.CreateInstance<BuffConfigData>();
            buff.id = 303;
            buff.buffName = "荆棘";
            buff.parent = table;
            table.buffs.Add(buff);
            var window = ScriptableObject.CreateInstance<BuffConfigsWindow>();
            try
            {
                window.SetCurrentConfigs(table);
                window.ShowUtility();
                window.position = new Rect(80, 80, 780, 520);
                yield return null;
                window.SetSelection(buff.id);
                var root = window.rootVisualElement;
                var search = root.Q<ToolbarSearchField>("gameplay-search");
                Assert.That(root.Q("buff-effects"), Is.Not.Null);
                search.value = "404";
                Assert.That(root.Q("buff-effects"), Is.Null);
                Assert.That(root.Q("gameplay-list-empty"), Is.Not.Null);
                search.value = "303";
                Assert.That(root.Q<TextField>("domain-buffName").value, Is.EqualTo("荆棘"));
                window.SetCurrentConfigs(other);
                Assert.That(root.Q("buff-effects"), Is.Null);
                window.SetCurrentConfigs(table);
                Assert.That(root.Q<ToolbarSearchField>("gameplay-search").value, Is.EqualTo("303"));
                Assert.That(root.Q<TextField>("domain-buffName").value, Is.EqualTo("荆棘"));
                Assert.That(root.Query<VisualElement>("buff-effects").ToList(), Has.Count.EqualTo(1));
            }
            finally
            {
                window.Close();
                Object.DestroyImmediate(buff);
                Object.DestroyImmediate(table);
                Object.DestroyImmediate(other);
            }
        }

        [UnityTest]
        public IEnumerator SkillLinkMenuFiltersBothAddAndReplacementByNameOrId()
        {
            var table = ScriptableObject.CreateInstance<SkillsConfig>();
            var owner = Add(table, 101, "拍击");
            var first = Add(table, 102, "追击");
            var second = Add(table, 103, "加速");
            var window = ScriptableObject.CreateInstance<SkillWindow>();
            try
            {
                window.SetCurrentConfigs(table);
                window.SetSelection(owner.id);
                window.ShowUtility();
                window.position = new Rect(80, 80, 930, 620);
                window.Focus();
                var root = window.rootVisualElement;
                yield return null;
                var links = root.Q<Foldout>("skill-links");
                Assert.That(links.value, Is.False);
                Assert.That(links.contentContainer.childCount, Is.Zero);
                foreach (int id in new[] { 102, 103 })
                {
                    var name = id == 102 ? "skill-link-add" : "skill-link-choice";
                    yield return WaitFor(() => root.Q<Button>(name)?.worldBound.height > 0, "关联按钮挂载");
                    var button = root.Q<Button>(name);
                    root.Q<ScrollView>("gameplay-details").ScrollTo(button);
                    yield return WaitFor(() => CanPick(button), "关联按钮可点击");
                    if (id == 102)
                    {
                        var heading = links.Q<Toggle>().worldBound;
                        Assert.That(button.worldBound.center.y, Is.EqualTo(heading.center.y).Within(2));
                        Assert.That(button.worldBound.xMin, Is.GreaterThanOrEqualTo(heading.xMax - 1));
                    }
                    bool expanded = links.value;
                    foreach (var type in new[] { EventType.MouseDown, EventType.MouseUp })
                    {
                        window.SendEvent(new Event { type = type, button = 0, clickCount = 1, mousePosition = button.worldBound.center });
                    }

                    var panel = root.panel.visualTree;
                    yield return WaitFor(() => HasFocus(panel.Q<ToolbarSearchField>("skill-link-search")), "菜单搜索框获得焦点");
                    Assert.That(links.value, Is.EqualTo(expanded), "操作按钮不应切换折叠状态。");
                    Assert.That(panel.Query<ToolbarSearchField>("skill-link-search").ToList(), Has.Count.EqualTo(1));
                    var search = panel.Q<ToolbarSearchField>("skill-link-search");
                    var menu = panel.Q("workbench-menu");
                    search.value = "拍击";
                    yield return WaitFor(() => menu.Q("workbench-menu-empty").worldBound.height > 0, "无匹配提示可见");
                    Assert.That(menu.Q("workbench-menu-empty").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));

                    search.value = id == 102 ? "追击" : id.ToString();
                    yield return WaitFor(() => HasFocus(search) && CanPick(menu.Q(className: "yl-menu-first-match")),
                        "有效候选已布局，焦点仍在搜索框");
                    var match = menu.Q(className: "yl-menu-first-match");
                    Assert.That(match.Q<Label>(className: "yl-workbench-menu-caption").text, Does.Contain(id.ToString()));
                    window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
                    yield return WaitFor(() => menu.panel == null && owner.simultaneousSkillIds.Contains(id),
                        "菜单关闭并提交当前候选");
                    Assert.That(owner.simultaneousSkillIds, Is.EqualTo(new[] { id }));
                    yield return WaitFor(() => links.Q<Button>("skill-link-choice") is Button active &&
                        GameplayWindowTests.FocusedLeaf(root) == active, "键盘提交后应能直接操作刚添加或替换的关联");
                    yield return WaitForVersionCheck(root);
                    Assert.That(root.Q<Foldout>("skill-links"), Is.SameAs(links));
                    Assert.That(links.value, Is.True, "关联提交后不应因刷新而收起原列表。");
                    var choice = links.Q<Button>("skill-link-choice");
                    Assert.That(choice.tooltip, Does.Contain($"ID {id}"));
                    Assert.That(choice.resolvedStyle.unityTextOverflowPosition, Is.EqualTo(TextOverflowPosition.Middle));
                    Assert.That(choice.ClassListContains("yl-warning"), Is.False);
                }
                var update = typeof(SkillWindow).GetMethod("OnProjectChange", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(update, Is.Not.Null);
                table.skills.Remove(second);
                update.Invoke(window, null);
                yield return WaitFor(() => links.Q<Button>("skill-link-choice")?.ClassListContains("yl-warning") == true,
                    "目标移除后原地显示失效引用");
                Assert.That(owner.simultaneousSkillIds, Is.EqualTo(new[] { 103 }));
                table.skills.Add(second);
                update.Invoke(window, null);
                yield return WaitFor(() => links.Q<Button>("skill-link-choice")?.tooltip.Contains(second.skillName) == true,
                    "目标恢复后原地显示技能名");
                Assert.That(root.Q<Foldout>("skill-links"), Is.SameAs(links));

                owner.skillName = "外部改名";
                EditorUtility.SetDirty(owner);
                yield return WaitForVersionCheck(root);
                Assert.That(root.Q<TextField>("domain-skillName").value, Is.EqualTo("外部改名"));

                // 焦点、筛选布局和菜单关闭后提交分别由面板调度。批处理帧数不能代表面板更新次数。
                IEnumerator WaitFor(System.Func<bool> ready, string step)
                {
                    double deadline = EditorApplication.timeSinceStartup + 5;
                    while (!ready() && EditorApplication.timeSinceStartup < deadline)
                    {
                        window.Repaint();
                        yield return null;
                    }
                    Assert.That(ready(), Is.True, step);
                }

                static bool HasFocus(VisualElement element)
                {
                    var focused = element?.focusController?.focusedElement as VisualElement;
                    return focused != null && (focused == element || element.Contains(focused));
                }

                static bool CanPick(VisualElement element)
                {
                    var hit = element?.panel?.Pick(element.worldBound.center);
                    return hit != null && (hit == element || element.Contains(hit));
                }
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(owner);
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator SavedSkillRebindingKeepsThePendingIdAndOpenSection()
        {
            var table = ScriptableObject.CreateInstance<SkillsConfig>();
            var owner = Add(table, 101, "起手");
            var first = Add(table, 102, "追击");
            var second = Add(table, 103, "加速");
            owner.simultaneousSkillIds.Add(first.id);
            var window = ScriptableObject.CreateInstance<SkillWindow>();
            var path = AssetDatabase.GenerateUniqueAssetPath("Assets/YLLinkSkill.asset");
            try
            {
                AssetDatabase.CreateAsset(owner, path);
                window.SetCurrentConfigs(table);
                window.SetSelection(owner.id);
                foreach (var step in CheckSavedRebinding(window, owner, "skill-links", "skill-link-choice",
                    nameof(owner.simultaneousSkillIds), item => item.intValue = second.id))
                {
                    yield return step;
                }
                Assert.That(owner.simultaneousSkillIds, Is.EqualTo(new[] { 103 }));
                Assert.That(owner.id, Is.EqualTo(101));
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(owner);
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
                Object.DestroyImmediate(table);
                if (AssetDatabase.LoadMainAssetAtPath(path) == owner)
                {
                    AssetDatabase.DeleteAsset(path);
                }
            }
        }

        [UnityTest]
        public IEnumerator SavedEffectRebindingKeepsThePendingBuffIdAndOpenSection()
        {
            var table = ScriptableObject.CreateInstance<BuffsConfig>();
            var owner = ScriptableObject.CreateInstance<BuffConfigData>();
            var first = ScriptableObject.CreateInstance<EffectData>();
            var second = ScriptableObject.CreateInstance<EffectData>();
            var window = ScriptableObject.CreateInstance<BuffConfigsWindow>();
            var path = AssetDatabase.GenerateUniqueAssetPath("Assets/YLLinkBuff.asset");
            try
            {
                owner.id = 101;
                owner.parent = table;
                table.buffs.Add(owner);
                AssetDatabase.CreateAsset(owner, path);
                first.id = 102;
                second.id = 103;
                AssetDatabase.AddObjectToAsset(first, owner);
                AssetDatabase.AddObjectToAsset(second, owner);
                owner.effects.Add(first);
                EditorUtility.SetDirty(owner);
                AssetDatabase.SaveAssetIfDirty(owner);
                window.SetCurrentConfigs(table);
                window.SetSelection(owner.id);
                foreach (var step in CheckSavedRebinding(window, owner, "buff-effects", "buff-effect-choice",
                    nameof(owner.effects), item => item.objectReferenceValue = second))
                {
                    yield return step;
                }
                Assert.That(owner.effects, Is.EqualTo(new[] { second }));
                Assert.That(owner.id, Is.EqualTo(101));
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(owner);
                Object.DestroyImmediate(table);
                if (AssetDatabase.LoadMainAssetAtPath(path) == owner)
                {
                    AssetDatabase.DeleteAsset(path);
                }
            }
        }

        private static IEnumerable CheckSavedRebinding(EditorWindow window, ScriptableObject owner, string sectionName,
            string choiceName, string fieldName, System.Action<SerializedProperty> edit)
        {
            window.ShowUtility();
            window.position = new Rect(80, 80, 960, 660);
            window.Focus();
            yield return null;
            var root = window.rootVisualElement;
            var section = root.Q<Foldout>(sectionName);
            section.value = true;
            double deadline = EditorApplication.timeSinceStartup + 2;
            while (section.Q<Button>(choiceName)?.worldBound.width is not > 0 && EditorApplication.timeSinceStartup < deadline)
            {
                window.Repaint();
                yield return null;
            }
            Assert.That(section.Q<Button>(choiceName)?.text, Does.Contain("ID 102"));
            var id = root.Q<IntegerField>("domain-id");
            id.Focus();
            id.SelectAll();
            try
            {
                window.SendEvent(new Event { type = EventType.KeyDown, character = '8' });
                window.SendEvent(new Event { type = EventType.KeyUp, character = '8' });
                Assert.That(id.text, Is.EqualTo("8"));
                Assert.That(id.value, Is.EqualTo(101));

                using var source = new SerializedObject(owner);
                using var array = source.FindProperty(fieldName);
                using var item = array.GetArrayElementAtIndex(0);
                edit(item);
                Assert.That(source.ApplyModifiedProperties(), Is.True);
                AssetDatabase.SaveAssetIfDirty(owner);
                Assert.That(EditorUtility.IsDirty(owner), Is.False);
                var update = window.GetType().GetMethod("OnProjectChange", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(update, Is.Not.Null);
                update.Invoke(window, null);
                deadline = EditorApplication.timeSinceStartup + 2;
                while (section.Q<Button>(choiceName)?.text.Contains("ID 103") != true &&
                    EditorApplication.timeSinceStartup < deadline)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(root.Q<Foldout>(sectionName), Is.SameAs(section));
                Assert.That(section.value, Is.True);
                Assert.That(root.Q<IntegerField>("domain-id"), Is.SameAs(id));
                Assert.That(id.text, Is.EqualTo("8"));
                Assert.That(id.value, Is.EqualTo(101));
                Assert.That(section.Q<Button>(choiceName)?.text, Does.Contain("ID 103"));
            }
            finally
            {
                // 即使断言失败也取消草稿，避免下一窗口聚焦时触发延迟 ID 提交。
                window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Escape });
                window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Escape });
            }
        }

        [UnityTest]
        public IEnumerator RemovingBuffLinkKeepsItsDetailsAndDetectsSubsequentExternalChanges()
        {
            var table = ScriptableObject.CreateInstance<BuffsConfig>();
            var buff = ScriptableObject.CreateInstance<BuffConfigData>();
            var window = ScriptableObject.CreateInstance<BuffConfigsWindow>();
            try
            {
                buff.id = 303;
                buff.buffName = "荆棘";
                buff.parent = table;
                buff.effects.Add(null);
                table.buffs.Add(buff);
                window.SetCurrentConfigs(table);
                window.ShowUtility();
                window.position = new Rect(80, 80, 930, 620);
                window.SetSelection(buff.id);
                var root = window.rootVisualElement;
                var links = root.Q<Foldout>("buff-effects");
                Button remove = null;
                for (int frame = 0; frame < 60 && !(remove?.worldBound.height > 0); frame++)
                {
                    yield return null;
                    remove = links.Q<Button>("buff-effect-remove");
                }
                Assert.That(remove, Is.Not.Null);
                var choice = links.Q<Button>("buff-effect-choice");
                Assert.That(choice.ClassListContains("yl-warning"), Is.True);
                Assert.That(choice.enabledInHierarchy, Is.True);
                Assert.That(links.Q<Button>("buff-effect-open").enabledInHierarchy, Is.False);
                Assert.That(remove.tooltip, Does.Contain("保留效果资产"));
                root.Q<ScrollView>("gameplay-details").ScrollTo(remove);
                yield return null;
                foreach (var type in new[] { EventType.MouseDown, EventType.MouseUp })
                {
                    window.SendEvent(new Event { type = type, button = 0, clickCount = 1, mousePosition = remove.worldBound.center });
                }
                Assert.That(buff.effects, Is.Empty);
                Assert.That(links.contentContainer.childCount, Is.Zero);
                Assert.That(links.Query<Button>("buff-effect-add").ToList(), Has.Count.EqualTo(1));
                Assert.That(links.Query<Button>().ToList().Count(button => button.text == "打开效果配置"), Is.EqualTo(1));
                yield return WaitForVersionCheck(root);
                Assert.That(root.Q<Foldout>("buff-effects"), Is.SameAs(links));
                buff.buffName = "外部改名";
                EditorUtility.SetDirty(buff);
                yield return WaitForVersionCheck(root);
                Assert.That(root.Q<TextField>("domain-buffName").value, Is.EqualTo("外部改名"));
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(buff);
                Object.DestroyImmediate(buff);
                Object.DestroyImmediate(table);
            }
        }

        private static IEnumerator WaitForVersionCheck(VisualElement root)
        {
            // 明确离开详情，避免编辑保护掩盖下一次 500 ms 的真实变更检查。
            var list = root.Q<ListView>("gameplay-entries");
            list.Focus();
            bool reached = false;
            list.schedule.Execute(() => reached = true).StartingIn(650);
            double deadline = EditorApplication.timeSinceStartup + 6;
            while (!reached && EditorApplication.timeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.That(reached, Is.True, "未到达列表调度检查时间。");
        }

        private static SkillConfigData Add(SkillsConfig owner, int id, string title)
        {
            var data = ScriptableObject.CreateInstance<SkillConfigData>();
            data.parent = owner;
            data.id = id;
            data.skillName = title;
            owner.skills.Add(data);
            return data;
        }
    }
}
