#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using YLFramework.Attributes;
using YLFramework.Skill;

namespace YLFramework.Editor.Skill
{
    /// <summary>编辑当前技能的同时释放列表，候选限于同一张配表。</summary>
    public class CustomSkillConfigDataSkillGui : CustomPropertyGui
    {
        private bool _showSkills;
        private ReorderableList _skillList;
        private SerializedProperty _property;
        private SkillsConfig _root;
        private int _removeIndex = -1;

        /// <summary>展示现有引用，新增或替换时直接选择有效候选，避免插入临时 ID。</summary>
        /// <param name="simultaneousSkillIdsProperty">当前技能定义中的并行技能 ID 列表。</param>
        public override void OnPropertyGui(SerializedProperty simultaneousSkillIdsProperty)
        {
            if (_property != simultaneousSkillIdsProperty)
            {
                _property = simultaneousSkillIdsProperty;
                _skillList = new ReorderableList(_property.serializedObject, _property,
                    draggable: true, displayHeader: false, displayAddButton: false, displayRemoveButton: false)
                {
                    headerHeight = 1,
                    footerHeight = 0,
                    elementHeight = EditorGUIUtility.singleLineHeight + 4f,
                    drawElementCallback = DrawRow
                };
            }

            using var parent = _property.serializedObject.FindProperty(nameof(SkillConfigData.parent));
            _root = (SkillsConfig)parent.objectReferenceValue;
            string title = $"可同时释放的技能（{_property.arraySize}）";
            bool changed = GUI.changed;
            _showSkills = EditorGUILayout.BeginFoldoutHeaderGroup(_showSkills, new GUIContent(title, _property.tooltip));
            EditorGUILayout.EndFoldoutHeaderGroup();
            GUI.changed = changed;
            if (!_showSkills)
            {
                return;
            }

            if (_property.arraySize != 0)
            {
                _skillList.DoLayoutList();
            }
            if (_removeIndex >= 0 && _removeIndex < _property.arraySize)
            {
                _property.DeleteArrayElementAtIndex(_removeIndex);
                _skillList.index = Mathf.Min(_removeIndex, _property.arraySize - 1);
            }
            _removeIndex = -1;
            bool canChoose = _root && _root.skills != null;
            if (!canChoose)
            {
                EditorGUILayout.HelpBox("找不到所属配表，无法选择关联技能。仍可移除已有项。", MessageType.Warning);
            }
            else if (_property.arraySize == 0)
            {
                EditorGUILayout.LabelField("尚未添加关联技能。", EditorStyles.wordWrappedMiniLabel);
            }

            using (new EditorGUI.DisabledScope(!canChoose))
            {
                var rect = EditorGUILayout.GetControlRect(false);
                if (EditorGUI.DropdownButton(rect, new GUIContent("＋ 添加技能"), FocusType.Keyboard))
                {
                    ShowChoices(rect, -1, null);
                }
            }
        }

        private void DrawRow(Rect rect, int index, bool isActive, bool isFocused)
        {
            if (index < 0 || index >= _property.arraySize)
            {
                return;
            }

            using var item = _property.GetArrayElementAtIndex(index);
            int id = item.intValue;
            var owner = (SkillConfigData)_property.serializedObject.targetObject;
            var skill = _root && _root.skills != null ? _root.skills.Find(entry => entry && entry.id == id) : null;
            string title = skill && skill != owner ? GetChoiceLabel(skill) : $"失效引用（ID {id}）";
            string tooltip = skill == owner ? "不能关联当前技能。" :
                skill ? title : "当前配表中找不到此 ID，可重新选择或移除。";
            var content = new GUIContent(title, tooltip);
            using var scope = new EditorGUI.PropertyScope(rect, content, item);
            rect.y += 2f;
            rect.height = EditorGUIUtility.singleLineHeight;
            float removeWidth = Mathf.Min(48f, rect.width * 0.35f);
            var removeRect = new Rect(rect.xMax - removeWidth, rect.y, removeWidth, rect.height);
            rect.width = Mathf.Max(0f, rect.width - removeWidth - 4f);
            using (new EditorGUI.DisabledScope(!_root || _root.skills == null))
            {
                if (EditorGUI.DropdownButton(rect, content, FocusType.Keyboard))
                {
                    ShowChoices(rect, index, id);
                }
            }
            if (GUI.Button(removeRect, new GUIContent("移除", "仅移除当前关联。")))
            {
                _removeIndex = index;
                GUI.changed = true;
            }
        }

        private void ShowChoices(Rect rect, int index, int? originalId)
        {
            var owner = (SkillConfigData)_property.serializedObject.targetObject;
            var root = _root;
            var window = EditorWindow.focusedWindow;
            var menu = new GenericMenu();
            bool hasCandidate = false;
            foreach (var skill in Choices(root, owner))
            {
                hasCandidate = true;
                menu.AddItem(new GUIContent(GetChoiceLabel(skill).Replace("/", "／")), false,
                    () =>
                    {
                        if (ApplyChoice(root, owner, skill, index, originalId) && window)
                        {
                            window.Repaint();
                        }
                    });
            }
            if (!hasCandidate)
            {
                menu.AddDisabledItem(new GUIContent("当前配表没有其他可关联的技能"));
            }
            menu.DropDown(rect);
        }

        internal static IEnumerable<SkillConfigData> Choices(SkillsConfig root, SkillConfigData owner)
        {
            var used = new HashSet<int>(owner.simultaneousSkillIds) { owner.id };
            var candidates = root.skills.Where(skill => skill);
            foreach (var group in candidates.GroupBy(skill => skill.id))
            {
                // 重复 ID 在运行时不可解析，不能用列表中的第一个对象猜测关联目标。
                var skill = group.First();
                if (group.Count() == 1 && (!skill.parent || skill.parent == root) && used.Add(group.Key))
                {
                    yield return skill;
                }
            }
        }

        internal static bool ApplyChoice(SkillsConfig root, SkillConfigData owner, SkillConfigData skill, int index,
            int? originalId)
        {
            // 菜单可能在一次 GUI 绘制结束后提交，重新验证引用和原始行，避免使用已经释放的游标。
            if (!root || !owner || !skill || owner == skill || (owner.parent && owner.parent != root) ||
                root.skills == null || !root.skills.Contains(owner) || !Choices(root, owner).Contains(skill))
            {
                return false;
            }
            using var serialized = new SerializedObject(owner);
            using var ids = serialized.FindProperty(nameof(SkillConfigData.simultaneousSkillIds));
            if (index < 0)
            {
                index = ids.arraySize;
                ids.InsertArrayElementAtIndex(index);
            }
            else if (index >= ids.arraySize || owner.simultaneousSkillIds[index] != originalId)
            {
                return false;
            }

            using var entry = ids.GetArrayElementAtIndex(index);
            entry.intValue = skill.id;
            using var parent = serialized.FindProperty(nameof(SkillConfigData.parent));
            if (!parent.objectReferenceValue)
            {
                parent.objectReferenceValue = root;
            }
            return serialized.ApplyModifiedProperties();
        }

        internal static string GetChoiceLabel(SkillConfigData skill) =>
            $"{(string.IsNullOrWhiteSpace(skill.skillName) ? skill.name : skill.skillName)} · ID {skill.id}";
    }
}
#endif
