using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Buff;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Buff
{
    public partial class EffectConfigsWindow
    {
        private int ResolveEffect(VisualElement hit)
        {
            for (var cell = hit; cell != null && cell != _tree; cell = cell.parent)
            {
                if (cell.userData is EffectData effect && effect && _rowIds.TryGetValue(effect, out int key))
                {
                    return key;
                }
            }
            return -1;
        }

        private void OnContextMenu(int key, Vector2 point)
        {
            var effect = key < 0 ? null : _tree.GetItemDataForId<Row>(key)?.Effect;
            OpenMenu(_tree, effect, point);
        }

        private void OpenMenu(VisualElement anchor, EffectData item = null, Vector2? position = null)
        {
            if (!_view.CommitFields())
            {
                return;
            }
            int revision = _revision;
            bool IsCurrent(EffectData effect) => revision == _revision && IsVisible(effect);
            var menu = new YLEditorMenu();
            if (item)
            {
                var targets = _selection.Contains(item) ? _selection.Where(IsVisible).ToArray() : new[] { item };
                menu.Add("创建副本", () =>
                {
                    if (targets.All(IsCurrent))
                    {
                        RunCommand(() => SelectCreated(EffectAuthoring.Copy(targets, IsCurrent).ToArray()));
                    }
                });
                if (targets.Length == 1)
                {
                    menu.Add("定位效果资产", () =>
                    {
                        if (IsCurrent(item))
                        {
                            EditorGUIUtility.PingObject(item);
                        }
                    });
                }
                string reason = targets.All(EffectAuthoring.CanDeleteFile) ? null : "仅可删除项目中独占文件的可写效果资产";
                menu.Add("删除效果资产…", () =>
                {
                    if (targets.All(IsCurrent))
                    {
                        RunCommand(() =>
                        {
                            if (EffectAuthoring.ConfirmDelete(targets, IsCurrent, EditorUtility.DisplayDialog))
                            {
                                _selection = Array.Empty<EffectData>();
                            }
                        });
                    }
                }, reason, isDangerous: true);
                menu.AddSeparator();
            }

            foreach (var (caption, type) in EffectAuthoring.CreationOptions())
            {
                menu.Add(item ? "新建 · " + caption : caption, () =>
                {
                    if (revision == _revision)
                    {
                        RunCommand(() => SelectCreated(new[] { EffectAuthoring.Create(type) }));
                    }
                });
            }
            menu.Open(anchor, position);
        }

        private void SelectCreated(EffectData[] effects)
        {
            if (effects.Length == 0)
            {
                return;
            }
            _selection = effects;
            _query = string.Empty;
            _category = null;
            _view.SetSearch(_query);
            if (effects.Length == 1)
            {
                _pendingReveal = effects[0];
            }
        }

        private void CategoryMenu(Button anchor, EffectData effect)
        {
            if (!_view.CommitFields())
            {
                return;
            }
            int revision = _revision;
            int? selected = effect ? effect.type : _category;
            bool isFilter = !effect;
            var menu = new YLEditorMenu();
            if (isFilter)
            {
                menu.Add("全部分类", () =>
                {
                    if (revision == _revision)
                    {
                        Filter(_query, null);
                    }
                }, isChecked: !selected.HasValue);
            }
            AddCategory(0);
            foreach (var entry in BuffSystemSettings.Instance.AllEffectType.Where(entry => entry != null && entry.type != 0))
            {
                AddCategory(entry.type);
            }
            menu.AddSeparator();
            menu.Add("编辑效果分类", BuffSettingsProvider.Open);
            menu.Open(anchor);

            void AddCategory(int category)
            {
                string caption = EffectGroups.CategoryName(category);
                menu.Add(caption, () =>
                {
                    if (revision != _revision)
                    {
                        return;
                    }
                    if (isFilter)
                    {
                        Filter(_query, category);
                    }
                    else if (IsVisible(effect) && effect.type == selected &&
                        DomainInspectorFields.CanEditEntry(effect, _settings))
                    {
                        try
                        {
                            EffectAuthoring.SetCategory(effect, category, QueueRefresh, caption);
                        }
                        catch (Exception error) when (IsSettingsError(error))
                        {
                            YLEditorFeedback.ShowToast(_view.Status, error.Message, YLEditorFeedback.FeedbackKind.Warning);
                            QueueRefresh();
                        }
                    }
                }, isChecked: selected == category);
            }
        }

        private void AddFields(EffectData effect, DomainFields fields)
        {
            bool CanEdit() => _fields == fields && _detail == effect &&
                DomainInspectorFields.CanEditEntry(effect, _settings);

            bool editable = CanEdit();
            var details = _view.Details;
            if (!editable)
            {
                var hint = new Label("当前效果只读，可在列表中右键「创建副本」后编辑。") { name = "effect-readonly" };
                hint.AddToClassList("yl-empty-copy");
                details.Add(hint);
            }
            var section = fields.AddSection(details, "基础信息");
            fields.AddSpecial(section, nameof(effect.effectName), (parent, property) =>
            {
                var input = new TextField("效果名称")
                {
                    name = "effect-name",
                    isDelayed = true,
                    isReadOnly = !editable
                };
                var issue = YLEditorForm.AddIssue(parent, "effect-name-error");
                string displayed = property.stringValue;
                YLEditorForm.AddField(parent, input, displayed, value =>
                {
                    if (!CanEdit() || !IsVisible(effect))
                    {
                        return;
                    }
                    if (effect.effectName != displayed)
                    {
                        displayed = effect.effectName;
                        input.SetValueWithoutNotify(displayed);
                        YLEditorForm.SetIssue(issue, "效果名称已被外部修改，已显示新值，请重新输入。");
                        return;
                    }
                    var error = EffectAuthoring.Rename(effect, value);
                    YLEditorForm.SetIssue(issue, error);
                    if (error == null)
                    {
                        displayed = effect.effectName;
                        QueueRefresh();
                    }
                });
                issue.BringToFront();
                YLEditorForm.SetIssue(issue, null);
            });
            fields.AddSpecial(section, nameof(effect.id), (parent, property) =>
            {
                var input = new IntegerField("效果 ID")
                {
                    name = "effect-id",
                    isDelayed = true,
                    isReadOnly = !editable
                };
                input.AddToClassList("yl-form-number");
                var issue = YLEditorForm.AddIssue(parent, "effect-id-error");
                int displayed = property.intValue;
                YLEditorForm.AddField(parent, input, displayed, value =>
                {
                    if (!CanEdit())
                    {
                        return;
                    }
                    if (effect.id != displayed)
                    {
                        // 旧 ID 已不能定位当前行。先保留外部值，重建分组索引后再接受下一次编辑。
                        input.SetValueWithoutNotify(effect.id);
                        _settings.ClearCache();
                        QueueRefresh();
                        return;
                    }
                    if (!IsVisible(effect))
                    {
                        return;
                    }
                    string error = EffectAuthoring.ValidateId(effect, value);
                    YLEditorForm.SetIssue(issue, error);
                    if (error != null)
                    {
                        return;
                    }
                    // 同帧改名可能已通过独立的 SerializedObject 提交，先同步详情再写 ID。
                    var serialized = property.serializedObject;
                    serialized.UpdateIfRequiredOrScript();
                    property.intValue = value;
                    serialized.ApplyModifiedProperties();
                    _settings.ClearCache();
                    AssetDatabase.SaveAssetIfDirty(effect);
                    QueueRefresh();
                });
                issue.BringToFront();
                YLEditorForm.SetIssue(issue, null);
            });
            fields.AddSpecial(section, nameof(effect.type), (parent, property) =>
            {
                string category = EffectGroups.CategoryName(property.intValue);
                var button = new Button
                {
                    name = "effect-type",
                    text = category,
                    tooltip = editable ? $"更改效果分类 · {category}" : $"只读效果 · {category}",
                    displayTooltipWhenElided = false,
                    enableRichText = false
                };
                var row = new VisualElement();
                row.AddToClassList("yl-form-row");
                row.AddToClassList("yl-form-next");
                var caption = new Label("效果分类");
                caption.AddToClassList("yl-form-caption");
                caption.AddToClassList("yl-muted");
                row.Add(caption);
                YLEditorIcon.Dropdown(button);
                YLEditorMenu.BindTrigger(button);
                button.SetEnabled(editable);
                button.clicked += () => CategoryMenu(button, effect);
                row.Add(button);
                parent.Add(row);
            });
            fields.AddField(section, nameof(effect.description));
            fields.AddField(section, "m_Script");
            var custom = fields.AddCustomFields(details);
            if (!editable)
            {
                section.Q<TextField>("domain-description").isReadOnly = true;
                // 派生字段可能由外部绘制器写入。保留标题可折叠，只保护正文。
                custom?.contentContainer.SetEnabled(false);
            }
        }
    }
}
