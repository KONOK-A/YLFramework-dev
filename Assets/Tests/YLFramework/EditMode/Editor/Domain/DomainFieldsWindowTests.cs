using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using YLFramework.Attributes;
using YLFramework.Buff;
using YLFramework.Editor.Buff;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Equipment;
using YLFramework.Mission;
using YLFramework.Skill;
using YLFramework.Tests.Extensions.Shared;
using EquipmentWindow = YLFramework.Editor.Equipment.ConfigsWindow;
using MissionWindow = YLFramework.Editor.Mission.ConfigsWindow;
using Object = UnityEngine.Object;
using SkillWindow = YLFramework.Editor.Skill.ConfigsWindow;

namespace YLFramework.Tests.Extensions.Domain
{
    public sealed class GameplayWindowTests
    {
        // ListView 会将公开焦点重定向到列表，断言需要区分各行实际获得焦点的子按钮。
        internal static Focusable FocusedLeaf(VisualElement root) =>
            (Focusable)typeof(FocusController).GetMethod("GetLeafFocusedElement",
                BindingFlags.Instance | BindingFlags.NonPublic).Invoke(root.focusController, null);

        private sealed class DashSkill : SkillConfigData
        {
            [Tooltip("连续施放的最大次数")] public int charges = 2;
            public bool pierceTargets = true;
            [Header("位移参数")]
            [UnityEngine.Range(1, 12)] public float moveDistance = 6;
            public Vector2 launchOffset = new(0, 0.5f);
            public float minimumTravelDistanceAfterBreakingStealth = 1.5f;
        }

        private sealed class HasteBuff : BuffConfigData
        {
            public int stackLimit = 3;
            public float speedMultiplier = 1.25f;
            public bool refreshOnHit = true;
        }

        [Serializable]
        private sealed class Waypoint
        {
            public string landmark = "北岸";
            public Vector3 position = new(15, 0, 8);
        }

        private sealed class BeaconMission : MissionConfigData
        {
            public int rewardCount = 5;
            public List<Waypoint> route = new() { new Waypoint() };
            [TextArea(2, 4)] public string hint = "沿石阶走到塔顶，\n再拉下灯室的开关。";
        }

        private enum AimMode
        {
            [InspectorName("在移动中瞄准时优先跟随上一次锁定的目标")]
            TrackPrevious
        }

        private sealed class Longbow : EquipmentConfigData
        {
            public int attackPower = 32;
            public KeyCode aimKey = KeyCode.LeftShift;
            public AimMode aimMode = AimMode.TrackPrevious;
            public Sprite reticle = null;
        }

        private sealed class WindShield : EffectData
        {
            public int shieldPoints = 120;
            public Color shieldColor = new(0.45f, 0.8f, 1);
        }

        private readonly List<ScriptableObject> _owned = new();
        private Action _restoreSettings;

        [UnityTest, Category("YL.Window")]
        public IEnumerator Skill()
        {
            var table = Create<SkillsConfig>();
            table.displayName = "游侠技能";
            var skill = Create<DashSkill>();
            // 内存配表只属于测试，编辑序列化字段时不能让 Unity 标脏宿主场景。
            table.hideFlags = HideFlags.DontSaveInEditor;
            skill.hideFlags = HideFlags.DontSaveInEditor;
            skill.parent = table;
            skill.id = 1101;
            skill.skillName = "踏风";
            skill.description = "向前冲刺一段距离。";
            skill.cooldownSeconds = 6;
            table.skills.Add(skill);
            var other = Create<SkillConfigData>();
            other.parent = table;
            other.id = 1102;
            other.skillName = "回旋斩";
            table.skills.Add(other);
            var window = Create<SkillWindow>();
            window.SetCurrentConfigs(table);
            window.SetSelection(skill.id);
            return CheckSelection(window, skill.id, skill.skillName, "gameplay-skill", nameof(skill.charges), skill);
        }

        [UnityTest, Category("YL.Window")]
        public IEnumerator Buff()
        {
            var table = Create<BuffsConfig>();
            table.displayName = "战斗状态";
            var buff = Create<HasteBuff>();
            buff.parent = table;
            buff.id = 2101;
            buff.buffName = "疾行";
            buff.description = "短时间内提升移动速度。";
            buff.duration = 5;
            table.buffs.Add(buff);
            var window = Create<BuffConfigsWindow>();
            window.SetCurrentConfigs(table);
            window.SetSelection(buff.id);
            return CheckSelection(window, buff.id, buff.buffName, "gameplay-buff", nameof(buff.stackLimit));
        }

        [UnityTest, Category("YL.Window")]
        public IEnumerator Mission()
        {
            var table = Create<MissionsConfig>();
            table.displayName = "山谷委托";
            var mission = Create<BeaconMission>();
            mission.parent = table;
            mission.id = 3101;
            mission.missionName = "点亮灯塔";
            mission.description = "沿山路抵达北岸，点亮灯塔。";
            table.missions.Add(mission);
            var window = Create<MissionWindow>();
            window.SetCurrentConfigs(table);
            window.SetSelection(mission.id);
            return CheckSelection(window, mission.id, mission.missionName,
                "gameplay-mission", nameof(mission.rewardCount));
        }

        [UnityTest, Category("YL.Window")]
        public IEnumerator Equipment()
        {
            var table = Create<EquipmentsConfig>();
            table.displayName = "旅途装备";
            var item = Create<Longbow>();
            item.parent = table;
            item.id = 4101;
            item.equipmentName = "巡林长弓";
            item.description = "适合山地巡逻的轻型长弓。";
            table.Equipments.Add(item);
            var window = Create<EquipmentWindow>();
            window.SetCurrentConfigs(table);
            window.SetSelection(item.id);
            return CheckSelection(window, item.id, item.equipmentName, "gameplay-equipment", nameof(item.attackPower));
        }

        [UnityTest, Category("YL.Window")]
        public IEnumerator Effect()
        {
            var effect = Create<WindShield>();
            effect.id = 5101;
            effect.effectName = "风之庇护";
            effect.description = "为目标施加短暂的护盾。";

            // 效果窗口首次读取空登记时会扫描资产并保存项目设置。预填两份内存登记，再临时替换缓存。
            var settings = Create<BuffSystemSettings>();
            const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(BuffSystemSettings).GetField("allEffectDatas", Fields).SetValue(settings,
                new List<EffectData> { effect });
            typeof(BuffSystemSettings).GetField("allEffectDataWithType", Fields).SetValue(settings,
                new List<GroupEffectData> { new GroupEffectData { effectDatas = { effect } } });
            var cache = typeof(ProjectSettingsScriptableObject<BuffSystemSettings>)
                .GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic);
            var previous = cache.GetValue(null);
            _restoreSettings = () => cache.SetValue(null, previous);
            cache.SetValue(null, settings);
            var window = Create<EffectConfigsWindow>();
            return CheckSelection(window, effect.id, effect.effectName, "gameplay-effect", nameof(effect.shieldPoints));
        }

        private static IEnumerator CheckSelection(EditorWindow window, int id, string title, string captureName,
            string fieldName, DashSkill skill = null)
        {
            try
            {
                window.ShowUtility();
                window.position = new Rect(80, 80, 1050, 620);
                var root = window.rootVisualElement;
                if (window is EquipmentWindow)
                {
                    // 只切换该测试窗口内容的主题，保留用户的 Editor 皮肤。
                    YLEditorTheme.SetDark(root, false);
                }
                bool isEffect = window is EffectConfigsWindow;
                int index = isEffect ? 1 : 0;
                var entries = root.Q(isEffect ? "effect-tree" : "gameplay-entries") as BaseVerticalCollectionView;
                var details = root.Q<ScrollView>("gameplay-details");
                Assert.That(entries, Is.Not.Null);
                Assert.That(details, Is.Not.Null);
                for (int frame = 0; frame < 90; frame++)
                {
                    window.Repaint();
                    yield return null;
                    if (entries.GetRootElementForIndex(index)?.worldBound.height > 0 && details.worldBound.width > 0)
                    {
                        break;
                    }
                }
                // 几何完成时，窗口的第一帧可能尚未提交给图形设备。
                window.Repaint();
                yield return null;
                Assert.That(entries.selectedIndex, Is.EqualTo(index));
                Assert.That(entries.GetRootElementForIndex(index)?.worldBound.height, Is.Positive);
                Assert.That(details.worldBound.width, Is.Positive);
                Assert.That(details.worldBound.xMin, Is.GreaterThanOrEqualTo(entries.worldBound.xMax - 1));
                Assert.That(root.Q<Label>("gameplay-name").text, Is.EqualTo(title));
                Assert.That(root.Q<Label>("gameplay-id").text, Is.EqualTo($"ID {id}"));
                yield return ShowExtension(window, details, fieldName, captureName);
                if (skill)
                {
                    var charges = details.Q("domain-charges").Q<IntegerField>();
                    Assert.That(charges.value, Is.EqualTo(2));
                    Assert.That(details.Q("domain-pierceTargets").Q<Toggle>().value, Is.True);
                    Assert.That(details.Q("domain-launchOffset").Q<Vector2Field>().value, Is.EqualTo(skill.launchOffset));
                    Assert.That(details.Q("domain-moveDistance").Q<Slider>().value, Is.EqualTo(skill.moveDistance));
                    Assert.That(details.Q("domain-minimumTravelDistanceAfterBreakingStealth").Q<FloatField>()
                        .labelElement.isElided, Is.False, "过长的业务名应换行显示。");
                    charges.Focus();
                    yield return null;
                    charges.value = 3;
                    charges.Blur();
                    yield return null;
                    Assert.That(skill.charges, Is.EqualTo(3));
                    var skills = (SkillWindow)window;
                    skills.SetSelection(skill.parent.skills[1].id);
                    Assert.That(details.Q("domain-charges"), Is.Null);
                    Assert.That(details.Q<TextField>("domain-skillName").value, Is.EqualTo("回旋斩"));
                    skills.SetSelection(skill.id);
                    window.position = new Rect(80, 80, 350, 620);
                    yield return ShowExtension(window, details, fieldName, captureName + "-compact");
                    Assert.That(root.ClassListContains("gameplay-compact"), Is.True);
                    var compactNumber = details.Q("domain-charges").Q<IntegerField>();
                    Assert.That(compactNumber.value, Is.EqualTo(3));
                    var offset = details.Q("domain-launchOffset").Q<Vector2Field>();
                    var range = details.Q("domain-moveDistance").Q<Slider>();
                    Assert.That(range.labelElement.isElided, Is.False, "紧凑滑块应保留完整标签。");
                    Assert.That(offset.labelElement.worldBound.yMax, Is.LessThanOrEqualTo(
                        offset.Q<FloatField>().worldBound.yMin + 1), "向量分量在紧凑布局中使用整行宽度。");
                    compactNumber.Focus();
                    yield return null;
                    window.position = new Rect(80, 80, 300, 620);
                    for (int frame = 0; frame < 30 && details.worldBound.width > 310; frame++)
                    {
                        yield return null;
                    }
                    yield return null;
                    Assert.That(details.Q("domain-charges").Q<IntegerField>(), Is.SameAs(compactNumber));
                    Assert.That(compactNumber.labelElement.worldBound.yMax,
                        Is.LessThanOrEqualTo(compactNumber.Q(className: "unity-base-field__input").worldBound.yMin + 1));
                    Assert.That(compactNumber.value, Is.EqualTo(3));
                }
            }
            finally
            {
                window.Close();
            }
        }

        private static IEnumerator ShowExtension(EditorWindow window, ScrollView details, string fieldName, string name)
        {
            var property = details.Q("domain-" + fieldName);
            Assert.That(property, Is.InstanceOf<UnityEditor.UIElements.PropertyField>());
            var section = property.GetFirstAncestorOfType<Foldout>();
            Assert.That(section.text, Is.EqualTo("自定义属性"));
            for (int frame = 0; frame < 90 && !(property.Q<IntegerField>()?.worldBound.height > 0); frame++)
            {
                window.Repaint();
                yield return null;
            }
            details.ScrollTo(section);
            window.Repaint();
            yield return null;
            var number = property.Q<IntegerField>();
            Assert.That(number.worldBound.height, Is.Positive);
            Assert.That(details.contentViewport.worldBound.Overlaps(number.worldBound), Is.True);
            CheckLayout(window, details, section, number);
            yield return YLFramework.Testing.Editor.YLTestEntry.CaptureSettledWindow(window, name, number);
        }

        private static void CheckLayout(EditorWindow window, ScrollView details, Foldout section, IntegerField number)
        {
            const string Input = "unity-base-field__input";
            var input = number.Q(className: Input).worldBound;
            var label = number.labelElement.worldBound;
            bool compact = window.rootVisualElement.ClassListContains("gameplay-compact");
            Assert.That(input.width, Is.Positive.And.LessThanOrEqualTo(113));
            Assert.That(input.xMax, Is.LessThanOrEqualTo(details.contentViewport.worldBound.xMax + 1));
            Assert.That(label.width, Is.Positive);
            if (!compact || label.yMax > input.yMin + 1)
            {
                var id = details.Q<IntegerField>(window is EffectConfigsWindow ? "effect-id" : "domain-id");
                Assert.That(label.width, Is.EqualTo(compact ? 96 : 122).Within(1));
                Assert.That(input.xMin, Is.EqualTo(id.Q(className: Input).worldBound.xMin).Within(1));
            }
            if (window is SkillWindow)
            {
                var slider = details.Q("domain-moveDistance").Q<Slider>();
                var range = slider.Q(className: Input);
                var value = slider.Q<TextField>();
                Assert.That(range.worldBound.width, Is.InRange(160, 362));
                Assert.That(value.worldBound.width, Is.GreaterThanOrEqualTo(48));
                Assert.That(value.worldBound.xMax, Is.LessThanOrEqualTo(range.worldBound.xMax + 1));
                var vector = details.Q("domain-launchOffset").Q<Vector2Field>();
                Assert.That(vector.Q(className: Input).worldBound.width, Is.InRange(160, 362));
                var components = vector.Query<FloatField>().ToList();
                Assert.That(components, Has.Count.EqualTo(2));
                foreach (var component in components)
                {
                    Assert.That(component.Q(className: Input).worldBound.width, Is.GreaterThan(32));
                }
            }
            if (window is EquipmentWindow)
            {
                var source = details.Q("domain-equipmentType").Q(className: "yl-select-box");
                Assert.That(source.worldBound.width, Is.InRange(100, 242));
                Assert.That(source.Q<Label>().isElided, Is.False);
                var key = details.Q("domain-aimKey").Q(className: Input);
                Assert.That(key.worldBound.width, Is.InRange(100, 242));
                Assert.That(key.worldBound.xMin, Is.EqualTo(input.xMin).Within(1));
                var mode = details.Q("domain-aimMode").Q(className: Input);
                Assert.That(mode.worldBound.width, Is.GreaterThan(key.worldBound.width));
                Assert.That(mode.worldBound.xMax, Is.LessThanOrEqualTo(details.contentViewport.worldBound.xMax + 1));
                Assert.That(mode.Q<TextElement>().isElided, Is.False);
                Assert.That(details.Q("domain-reticle").Q(className: Input).worldBound.width,
                    Is.GreaterThan(key.worldBound.width));
            }
            if (window is EffectConfigsWindow)
            {
                var color = details.Q("domain-shieldColor").Q(className: Input);
                Assert.That(color.worldBound.width, Is.InRange(110, 182));
                Assert.That(color.worldBound.xMin, Is.EqualTo(input.xMin).Within(1));
            }
            if (window is SkillWindow or BuffConfigsWindow or MissionWindow)
            {
                var binding = details.Query<Foldout>().Where(f => f.text == "脚本绑定").First();
                Assert.That(binding, Is.Not.Null);
                Assert.That(binding.worldBound.yMin, Is.GreaterThanOrEqualTo(section.worldBound.yMax - 1));
            }
        }

        private T Create<T>() where T : ScriptableObject
        {
            var instance = ScriptableObject.CreateInstance<T>();
            _owned.Add(instance);
            return instance;
        }

        [TearDown]
        public void TearDown()
        {
            _restoreSettings?.Invoke();
            _restoreSettings = null;
            for (int i = _owned.Count - 1; i >= 0; i--)
            {
                if (_owned[i])
                {
                    Object.DestroyImmediate(_owned[i]);
                }
            }
            _owned.Clear();
        }
    }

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

        [UnityTest, Category("YL.Window")]
        public IEnumerator IconPreviewFollowsItsAddressAndStaysIndependentOfTheEquipmentSource()
        {
            const string Path = "Icons/Weapons/Bow.png";
            var table = ScriptableObject.CreateInstance<EquipmentsConfig>();
            var item = ScriptableObject.CreateInstance<EquipmentConfigData>();
            table.Equipments.Add(item);
            item.parent = table;
            item.id = 103;
            item.name = item.id.ToString();
            item.icon.projectName = "ui";
            item.icon.iconName = Path;
            item.projectName = "models";
            item.assetName = "Weapons/Bow";
            var window = ScriptableObject.CreateInstance<E0ReorderableTestWindow>();
            var previous = EditorAssetTool.PreviewResolver;
            try
            {
                int queries = 0;
                var script = MonoScript.FromScriptableObject(table);
                EditorAssetTool.PreviewResolver = (project, path) =>
                {
                    queries++;
                    return project == "ui" && path == Path ? script : null;
                };
                window.ShowUtility();
                window.position = new Rect(80, 80, 540, 450);
                var root = window.rootVisualElement;
                Assert.That(YLEditorTheme.Apply(root), Is.True);
                using var fields = new DomainFields(item, (_, _) => { }, table);
                var basic = fields.AddSection(root, "基础信息", "icon");
                fields.AddSection(root, "来源设置", "equipmentType", "projectName", "assetName");
                var icon = root.Q<Foldout>("domain-icon");
                Assert.That(icon.text, Does.EndWith("Weapons/Bow.png"));
                Assert.That(icon.tooltip, Is.EqualTo("ui/" + Path));
                Assert.That(queries, Is.Zero, "收起的图标字段不应查询资产。");
                icon.value = true;
                var locate = icon.Q<Button>("domain-preview");
                var projectField = icon.Q<TextField>("domain-icon.projectName");
                var pathField = icon.Q<TextField>("domain-icon.iconName");
                Assert.That(projectField.isDelayed && pathField.isDelayed, Is.True);
                Assert.That(locate.userData, Is.SameAs(script));
                yield return null;
                Assert.That(locate.worldBound.height, Is.Positive);
                Assert.That(locate.worldBound.xMin, Is.GreaterThan(pathField.parent.Q<Button>().worldBound.xMax));
                CheckPicker(projectField, "chevron-right");
                CheckPicker(pathField, "circle-dot");
                CheckPicker(root.Q<TextField>("domain-projectName"), "chevron-right");
                CheckPicker(root.Q<TextField>("domain-assetName"), "circle-dot");

                void CheckPicker(TextField field, string glyph)
                {
                    var box = field.Q(className: "unity-base-field__input");
                    var button = field.parent.Q<Button>();
                    Assert.That(button.worldBound.center.y, Is.EqualTo(box.worldBound.center.y).Within(1));
                    Assert.That(button.worldBound.xMax, Is.EqualTo(box.worldBound.xMax).Within(1));
                    Assert.That(button.worldBound.width, Is.EqualTo(26).Within(1));
                    Assert.That(box.resolvedStyle.paddingRight, Is.GreaterThanOrEqualTo(26));
                    Assert.That(button.tooltip, Does.Contain(field.label));
                    Assert.That(button.Q(className: "yl-icon-" + glyph), Is.Not.Null);
                    Assert.That(root.panel.Pick(button.worldBound.center), Is.SameAs(button));
                    var textHit = root.panel.Pick(box.LocalToWorld(box.contentRect.center));
                    Assert.That(textHit == box || box.Contains(textHit), Is.True);
                }
                Assert.That(locate.worldBound.height, Is.EqualTo(locate.worldBound.width).Within(1));
                Assert.That(pathField.worldBound.xMax, Is.EqualTo(projectField.worldBound.xMax).Within(1));

                var picker = pathField.parent.Q<Button>();
                picker.Focus();
                yield return null;
                window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Return });
                window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Return });
                yield return null;
                Assert.That(root.panel.visualTree.Q("workbench-menu"), Is.Not.Null);
                window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Escape });
                window.SendEvent(new Event { type = EventType.KeyUp, keyCode = KeyCode.Escape });
                yield return null;
                Assert.That(root.panel.visualTree.Q("workbench-menu"), Is.Null);
                Assert.That(item.icon.iconName, Is.EqualTo(Path));

                var image = locate.Q<Image>().image;
                int beforeDetach = queries;
                basic.RemoveFromHierarchy();
                Assert.That(icon.panel, Is.Null);
                root.Insert(0, basic);
                Assert.That(icon.panel, Is.SameAs(root.panel));
                Assert.That(icon.value, Is.True);
                Assert.That(icon.text, Does.EndWith("Weapons/Bow.png"));
                Assert.That(icon.tooltip, Is.EqualTo("ui/" + Path));
                Assert.That(pathField.value, Is.EqualTo(Path));
                Assert.That(locate.userData, Is.SameAs(script));
                Assert.That(locate.Q<Image>().image, Is.SameAs(image));
                Assert.That(queries, Is.EqualTo(beforeDetach));

                projectField.value = "missing";
                Assert.That(locate.enabledSelf, Is.False);
                Assert.That(locate.userData, Is.Null);
                Assert.That(icon.Q<Label>("domain-preview-issue").text, Does.Contain("资源预览失败"));
                icon.value = false;
                Assert.That(icon.text, Does.Contain("预览失败"));
                icon.value = true;
                projectField.value = "ui";
                Assert.That(locate.userData, Is.SameAs(script));
                pathField.value = "Icons/Rewards/Bow.png";
                Assert.That(locate.userData, Is.Null);
                Assert.That(icon.text, Does.EndWith("Rewards/Bow.png"));
                pathField.value = Path;
                Assert.That(locate.userData, Is.SameAs(script));

                var source = root.Q<YLEditorMenu.SelectField<int>>("domain-equipmentType");
                source.value = (int)EquipmentType.Script;
                root.Q<TextField>("domain-assetName").value = "ignored";
                Assert.That(item.assetName, Is.EqualTo("Weapons/Bow"));
                Assert.That(root.Q<TextField>("domain-assetName").value, Is.EqualTo(item.assetName));
                source.value = (int)EquipmentType.Asset;
                Assert.That(item.projectName, Is.EqualTo("models"));
                Assert.That(item.icon.projectName, Is.EqualTo("ui"));
                Assert.That(item.icon.iconName, Is.EqualTo(Path));
                Assert.That(locate.userData, Is.SameAs(script));
                table.Equipments.Remove(item);
                pathField.value = "late-edit";
                Assert.That(item.icon.iconName, Is.EqualTo(Path));
                Assert.That(pathField.value, Is.EqualTo(Path));
                fields.Dispose();
                Assert.That(locate.enabledSelf, Is.False);
                Assert.That(locate.userData, Is.Null);
                Assert.That(locate.Q<Image>().image, Is.Null);
                root.Clear();
                Assert.That(locate.userData, Is.Null);
                Assert.That(locate.Q<Image>().image, Is.Null);
            }
            finally
            {
                EditorAssetTool.PreviewResolver = previous;
                window.Close();
                Undo.ClearUndo(item);
                Object.DestroyImmediate(item);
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
