using System;
using System.Linq;
using UnityEditor;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Skill;

namespace YLFramework.Editor.Skill
{
    /// <summary>只编辑当前技能的关联 ID，不创建或删除目标资产。</summary>
    internal static class SkillLinksView
    {
        internal static Action Add(VisualElement parent, SkillsConfig table, SkillConfigData owner,
            Func<bool> isCurrent, Action<int> changed)
        {
            var section = new Foldout { name = "skill-links", value = false };
            section.AddToClassList("yl-form-section");
            section.AddToClassList("yl-card");
            parent.Add(section);
            int[] displayed = null;
            Refresh();
            return () =>
            {
                if (owner.simultaneousSkillIds.SequenceEqual(displayed))
                {
                    section.Q<ListView>()?.RefreshItems();
                }
                else
                {
                    Refresh();
                }
            };

            void Refresh(int reveal = -1)
            {
                bool restoreFocus = GameplayWindowView.ClearReferences(section);
                // 已弹出的选择器保留发起时的快照，外部项目变更只与最近一次绑定的列表比较。
                var original = owner.simultaneousSkillIds.ToArray();
                displayed = original;
                section.text = $"可同时释放的技能（{original.Length}）";
                if (original.Length == 0)
                {
                    var empty = new Label("尚未添加关联技能。");
                    empty.AddToClassList("yl-muted");
                    section.Add(empty);
                }
                else
                {
                    var list = new ListView
                    {
                        name = "skill-links-list",
                        makeItem = () => new LinkRow(),
                        bindItem = (row, index) =>
                        {
                            int id = original[index];
                            var matches = table.skills.Where(item => item && item.id == id).ToArray();
                            var target = matches.Length == 1 ? matches[0] : null;
                            bool hasTarget = target && target != owner && (!target.parent || target.parent == table);
                            string text = hasTarget ? CustomSkillConfigDataSkillGui.GetChoiceLabel(target) : $"失效引用（ID {id}）";
                            ((LinkRow)row).Bind(text, hasTarget, button => Choose(button, index), () => Edit(index, -1));
                        },
                        unbindItem = (row, _) => ((LinkRow)row).Unbind()
                    };
                    GameplayWindowView.AddReferenceList(section, list, original, CanEdit(), Edit);
                }

                var add = new Button { name = "skill-link-add", text = "添加技能 ▾" };
                add.AddToClassList("yl-secondary");
                YLEditorMenu.BindTrigger(add);
                add.clicked += () => Choose(add, -1);
                section.Add(add);
                section.SetEnabled(CanEdit());
                GameplayWindowView.RevealReference(section, add, reveal, restoreFocus);

                bool CanEdit() => ReferenceEquals(displayed, original) && isCurrent() && table && (!owner.parent || owner.parent == table) &&
                    DomainRootInspectorGUI.CanEdit(table) && DomainRootInspectorGUI.CanEdit(owner) &&
                    owner.simultaneousSkillIds.SequenceEqual(original);

                void Choose(Button anchor, int index)
                {
                    if (!CanEdit())
                    {
                        return;
                    }
                    var menu = new YLEditorMenu();
                    bool any = false;
                    foreach (var skill in CustomSkillConfigDataSkillGui.Choices(table, owner))
                    {
                        any = true;
                        int id = skill.id;
                        menu.Add(CustomSkillConfigDataSkillGui.GetChoiceLabel(skill), () =>
                        {
                            if (!CanEdit() || !skill || skill.id != id)
                            {
                                return;
                            }
                            int version = EditorUtility.GetDirtyCount(owner);
                            if (CustomSkillConfigDataSkillGui.ApplyChoice(table, owner, skill, index,
                                    index < 0 ? null : original[index]))
                            {
                                changed(version);
                                Refresh(index < 0 ? original.Length : index);
                            }
                        });
                    }
                    if (!any)
                    {
                        const string NoChoice = "当前配表没有其他可关联的技能";
                        menu.Add(NoChoice, null, NoChoice);
                    }
                    if (any)
                    {
                        menu.OpenSearch(anchor, "skill-link-search", "搜索技能名称或 ID", "没有匹配的技能");
                    }
                    else
                    {
                        menu.Open(anchor);
                    }
                }

                void Edit(int source, int destination)
                {
                    if (!CanEdit())
                    {
                        if (isCurrent())
                        {
                            Refresh();
                        }
                        return;
                    }
                    int version = EditorUtility.GetDirtyCount(owner);
                    using var serialized = new SerializedObject(owner);
                    using var ids = serialized.FindProperty(nameof(owner.simultaneousSkillIds));
                    if (destination == -1)
                    {
                        ids.DeleteArrayElementAtIndex(source);
                    }
                    else
                    {
                        ids.MoveArrayElement(source, destination);
                    }
                    if (!owner.parent)
                    {
                        using var root = serialized.FindProperty(nameof(owner.parent));
                        root.objectReferenceValue = table;
                    }
                    if (serialized.ApplyModifiedProperties())
                    {
                        changed(version);
                    }
                    Refresh(destination < 0 ? source : destination);
                }
            }
        }

        private sealed class LinkRow : VisualElement
        {
            private readonly Button _choice = new() { name = "skill-link-choice", enableRichText = false };
            private Action<Button> _choose;
            private Action _remove;

            internal LinkRow()
            {
                AddToClassList("yl-form-row");
                _choice.displayTooltipWhenElided = false;
                _choice.clicked += () => _choose?.Invoke(_choice);
                YLEditorMenu.BindTrigger(_choice);
                Add(_choice);
                Add(new Button(() => _remove?.Invoke()) { text = "移除", tooltip = "只移除引用，保留技能资产。" });
            }

            internal void Bind(string text, bool hasTarget, Action<Button> choose, Action remove)
            {
                _choice.EnableInClassList("yl-warning", !hasTarget);
                _choice.text = text + "  ▾";
                _choice.tooltip = hasTarget ? "更换关联技能 · " + text : text + "，可重新选择技能或移除引用。";
                _choose = choose;
                _remove = remove;
            }

            internal void Unbind()
            {
                _choice.text = _choice.tooltip = null;
                _choose = null;
                _remove = null;
            }
        }
    }
}
