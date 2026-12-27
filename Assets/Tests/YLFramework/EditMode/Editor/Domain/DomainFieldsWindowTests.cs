using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Attributes;
using YLFramework.Buff;
using YLFramework.Editor.Domain;
using YLFramework.Mission;
using YLFramework.Skill;
using YLFramework.Tests.Extensions.Shared;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Extensions.Domain
{
    public sealed class DomainFieldsWindowTests
    {
        private sealed class ExtraSkill : SkillConfigData
        {
            [Increment] public int amount = 1;
            public int extra = 12;
            public Vector2 direction = Vector2.right;
            [DeferredDrawer] public int custom = 7;
            [HideInInspector] public int hidden;
        }

        private sealed class DeferredDrawerAttribute : UnityEngine.PropertyAttribute
        {
        }

        [CustomPropertyDrawer(typeof(DeferredDrawerAttribute))]
        public sealed class DeferredIntDrawer : PropertyDrawer
        {
            public override VisualElement CreatePropertyGUI(SerializedProperty property) =>
                new IntegerField(property.displayName) { name = "deferred-int", bindingPath = property.propertyPath };
        }

        private sealed class IncrementAttribute : CustomPropertyGui
        {
            internal static bool Requested;

            public IncrementAttribute() : base(true)
            {
            }

            public override void OnPropertyGui(SerializedProperty property)
            {
                GUILayout.Label(property.displayName);
                if (Requested && Event.current.type == EventType.Repaint)
                {
                    Requested = false;
                    property.intValue++;
                    GUI.changed = true;
                }
            }
        }

        [UnityTest]
        public IEnumerator NumericInputsStayCompactWithoutShorteningTheName()
        {
            var table = ScriptableObject.CreateInstance<SkillsConfig>();
            var skill = ScriptableObject.CreateInstance<SkillConfigData>();
            var window = ScriptableObject.CreateInstance<global::YLFramework.Editor.Skill.ConfigsWindow>();
            try
            {
                skill.parent = table;
                skill.skillName = "长距离冲刺";
                skill.id = int.MaxValue;
                skill.cooldownSeconds = 12.5f;
                table.skills.Add(skill);
                window.SetCurrentConfigs(table);
                window.ShowUtility();
                window.position = new Rect(80, 80, 960, 620);
                window.SetSelection(skill.id);
                var root = window.rootVisualElement;
                var name = root.Q<TextField>("domain-skillName").Q(className: "unity-base-field__input");
                var id = root.Q<IntegerField>("domain-id");
                var duration = root.Q<FloatField>("domain-cooldownSeconds");
                for (int frame = 0; frame < 60 && !(duration.worldBound.width > 0); frame++)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(id.value, Is.EqualTo(int.MaxValue));
                Assert.That(duration.value, Is.EqualTo(12.5f));
                Assert.That(name.worldBound.width, Is.GreaterThan(220));
                foreach (var field in new VisualElement[] { id, duration })
                {
                    var input = field.Q(className: "unity-base-field__input");
                    Assert.That(input.worldBound.xMin, Is.EqualTo(name.worldBound.xMin).Within(1));
                    Assert.That(input.worldBound.width, Is.InRange(80f, 121f));
                }
            }
            finally
            {
                window.Close();
                Object.DestroyImmediate(skill);
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator ToolkitEditsAndExternalDrawerUseOnlyTheCurrentSelection()
        {
            var data = ScriptableObject.CreateInstance<ExtraSkill>();
            var window = ScriptableObject.CreateInstance<E0ReorderableTestWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(80, 80, 580, 530);
                var panel = window.rootVisualElement;
                var changes = new List<(string Field, bool Reload)>();
                using var fields = new DomainFields(data, (name, reload) => changes.Add((name, reload)));
                var section = fields.AddSection(panel, "基础信息", "skillName", "parent", "m_Script");
                fields.AddSpecial(section, "amount", (_, _) => Assert.Fail("外部特性应优先于内置绘制。"));
                fields.AddField(section, "amount");
                fields.AddField(section, "hidden");
                Assert.That(panel.Q("domain-parent").enabledSelf, Is.False);
                Assert.That(panel.Q("domain-m_Script").enabledSelf, Is.False);
                Assert.That(panel.Q("domain-hidden"), Is.Null);
                Assert.That(panel.Query<IMGUIContainer>("domain-amount").ToList(), Has.Count.EqualTo(1));
                Assert.That(changes, Is.Empty);
                var nameField = panel.Q<TextField>("domain-skillName");
                nameField.value = "风刃";
                Assert.That(data.skillName, Is.EqualTo("风刃"));

                IncrementAttribute.Requested = true;
                for (int frame = 0; frame < 40 && IncrementAttribute.Requested; frame++)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(data.amount, Is.EqualTo(2));
                Assert.That(changes, Is.EqualTo(new[] { ("skillName", false), ("amount", true) }));

                fields.Dispose();
                nameField.value = "过期写入";
                Assert.That(data.skillName, Is.EqualTo("风刃"));
                Assert.That(changes, Has.Count.EqualTo(2));
            }
            finally
            {
                IncrementAttribute.Requested = false;
                window.Close();
                Object.DestroyImmediate(data);
            }
        }

        [UnityTest]
        public IEnumerator OnlyLocalPropertyEditsRestoreMissingParent()
        {
            var owner = ScriptableObject.CreateInstance<SkillsConfig>();
            var data = ScriptableObject.CreateInstance<ExtraSkill>();
            owner.skills.Add(data);
            var window = ScriptableObject.CreateInstance<E0ReorderableTestWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(80, 80, 580, 380);
                int changes = 0;
                using var fields = new DomainFields(data, (_, _) => changes++, owner);
                var panel = window.rootVisualElement;
                fields.AddField(panel, "extra");
                fields.AddField(panel, "custom");
                yield return null;
                var field = panel.Q("domain-extra").Q<IntegerField>();
                Assert.That(field.value, Is.EqualTo(12));
                field.Focus();
                yield return null;
                field.Blur();
                yield return null;
                Assert.That(changes, Is.Zero);
                Assert.That(data.parent, Is.Null);

                using (var other = new SerializedObject(data))
                {
                    using var extra = other.FindProperty("extra");
                    extra.intValue = 20;
                    Assert.That(other.ApplyModifiedProperties(), Is.True);
                }
                // 2022.3 的 UI Toolkit 按时间节流绑定。批处理下 60 帧可能还不到一次检查间隔。
                double deadline = EditorApplication.timeSinceStartup + 5;
                while (field.value != 20 && EditorApplication.timeSinceStartup < deadline)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(field.value, Is.EqualTo(20));
                Assert.That(changes, Is.Zero);
                Assert.That(data.parent, Is.Null);

                field.Focus();
                yield return null;
                field.value = 35;
                yield return null;
                Assert.That(data.extra, Is.EqualTo(35));
                Assert.That(changes, Is.EqualTo(1));
                Assert.That(data.parent, Is.SameAs(owner));

                var custom = panel.Q<IntegerField>("deferred-int");
                Assert.That(custom, Is.Not.Null);
                custom.Focus();
                yield return null;
                custom.value = 42;
                field.Focus();
                Assert.That(data.custom, Is.EqualTo(42));
                Assert.That(changes, Is.EqualTo(2), "离开自定义字段应完成真实修改的通知。");
                yield return null;
                Assert.That(changes, Is.EqualTo(2), "下一帧的绑定通知不能重复执行。");
            }
            finally
            {
                window.Close();
                Object.DestroyImmediate(data);
                Object.DestroyImmediate(owner);
            }
        }

        [UnityTest]
        public IEnumerator RemovedEntryRejectsBoundChangesBeforeTheyReachTheObject()
        {
            var owner = ScriptableObject.CreateInstance<SkillsConfig>();
            var data = ScriptableObject.CreateInstance<ExtraSkill>();
            data.parent = owner;
            owner.skills.Add(data);
            var window = ScriptableObject.CreateInstance<E0ReorderableTestWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(80, 80, 580, 380);
                int changes = 0;
                using var fields = new DomainFields(data, (_, _) => changes++, owner);
                var panel = window.rootVisualElement;
                fields.AddField(panel, "extra");
                fields.AddField(panel, "custom");
                fields.AddField(panel, "direction");
                yield return null;
                var field = panel.Q("domain-extra").Q<IntegerField>();
                var custom = panel.Q<IntegerField>("deferred-int");
                var direction = panel.Q("domain-direction").Q<Vector2Field>();
                Assert.That(direction.value, Is.EqualTo(Vector2.right));
                field.Focus();
                yield return null;
                int version = EditorUtility.GetDirtyCount(data);
                bool lostFocus = false;
                field.RegisterCallback<FocusOutEvent>(_ => lostFocus = true);
                Assert.That(owner.skills.Remove(data), Is.True);
                field.value = 35;
                custom.Focus();
                custom.value = 42;
                direction.value = Vector2.up;
                yield return null;
                Assert.That(lostFocus, Is.True);
                Assert.That(data.extra, Is.EqualTo(12));
                Assert.That(data.custom, Is.EqualTo(7));
                Assert.That(data.direction, Is.EqualTo(Vector2.right));
                Assert.That(EditorUtility.GetDirtyCount(data), Is.EqualTo(version));
                Assert.That(changes, Is.Zero);
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(data);
                Object.DestroyImmediate(data);
                Object.DestroyImmediate(owner);
            }
        }

        [TestCase(typeof(SkillsConfig), typeof(SkillConfigData), typeof(SkillBase),
            "skills", "skillName", "skillClassFullName", "skillClassGuid")]
        [TestCase(typeof(BuffsConfig), typeof(BuffConfigData), typeof(BuffBase),
            "buffs", "buffName", "buffClassFullName", "buffClassGuid")]
        [TestCase(typeof(MissionsConfig), typeof(MissionConfigData), typeof(MissionBase),
            "missions", "missionName", "missionTypeClassFullName", "missionTypeGuid")]
        public void RemovedEntryRejectsPendingFieldsAndScriptBindingEvenWithItsOriginalParent(
            Type rootType, Type dataType, Type baseType, string listPath, string title, string script, string guid)
        {
            string path = $"Assets/DomainFields-{Guid.NewGuid():N}.asset";
            Assert.That(File.Exists(path) || File.Exists(path + ".meta"), Is.False);
            var owner = ScriptableObject.CreateInstance(rootType);
            var window = ScriptableObject.CreateInstance<E0ReorderableTestWindow>();
            try
            {
                AssetDatabase.CreateAsset(owner, path);
                var data = ScriptableObject.CreateInstance(dataType);
                data.name = "65321";
                dataType.GetField("id").SetValue(data, 65321);
                dataType.GetField("parent").SetValue(data, owner);
                dataType.GetField(title).SetValue(data, "原名");
                dataType.GetField(script).SetValue(data, "Game.Original");
                dataType.GetField(guid).SetValue(data, "original");
                AssetDatabase.AddObjectToAsset(data, owner);
                var rows = (IList)rootType.GetField(listPath).GetValue(owner);
                rows.Add(data);
                EditorUtility.SetDirty(owner);
                AssetDatabase.SaveAssetIfDirty(owner);
                var saved = File.ReadAllBytes(path);

                window.ShowUtility();
                int changes = 0;
                using var fields = new DomainFields(data, (_, _) => changes++, owner);
                var panel = window.rootVisualElement;
                fields.AddSection(panel, "基础信息", title, "id");
                var name = panel.Q<TextField>("domain-" + title);
                name.Focus();
                name.Blur();
                Assert.That(changes, Is.Zero);
                rows.Remove(data);
                EditorUtility.SetDirty(owner);
                name.value = "过期名称";
                panel.Q<IntegerField>("domain-id").value = 65323;
                bool bound = DomainScriptField.TryBind(data, script, guid, baseType, "", "", owner);

                Assert.That(bound, Is.False);
                Assert.That(changes, Is.Zero);
                Assert.That(dataType.GetField(title).GetValue(data), Is.EqualTo("原名"));
                Assert.That(dataType.GetField("id").GetValue(data), Is.EqualTo(65321));
                Assert.That(data.name, Is.EqualTo("65321"));
                Assert.That(dataType.GetField(script).GetValue(data), Is.EqualTo("Game.Original"));
                Assert.That(dataType.GetField(guid).GetValue(data), Is.EqualTo("original"));
                Assert.That(EditorUtility.IsDirty(owner), Is.True);
                CollectionAssert.AreEqual(saved, File.ReadAllBytes(path));
            }
            finally
            {
                window.Close();
                if (AssetDatabase.GetAssetPath(owner) == path)
                {
                    Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                }
                else if (owner && !EditorUtility.IsPersistent(owner))
                {
                    Object.DestroyImmediate(owner);
                }
            }
        }

        [Test]
        public void DelayedIdRejectsAnExternalChangeBeforeRenamingAndShowsTheNewId()
        {
            string path = $"Assets/DomainFields-{Guid.NewGuid():N}.asset";
            Assert.That(File.Exists(path) || File.Exists(path + ".meta"), Is.False);
            var owner = ScriptableObject.CreateInstance<SkillsConfig>();
            var window = ScriptableObject.CreateInstance<E0ReorderableTestWindow>();
            try
            {
                AssetDatabase.CreateAsset(owner, path);
                var skill = ScriptableObject.CreateInstance<SkillConfigData>();
                skill.name = "65321";
                skill.id = 65321;
                skill.parent = owner;
                AssetDatabase.AddObjectToAsset(skill, owner);
                owner.skills.Add(skill);
                EditorUtility.SetDirty(owner);
                AssetDatabase.SaveAssetIfDirty(owner);
                var saved = File.ReadAllBytes(path);

                window.ShowUtility();
                int changes = 0;
                using var fields = new DomainFields(skill, (_, _) => changes++, owner);
                fields.AddField(window.rootVisualElement, "id");
                var input = window.rootVisualElement.Q<IntegerField>("domain-id");
                input.Focus();
                Assert.That(input.value, Is.EqualTo(65321));
                skill.id = 65322;
                EditorUtility.SetDirty(skill);
                input.value = 65323;
                Assert.That(skill.id, Is.EqualTo(65322));
                Assert.That(input.value, Is.EqualTo(65322));
                Assert.That(changes, Is.Zero);
                Assert.That(skill.name, Is.EqualTo("65321"));
                Assert.That(EditorUtility.IsDirty(skill), Is.True);
                CollectionAssert.AreEqual(saved, File.ReadAllBytes(path));

                input.value = 65324;
                Assert.That(skill.id, Is.EqualTo(65324));
                Assert.That(skill.name, Is.EqualTo("65324"));
                Assert.That(changes, Is.EqualTo(1));
            }
            finally
            {
                window.Close();
                if (AssetDatabase.GetAssetPath(owner) == path)
                {
                    Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                }
                else if (owner && !EditorUtility.IsPersistent(owner))
                {
                    Object.DestroyImmediate(owner);
                }
            }
        }

        [Test]
        public void IdEditorRejectsDuplicatesAndRenamesOnlyTheEditedSubAsset()
        {
            string path = $"Assets/DomainFields-{Guid.NewGuid():N}.asset";
            Assert.That(File.Exists(path) || File.Exists(path + ".meta"), Is.False);
            var owner = ScriptableObject.CreateInstance<SkillsConfig>();
            var window = ScriptableObject.CreateInstance<E0ReorderableTestWindow>();
            try
            {
                AssetDatabase.CreateAsset(owner, path);
                var skill = CreateSkill(65321);
                var other = CreateSkill(65322);
                skill.parent = null;
                EditorUtility.SetDirty(skill);
                EditorUtility.SetDirty(owner);
                AssetDatabase.SaveAssetIfDirty(owner);

                window.ShowUtility();
                int changes = 0;
                using var fields = new DomainFields(skill, (name, reload) =>
                {
                    Assert.That(name, Is.EqualTo("id"));
                    Assert.That(reload, Is.True);
                    changes++;
                }, owner);
                fields.AddField(window.rootVisualElement, "id");
                fields.AddField(window.rootVisualElement, "parent");
                Assert.That(skill.parent, Is.Null, "浏览条目不能自动改写所属配表。");
                var input = window.rootVisualElement.Q<IntegerField>("domain-id");
                var error = window.rootVisualElement.Q<Label>("domain-id-error");
                Assert.That(input.isDelayed, Is.True);
                input.value = other.id;
                Assert.That(skill.id, Is.EqualTo(65321));
                Assert.That(input.value, Is.EqualTo(skill.id));
                Assert.That(error.text, Does.Contain("占用"));
                Assert.That(changes, Is.Zero);
                Assert.That(skill.parent, Is.Null);

                Undo.IncrementCurrentGroup();
                input.value = 65323;
                Undo.FlushUndoRecordObjects();
                Assert.That(changes, Is.EqualTo(1));
                Assert.That(skill.id, Is.EqualTo(65323));
                Assert.That(skill.parent, Is.SameAs(owner));
                Assert.That(skill.name, Is.EqualTo("65323"));
                Assert.That(other.name, Is.EqualTo("65322"));
                Assert.That(error.style.display.value, Is.EqualTo(DisplayStyle.None));
                Undo.PerformUndo();
                Assert.That(skill.id, Is.EqualTo(65321));
                Assert.That(skill.parent, Is.Null);
                Assert.That(other.id, Is.EqualTo(65322));
            }
            finally
            {
                window.Close();
                if (AssetDatabase.GetAssetPath(owner) == path)
                {
                    Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                }
                else if (owner && !EditorUtility.IsPersistent(owner))
                {
                    Object.DestroyImmediate(owner);
                }
            }

            SkillConfigData CreateSkill(int id)
            {
                var skill = ScriptableObject.CreateInstance<SkillConfigData>();
                skill.name = id.ToString();
                skill.parent = owner;
                skill.id = id;
                AssetDatabase.AddObjectToAsset(skill, owner);
                owner.skills.Add(skill);
                return skill;
            }
        }
    }
}
