using System;
using UnityEditor;
using UnityEngine.UIElements;
using YLFramework.Buff;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Buff
{
    /// <summary>编辑 Buff 内的有序引用。弹窗回调仅对打开时的同一条目和原始序列生效。</summary>
    internal static class BuffEffectsView
    {
        internal static Action Add(VisualElement parent, BuffsConfig table, BuffConfigData data,
            Func<bool> isCurrent, Action<int> changed)
        {
            var section = new Foldout { name = "buff-effects", value = true };
            section.AddToClassList("yl-form-section");
            section.AddToClassList("yl-card");
            parent.Add(section);
            EffectData[] displayed = null;
            Refresh();
            return () =>
            {
                if (EntryOrder.Matches(data.effects, displayed))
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
                var original = data.effects.ToArray();
                displayed = original;
                section.text = $"关联效果（{original.Length}）";
                bool editable = CanEdit();
                if (original.Length == 0)
                {
                    var label = new Label("尚未添加关联效果。");
                    label.AddToClassList("yl-muted");
                    section.Add(label);
                }
                else
                {
                    var list = new ListView
                    {
                        name = "buff-effects-list",
                        makeItem = () => new EffectRow(),
                        bindItem = (row, index) => ((EffectRow)row).Bind(original[index], editable,
                            button => Choose(button, index), () => Edit(index, -1)),
                        unbindItem = (row, _) => ((EffectRow)row).Unbind()
                    };
                    GameplayWindowView.AddReferenceList(section, list, original, editable, Edit);
                }

                var actions = new VisualElement();
                actions.AddToClassList("yl-form-row");
                var add = new Button { name = "buff-effect-add", text = "添加效果 ▾" };
                add.AddToClassList("yl-secondary");
                YLEditorMenu.BindTrigger(add);
                add.clicked += () => Choose(add, -1);
                add.SetEnabled(editable);
                actions.Add(add);
                actions.Add(new Button(() => EffectConfigsWindow.OpenEffect(null)) { text = "打开效果配置" });
                section.Add(actions);
                GameplayWindowView.RevealReference(section, add, reveal, restoreFocus);

                bool CanEdit() => ReferenceEquals(displayed, original) && isCurrent() && DomainRootInspectorGUI.CanEdit(table) &&
                    DomainRootInspectorGUI.CanEdit(data) && (!data.parent || data.parent == table) &&
                    table.buffs.Contains(data) && EntryOrder.Matches(data.effects, original);

                void Choose(Button anchor, int index)
                {
                    if (!CanEdit())
                    {
                        return;
                    }
                    UnityEditor.PopupWindow.Show(anchor.worldBound, new SelectEffectPopWindow(effect =>
                    {
                        if (section.panel == null || !CanEdit())
                        {
                            return;
                        }
                        int version = EditorUtility.GetDirtyCount(data);
                        if (CustomBuffConfigDataEffectsGui.ApplyEffect(data, index, original, effect, table))
                        {
                            changed(version);
                            Refresh(index < 0 ? original.Length : index);
                        }
                    }, index < 0 ? null : original[index]));
                }

                void Edit(int source, int destination)
                {
                    if (CanEdit())
                    {
                        int version = EditorUtility.GetDirtyCount(data);
                        using var serialized = new SerializedObject(data);
                        using var effects = serialized.FindProperty(nameof(data.effects));
                        if (destination < 0)
                        {
                            using var item = effects.GetArrayElementAtIndex(source);
                            item.objectReferenceValue = null;
                            effects.DeleteArrayElementAtIndex(source);
                        }
                        else
                        {
                            effects.MoveArrayElement(source, destination);
                        }
                        if (!data.parent)
                        {
                            using var root = serialized.FindProperty(nameof(data.parent));
                            root.objectReferenceValue = table;
                        }
                        if (serialized.ApplyModifiedProperties())
                        {
                            changed(version);
                        }
                    }
                    if (isCurrent())
                    {
                        Refresh(destination < 0 ? source : destination);
                    }
                }
            }
        }

        private sealed class EffectRow : VisualElement
        {
            private readonly Button _choice = new() { name = "buff-effect-choice", enableRichText = false };
            private readonly Button _open = new() { name = "buff-effect-open", text = "编辑" };
            private readonly Button _remove = new() { name = "buff-effect-remove", text = "移除", tooltip = "只移除引用，保留效果资产。" };
            private EffectData _effect;
            private Action<Button> _choose;
            private Action _unlink;

            internal EffectRow()
            {
                AddToClassList("yl-form-row");
                _choice.displayTooltipWhenElided = false;
                YLEditorMenu.BindTrigger(_choice);
                _choice.clicked += () => _choose?.Invoke(_choice);
                _open.clicked += () =>
                {
                    if (_effect)
                    {
                        EffectConfigsWindow.OpenEffect(_effect);
                    }
                };
                _remove.clicked += () => _unlink?.Invoke();
                Add(_choice);
                Add(_open);
                Add(_remove);
            }

            internal void Bind(EffectData effect, bool editable, Action<Button> choose, Action unlink)
            {
                _effect = effect;
                _choose = choose;
                _unlink = unlink;
                string title = effect ? $"{effect.effectName} · ID {effect.id}" : "未设置或引用失效";
                _choice.EnableInClassList("yl-warning", !effect);
                _choice.text = title + "  ▾";
                _choice.tooltip = effect ? $"更换关联效果 · {title}\n{effect.description}" : "可重新选择效果或移除此引用。";
                _open.tooltip = effect ? $"在效果配置中编辑 · {title}" : "请先选择有效的效果。";
                _choice.SetEnabled(editable);
                _open.SetEnabled(effect);
                _remove.SetEnabled(editable);
            }

            internal void Unbind()
            {
                _choice.text = _choice.tooltip = _open.tooltip = null;
                _effect = null;
                _choose = null;
                _unlink = null;
            }
        }
    }
}
