using System;
using System.Linq;
using UnityEditor;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{
    /// <summary>参数内联保存在任务配表中，提交时核对原对象和位置后才获取序列化属性。</summary>
    internal static class ParameterFields
    {
        internal static void Review(VisualElement parent, MissionParameters.ParameterChange request, Action commit,
            bool restoreName)
        {
            parent.Clear();
            if (request.Impact == null)
            {
                commit();
                return;
            }
            string prefix = restoreName ? "parameter-rebind-" : "parameter-type-";
            var message = YLEditorForm.AddIssue(parent, prefix + "impact", warning: true);
            YLEditorForm.SetIssue(message, request.Impact);
            var buttons = new VisualElement();
            buttons.AddToClassList("yl-form-row");
            parent.Add(buttons);
            buttons.Add(new Button(parent.Clear) { name = prefix + "cancel", text = "取消" });
            buttons.Add(new Button(() =>
            {
                parent.Clear();
                commit();
            })
            {
                name = prefix + "confirm",
                text = restoreName ? "确认恢复引用" : "仅改类型"
            });
        }

        internal static void Add(VisualElement parent, MissionsConfig table, MissionParameter item, int slot,
            MissionParameters commands, Func<bool> isCurrent, Action changed)
        {
            var basics = new Foldout { text = "参数设置", value = true };
            basics.AddToClassList("yl-card");
            basics.AddToClassList("yl-form-section");
            parent.Add(basics);

            var name = new TextField("名称") { name = "parameter-name", isDelayed = true };
            string displayedName = item.name;
            Label error = null;
            var renameReview = new VisualElement();
            YLEditorForm.AddField(basics, name, displayedName, value =>
            {
                if (!CanEdit())
                {
                    return;
                }
                renameReview.Clear();
                if (displayedName != item.name)
                {
                    displayedName = item.name;
                    name.SetValueWithoutNotify(displayedName);
                    YLEditorForm.SetIssue(error, "参数名称已在其他位置修改，已恢复最新名称。请核对后重新输入。");
                    changed();
                    return;
                }
                if (value == item.name)
                {
                    return;
                }
                name.SetValueWithoutNotify(item.name);
                if (string.IsNullOrWhiteSpace(value) || table.parameters.Any(entry => entry?.name == value))
                {
                    YLEditorForm.SetIssue(error, "名称须非空且在表内唯一。");
                    return;
                }
                var request = new MissionParameters.ParameterChange(table, item, slot, item.type, value);
                Review(renameReview, request, () =>
                {
                    if (!CanEdit() || !commands.Rename(item, value, request))
                    {
                        YLEditorForm.SetIssue(error, "参数或引用已变化，请检查名称及引用任务是否可写。");
                        return;
                    }
                    displayedName = item.name;
                    name.SetValueWithoutNotify(item.name);
                    YLEditorForm.SetIssue(error, null);
                    changed();
                }, restoreName: true);
            });
            error = YLEditorForm.AddIssue(basics, "parameter-name-error");
            YLEditorForm.SetIssue(error, null);
            basics.Add(renameReview);

            var description = new TextField { name = "parameter-description", multiline = true };
            description.style.whiteSpace = WhiteSpace.Normal;
            description.style.minHeight = 48;
            description.style.flexShrink = 0;
            description.SetValueWithoutNotify(item.description);
            description.RegisterValueChangedCallback(evt =>
                Edit(nameof(item.description), field => field.stringValue = evt.newValue));
            var caption = new Label("描述");
            caption.AddToClassList("yl-form-label");
            caption.AddToClassList("yl-form-next");
            basics.Add(caption);
            basics.Add(description);

            var types = Enum.GetValues(typeof(MissionParamType)).Cast<MissionParamType>().ToList();
            var typeField = new YLEditorMenu.SelectField<MissionParamType>("类型", types, item.type,
                MissionParameterInspector.GetTypeLabel)
            {
                name = "parameter-type"
            };
            var larger = new Toggle { name = "parameter-only-larger" };
            var review = new VisualElement();
            UpdateLimit();
            YLEditorForm.AddField(basics, typeField, item.type, ChangeType);
            basics.Add(review);
            YLEditorForm.AddField(basics, new Toggle { text = "仅在任务执行中设置" }, item.onlySetInProgress,
                value => Edit(nameof(item.onlySetInProgress), field => field.boolValue = value));
            YLEditorForm.AddField(basics, larger, item.onlySetLarger,
                value => Edit(nameof(item.onlySetLarger), field => field.boolValue = value));
            basics.SetEnabled(CanEdit());

            var custom = new Foldout { value = false };
            custom.AddToClassList("yl-card");
            custom.AddToClassList("yl-form-section");
            parent.Add(custom);
            RefreshCustom();

            void ChangeType(MissionParamType next)
            {
                review.Clear();
                typeField.SetValueWithoutNotify(item.type);
                if (!CanEdit() || next == item.type || !types.Contains(next))
                {
                    return;
                }
                if (MissionParameters.FindDefinition(table, item.name) != item)
                {
                    YLEditorForm.SetIssue(error, "请先修复重复的参数名。");
                    return;
                }
                var request = new MissionParameters.ParameterChange(table, item, slot, next);
                Review(review, request, Commit, restoreName: false);

                void Commit()
                {
                    review.Clear();
                    if (!CanEdit())
                    {
                        return;
                    }
                    if (!request.IsCurrent())
                    {
                        typeField.SetValueWithoutNotify(item.type);
                        YLEditorForm.SetIssue(error, "参数或引用已改变，请重新核对。");
                        return;
                    }
                    YLEditorForm.SetIssue(error, null);
                    Edit(nameof(item.type), field => field.intValue = (int)next);
                    typeField.SetValueWithoutNotify(item.type);
                    UpdateLimit();
                }
            }

            void UpdateLimit()
            {
                larger.text = MissionParameterInspector.GetLimitLabel(item.type);
                larger.tooltip = item.type == MissionParamType.Bool ? "启用后，MissionManager.SetBool 无法将真改回假。" :
                    "启用后，MissionManager 只接受大于当前值的目标值。";
            }

            bool CanEdit() => isCurrent() && DomainRootInspectorGUI.CanEdit(table) &&
                slot < table.parameters.Count && ReferenceEquals(item, table.parameters[slot]);

            void Edit(string path, Action<SerializedProperty> write)
            {
                if (!CanEdit())
                {
                    return;
                }
                using var owner = new SerializedObject(table);
                using var parameters = owner.FindProperty(nameof(table.parameters));
                using var parameter = parameters.GetArrayElementAtIndex(slot);
                using var property = parameter.FindPropertyRelative(path);
                write(property);
                if (owner.ApplyModifiedProperties())
                {
                    changed();
                }
            }

            void RefreshCustom(int reveal = -1)
            {
                bool restoreFocus = GameplayWindowView.ClearReferences(custom);
                using var owner = new SerializedObject(table);
                using var parameters = owner.FindProperty(nameof(table.parameters));
                using var parameter = parameters.GetArrayElementAtIndex(slot);
                using var data = parameter.FindPropertyRelative("customData");
                var values = Read(data);
                custom.text = $"自定义数据（{values.Length}）";
                if (values.Length > 0)
                {
                    var list = new ListView
                    {
                        makeItem = () => new VisualElement(),
                        bindItem = Bind,
                        unbindItem = (row, _) => row.Clear()
                    };
                    GameplayWindowView.AddReferenceList(custom, list, values, CanEdit(),
                        (from, to) => Change(field => field.MoveArrayElement(from, to), to));
                }
                var add = new Button(() => Change(field =>
                {
                    int index = field.arraySize++;
                    using var text = field.GetArrayElementAtIndex(index);
                    text.stringValue = "";
                }, values.Length))
                {
                    text = "添加条目",
                    name = "parameter-add-custom"
                };
                add.AddToClassList("yl-secondary");
                custom.Add(add);
                custom.SetEnabled(CanEdit());
                GameplayWindowView.RevealReference(custom, add, reveal, restoreFocus);

                void Bind(VisualElement row, int index)
                {
                    row.Clear();
                    row.AddToClassList("yl-form-row");
                    var text = new TextField { isDelayed = true };
                    YLEditorForm.AddField(row, text, values[index], value =>
                        Change(field =>
                        {
                            using var entry = field.GetArrayElementAtIndex(index);
                            entry.stringValue = value;
                        }, index));
                    row.Add(new Button(() => Change(field => field.DeleteArrayElementAtIndex(index), index))
                    {
                        text = "移除"
                    });
                }

                void Change(Action<SerializedProperty> write, int focus)
                {
                    if (CanEdit())
                    {
                        Edit("customData", field =>
                        {
                            if (values.SequenceEqual(Read(field)))
                            {
                                write(field);
                            }
                        });
                        RefreshCustom(focus);
                    }
                }

                static string[] Read(SerializedProperty field)
                {
                    var result = new string[field.arraySize];
                    for (int i = 0; i < result.Length; i++)
                    {
                        using var entry = field.GetArrayElementAtIndex(i);
                        result[i] = entry.stringValue;
                    }
                    return result;
                }
            }
        }
    }
}
