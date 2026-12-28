using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Mission;
using YLFramework.Mission;
using YLFramework.Testing.Editor;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Extensions.Domain
{
    public sealed class MissionWindowTests
    {
        [Test]
        public void ParameterClipboardRejectsTheWholeBatchIfATypeIsUndefined()
        {
            using var clipboard = new TestClipboard();
            var first = new MissionParameter { name = "进度", type = MissionParamType.Int };
            var second = new MissionParameter { name = "抵达", type = MissionParamType.Bool };
            clipboard.Write(() => MissionParameters.Copy(new[] { first, second }));
            Assert.That(MissionParameters.ReadClipboard(), Has.Count.EqualTo(2));
            second.type = (MissionParamType)999;
            clipboard.Write(() => MissionParameters.Copy(new[] { first, second }));
            Assert.That(MissionParameters.ReadClipboard(), Is.Null);
        }

        [Test]
        public void ParameterDeletionRejectsAnInPlaceRenameDuringConfirmation()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            try
            {
                var first = new MissionParameter { name = "进度" };
                var second = new MissionParameter { name = "抵达" };
                table.parameters.AddRange(new[] { first, second });
                var commands = new MissionParameters(table);
                bool confirmed = false;
                bool deleted = commands.ConfirmDelete(new[] { first, second }, (_, message, _, _) =>
                {
                    Assert.That(message, Does.Contain("进度").And.Contain("抵达"));
                    second.name = "已完成";
                    confirmed = true;
                    return true;
                }, () => table.parameters.Contains(first) && table.parameters.Contains(second));
                Assert.That(confirmed, Is.True);
                Assert.That(deleted, Is.False);
                Assert.That(table.parameters, Is.EqualTo(new[] { first, second }));
                Assert.That(second.name, Is.EqualTo("已完成"));
            }
            finally
            {
                Undo.ClearUndo(table);
                Object.DestroyImmediate(table);
            }
        }

        [TestCase(MissionParamType.Int, 1.8f, 2)]
        [TestCase(MissionParamType.Int, -1.8f, -2)]
        [TestCase(MissionParamType.Bool, 0.8f, 1)]
        public void ConditionTargetShowsRuntimeRoundingWithoutChangingTheAsset(MissionParamType type,
            float target, int expected)
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            var parameter = new MissionParameter { name = "进度", type = type };
            var condition = new MissionCondition { paramName = parameter.name, target = target, compareType = CompareType.Equals };
            try
            {
                table.parameters.Add(parameter);
                mission.parent = table;
                mission.conditions.Add(condition);
                window.SetCurrentConfigs(table);
                using var owner = new SerializedObject(mission);
                using var conditions = owner.FindProperty(nameof(mission.conditions));
                var content = new VisualElement();
                MissionConditionsView.Add(content, window, mission, conditions, () => true);
                var list = content.Q<ListView>("mission-conditions");
                var row = list.makeItem();
                list.bindItem(row, 0);
                if (type == MissionParamType.Bool)
                {
                    Assert.That(row.Q<Button>("mission-target-true").ClassListContains("mission-active"),
                        Is.EqualTo(expected == 1));
                    Assert.That(row.Q<Button>("mission-target-false").ClassListContains("mission-active"),
                        Is.EqualTo(expected == 0));
                    Assert.That(row.Q("mission-invalid-target"), Is.Null);
                }
                else
                {
                    Assert.That(row.Q<IntegerField>("mission-target").value, Is.EqualTo(expected));
                }
                Assert.That(mission.conditions[0].target, Is.EqualTo(target));
                var runtime = parameter.CloneConfiguration();
                runtime.Value = expected;
                condition.Bind(runtime);
                Assert.That(condition.IsMet, Is.True);
            }
            finally
            {
                condition.Dispose();
                Object.DestroyImmediate(window);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        [Test]
        public void PastingInvalidTaskAndParameterPayloadsLeavesTheTableUnchanged()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var task = ScriptableObject.CreateInstance<MissionConfigData>();
            string path = $"Assets/PasteSource-{Guid.NewGuid():N}.asset";
            string destination = $"Assets/PasteTarget-{Guid.NewGuid():N}.asset";
            Assert.That(File.Exists(path) || File.Exists(path + ".meta"), Is.False);
            Assert.That(File.Exists(destination) || File.Exists(destination + ".meta"), Is.False);
            try
            {
                using var clipboard = new TestClipboard();
                AssetDatabase.CreateAsset(table, destination);
                AssetDatabase.SaveAssetIfDirty(table);
                Assert.That(EditorUtility.IsDirty(table), Is.False);
                var original = File.ReadAllBytes(destination);
                AssetDatabase.CreateAsset(task, path);
                clipboard.Write(() => MissionAuthoring.CopyToClipboard(new[] { task }));
                Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                clipboard.RequireCurrent();
                Assert.That(MissionAuthoring.Paste(table), Is.Empty);

                clipboard.Write(() => GUIUtility.systemCopyBuffer = MissionAuthoring.MissionCopyFlag + "[");
                Assert.That(MissionAuthoring.Paste(table), Is.Empty);
                clipboard.Write(() => GUIUtility.systemCopyBuffer = ParamListTree.ParameterCopyFlag + "[");
                Assert.That(MissionParameters.ReadClipboard(), Is.Null);
                Assert.That(table.missions, Is.Empty);
                Assert.That(table.parameters, Is.Empty);
                Assert.That(EditorUtility.IsDirty(table), Is.False);
                Assert.That(File.ReadAllBytes(destination), Is.EqualTo(original));
            }
            finally
            {
                if (task && AssetDatabase.GetAssetPath(task) == path)
                {
                    AssetDatabase.DeleteAsset(path);
                }
                if (table && AssetDatabase.GetAssetPath(table) == destination)
                {
                    Assert.That(AssetDatabase.DeleteAsset(destination), Is.True);
                }
                if (task && !EditorUtility.IsPersistent(task))
                {
                    Object.DestroyImmediate(task);
                }
                if (table && !EditorUtility.IsPersistent(table))
                {
                    Object.DestroyImmediate(table);
                }
            }
        }

        [UnityTest]
        public IEnumerator ParameterMenuRechecksNameAndFilterBeforeDuplicating()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                var item = new MissionParameter { name = "进度", description = "风谷" };
                table.parameters.Add(item);
                window.SetCurrentConfigs(table);
                window.ShowUtility();
                window.position = new Rect(100, 100, 920, 600);
                yield return null;
                window.LocateParameter(item.name);
                var root = window.rootVisualElement;
                var list = root.Q<ListView>("gameplay-entries");
                root.Q<ToolbarSearchField>("gameplay-search").value = "风谷";
                yield return DuplicateAfter(() => item.name = "抵达");
                Assert.That(table.parameters, Is.EqualTo(new[] { item }));
                yield return DuplicateAfter(() => item.description = "海港");
                Assert.That(table.parameters, Is.EqualTo(new[] { item }));
                item.description = "风谷";
                yield return DuplicateAfter(() => { });
                Assert.That(table.parameters, Has.Count.EqualTo(2));
                Assert.That(table.parameters[1].name, Is.EqualTo("抵达 (1)"));

                // 菜单存活时在同一个列表中删除末行。刷新后的快照有效，旧槽位却已不存在。
                list.SetSelection(1);
                yield return DuplicateAfter(() =>
                {
                    table.parameters.RemoveAt(1);
                    typeof(ConfigsWindow).GetMethod("OnProjectChange",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(window, null);
                    Assert.That(list.itemsSource.Count, Is.EqualTo(1));
                }, 1);
                Assert.That(table.parameters, Is.EqualTo(new[] { item }));

                IEnumerator DuplicateAfter(Action change, int index = 0)
                {
                    yield return WaitFor(() => list.GetRootElementForIndex(index)?.worldBound.height > 0);
                    Click(list.GetRootElementForIndex(index), 1);
                    var panel = root.panel.visualTree;
                    yield return WaitFor(() => panel.Q("workbench-menu")?.worldBound.height > 0);
                    var menu = panel.Q("workbench-menu");
                    var duplicate = menu.Query(className: "yl-workbench-menu-row").ToList().Single(row =>
                        row.Q<Label>(className: "yl-workbench-menu-caption").text == "创建副本");
                    change();
                    Click(duplicate, 0);
                    bool dispatched = false;
                    list.schedule.Execute(() => dispatched = true);
                    yield return WaitFor(() => menu.panel == null && dispatched);
                }

                void Click(VisualElement target, int button)
                {
                    var point = target.worldBound.center;
                    window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = point, button = button });
                    window.SendEvent(new Event { type = EventType.MouseUp, mousePosition = point, button = button });
                }

                IEnumerator WaitFor(Func<bool> ready, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
                {
                    for (int i = 0; i < 90 && !ready(); i++)
                    {
                        window.Repaint();
                        yield return null;
                    }
                    Assert.That(ready(), Is.True, $"第 {line} 行等待参数菜单超时。");
                }
            }
            finally
            {
                window.Close();
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator ParameterLimitFollowsTypeAndSaveHintClearsWithoutRebuildingFields()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            var path = $"Assets/MissionLimit-{Guid.NewGuid():N}.asset";
            Assert.That(File.Exists(path) || File.Exists(path + ".meta"), Is.False);
            try
            {
                window.SetCurrentConfigs(table);
                table.parameters.Add(new MissionParameter { name = "抵达", type = MissionParamType.Bool, onlySetLarger = true });
                AssetDatabase.CreateAsset(table, path);
                AssetDatabase.SaveAssetIfDirty(table);
                window.ShowUtility();
                window.position = new Rect(100, 100, 920, 600);
                yield return null;
                window.LocateParameter("抵达");
                var root = window.rootVisualElement;
                var limit = root.Q<Toggle>("parameter-only-larger");
                var type = root.Q<BaseField<MissionParamType>>("parameter-type");
                var status = root.Q<Label>("gameplay-status");
                Assert.That(limit.text, Is.EqualTo("仅允许从假变为真"));
                Assert.That(limit.tooltip, Does.Contain("SetBool"));
                Assert.That(status.tooltip, Is.Null.Or.Empty);

                type.value = MissionParamType.Int;
                Assert.That(limit.text, Is.EqualTo("仅允许增大值"));
                Assert.That(limit.tooltip, Does.Not.Contain("SetBool"));
                Assert.That(limit.value && table.parameters[0].onlySetLarger, Is.True);
                Assert.That(table.parameters[0].type, Is.EqualTo(MissionParamType.Int));
                Assert.That(EditorUtility.IsDirty(table), Is.True);
                Assert.That(status.text, Does.StartWith("未保存").And.Contain("File → Save Project"));
                Assert.That(status.tooltip, Does.Contain("File → Save Project").And.Contain("其他"));

                AssetDatabase.SaveAssetIfDirty(table);
                typeof(ConfigsWindow).GetMethod("OnInspectorUpdate",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(window, null);
                Assert.That(EditorUtility.IsDirty(table), Is.False);
                Assert.That(status.text, Does.Not.Contain("未保存"));
                Assert.That(status.tooltip, Is.Null.Or.Empty);
                Assert.That(root.Q<Toggle>("parameter-only-larger"), Is.SameAs(limit));

                type.value = MissionParamType.Bool;
                Assert.That(limit.text, Is.EqualTo("仅允许从假变为真"));
                Assert.That(limit.value && table.parameters[0].onlySetLarger, Is.True);
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(table);
                if (AssetDatabase.LoadMainAssetAtPath(path) == table)
                {
                    Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                }
                if (table && !EditorUtility.IsPersistent(table))
                {
                    Object.DestroyImmediate(table);
                }
            }
        }

        [UnityTest]
        public IEnumerator RepairingInvalidParameterTypeKeepsReferencesWithoutReselecting()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                var ammo = new MissionParameter { name = "Ammo", type = (MissionParamType)999 };
                table.parameters.Add(ammo);
                mission.parent = table;
                mission.id = 81;
                mission.conditions.Add(new MissionCondition { paramName = ammo.name, target = 5 });
                table.missions.Add(mission);
                window.SetCurrentConfigs(table);
                window.ShowUtility();
                window.position = new Rect(100, 100, 960, 640);
                yield return null;
                window.LocateParameter(ammo.name);
                var root = window.rootVisualElement;
                var type = root.Q<BaseField<MissionParamType>>("parameter-type");
                int before = EditorUtility.GetDirtyCount(mission);
                Assert.That(MissionParameters.Resolve(table, ammo.name), Is.Null);
                var link = root.Q<Button>("mission-reference");
                Assert.That(link, Is.Not.Null, "类型失效不应隐藏按名称引用的任务。");
                Assert.That(link.text, Does.Contain("ID 81"));
                type.value = MissionParamType.Int;
                SubmitButton(root, "parameter-type-confirm");
                Assert.That(ammo.type, Is.EqualTo(MissionParamType.Int));
                Assert.That(root.Q("mission-reference"), Is.SameAs(link));
                Assert.That(root.Q("parameter-type"), Is.SameAs(type));
                type.value = MissionParamType.Float;
                SubmitButton(root, "parameter-type-confirm");
                Assert.That(ammo.type, Is.EqualTo(MissionParamType.Float));
                Assert.That(root.Q("mission-reference"), Is.SameAs(link));
                Assert.That(EditorUtility.GetDirtyCount(mission), Is.EqualTo(before));
                SubmitButton(root, "mission-reference");
                Assert.That(root.Q<ListView>("mission-conditions").selectedIndex, Is.Zero);
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(table);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator SelectingThePreviousParameterLeavesTheNewParameterForm()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                table.parameters.Add(new MissionParameter { name = "Ammo", type = MissionParamType.Int });
                mission.parent = table;
                mission.id = 42;
                mission.conditions.Add(new MissionCondition { paramName = "Missing" });
                table.missions.Add(mission);
                window.SetCurrentConfigs(table);
                window.ShowUtility();
                window.position = new Rect(100, 100, 960, 640);
                yield return null;
                window.LocateParameter("Ammo");
                var root = window.rootVisualElement;
                Assert.That(root.Q<TextField>("parameter-name").value, Is.EqualTo("Ammo"));
                window.SetSelection(mission.id);
                int before = EditorUtility.GetDirtyCount(table);
                window.CreateForCondition(mission, 0);
                var list = root.Q<ListView>("gameplay-entries");
                Assert.That(list.selectedIndex, Is.EqualTo(-1));
                Assert.That(root.Q<TextField>("parameter-new-name").value, Is.EqualTo("Missing"));
                list.SetSelection(0);
                Assert.That(root.Q("parameter-new-save"), Is.Null);
                Assert.That(root.Q<TextField>("parameter-name").value, Is.EqualTo("Ammo"));
                Assert.That(root.Q<Label>("gameplay-status").text, Does.Contain("已选择 1 项"));

                SubmitButton(root, "mission-return");
                window.CreateForCondition(mission, 0);
                var draft = root.Q<TextField>("parameter-new-name");
                draft.value = "Unsubmitted";
                var type = root.Q<BaseField<MissionParamType>>("parameter-new-type");
                type.value = MissionParamType.Bool;
                typeof(ConfigsWindow).GetMethod("OnProjectChange",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(window, null);
                Assert.That(root.Q("parameter-new-name"), Is.SameAs(draft));
                Assert.That(draft.value, Is.EqualTo("Unsubmitted"));
                Assert.That(root.Q<BaseField<MissionParamType>>("parameter-new-type").value, Is.EqualTo(MissionParamType.Bool));
                Assert.That(root.Q<Label>("gameplay-status").text, Does.Contain("已选择 0 项"));
                Assert.That(table.parameters.Single().name, Is.EqualTo("Ammo"));
                Assert.That(mission.conditions.Single().paramName, Is.EqualTo("Missing"));
                Assert.That(EditorUtility.GetDirtyCount(table), Is.EqualTo(before));
            }
            finally
            {
                window.Close();
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator ChangingAReferencedTypeRequiresConfirmationAndExplicitTargetRepair()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            var other = ScriptableObject.CreateInstance<MissionConfigData>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                var ammo = new MissionParameter { name = "Ammo", type = MissionParamType.Int };
                table.parameters.Add(ammo);
                SetMission(mission, 101, 5);
                SetMission(other, 102, 1);
                window.SetCurrentConfigs(table);
                window.ShowUtility();
                window.position = new Rect(100, 100, 940, 660);
                yield return null;
                window.LocateParameter(ammo.name);
                var root = window.rootVisualElement;
                var type = root.Q<BaseField<MissionParamType>>("parameter-type");
                int before = EditorUtility.GetDirtyCount(table);
                type.value = MissionParamType.Bool;
                Assert.That(ammo.type, Is.EqualTo(MissionParamType.Int));
                var impact = root.Q<Label>("parameter-type-impact");
                Assert.That(impact.text,
                    Does.Contain("101").And.Contain("102").And.Contain(">= 5").And.Contain("Bool"));
                SubmitButton(root, "parameter-type-cancel");
                Assert.That(type.value, Is.EqualTo(MissionParamType.Int));
                Assert.That(EditorUtility.GetDirtyCount(table), Is.EqualTo(before));

                type.value = MissionParamType.Bool;
                other.conditions[0].target = 3;
                SubmitButton(root, "parameter-type-confirm");
                Assert.That(ammo.type, Is.EqualTo(MissionParamType.Int), "引用条件在确认前变化，不能继续提交原提示。");
                type.value = MissionParamType.Bool;
                SubmitButton(root, "parameter-type-confirm");
                Assert.That(table.parameters[0].type, Is.EqualTo(MissionParamType.Bool));
                Assert.That(other.conditions[0].target, Is.EqualTo(3));
                Assert.That(mission.conditions[0].target, Is.EqualTo(5));
                Assert.That(mission.conditions[0].compareType, Is.EqualTo(CompareType.GreaterEqual));
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();

                window.SetSelection(mission.id);
                for (int i = 0; i < 60 && root.Q("mission-invalid-target") == null; i++)
                {
                    yield return null;
                }
                Assert.That(root.Q<Label>("mission-invalid-target")?.text, Does.Contain("5"));
                CheckRuntime(whenFalse: false, whenTrue: false);
                SubmitButton(root, "mission-target-false");
                Assert.That(mission.conditions[0].target, Is.Zero);
                Assert.That(other.conditions[0].target, Is.EqualTo(3));
                CheckRuntime(whenFalse: true, whenTrue: false);
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(mission.conditions[0].target, Is.EqualTo(5));
                Assert.That(table.parameters[0].type, Is.EqualTo(MissionParamType.Bool));
                Undo.PerformUndo();
                Assert.That(table.parameters[0].type, Is.EqualTo(MissionParamType.Int));
                Undo.PerformRedo();
                Undo.PerformRedo();
                Assert.That(mission.conditions[0].target, Is.Zero);
                Assert.That(table.parameters[0].type, Is.EqualTo(MissionParamType.Bool));

                void SetMission(MissionConfigData data, int id, float target)
                {
                    data.id = id;
                    data.parent = table;
                    data.missionName = "补给";
                    data.conditions.Add(new MissionCondition
                    {
                        paramName = ammo.name,
                        compareType = CompareType.GreaterEqual,
                        target = target
                    });
                    table.missions.Add(data);
                }

                void CheckRuntime(bool whenFalse, bool whenTrue)
                {
                    var condition = mission.conditions[0];
                    var runtime = table.parameters[0].CloneConfiguration();
                    try
                    {
                        condition.Bind(runtime);
                        Assert.That(condition.IsMet, Is.EqualTo(whenFalse));
                        runtime.Value = 1;
                        Assert.That(condition.IsMet, Is.EqualTo(whenTrue));
                    }
                    finally
                    {
                        condition.Dispose();
                    }
                }
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(table);
                Undo.ClearUndo(mission);
                Object.DestroyImmediate(other);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        private static void SubmitButton(VisualElement root, string name)
        {
            var button = root.Q<Button>(name);
            Assert.That(button?.panel, Is.Not.Null, name);
            using var evt = NavigationSubmitEvent.GetPooled();
            evt.target = button;
            button.SendEvent(evt);
        }

        [UnityTest]
        public IEnumerator MissionAndParameterPagesKeepSeparateSelectionsAndRenameAsOneUndo()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            var path = $"Assets/MissionWindow-{Guid.NewGuid():N}.asset";
            Assert.That(File.Exists(path) || File.Exists(path + ".meta"), Is.False);
            try
            {
                // 先指定尚未落盘的临时表，不替换项目原有的已选配表 GUID。
                window.SetCurrentConfigs(table);
                AssetDatabase.CreateAsset(table, path);
                AssetDatabase.AddObjectToAsset(mission, table);
                mission.id = 1024;
                mission.parent = table;
                mission.missionName = "抵达";
                mission.description = "风谷";
                mission.conditions.Add(new MissionCondition { paramName = "旧名" });
                table.missions.Add(mission);
                table.parameters.Add(new MissionParameter { name = "其他" });
                table.parameters.Add(new MissionParameter { name = "旧名", description = "进度" });
                EditorUtility.SetDirty(mission);
                EditorUtility.SetDirty(table);
                AssetDatabase.SaveAssetIfDirty(table);
                window.ShowUtility();
                window.position = new Rect(100, 100, 920, 600);
                window.SetSelection(mission.id);
                yield return null;
                var root = window.rootVisualElement;
                var search = root.Q<ToolbarSearchField>("gameplay-search");
                search.value = "风谷";
                Assert.That(root.Q<ListView>("gameplay-entries").selectedIndex, Is.Zero);
                Assert.That(root.Q<TextField>("domain-missionName").value, Is.EqualTo("抵达"));
                window.LocateParameter("旧名");
                var parameters = root.Q<ToolbarSearchField>("gameplay-search");
                Assert.That(parameters.value, Is.Null.Or.Empty);
                parameters.value = "进度";
                Assert.That(root.Q<ListView>("gameplay-entries").itemsSource, Is.EqualTo(new[] { 1 }));
                var name = root.Q<TextField>("parameter-name");
                Assert.That(name.isDelayed, Is.True);
                name.value = "其他";
                Assert.That(table.parameters[1].name, Is.EqualTo("旧名"));
                name.value = "新名";
                Assert.That(table.parameters[1].name, Is.EqualTo("新名"));
                Assert.That(mission.conditions[0].paramName, Is.EqualTo("新名"));
                var back = root.Q<Button>("mission-return");
                Assert.That(back, Is.Not.Null);
                Assert.That(back.text, Does.Contain($"ID {mission.id}").And.Contain(mission.missionName));
                window.SetSelection(mission.id);
                Assert.That(root.Q<ToolbarSearchField>("gameplay-search").value, Is.EqualTo("风谷"));
                window.LocateParameter("新名");
                Assert.That(root.Q<ToolbarSearchField>("gameplay-search").value, Is.EqualTo("进度"));
                Assert.That(root.Q<TextField>("parameter-name").value, Is.EqualTo("新名"));
                name.value = "旧控件误写";
                Assert.That(table.parameters[1].name, Is.EqualTo("新名"));
                Undo.PerformUndo();
                Assert.That(table.parameters[1].name, Is.EqualTo("旧名"));
                Assert.That(mission.conditions[0].paramName, Is.EqualTo("旧名"));
                Undo.PerformRedo();
                Assert.That(table.parameters[1].name, Is.EqualTo("新名"));
                Assert.That(mission.conditions[0].paramName, Is.EqualTo("新名"));

                window.LocateParameter("新名");
                parameters = root.Q<ToolbarSearchField>("gameplay-search");
                parameters.value = "";
                var list = root.Q<ListView>("gameplay-entries");
                list.SetSelection(new[] { 0, 1 });
                parameters.value = "新名";
                Assert.That(list.itemsSource, Is.EqualTo(new[] { 1 }));
                parameters.value = "";
                Assert.That(list.selectedIndices, Is.EqualTo(new[] { 0, 1 }));

                parameters.value = "新名";
                var active = root.Q<TextField>("parameter-name");
                active.value = "抵达风谷";
                Assert.That(parameters.value, Is.Empty);
                Assert.That(list.selectedIndices, Is.EqualTo(new[] { 1 }));
                Assert.That(root.Q<TextField>("parameter-name"), Is.SameAs(active));
                Assert.That(table.parameters[0].name, Is.EqualTo("其他"));
                Assert.That(table.parameters[1].name, Is.EqualTo("抵达风谷"));
                Assert.That(mission.conditions[0].paramName, Is.EqualTo("抵达风谷"));

                // 另一窗口原地改名，未提交的旧输入不能覆盖新名称及关联条件。
                Assert.That(new MissionParameters(table).Rename(table.parameters[1], "外部改名"), Is.True);
                active.value = "旧输入";
                Assert.That(table.parameters[1].name, Is.EqualTo("外部改名"));
                Assert.That(mission.conditions[0].paramName, Is.EqualTo("外部改名"));
                Assert.That(active.value, Is.EqualTo("外部改名"));
                Assert.That(root.Q<Label>("parameter-name-error").text, Is.Not.Empty);
                active.value = "重新提交";
                Assert.That(table.parameters[1].name, Is.EqualTo("重新提交"));
                Assert.That(mission.conditions[0].paramName, Is.EqualTo("重新提交"));
                Assert.That(root.Q<Label>("parameter-name-error").text, Is.Empty);
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(table);
                Undo.ClearUndo(mission);
                if (AssetDatabase.LoadMainAssetAtPath(path) == table)
                {
                    Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                }
                if (mission && !EditorUtility.IsPersistent(mission))
                {
                    Object.DestroyImmediate(mission);
                }
                if (table && !EditorUtility.IsPersistent(table))
                {
                    Object.DestroyImmediate(table);
                }
            }
        }

        [UnityTest]
        public IEnumerator ParameterReferencesSelectTheExactConditionAndFindDanglingNames()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            var ammo = new MissionParameter { name = "Ammo", type = MissionParamType.Int };
            string path = $"Assets/MissionRefs-{Guid.NewGuid():N}.asset";
            Assert.That(File.Exists(path) || File.Exists(path + ".meta"), Is.False);
            table.parameters.Add(ammo);
            try
            {
                window.SetCurrentConfigs(table);
                AssetDatabase.CreateAsset(table, path);
                for (int i = 0; i < 10; i++)
                {
                    var task = ScriptableObject.CreateInstance<MissionConfigData>();
                    task.parent = table;
                    task.id = 101 + i;
                    task.missionName = "补给";
                    task.conditions.Add(new MissionCondition { paramName = ammo.name });
                    AssetDatabase.AddObjectToAsset(task, table);
                    table.missions.Add(task);
                }
                var last = table.missions[9];
                last.conditions.Add(new MissionCondition { paramName = ammo.name, target = 5 });
                EditorUtility.SetDirty(table);
                AssetDatabase.SaveAssetIfDirty(table);
                window.ShowUtility();
                window.position = new Rect(100, 100, 960, 620);
                yield return null;
                var root = window.rootVisualElement;
                root.Q<ToolbarSearchField>("gameplay-search").value = "101";
                // 旧空行在保存前可能是 null，经过 Unity 序列化后是空串。两者都不指向参数。
                last.conditions.Add(new MissionCondition());
                last.conditions.Add(new MissionCondition { paramName = "" });
                Assert.That(MissionParameters.FindReferences(table, _ => true).Count(), Is.EqualTo(11));
                window.LocateParameter("Ammo");
                Assert.That(root.Q<Foldout>("mission-references").text, Does.Contain("10"));
                var links = root.Query<Button>("mission-reference").ToList();
                Assert.That(links.Count, Is.EqualTo(11));
                Assert.That(links.Last().text, Does.Contain("110").And.Contain("2"));
                var duplicate = table.missions[0];
                duplicate.id = last.id;
                SubmitButton(links.Last().parent, "mission-reference");
                Assert.That(root.Q("parameter-name"), Is.Not.Null, "重复 ID 不能导航到其他任务。");
                duplicate.id = 101;

                var link = root.Query<Button>("mission-reference").ToList().Last();
                using (var evt = NavigationSubmitEvent.GetPooled())
                {
                    evt.target = link;
                    link.SendEvent(evt);
                }
                yield return null;
                Assert.That(root.Q<ListView>("gameplay-entries").selectedIndex, Is.EqualTo(9));
                Assert.That(root.Q<ListView>("mission-conditions").selectedIndex, Is.EqualTo(1));
                window.position = new Rect(100, 100, 300, 580);
                yield return null;
                window.SetSelection(last.id);
                yield return null;
                var identity = root.Q<Label>("gameplay-id");
                Assert.That(identity.text, Is.EqualTo("ID 110"));
                Assert.That(identity.worldBound.width, Is.GreaterThan(30f));
                Assert.That(identity.isElided, Is.False);
                Assert.That(identity.worldBound.xMin, Is.GreaterThanOrEqualTo(root.Q("gameplay-name").worldBound.xMax));
                var commands = new MissionParameters(table);
                Assert.That(commands.ConfirmDelete(new[] { ammo }, (_, message, _, _) =>
                    message.Contains("101") && message.Contains("10 项"), () => true), Is.True);
                Assert.That(table.parameters, Is.Empty);
                root.Q<ToolbarSearchField>("gameplay-search").value = "Ammo";
                Assert.That(root.Q<ListView>("gameplay-entries").itemsSource.Count, Is.EqualTo(10));
                Assert.That(last.conditions[1].paramName, Is.EqualTo("Ammo"));
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(table);
                if (table && AssetDatabase.LoadMainAssetAtPath(path) == table)
                {
                    Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                }
                if (table && !EditorUtility.IsPersistent(table))
                {
                    Object.DestroyImmediate(table);
                }
            }
        }

        private static void ApplyConditionStyles(VisualElement root)
        {
            Assert.That(YLEditorTheme.Apply(root), Is.True);
            var path = FrameworkPackagePaths.AssetPath(typeof(ConfigsWindow).Assembly, "Editor/Shared/GameplayWindow.uss");
            root.styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>(path));
        }

        private static void SubmitPicker(EditorWindow owner, KeyCode key = KeyCode.Return)
        {
            var popup = EditorWindow.focusedWindow as UnityEditor.PopupWindow;
            Assert.That(popup, Is.Not.Null);
            var search = popup.rootVisualElement.Q<ToolbarSearchField>("parameter-picker-search");
            Assert.That(search, Is.Not.Null);
            search.Focus();
            popup.SendEvent(new Event { type = EventType.KeyDown, keyCode = key });
            if (popup)
            {
                popup.SendEvent(new Event { type = EventType.KeyUp, keyCode = key });
            }
            owner.Focus();
        }

        [UnityTest]
        public IEnumerator NewMissionParameterNeedsSeparateConfirmationBeforeBinding()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            string path = $"Assets/MissionNewParameter-{Guid.NewGuid():N}.asset";
            Assert.That(File.Exists(path) || File.Exists(path + ".meta"), Is.False);
            try
            {
                window.SetCurrentConfigs(table);
                AssetDatabase.CreateAsset(table, path);
                AssetDatabase.AddObjectToAsset(mission, table);
                mission.parent = table;
                mission.id = 1;
                table.missions.Add(mission);
                EditorUtility.SetDirty(table);
                EditorUtility.SetDirty(mission);
                AssetDatabase.SaveAssetIfDirty(table);
                window.ShowUtility();
                window.position = new Rect(100, 100, 930, 640);
                window.SetSelection(1);
                yield return null;
                var root = window.rootVisualElement;
                SubmitButton(root, "mission-create-parameter");
                Assert.That(table.parameters, Is.Empty);
                Assert.That(mission.conditions, Is.Empty);
                SubmitButton(root, "mission-return");
                Assert.That(table.parameters, Is.Empty);

                SubmitButton(root, "mission-create-parameter");
                root.Q<TextField>("parameter-new-name").value = "Ammo";
                SubmitButton(root, "parameter-new-save");
                Assert.That(table.parameters.Single().name, Is.EqualTo("Ammo"));
                Assert.That(mission.conditions, Is.Empty);
                Assert.That(EditorUtility.IsDirty(table), Is.False);
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                SubmitButton(root, "mission-use-parameter");
                Assert.That(mission.conditions.Single().paramName, Is.EqualTo("Ammo"));
                Assert.That(mission.conditions.Single().compareType, Is.EqualTo(CompareType.Greater));
                Undo.FlushUndoRecordObjects();
                Undo.PerformUndo();
                Assert.That(mission.conditions, Is.Empty);
                Assert.That(table.parameters.Single().name, Is.EqualTo("Ammo"));
                Undo.PerformRedo();
                Assert.That(mission.conditions.Single().paramName, Is.EqualTo("Ammo"));
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(table);
                Undo.ClearUndo(mission);
                if (table && AssetDatabase.LoadMainAssetAtPath(path) == table)
                {
                    Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                }
                if (mission && !EditorUtility.IsPersistent(mission))
                {
                    Object.DestroyImmediate(mission);
                }
                if (table && !EditorUtility.IsPersistent(table))
                {
                    Object.DestroyImmediate(table);
                }
            }
        }

        [UnityTest]
        public IEnumerator CreatingAParameterChecksOwnershipAndRevealsTheSeventhCondition()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var other = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                mission.parent = table;
                mission.id = 12;
                table.missions.Add(mission);
                for (int i = 0; i < 6; i++)
                {
                    mission.conditions.Add(new MissionCondition { paramName = $"Missing{i}" });
                }
                window.SetCurrentConfigs(table);
                window.ShowUtility();
                window.position = new Rect(100, 100, 960, 640);
                window.SetSelection(mission.id);
                yield return null;
                var root = window.rootVisualElement;
                window.CreateForCondition(mission, -1);
                root.Q<TextField>("parameter-new-name").value = "Ammo";
                mission.parent = other;
                SubmitButton(root, "parameter-new-save");
                Assert.That(table.parameters, Is.Empty);
                mission.parent = table;
                SubmitButton(root, "parameter-new-save");
                mission.parent = null;
                SubmitButton(root, "mission-use-parameter");
                Assert.That(mission.conditions.Count, Is.EqualTo(6));
                mission.parent = table;
                SubmitButton(root, "mission-use-parameter");
                Assert.That(mission.conditions[6].paramName, Is.EqualTo("Ammo"));
                var list = root.Q<ListView>("mission-conditions");
                Assert.That(list.selectedIndex, Is.EqualTo(6));
                var viewport = list.Q<ScrollView>().contentViewport;
                bool Revealed() => list.GetRootElementForIndex(6) is { } row && row.worldBound.height > 0 &&
                    viewport.worldBound.Contains(row.worldBound.center);
                double deadline = EditorApplication.timeSinceStartup + 5;
                while (!Revealed() && EditorApplication.timeSinceStartup < deadline)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(Revealed(), Is.True);
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(table);
                Undo.ClearUndo(mission);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(other);
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator RebindingTheLastMatchingConditionClearsOnlyTheStaleTaskFilter()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                mission.parent = table;
                mission.id = 11;
                table.missions.Add(mission);
                mission.conditions.Add(new MissionCondition { paramName = "OldAmmo" });
                table.parameters.Add(new MissionParameter { name = "Ammo", type = MissionParamType.Int });
                window.SetCurrentConfigs(table);
                window.ShowUtility();
                window.position = new Rect(100, 100, 960, 680);
                window.Focus();
                window.SetSelection(mission.id);
                var root = window.rootVisualElement;
                var search = root.Q<ToolbarSearchField>("gameplay-search");
                search.value = "OldAmmo";
                double deadline = EditorApplication.timeSinceStartup + 5;
                while (!(root.Q<Button>("mission-choose-parameter")?.worldBound.height > 0) &&
                    EditorApplication.timeSinceStartup < deadline)
                {
                    window.Repaint();
                    yield return null;
                }
                Assert.That(search.value, Is.EqualTo("OldAmmo"));
                SubmitButton(root, "mission-choose-parameter");
                SubmitPicker(window);
                Assert.That(mission.conditions.Single().paramName, Is.EqualTo("Ammo"));
                Assert.That(search.value, Is.Empty);
                Assert.That(root.Q<ListView>("gameplay-entries").selectedIndex, Is.Zero);
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(mission);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        [Test]
        public void ParameterTreeIgnoresCreationAfterTheTableBecameReadOnly()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            try
            {
#if UNITY_6000_2_OR_NEWER
                using var tree = new ParamListTree(new UnityEditor.IMGUI.Controls.TreeViewState<int>(), table);
#else
                using var tree = new ParamListTree(new UnityEditor.IMGUI.Controls.TreeViewState(), table);
#endif
                tree.Reload();
                var create = typeof(ParamListTree).GetMethod("CreateMissionParam",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                table.hideFlags |= HideFlags.NotEditable;
                int before = EditorUtility.GetDirtyCount(table);
                create.Invoke(tree, new object[] { MissionParamType.Int });
                Assert.That(table.parameters, Is.Empty);
                Assert.That(EditorUtility.GetDirtyCount(table), Is.EqualTo(before));

                table.hideFlags &= ~HideFlags.NotEditable;
                var item = new MissionParameter { name = "Ammo" };
                table.parameters.Add(item);
                tree.Reload();
                int prompts = 0;
                tree.ConfirmDelete(new[] { item }, (_, _, _, _) =>
                {
                    prompts++;
                    table.hideFlags |= HideFlags.NotEditable;
                    return true;
                });
                Assert.That(prompts, Is.EqualTo(1));
                Assert.That(table.parameters.Single(), Is.SameAs(item));
                var duplicate = typeof(ParamListTree).GetMethod("Duplicate",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                duplicate.Invoke(tree, new object[] { new[] { item } });
                Assert.That(table.parameters.Single(), Is.SameAs(item));
            }
            finally
            {
                Object.DestroyImmediate(table);
            }
        }

        [Test]
        public void ParameterRepairKeepsBlankConditionsUnboundAndRejectsAmbiguousChanges()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            var host = ScriptableObject.CreateInstance<PickerHost>();
            try
            {
                var item = new MissionParameter { name = " ", type = (MissionParamType)999 };
                table.parameters.Add(item);
                table.missions.Add(mission);
                mission.parent = table;
                mission.conditions.Add(new MissionCondition { paramName = " " });
                host.ShowUtility();
                var root = host.rootVisualElement;
                ParameterFields.Add(root, table, item, 0, new MissionParameters(table), () => true, () => { });
                root.Q<TextField>("parameter-name").value = "Count";
                Assert.That(item.name, Is.EqualTo("Count"));
                Assert.That(mission.conditions[0].paramName, Is.EqualTo(" "));
                Assert.That(MissionParameters.Resolve(table, item.name), Is.Null);
                var type = root.Q<BaseField<MissionParamType>>("parameter-type");
                table.parameters.Add(new MissionParameter { name = "Count" });
                type.value = MissionParamType.Int;
                Assert.That(item.type, Is.EqualTo((MissionParamType)999));
                table.parameters.RemoveAt(1);
                type.value = MissionParamType.Int;
                Assert.That(item.type, Is.EqualTo(MissionParamType.Int));
                Assert.That(MissionParameters.Resolve(table, item.name), Is.SameAs(item));
            }
            finally
            {
                host.Close();
                Undo.ClearUndo(table);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        [Test]
        public void RestoringANameRechecksBothTheRenamedAndRecoveredConditions()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            try
            {
                var item = new MissionParameter { name = "Ammo", type = MissionParamType.Bool };
                table.parameters.Add(item);
                table.missions.Add(mission);
                mission.parent = table;
                mission.conditions.Add(new MissionCondition { paramName = "Ammo", compareType = CompareType.Less, target = 0.8f });
                mission.conditions.Add(new MissionCondition { paramName = "Count" });
                var toInt = new MissionParameters.ParameterChange(table, item, 0, MissionParamType.Int);
                Assert.That(toInt.Impact, Does.Contain("< 1").And.Contain("取整"));
                var toFloat = new MissionParameters.ParameterChange(table, item, 0, MissionParamType.Float);
                Assert.That(toFloat.Impact, Does.Contain("< 0.8"));
                var request = new MissionParameters.ParameterChange(table, item, 0, item.type, "Count");
                Assert.That(request.Impact, Does.Contain("Ammo").And.Contain("Count").And.Contain("跟随").And.Contain("恢复"));
                mission.conditions.Add(new MissionCondition { paramName = "Ammo" });
                Assert.That(new MissionParameters(table).Rename(item, "Count", request), Is.False);
                Assert.That(item.name, Is.EqualTo("Ammo"));
            }
            finally
            {
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        [Test]
        public void GeneratedParameterNamesDoNotClaimDanglingReferences()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            try
            {
                mission.parent = table;
                table.missions.Add(mission);
                var condition = new MissionCondition { paramName = "New Int 1", target = 5 };
                mission.conditions.Add(condition);
                var commands = new MissionParameters(table);
                var created = commands.Create(MissionParamType.Int);
                Assert.That(created.name, Is.EqualTo("New Int 2"));
                var review = new MissionParameters.ParameterChange(table, created, 0, created.type, condition.paramName);
                Assert.That(review.Impact, Does.Contain("New Int 1"));
                condition.target = 6;
                Assert.That(commands.Rename(created, condition.paramName, review), Is.False);
                Assert.That(commands.Rename(created, condition.paramName), Is.False);
                Assert.That(condition.target, Is.EqualTo(6));
                Assert.That(created.name, Is.EqualTo("New Int 2"));
            }
            finally
            {
                Undo.ClearUndo(table);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator MissionRewardsKeepOneNativeHeaderAndUndoableOrder()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            var empty = ScriptableObject.CreateInstance<MissionConfigData>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                mission.parent = table;
                mission.id = 7;
                mission.rewards.Add(new RewardInfo { id = 401, count = 3 });
                mission.rewards.Add(new RewardInfo { id = 402, count = 8 });
                empty.id = 8;
                empty.parent = table;
                table.missions.Add(empty);
                table.missions.Add(mission);
                Show(empty.id);
                yield return WaitForLayout(window, () => Rewards()?.worldBound.height > 0, "空奖励列表");
                var field = window.rootVisualElement.Q<PropertyField>("domain-rewards");
                Assert.That(field.GetFirstAncestorOfType<Foldout>(), Is.Null);
                var decorator = field.Q(className: "unity-decorator-drawers-container");
                if (decorator != null)
                {
                    Assert.That(decorator.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                }
                var list = Rewards();
                Assert.That(list.headerTitle, Is.EqualTo("任务奖励"));
                Assert.That(list.showFoldoutHeader && list.showBoundCollectionSize, Is.True);
                Assert.That(list.showAddRemoveFooter && list.reorderable, Is.True);
                var header = list.Q<Foldout>();
                header.value = false;
                yield return WaitForLayout(window, () => header.contentContainer.resolvedStyle.display == DisplayStyle.None,
                    "折叠奖励");
                header.value = true;
                yield return WaitForLayout(window,
                    () => list.Q<Button>(BaseListView.footerAddButtonName)?.worldBound.height > 0, "展开后可以添加");
                list.viewController.AddItems(1);
                Assert.That(empty.rewards, Has.Count.EqualTo(1));
                // 原生列表先提交数组长度，待绑定刷新后的属性列表才接受按索引删除。
                yield return WaitForLayout(window, () => list.itemsSource?.Count == 1, "新增奖励完成绑定");
                list.viewController.RemoveItem(0);
                Assert.That(empty.rewards, Is.Empty);
                yield return WaitForLayout(window, () => list.itemsSource?.Count == 0, "删除奖励完成绑定");
                window.SetSelection(mission.id);
                yield return WaitForLayout(window, () => Rewards()?.itemsSource?.Count == 2, "两项奖励完成绑定");
                Undo.IncrementCurrentGroup();
                Rewards().viewController.Move(0, 1);
                Assert.That(mission.rewards.Select(item => item.id), Is.EqualTo(new[] { 402, 401 }));
                Undo.PerformUndo();
                Assert.That(mission.rewards.Select(item => item.id), Is.EqualTo(new[] { 401, 402 }));
                Undo.PerformRedo();
                window.Close();
                table.hideFlags |= HideFlags.NotEditable;
                window = ScriptableObject.CreateInstance<ConfigsWindow>();
                Show(mission.id);
                yield return WaitForLayout(window, () => Rewards()?.worldBound.height > 0, "只读重开");
                Assert.That(Rewards().enabledInHierarchy, Is.False);
                Assert.That(mission.rewards.Select(item => item.id), Is.EqualTo(new[] { 402, 401 }));

                void Show(int id)
                {
                    window.SetCurrentConfigs(table);
                    window.ShowUtility();
                    window.SetSelection(id);
                }

                ListView Rewards() => window.rootVisualElement.Q("domain-rewards")?.Q<ListView>();
            }
            finally
            {
                if (window)
                {
                    window.Close();
                }
                Undo.ClearUndo(empty);
                Object.DestroyImmediate(empty);
                Undo.ClearUndo(mission);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator MissionConditionsFollowTheViewportAndHandOffWheelAtBothEnds()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            try
            {
                mission.parent = table;
                mission.id = 7;
                table.missions.Add(mission);
                table.parameters.Add(new MissionParameter { name = "Ammo", type = MissionParamType.Int });
                for (int i = 0; i < 7; i++)
                {
                    mission.conditions.Add(new MissionCondition { paramName = "Ammo", target = i + 1 });
                }
                window.SetCurrentConfigs(table);
                window.ShowUtility();
                window.position = new Rect(100, 100, 960, 720);
                window.SetSelection(mission.id);
                var outer = window.rootVisualElement.Q<ScrollView>("gameplay-details");
                var list = outer.Q<ListView>("mission-conditions");
                var inner = list.Q<ScrollView>();
                var section = list.GetFirstAncestorOfType<Foldout>();
                list.style.width = 460;
                yield return CheckAllRows(38);
                window.position = new Rect(100, 100, 960, 340);
                yield return WaitForLayout(window, () => list.worldBound.height < 6 * 38 &&
                    inner.verticalScroller.highValue > 38, "只改高度时限制列表");
                outer.ScrollTo(section);
                yield return WaitForLayout(window, () => outer.scrollOffset.y > 0 &&
                    outer.scrollOffset.y < outer.verticalScroller.highValue, "外层滚动位置");
                inner.scrollOffset = Vector2.zero;
                float start = outer.scrollOffset.y;
                Wheel(-1);
                Assert.That(outer.scrollOffset.y, Is.LessThan(start), "内层在顶部时向外传递滚轮");
                float afterUp = outer.scrollOffset.y;
                Wheel(1);
                Assert.That(inner.scrollOffset.y, Is.Positive);
                Assert.That(outer.scrollOffset.y, Is.EqualTo(afterUp), "内层可滚动时不带动外层");
                list.ScrollToItem(6);
                yield return WaitForLayout(window, () => list.GetRootElementForIndex(6) is { } last &&
                    inner.contentViewport.worldBound.Contains(last.worldBound.center), "末项可见");
                inner.verticalScroller.value = inner.verticalScroller.highValue;
                Wheel(1);
                Assert.That(outer.scrollOffset.y, Is.GreaterThan(afterUp), "内层在底部时向外传递滚轮");
                section.value = false;
                yield return WaitForLayout(window, () => section.contentContainer.resolvedStyle.display == DisplayStyle.None,
                    "折叠条件");
                window.position = new Rect(100, 100, 960, 720);
                list.style.width = 236;
                section.value = true;
                yield return CheckAllRows(66);
                list.viewController.Move(6, 0);
                Assert.That(mission.conditions.Select(item => item.target), Is.EqualTo(new[] { 7, 1, 2, 3, 4, 5, 6 }));

                IEnumerator CheckAllRows(int rowHeight)
                {
                    yield return WaitForLayout(window, () => Mathf.Abs(list.worldBound.height - rowHeight * 7) < 1 &&
                        list.GetRootElementForIndex(6)?.worldBound.height > 0, $"七项完整显示，每行 {rowHeight}");
                    Assert.That(inner.verticalScroller.highValue, Is.LessThanOrEqualTo(1));
                    Assert.That(inner.contentViewport.worldBound.Contains(list.GetRootElementForIndex(6).worldBound.center),
                        Is.True);
                }

                void Wheel(float direction)
                {
                    using var evt = WheelEvent.GetPooled(new Event
                    {
                        type = EventType.ScrollWheel,
                        mousePosition = inner.contentViewport.worldBound.center,
                        delta = Vector2.up * direction
                    });
                    evt.target = inner.contentViewport;
                    inner.contentViewport.SendEvent(evt);
                }
            }
            finally
            {
                window.Close();
                Undo.ClearUndo(mission);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        private static IEnumerator WaitForLayout(EditorWindow window, Func<bool> ready, string step)
        {
            double deadline = EditorApplication.timeSinceStartup + 5;
            while (!ready() && EditorApplication.timeSinceStartup < deadline)
            {
                window.Repaint();
                yield return null;
            }
            Assert.That(ready(), Is.True, step);
        }

        [UnityTest]
        public IEnumerator MissionConditionRowsPreserveTargetsAndDraftAcrossWidthChanges()
        {
            var host = ScriptableObject.CreateInstance<PickerHost>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            try
            {
                mission.parent = table;
                table.missions.Add(mission);
                foreach (var type in new[] { MissionParamType.Int, MissionParamType.Float, MissionParamType.Bool })
                {
                    table.parameters.Add(new MissionParameter { name = type.ToString(), type = type });
                }
                for (int i = 0; i < 7; i++)
                {
                    mission.conditions.Add(new MissionCondition { paramName = table.parameters[i % 3].name });
                }
                window.SetCurrentConfigs(table);
                host.ShowUtility();
                host.position = new Rect(100, 100, 960, 520);
                host.Focus();
                using var owner = new SerializedObject(mission);
                using var conditions = owner.FindProperty(nameof(mission.conditions));
                var root = host.rootVisualElement;
                ApplyConditionStyles(root);
                MissionConditionsView.Add(root, window, mission, conditions, () => true);
                var list = root.Q<ListView>("mission-conditions");
                yield return CheckRows(460, 38);
                var add = root.Q<Button>("mission-add-condition");
                Assert.That(add.Q<YLEditorIcon>().ClassListContains("yl-icon-plus"), Is.True);
                Assert.That(add.contentRect.width, Is.GreaterThanOrEqualTo(24));
                list.SetSelection(0);
                var draft = list.GetRootElementForIndex(0).Q<IntegerField>("mission-target");
                draft.SetValueWithoutNotify(27);
                bool focused = false;
                draft.RegisterCallback<FocusInEvent>(_ => focused = true);
                draft.RegisterCallback<FocusOutEvent>(_ => focused = false);
                draft.Focus();
                yield return null;
                Assert.That(focused, Is.True);
                yield return CheckRows(236, 66);
                yield return CheckRows(460, 38);
                Assert.That(list.selectedIndex, Is.Zero);
                Assert.That(list.GetRootElementForIndex(0).Q<IntegerField>("mission-target"), Is.SameAs(draft));
                Assert.That(focused, Is.True);
                Assert.That(draft.value, Is.EqualTo(27));
                Assert.That(mission.conditions[0].target, Is.Zero);

                IEnumerator CheckRows(int width, int height)
                {
                    list.style.width = width;
                    double deadline = EditorApplication.timeSinceStartup + 5;
                    while (EditorApplication.timeSinceStartup < deadline &&
                        (!(list.GetRootElementForIndex(5)?.worldBound.height > 0) ||
                            Mathf.Abs(list.worldBound.width - width) > 1 || Mathf.Abs(list.worldBound.height - height * 6) > 1))
                    {
                        host.Repaint();
                        yield return null;
                    }
                    Assert.That(list.worldBound.width, Is.EqualTo(width).Within(1));
                    Assert.That(list.worldBound.height, Is.EqualTo(height * 6).Within(1));
                    for (int index = 0; index < 6; index++)
                    {
                        var row = list.GetRootElementForIndex(index);
                        Assert.That(row, Is.Not.Null);
                        var name = row.Q("mission-choose-parameter");
                        var arrow = name.Q<YLEditorIcon>();
                        Assert.That(arrow.ClassListContains("yl-icon-down"), Is.True);
                        Assert.That(name.worldBound.Contains(arrow.worldBound.center), Is.True);
                        Assert.That(arrow.pickingMode, Is.EqualTo(PickingMode.Ignore));
                        var more = row.Q("mission-condition-more");
                        Assert.That(more.Q(className: "yl-icon-ellipsis").pickingMode, Is.EqualTo(PickingMode.Ignore));
                        var value = row.Q("mission-target") ?? row.Q("mission-target-false");
                        Assert.That(value, Is.Not.Null);
                        Assert.That(name.worldBound.Overlaps(value.worldBound), Is.False);
                        var slot = row;
                        while (!slot.ClassListContains(BaseVerticalCollectionView.itemUssClassName))
                        {
                            slot = slot.parent;
                        }
                        Assert.That(slot.worldBound.height, Is.EqualTo(height).Within(1));
                        foreach (var field in new[] { name, value })
                        {
                            Assert.That(slot.worldBound.Contains(field.worldBound.center), Is.True);
                            var hit = field.panel.Pick(field.worldBound.center);
                            Assert.That(hit == field || field.Contains(hit), Is.True, $"{width} 点第 {index + 1} 行 {field.name}");
                        }
                    }
                }
            }
            finally
            {
                host.Close();
                Object.DestroyImmediate(window);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator AppendedMissionConditionRemainsVisibleBeyondSixRows()
        {
            var host = ScriptableObject.CreateInstance<PickerHost>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            try
            {
                mission.parent = table;
                table.missions.Add(mission);
                table.parameters.Add(new MissionParameter { name = "Count", type = MissionParamType.Int });
                for (int i = 0; i < 5; i++)
                {
                    mission.conditions.Add(new MissionCondition { paramName = "Count" });
                }
                window.SetCurrentConfigs(table);
                host.ShowUtility();
                host.position = new Rect(100, 100, 460, 520);
                host.Focus();
                using var owner = new SerializedObject(mission);
                using var conditions = owner.FindProperty(nameof(mission.conditions));
                var root = host.rootVisualElement;
                ApplyConditionStyles(root);
                MissionConditionsView.Add(root, window, mission, conditions, () => true);
                for (int count = 6; count <= 20; count++)
                {
                    // Unity 在刚关闭同类型弹窗后会抑制原位置的连点。逐轮等待独立手势，仍用真实按钮和选择器。
                    double readyAt = EditorApplication.timeSinceStartup + .3;
                    var add = root.Q<Button>("mission-add-condition");
                    while (EditorApplication.timeSinceStartup < readyAt)
                    {
                        yield return null;
                    }
                    for (int frame = 0; frame < 60 && !(add.worldBound.height > 0); frame++)
                    {
                        yield return null;
                    }
                    Assert.That(add.enabledInHierarchy, Is.True);
                    var point = add.worldBound.center;
                    Assert.That(add.panel.Pick(point), Is.SameAs(add), $"第 {count} 次添加应命中实际按钮");
                    host.SendEvent(new Event { type = EventType.MouseMove, mousePosition = point });
                    foreach (var type in new[] { EventType.MouseDown, EventType.MouseUp })
                    {
                        host.SendEvent(new Event { type = type, button = 0, clickCount = 1, mousePosition = point });
                    }
                    Assert.That(mission.conditions, Has.Count.EqualTo(count - 1));
                    Assert.That(EditorWindow.focusedWindow, Is.InstanceOf<UnityEditor.PopupWindow>(), $"第 {count} 条");
                    SubmitPicker(host);
                    Assert.That(mission.conditions, Has.Count.EqualTo(count));
                    Assert.That(mission.conditions.Last().paramName, Is.EqualTo("Count"));
                    var list = root.Q<ListView>("mission-conditions");
                    bool IsVisible()
                    {
                        var row = list.GetRootElementForIndex(count - 1);
                        var viewport = list.Q<ScrollView>().contentViewport.worldBound;
                        return row?.worldBound.height > 0 && viewport.Contains(row.worldBound.center);
                    }
                    // 无图形批处理会在一次面板布局间推进多帧，等待真实滚动结果。
                    double deadline = EditorApplication.timeSinceStartup + 5;
                    while (!IsVisible() && EditorApplication.timeSinceStartup < deadline)
                    {
                        host.Repaint();
                        yield return null;
                    }
                    Assert.That(IsVisible(), Is.True, $"新增第 {count} 条后未显示该行。");
                }
            }
            finally
            {
                host.Close();
                Object.DestroyImmediate(window);
                Undo.ClearUndo(mission);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator ConditionEditsRestoreTheActiveRowWithoutStealingTransferredFocus()
        {
            var host = ScriptableObject.CreateInstance<PickerHost>();
            var window = ScriptableObject.CreateInstance<ConfigsWindow>();
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            try
            {
                mission.parent = table;
                table.missions.Add(mission);
                table.parameters.Add(new MissionParameter { name = "Count", type = MissionParamType.Int });
                mission.conditions.Add(new MissionCondition { paramName = "Count", target = 1 });
                mission.conditions.Add(new MissionCondition { paramName = "Count", target = 2 });
                window.SetCurrentConfigs(table);
                host.ShowUtility();
                host.position = new Rect(100, 100, 460, 380);
                host.Focus();
                using var owner = new SerializedObject(mission);
                using var conditions = owner.FindProperty(nameof(mission.conditions));
                var root = host.rootVisualElement;
                ApplyConditionStyles(root);
                var outside = new Button { text = "其他操作" };
                root.Add(outside);
                MissionConditionsView.Add(root, window, mission, conditions, () => true);

                yield return RemoveFirst();
                Assert.That(mission.conditions.Single().target, Is.EqualTo(2));
                yield return WaitFor(() => Row(0)?.Q<Button>("mission-choose-parameter") is Button button &&
                    FocusedLeaf() == button, "移除后聚焦相邻行");

                yield return RemoveFirst();
                Assert.That(mission.conditions, Is.Empty);
                yield return WaitFor(() => FocusedLeaf() == Add(), "移除最后一项后回到添加入口");

                yield return Click(Add);
                Assert.That(mission.conditions, Has.Count.EqualTo(1));
                yield return WaitFor(() => Row(0)?.Q<Button>("mission-choose-parameter") is Button button &&
                    FocusedLeaf() == button, "新增后聚焦新条件");

                yield return Click(Add, transfer: true);
                Assert.That(mission.conditions, Has.Count.EqualTo(2));
                yield return WaitFor(() => Row(1)?.worldBound.height > 0, "第二行完成布局");
                yield return null;
                Assert.That(FocusedLeaf(), Is.SameAs(outside));

                Focusable FocusedLeaf() => GameplayWindowTests.FocusedLeaf(root);

                Button Add() => root.Q<Button>("mission-add-condition");
                VisualElement Row(int index) => root.Q<ListView>("mission-conditions")?.GetRootElementForIndex(index);

                IEnumerator RemoveFirst()
                {
                    yield return Click(() => Row(0)?.Q<Button>("mission-condition-more"));
                    var menu = root.panel.visualTree.Q("workbench-menu");
                    Assert.That(menu, Is.Not.Null);
                    var remove = menu.Query(className: "yl-workbench-menu-row").ToList().Single(row =>
                        row.Q<Label>(className: "yl-workbench-menu-caption").text == "移除条件");
                    yield return WaitFor(() => remove.worldBound.height > 0 &&
                        remove.panel?.Pick(remove.worldBound.center) is { } hit && (hit == remove || remove.Contains(hit)),
                        "移除条件可点击");
                    int before = mission.conditions.Count;
                    var point = remove.worldBound.center;
                    host.SendEvent(new Event { type = EventType.MouseMove, mousePosition = point });
                    host.SendEvent(new Event { type = EventType.MouseDown, mousePosition = point, clickCount = 1 });
                    host.SendEvent(new Event { type = EventType.MouseUp, mousePosition = point, clickCount = 1 });
                    // 菜单关闭后才在所属面板调度命令。批处理中的下一帧可能早于这轮调度。
                    yield return WaitFor(() => menu.panel == null && mission.conditions.Count == before - 1,
                        "菜单关闭并移除一条条件");
                }

                IEnumerator Click(Func<Button> find, bool transfer = false)
                {
                    yield return WaitFor(() => find()?.worldBound.height > 0, "按钮完成布局");
                    var source = find();
                    source.Focus();
                    yield return WaitFor(() => FocusedLeaf() == source, "源按钮获得焦点");
                    var point = source.worldBound.center;
                    foreach (var type in new[] { EventType.MouseDown, EventType.MouseUp })
                    {
                        host.SendEvent(new Event { type = type, button = 0, clickCount = 1, mousePosition = point });
                    }
                    if (source == Add())
                    {
                        SubmitPicker(host);
                    }
                    if (transfer)
                    {
                        outside.Focus();
                    }
                }

                IEnumerator WaitFor(Func<bool> ready, string step)
                {
                    double deadline = EditorApplication.timeSinceStartup + 5;
                    while (!ready() && EditorApplication.timeSinceStartup < deadline)
                    {
                        host.Repaint();
                        yield return null;
                    }
                    Assert.That(ready(), Is.True, $"{step}，当前焦点：{FocusedLeaf()}");
                }
            }
            finally
            {
                host.Close();
                Object.DestroyImmediate(window);
                Undo.ClearUndo(mission);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator MatchingByParameterDescriptionShowsWhyTheCandidateMatched()
        {
            var host = ScriptableObject.CreateInstance<PickerHost>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var original = new MissionCondition { paramName = "拥有钥匙" };
            mission.parent = table;
            table.missions.Add(mission);
            mission.conditions.Add(original);
            table.parameters.Add(new MissionParameter { name = "拥有钥匙", type = MissionParamType.Bool });
            table.parameters.Add(new MissionParameter { name = "进度", description = "已经点亮的灯塔总数" });
            using var owner = new SerializedObject(mission);
            using var conditions = owner.FindProperty(nameof(mission.conditions));
            using var property = conditions.GetArrayElementAtIndex(0);
            var picker = new SelectParamPopWindow(280, table, property);
            try
            {
                host.ShowUtility();
                host.position = new Rect(100, 100, 280, 240);
                var root = host.rootVisualElement;
                picker.BuildContent(root);
                var search = root.Q<ToolbarSearchField>("parameter-picker-search");
                var list = root.Q<ListView>("parameter-picker-list");
                search.value = "灯塔";
                Assert.That(list.itemsSource.Count, Is.EqualTo(1));
                for (int frame = 0; frame < 60 && !(list.GetRootElementForIndex(0)?.worldBound.height > 0); frame++)
                {
                    yield return null;
                }
                var row = list.GetRootElementForIndex(0);
                Assert.That(row, Is.Not.Null);
                var summary = row.Query<Label>().ToList().Single(label => label.text?.Contains("灯塔") == true);
                Assert.That(summary.worldBound.height, Is.GreaterThan(0), "说明命中时应直接展示匹配依据。");
                Assert.That(summary.worldBound.yMax, Is.LessThanOrEqualTo(row.worldBound.yMax),
                    "不能裁掉说明下沿。");
                Assert.That(original.paramName, Is.EqualTo("拥有钥匙"));
            }
            finally
            {
                picker.OnClose();
                host.Close();
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        [Test]
        public void ParameterPickerMarksOnlyUniqueValidBindingsAcrossTheWholeTable()
        {
            var host = ScriptableObject.CreateInstance<PickerHost>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var condition = new MissionCondition { paramName = "抵达" };
            var item = new MissionParameter { name = "抵达", type = MissionParamType.Bool, description = "只命中这一项" };
            mission.parent = table;
            table.missions.Add(mission);
            mission.conditions.Add(condition);
            table.parameters.Add(item);
            using var owner = new SerializedObject(mission);
            using var conditions = owner.FindProperty(nameof(mission.conditions));
            using var property = conditions.GetArrayElementAtIndex(0);
            var picker = new SelectParamPopWindow(280, table, property);
            try
            {
                host.ShowUtility();
                var root = host.rootVisualElement;
                picker.BuildContent(root);
                var search = root.Q<ToolbarSearchField>("parameter-picker-search");
                var list = root.Q<ListView>("parameter-picker-list");
                var row = list.makeItem();
                CheckMark(true);
                table.parameters.Add(new MissionParameter { name = "抵达" });
                search.value = "只命中";
                CheckMark(false);
                table.parameters.RemoveAt(1);
                item.type = (MissionParamType)999;
                search.value = "";
                CheckMark(false);
                item.type = MissionParamType.Int;
                item.name = "";
                condition.paramName = "";
                search.value = "只命中";
                CheckMark(false);
                Assert.That(condition.paramName, Is.Empty);

                void CheckMark(bool expected)
                {
                    Assert.That(list.itemsSource.Count, Is.EqualTo(1));
                    list.bindItem(row, 0);
                    var mark = row.Q<YLEditorIcon>("parameter-picker-current");
                    Assert.That(mark.ClassListContains("yl-icon-check"), Is.True);
                    Assert.That(mark.style.visibility.value, Is.EqualTo(expected ? Visibility.Visible : Visibility.Hidden));
                    Assert.That(row[row.childCount - 1], Is.SameAs(mark));
                    Assert.That(mark.style.flexShrink.value, Is.Zero);
                }
            }
            finally
            {
                picker.OnClose();
                host.Close();
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        [UnityTest]
        public IEnumerator ParameterPickerRevalidatesRowOwnerAndCandidateAtSubmit()
        {
            var host = ScriptableObject.CreateInstance<PickerHost>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var other = ScriptableObject.CreateInstance<MissionsConfig>();
            try
            {
                host.ShowUtility();
                table.missions.Add(mission);
                mission.parent = table;
                var condition = new MissionCondition { paramName = "旧", compareType = CompareType.Less, target = 5 };
                var choice = new MissionParameter { name = "抵达", type = MissionParamType.Bool };
                mission.conditions.Add(condition);
                table.parameters.Add(new MissionParameter { name = "旧", type = MissionParamType.Int });
                table.parameters.Add(choice);
                yield return Submit(() => { }, false, "旧");
                yield return Submit(() => { }, false, "旧", KeyCode.KeypadEnter);
                yield return Submit(() => { }, false, "旧", KeyCode.None);
                yield return Submit(() => { }, false, "Bool", KeyCode.Escape);
                var previous = table.parameters[0];
                yield return Submit(() => table.parameters[0] = new MissionParameter { name = "旧" }, false);
                table.parameters[0] = previous;
                yield return Submit(() => mission.conditions[0] = new MissionCondition { paramName = "替代" }, false);
                Assert.That(mission.conditions[0].paramName, Is.EqualTo("替代"));
                mission.conditions[0] = condition;
                yield return Submit(() => mission.parent = other, false);
                mission.parent = table;
                yield return Submit(() => table.parameters.Remove(choice), false);
                table.parameters.Add(choice);
                yield return Submit(() => choice.name = "已改名", false);
                choice.name = "抵达";
                yield return Submit(() => table.parameters.Add(new MissionParameter { name = "抵达" }), false);
                table.parameters.RemoveAt(2);
                yield return Submit(() => { }, true);
                Assert.That(mission.conditions[0].paramName, Is.EqualTo("抵达"));
                Assert.That(mission.conditions[0].compareType, Is.EqualTo(CompareType.Equals));
                var applied = mission.conditions[0];
                Assert.That(applied.target, Is.Zero);
                var runtime = choice.CloneConfiguration();
                try
                {
                    applied.Bind(runtime);
                    Assert.That(applied.IsMet, Is.True);
                    runtime.Value = 1;
                    Assert.That(applied.IsMet, Is.False);
                }
                finally
                {
                    applied.Dispose();
                }
                Undo.PerformUndo();
                Assert.That(mission.conditions[0].paramName, Is.EqualTo("旧"));
                Assert.That(mission.conditions[0].compareType, Is.EqualTo(CompareType.Less));
                Assert.That(mission.conditions[0].target, Is.EqualTo(5));
                Undo.PerformRedo();
                Assert.That(mission.conditions[0].paramName, Is.EqualTo("抵达"));
                Assert.That(mission.conditions[0].compareType, Is.EqualTo(CompareType.Equals));
                Assert.That(mission.conditions[0].target, Is.Zero);

                IEnumerator Submit(Action beforeSubmit, bool accepted,
                    string filter = "Bool", KeyCode key = KeyCode.Return)
                {
                    host.rootVisualElement.Clear();
                    using var owner = new SerializedObject(mission);
                    using var conditions = owner.FindProperty(nameof(mission.conditions));
                    using var property = conditions.GetArrayElementAtIndex(0);
                    var picker = new SelectParamPopWindow(280, table, property);
                    int writes = 0;
                    try
                    {
                        picker.Applied = () => writes++;
                        picker.BuildContent(host.rootVisualElement);
                        var search = host.rootVisualElement.Q<ToolbarSearchField>("parameter-picker-search");
                        search.value = filter;
                        var list = host.rootVisualElement.Q<ListView>("parameter-picker-list");
                        Assert.That(list.itemsSource.Count, Is.EqualTo(1));
                        // 2022 将键盘事件路由给已聚焦的控件，即使事件显式设置了 target。
                        host.Focus();
                        for (int i = 0; i < 60 && !(list.GetRootElementForIndex(0)?.worldBound.height > 0); i++)
                        {
                            yield return null;
                        }
                        Assert.That(list.GetRootElementForIndex(0)?.worldBound.height, Is.GreaterThan(0));
                        search.Focus();
                        host.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.DownArrow });
                        Assert.That(list.selectedIndex, Is.Zero);
                        Assert.That(mission.conditions[0].target, Is.EqualTo(5));
                        beforeSubmit();
                        int before = EditorUtility.GetDirtyCount(mission);
                        if (key == KeyCode.None)
                        {
                            var point = list.GetRootElementForIndex(0).worldBound.center;
                            foreach (var action in new[] { EventType.MouseDown, EventType.MouseUp })
                            {
                                host.SendEvent(new Event { type = action, mousePosition = point, clickCount = 1 });
                            }
                        }
                        else
                        {
                            host.SendEvent(new Event { type = EventType.KeyDown, keyCode = key });
                            host.SendEvent(new Event { type = EventType.KeyUp, keyCode = key });
                        }
                        Assert.That(writes, Is.EqualTo(accepted ? 1 : 0));
                        if (!accepted)
                        {
                            Assert.That(EditorUtility.GetDirtyCount(mission), Is.EqualTo(before));
                            Assert.That(condition.paramName, Is.EqualTo("旧"));
                            Assert.That(condition.compareType, Is.EqualTo(CompareType.Less));
                            Assert.That(condition.target, Is.EqualTo(5));
                        }
                    }
                    finally
                    {
                        picker.OnClose();
                    }
                }
            }
            finally
            {
                host.Close();
                Undo.ClearUndo(mission);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
                Object.DestroyImmediate(other);
            }
        }

        [TestCase(MissionParamType.Bool, 0f)]
        [TestCase(MissionParamType.Bool, 1f)]
        [TestCase(MissionParamType.Int, 5f)]
        [TestCase(MissionParamType.Float, 1.5f)]
        public void SelectingParameterPreservesCompatibleTarget(MissionParamType type, float target)
        {
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            try
            {
                mission.conditions.Add(new MissionCondition { paramName = "旧", target = target });
                using var owner = new SerializedObject(mission);
                using var conditions = owner.FindProperty(nameof(mission.conditions));
                using var property = conditions.GetArrayElementAtIndex(0);
                SelectParamPopWindow.Apply(property, new MissionParameter { name = "新", type = type });
                Assert.That(mission.conditions[0].paramName, Is.EqualTo("新"));
                Assert.That(mission.conditions[0].target, Is.EqualTo(target));
            }
            finally
            {
                Undo.ClearUndo(mission);
                Object.DestroyImmediate(mission);
            }
        }

        [TestCase("reorder")]
        [TestCase("rebind")]
        [TestCase("replace")]
        [TestCase("detach")]
        public void ParameterTreeRejectsChangedTargetAtOriginalPropertyPath(string change)
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            try
            {
                mission.parent = table;
                table.missions.Add(mission);
                table.parameters.Add(new MissionParameter { name = "方向" });
                table.parameters.Add(new MissionParameter { name = "速度" });
                mission.conditions.Add(new MissionCondition { paramName = "速度", target = 2 });
                mission.conditions.Add(new MissionCondition { paramName = "速度", target = 7 });
                using var owner = new SerializedObject(mission);
                using var conditions = owner.FindProperty(nameof(mission.conditions));
                using var property = conditions.GetArrayElementAtIndex(0);
                var tree = new ParameterTree(table, property);
                tree.Reload();
                switch (change)
                {
                    case "reorder":
                        mission.conditions.Reverse();
                        break;
                    case "rebind":
                        mission.conditions[0].paramName = "外部新值";
                        break;
                    case "replace":
                        table.parameters[1] = new MissionParameter { name = "速度" };
                        break;
                    case "detach":
                        table.missions.Remove(mission);
                        break;
                }
                owner.Update();
                string before = EditorJsonUtility.ToJson(mission);
                int version = EditorUtility.GetDirtyCount(mission);
                tree.Choose(0);
                Assert.That(EditorJsonUtility.ToJson(mission), Is.EqualTo(before));
                Assert.That(EditorUtility.GetDirtyCount(mission), Is.EqualTo(version));
            }
            finally
            {
                Undo.ClearUndo(mission);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        [Test]
        public void ExistingParameterTreePreservesComparisonAndTargetOnReselect()
        {
            var table = ScriptableObject.CreateInstance<MissionsConfig>();
            var mission = ScriptableObject.CreateInstance<MissionConfigData>();
            try
            {
                mission.parent = table;
                table.missions.Add(mission);
                table.parameters.Add(new MissionParameter { name = "Ammo", type = MissionParamType.Int });
                table.parameters.Add(new MissionParameter { name = "Count", type = MissionParamType.Int });
                mission.conditions.Add(new MissionCondition
                {
                    paramName = "Ammo",
                    compareType = CompareType.Less,
                    target = 5
                });
                using var owner = new SerializedObject(mission);
                using var conditions = owner.FindProperty(nameof(mission.conditions));
                using var property = conditions.GetArrayElementAtIndex(0);
                var tree = new ParameterTree(table, property);
                tree.Reload();
                int writes = 0;
                tree.Applied += () => writes++;
                int before = EditorUtility.GetDirtyCount(mission);
                tree.Choose(0);
                Assert.That(mission.conditions[0].compareType, Is.EqualTo(CompareType.Less));
                Assert.That(mission.conditions[0].target, Is.EqualTo(5));
                Assert.That(writes, Is.Zero);
                Assert.That(EditorUtility.GetDirtyCount(mission), Is.EqualTo(before));
                tree.Choose(1);
                Assert.That(writes, Is.EqualTo(1));
                Assert.That(mission.conditions[0].paramName, Is.EqualTo("Count"));
                Assert.That(mission.conditions[0].compareType, Is.EqualTo(CompareType.Greater));
            }
            finally
            {
                Undo.ClearUndo(mission);
                Object.DestroyImmediate(mission);
                Object.DestroyImmediate(table);
            }
        }

        private sealed class ParameterTree : ParamPopupTreeView
        {
            internal ParameterTree(MissionsConfig table, SerializedProperty condition)
                : base(new UnityEditor.IMGUI.Controls.TreeViewState(), table, condition)
            {
            }

            internal void Choose(int index) => SingleClickedItem(index);
        }

        private sealed class PickerHost : EditorWindow
        {
        }
    }
}
