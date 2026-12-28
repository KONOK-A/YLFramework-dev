using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Mission;
using PopupWindow = UnityEditor.PopupWindow;

namespace YLFramework.Editor.Mission
{
    /// <summary>任务完成条件。行和弹窗都核对原条件对象，重排后不把输入交给同位置的新条件。</summary>
    internal static class MissionConditionsView
    {
        private static void TrackLayout(VisualElement section, ListView list)
        {
            var viewport = section.GetFirstAncestorOfType<ScrollView>()?.contentViewport;
            list.Q<ScrollView>().nestedInteractionKind = ScrollView.NestedInteractionKind.ForwardScrolling;
            list.RegisterCallback<GeometryChangedEvent>(Resize);
            if (viewport != null)
            {
                list.RegisterCallback<AttachToPanelEvent>(_ =>
                {
                    viewport.RegisterCallback<GeometryChangedEvent>(Resize);
                    section.RegisterCallback<GeometryChangedEvent>(Resize);
                });
                list.RegisterCallback<DetachFromPanelEvent>(_ =>
                {
                    viewport.UnregisterCallback<GeometryChangedEvent>(Resize);
                    section.UnregisterCallback<GeometryChangedEvent>(Resize);
                });
            }

            void Resize(GeometryChangedEvent evt)
            {
                if (!(list.layout.width > 0))
                {
                    return;
                }

                bool narrow = list.layout.width < 280;
                if (narrow != list.ClassListContains("mission-narrow"))
                {
                    list.EnableInClassList("mission-narrow", narrow);
                    list.fixedItemHeight = narrow ? 66 : 38;
                    // Unity 为新行设置高度，但已挂载的拖拽外层可能沿用旧值。只同步当前可复用的行槽。
                    list.Query(className: BaseVerticalCollectionView.itemUssClassName)
                        .ForEach(slot => slot.style.height = list.fixedItemHeight);
                }

                if (viewport == null || !(viewport.layout.height > 0))
                {
                    GameplayWindowView.SetReferenceHeight(list);
                    return;
                }

                // 保留标题、重置开关和底部操作，允许卡片底部留白滚出视口。短窗至少能在两行之间拖动。
                float controls = section.layout.height - list.layout.height - section.resolvedStyle.paddingBottom;
                int rows = Mathf.FloorToInt((viewport.layout.height - controls) / list.fixedItemHeight);
                GameplayWindowView.SetReferenceHeight(list, Math.Max(2, rows));
            }
        }

        internal static void Add(VisualElement parent, ConfigsWindow window, MissionConfigData data,
            SerializedProperty conditions, Func<bool> isCurrent, Action<int> changed = null)
        {
            var table = window.CurrentMissionConfig;
            var content = new VisualElement();
            parent.Add(content);
            Refresh();

            void Refresh(int reveal = -1, bool restorePickerFocus = false)
            {
                bool restoreFocus = GameplayWindowView.ClearReferences(content) || restorePickerFocus;
                var original = data.conditions.ToArray();
                bool hasParameters = table.parameters.Any(item => item != null);
                ListView list = null;
                if (original.Length > 0)
                {
                    list = new ListView
                    {
                        name = "mission-conditions",
                        makeItem = () => new VisualElement
                        {
                            style = { flexGrow = 1, height = Length.Percent(100), justifyContent = Justify.Center }
                        },
                        bindItem = Bind
                    };
                    TrackLayout(parent, list);
                    GameplayWindowView.AddReferenceList(content, list, original, CanEdit(), Edit, rowHeight: 38);
                }
                var add = new Button
                {
                    name = hasParameters ? "mission-add-condition" : "mission-create-parameter",
                    text = hasParameters ? "条件" : "新建参数",
                    tooltip = hasParameters ? "选择参数后添加一项，需全部满足" : "先创建参数，再绑定条件"
                };
                if (hasParameters)
                {
                    YLEditorIcon.Leading(add, "plus");
                    add.style.minWidth = 62;
                }
                add.clicked += () =>
                {
                    if (!CanEdit())
                    {
                        return;
                    }
                    if (!hasParameters)
                    {
                        window.CreateForCondition(data, -1);
                        return;
                    }
                    Pick(add, -1);
                };
                add.AddToClassList("yl-secondary");
                add.SetEnabled(CanEdit());
                var actions = new VisualElement();
                actions.AddToClassList("yl-form-row");
                actions.AddToClassList("yl-form-next");
                actions.Add(add);
                if (original.Length > 1)
                {
                    var all = new Label($"{original.Length} 项均需满足");
                    all.AddToClassList("yl-muted");
                    all.style.marginLeft = 8;
                    actions.Add(all);
                }
                content.Add(actions);
                GameplayWindowView.RevealReference(content, add, reveal, restoreFocus);

                bool CanEdit() => isCurrent() && window.CurrentMissionConfig == table &&
                    (!data.parent || data.parent == table) && DomainRootInspectorGUI.CanEdit(table) &&
                    DomainRootInspectorGUI.CanEdit(data) && data.conditions.SequenceEqual(original);

                void Edit(int from, int to)
                {
                    if (!CanEdit())
                    {
                        return;
                    }
                    int version = EditorUtility.GetDirtyCount(data);
                    conditions.serializedObject.UpdateIfRequiredOrScript();
                    if (to < 0)
                    {
                        conditions.DeleteArrayElementAtIndex(from);
                    }
                    else
                    {
                        conditions.MoveArrayElement(from, to);
                    }
                    conditions.serializedObject.ApplyModifiedProperties();
                    changed?.Invoke(version);
                    Refresh(to < 0 ? from : to);
                }

                void Pick(Button anchor, int index)
                {
                    if (!CanEdit() || anchor.panel == null)
                    {
                        return;
                    }
                    var bounds = anchor.worldBound;
                    float width = Mathf.Max(240, bounds.width);
                    int version = EditorUtility.GetDirtyCount(data);
                    SelectParamPopWindow picker;
                    if (index < 0)
                    {
                        picker = new SelectParamPopWindow(width, table, data);
                    }
                    else
                    {
                        conditions.serializedObject.UpdateIfRequiredOrScript();
                        using var condition = conditions.GetArrayElementAtIndex(index);
                        picker = new SelectParamPopWindow(width, table, condition);
                    }
                    picker.MayApply = () => anchor.panel != null && CanEdit();
                    picker.Applied = () =>
                    {
                        if (!isCurrent())
                        {
                            return;
                        }
                        changed?.Invoke(version);
                        conditions.serializedObject.Update();
                        Refresh(index < 0 ? original.Length : index, restorePickerFocus: true);
                    };
                    PopupWindow.Show(bounds, picker);
                }

                void Bind(VisualElement row, int index)
                {
                    // 每次条件变更都会创建新的列表快照。同一快照切换行高时，保留原控件的焦点与未提交输入。
                    if (row.userData is int bound && bound == index)
                    {
                        return;
                    }
                    row.userData = index;
                    row.Clear();
                    var source = original[index];
                    var parameter = MissionParameters.Resolve(table, source?.paramName);
                    var currentType = parameter?.type;
                    var name = source?.paramName;
                    var line = new VisualElement();
                    line.AddToClassList("mission-rule");
                    row.Add(line);
                    var choose = new Button
                    {
                        name = "mission-choose-parameter",
                        text = parameter?.name ?? (string.IsNullOrEmpty(name) ? "选择参数" : $"缺失 · {name}"),
                        enableRichText = false,
                        tooltip = parameter == null ? "重新选择有效参数，或新建同名参数恢复条件" :
                            $"{parameter.name} · {parameter.type}\n{parameter.description}".TrimEnd()
                    };
                    YLEditorIcon.Dropdown(choose);
                    choose.EnableInClassList("mission-missing", parameter == null);
                    choose.clicked += () => Pick(choose, index);
                    choose.SetEnabled(source != null && CanEdit() && hasParameters);
                    line.Add(choose);

                    var values = new VisualElement();
                    values.AddToClassList("mission-values");
                    values.AddToClassList("yl-form-row");
                    values.SetEnabled(CanEdit());
                    line.Add(values);
                    var more = new Button { name = "mission-condition-more", tooltip = "条件操作" };
                    more.Add(new YLEditorIcon("ellipsis", 16));
                    YLEditorMenu.BindTrigger(more);
                    more.clicked += ShowMenu;
                    line.Add(more);

                    bool IsBound() => row.Contains(line) && CanEdit() && currentType == parameter?.type &&
                        source?.paramName == name && MissionParameters.Resolve(table, name) == parameter;

                    void ShowMenu()
                    {
                        var menu = new YLEditorMenu();
                        if (parameter != null)
                        {
                            menu.Add("查看参数", () =>
                            {
                                if (isCurrent() && MissionParameters.Resolve(table, name) == parameter &&
                                    data.conditions.SequenceEqual(original) && source.paramName == name)
                                {
                                    window.LocateParameter(name);
                                }
                            });
                            menu.AddSeparator();
                        }
                        string reason = CanEdit() ? null : "当前任务不可编辑";
                        if (original.Length > 1)
                        {
                            menu.Add("上移", () => Move(index - 1), reason ?? (index == 0 ? "已在首行" : null));
                            menu.Add("下移", () => Move(index + 1),
                                reason ?? (index == original.Length - 1 ? "已在末行" : null));
                            menu.AddSeparator();
                        }
                        menu.Add("移除条件", () => Move(-1), reason, isDangerous: true);
                        menu.Open(more);

                        void Move(int to)
                        {
                            if (IsBound())
                            {
                                Edit(index, to);
                            }
                        }
                    }

                    if (parameter == null)
                    {
                        if (source == null)
                        {
                            values.Add(new Label("请移除失效条件"));
                            return;
                        }
                        var create = new Button(() =>
                        {
                            if (IsBound())
                            {
                                window.CreateForCondition(data, index);
                            }
                        })
                        {
                            name = "mission-create-parameter",
                            text = "新建参数"
                        };
                        values.Add(create);
                        return;
                    }

                    conditions.serializedObject.UpdateIfRequiredOrScript();
                    using var current = conditions.GetArrayElementAtIndex(index);
                    if (parameter.type == MissionParamType.Bool)
                    {
                        Label invalid = null;
                        if (!MissionParameters.IsBooleanTarget(source.target))
                        {
                            invalid = new Label($"原值 {source.target:R} 无效")
                            {
                                name = "mission-invalid-target",
                                tooltip = "目标取整后不是 0 或 1，条件无法满足。请选择新值。"
                            };
                            line.Insert(1, invalid);
                            line.AddToClassList("mission-invalid");
                        }
                        var yes = new Button { name = "mission-target-true", text = "True" };
                        var no = new Button { name = "mission-target-false", text = "False" };
                        values.Add(yes);
                        values.Add(no);
                        yes.clicked += () => SetBool(1);
                        no.clicked += () => SetBool(0);
                        UpdateBool();
                        return;

                        void SetBool(int next)
                        {
                            if (!IsBound())
                            {
                                return;
                            }
                            Write(nameof(source.target), field => field.floatValue = next);
                            UpdateBool();
                        }

                        void UpdateBool()
                        {
                            int value = Mathf.RoundToInt(source.target);
                            yes.EnableInClassList("mission-active", value == 1);
                            no.EnableInClassList("mission-active", value == 0);
                            if (value is 0 or 1)
                            {
                                invalid?.RemoveFromHierarchy();
                                line.RemoveFromClassList("mission-invalid");
                            }
                        }
                    }

                    using var comparison = current.FindPropertyRelative(nameof(source.compareType));
                    var choices = CustomMissionConfigDataCompleteConditionGui.ComparisonChoices(comparison, parameter.type,
                        out var labels, out _, out _);
                    var select = new YLEditorMenu.SelectField<int>(null, choices, comparison.enumValueIndex,
                        value => choices.Contains(value) ? labels[choices.IndexOf(value)] : "无效比较")
                    {
                        name = "mission-comparison"
                    };
                    YLEditorForm.AddField(values, select, comparison.enumValueIndex, SetComparison);
                    select.tooltip = "选择比较符";
                    if (parameter.type == MissionParamType.Int)
                    {
                        YLEditorForm.AddField(values, new IntegerField { name = "mission-target", tooltip = "目标值" },
                            Mathf.RoundToInt(source.target), number => SetTarget(number));
                    }
                    else
                    {
                        YLEditorForm.AddField(values, new FloatField { name = "mission-target", tooltip = "目标值" },
                            source.target, SetTarget);
                    }

                    void SetComparison(int value) => Write(nameof(source.compareType), field => field.enumValueIndex = value);
                    void SetTarget(float value) => Write(nameof(source.target), field => field.floatValue = value);

                    void Write(string path, Action<SerializedProperty> change)
                    {
                        if (!IsBound())
                        {
                            return;
                        }
                        int version = EditorUtility.GetDirtyCount(data);
                        conditions.serializedObject.UpdateIfRequiredOrScript();
                        using var condition = conditions.GetArrayElementAtIndex(index);
                        using var field = condition.FindPropertyRelative(path);
                        change(field);
                        if (conditions.serializedObject.ApplyModifiedProperties())
                        {
                            changed?.Invoke(version);
                        }
                    }
                }
            }
        }
    }
}
