using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.Editor.Domain;
using YLFramework.Mission;
#if UNITY_6000_2_OR_NEWER
using TreeState = UnityEditor.IMGUI.Controls.TreeViewState<int>;
#else
using TreeState = UnityEditor.IMGUI.Controls.TreeViewState;
#endif

namespace YLFramework.Editor.Mission
{
    public partial class ConfigsWindow
    {
        private TreeState _parameterState;
        private YLEditorEntries<MissionParameter> _parameters;
        private MissionParameters _values;
        private MissionParameter _parameter;
        private ListView _list;
        private ParameterRow _columns;
        private Label _runtime;
        private int _parameterSlot = -1;
        private string _boundName;
        private bool _creatingParameter;

        private void BuildParameters(MissionsConfig table)
        {
            _parameterState = treeViewStateGroupParam.Get(table.GetHashCode());
            _values = new MissionParameters(table);
            _values.RefreshRuntimeValues();
            _view.AddListTools(_parameterState.searchString, FilterParameters, CreateParameterMenu, "搜索名称或说明");
            _columns = new ParameterRow { name = "gameplay-columns" };
            _columns.ShowHeader();
            _view.ListPane.Add(_columns);
            _list = new ListView
            {
                name = "gameplay-entries",
                fixedItemHeight = 30,
                selectionType = SelectionType.Multiple,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
                makeItem = () => new ParameterRow(),
                unbindItem = (element, _) => ((ParameterRow)element).ClearItem()
            };
            _view.ListPane.Add(_list);
            YLEditorInteraction.BindRowMenu(_list, hit =>
            {
                var row = hit as ParameterRow ?? hit?.GetFirstAncestorOfType<ParameterRow>();
                return (row?.Slot ?? -1, row?.Binding ?? 0);
            }, ParameterMenu);
            _parameters = new YLEditorEntries<MissionParameter>(_list, table, () => table.parameters,
                () => DomainRootInspectorGUI.CanEdit(table));
            _list.bindItem = (element, index) =>
            {
                int slot = _parameters.VisibleSlots[index];
                var row = (ParameterRow)element;
                if (table && slot < table.parameters.Count && table.parameters[slot] != null)
                {
                    row.Bind(slot, table.parameters[slot], _values);
                }
                else
                {
                    row.ClearItem();
                }
            };
            _parameters.Reordered += AfterReorder;
            _list.selectionChanged += ParameterSelectionChanged;
            _list.itemsChosen += OpenParameter;
            RefreshParameters(restoreSelection: true);
            if (!_returnMission && _parameterState.scrollPos != Vector2.zero)
            {
                var list = _list;
                list.schedule.Execute(() =>
                {
                    if (_list == list)
                    {
                        list.Q<ScrollView>().scrollOffset = _parameterState.scrollPos;
                    }
                });
            }
        }

        private void ReleaseParameters()
        {
            if (_parameters == null)
            {
                return;
            }
            _parameterState.scrollPos = _list.Q<ScrollView>().scrollOffset;
            _list.selectionChanged -= ParameterSelectionChanged;
            _list.itemsChosen -= OpenParameter;
            _parameters.Reordered -= AfterReorder;
            _parameters.Dispose();
            _parameters = null;
            _values = null;
            _list = null;
            _columns = null;
            _runtime = null;
            _parameter = null;
            _parameterSlot = -1;
        }

        private bool MatchesParameter(MissionParameter item)
        {
            var query = _parameterState.searchString;
            return item != null && (string.IsNullOrEmpty(query) ||
                item.name?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                item.description?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void FilterParameters(string query)
        {
            _parameterState.searchString = query;
            RefreshParameters();
            if (query.Length == 0 && _list.selectedIndex >= 0)
            {
                _list.ScrollToItem(_list.selectedIndex);
            }
        }

        private void RefreshParameters(bool restoreSelection = false)
        {
            if (_parameters == null || !CurrentMissionConfig)
            {
                return;
            }

            _parameters.Refresh(MatchesParameter);
            if (restoreSelection)
            {
                // 旧窗口按名称哈希存储选区。不能消歧的同名或哈希碰撞项不自动选中。
                var saved = new HashSet<int>(_parameterState.selectedIDs);
                var slots = new Dictionary<int, int>();
                var rows = CurrentMissionConfig.parameters;
                for (int i = 0; i < rows.Count; i++)
                {
                    if (string.IsNullOrEmpty(rows[i]?.name))
                    {
                        continue;
                    }
                    int key = MissionManager.StringToHash(rows[i].name);
                    if (saved.Contains(key) && !slots.TryAdd(key, i))
                    {
                        slots[key] = -1;
                    }
                }
                _parameters.SetSelection(slots.Values.Where(slot => slot >= 0));
            }

            bool writable = DomainRootInspectorGUI.CanEdit(CurrentMissionConfig);
            _view.CreateButton.SetEnabled(writable);
            _view.CreateButton.tooltip = writable ? "新建参数" : "当前配表不可编辑";
            bool empty = _parameters.VisibleSlots.Count == 0;
            _list.style.display = empty ? DisplayStyle.None : DisplayStyle.Flex;
            if (!empty)
            {
                _view.SetListEmpty(null);
            }
            else if (CurrentMissionConfig.parameters.Any(item => item != null))
            {
                _view.SetListEmpty("没有匹配的参数", "清除搜索", _ => _view.Search.value = "");
            }
            else
            {
                _view.SetListEmpty("配表中还没有参数", "新建参数", writable ? CreateParameterMenu : null);
            }
            UpdateParameter(restoreSelection);
        }

        private void AfterReorder()
        {
            CurrentMissionConfig.ClearCache();
            UpdateParameter(true);
        }

        private void ParameterSelectionChanged(IEnumerable<object> items) => UpdateParameter(false);

        private void OpenParameter(IEnumerable<object> items)
        {
            if (_parameter != null && _parameters.IsCurrent())
            {
                _view.ShowDetails(true);
            }
        }

        private void ShowParameters(int[] slots)
        {
            if (slots.Any(slot => !MatchesParameter(CurrentMissionConfig.parameters[slot])))
            {
                _parameterState.searchString = "";
                _view.SetSearch("");
            }
            RefreshParameters();
            _parameters.SetSelection(slots);
            UpdateParameter(false);
            if (_list.selectedIndex >= 0)
            {
                _list.ScrollToItem(_list.selectedIndex);
            }
            if (_parameter != null)
            {
                _view.ShowDetails(true);
            }
        }

        private void UpdateParameter(bool rebuild)
        {
            if (!_parameters.IsCurrent())
            {
                return;
            }
            var rows = CurrentMissionConfig.parameters;
            var selection = _parameters.VisibleSelection;
            // 新建表单没有列表选中项。普通列表刷新保留草稿，取消返回后仍可恢复之前的参数选择。
            _creatingParameter = _creatingParameter && !rebuild && _returnMission && selection.Count == 0;
            if (!_creatingParameter)
            {
                _parameterState.selectedIDs = _parameters.Selection.Select(i => rows[i]?.name)
                    .Where(name => !string.IsNullOrEmpty(name)).Select(MissionManager.StringToHash).ToList();
            }
            int total = rows.Count(item => item != null);
            string count = string.IsNullOrEmpty(_parameterState.searchString) ? $"共 {total} 项" :
                $"匹配 {_parameters.VisibleSlots.Count} / {total} 项";
            _view.ShowStatus($"{count}    ·    已选择 {selection.Count} 项", EditorUtility.IsDirty(CurrentMissionConfig));

            int slot = selection.Count == 1 ? selection[0] : -1;
            var next = slot >= 0 ? rows[slot] : null;
            if (next != null && !rebuild && _parameter == next && slot == _parameterSlot)
            {
                _view.UpdateTitle(next.name, MissionParameterInspector.GetTypeLabel(next.type));
                if (_boundName != next.name)
                {
                    _boundName = next.name;
                    RefreshReferences(selection);
                }
                return;
            }
            _runtime = null;
            _parameter = next;
            _boundName = next?.name;
            _parameterSlot = slot;
            if (_creatingParameter)
            {
                return;
            }
            if (next == null)
            {
                if (selection.Count > 1)
                {
                    _view.ShowEntry("已选择多个参数", $"{selection.Count} 项", null);
                    if (RefreshReferences(selection))
                    {
                        return;
                    }
                }
                _view.ShowPlaceholder(selection.Count > 1
                    ? $"已选择 {selection.Count} 项，请选择单个参数进行编辑" : "请选择要编辑的参数");
                return;
            }
            _view.ShowEntry(next.name, MissionParameterInspector.GetTypeLabel(next.type), null);
            var details = _view.Details;
            if (_returnMission && CurrentMissionConfig.missions.Contains(_returnMission))
            {
                AddReturnButton(details, _returnMission);
            }
            if (Application.isPlaying)
            {
                _runtime = new Label { name = "parameter-runtime" };
                details.Add(_runtime);
                ShowRuntimeValue();
            }

            var entries = _parameters;
            ParameterFields.Add(details, CurrentMissionConfig, next, slot, _values,
                () => _parameters == entries && entries.IsCurrent() && _parameterSlot == slot && _parameter == next,
                () =>
                {
                    if (!MatchesParameter(next))
                    {
                        entries.SetSelection(entries.VisibleSelection);
                        _parameterState.searchString = "";
                        _view.SetSearch("");
                    }
                    RefreshParameters();
                });
            RefreshReferences(selection);
        }

        private void AddReturnButton(VisualElement details, MissionConfigData mission)
        {
            var back = new Button(ReturnToMission)
            {
                name = "mission-return",
                text = $"返回任务 · ID {mission.id} · {mission.missionName}",
                enableRichText = false
            };
            YLEditorIcon.Leading(back, "arrow-left");
            YLEditorInteraction.ShowClippedText(back, back);
            details.Add(back);
        }

        private bool RefreshReferences(IReadOnlyList<int> slots)
        {
            var details = _view.Details;
            var previous = details.Q<Foldout>("mission-references");
            previous?.RemoveFromHierarchy();
            var table = CurrentMissionConfig;
            // 关联只按唯一名称定位。旧类型无效时仍须能查看受影响的任务，不把它当作可绑定候选。
            var selected = slots.Select(slot => table.parameters[slot])
                .Where(item => !string.IsNullOrWhiteSpace(item?.name) &&
                    MissionParameters.FindDefinition(table, item.name) == item)
                .ToDictionary(item => item.name);
            var references = MissionParameters.FindReferences(table, selected.ContainsKey).ToArray();
            if (references.Length == 0)
            {
                return false;
            }
            int count = references.Select(entry => entry.Mission).Distinct().Count();
            var section = new Foldout
            {
                name = "mission-references",
                text = $"关联任务（{count}）",
                value = previous?.value ?? true
            };
            section.AddToClassList("yl-card");
            section.AddToClassList("yl-form-section");
            details.Add(section);
            foreach (var (mission, condition, index) in references)
            {
                int id = mission.id;
                string name = condition.paramName;
                var button = new Button
                {
                    name = "mission-reference",
                    text = $"{mission.missionName} · ID {id}    条件 {index + 1}",
                    tooltip = $"查看「{mission.missionName}」· ID {id} · 条件 {index + 1} · {name}",
                    enableRichText = false
                };
                section.Add(button);
                button.clicked += () =>
                {
                    if (button.panel == null || !_view.CommitFields())
                    {
                        return;
                    }
                    if (button.panel == null || !CanLocate(table, mission, id) ||
                        MissionParameters.FindDefinition(table, name) != selected[name] ||
                        index >= mission.conditions.Count || mission.conditions[index] != condition ||
                        condition.paramName != name)
                    {
                        ShowNotification(new GUIContent("任务或引用已变化，请重新选择。"));
                        RefreshParameters();
                        return;
                    }
                    ShowCondition(mission, index);
                };
            }
            return true;
        }

        private void ShowCondition(MissionConfigData mission, int index)
        {
            SetSelection(mission.id);
            var list = _view.Details.Q<ListView>("mission-conditions");
            if (list != null && _missions?.Current == mission)
            {
                list.SetSelection(index);
                GameplayWindowView.RevealReference(list.parent, null, index, false);
            }
        }

        private bool CanLocate(MissionsConfig table, MissionConfigData mission, int id) =>
            table && table == CurrentMissionConfig && mission && mission.id == id &&
            table.missions.Contains(mission) && table.missions.Count(item => item && item.id == id) == 1;

        private void RefreshRuntimeValues()
        {
            _values.RefreshRuntimeValues();
            foreach (var row in _list.Query<ParameterRow>().ToList())
            {
                if (row.Slot >= 0 && row.Slot < CurrentMissionConfig.parameters.Count)
                {
                    row.ShowValue(CurrentMissionConfig.parameters[row.Slot], _values);
                }
            }
            ShowRuntimeValue();
        }

        private void ShowRuntimeValue()
        {
            if (_runtime != null)
            {
                _runtime.text = "运行值    " + (_values.GetRuntimeValue(_parameter) ?? "当前运行配表中未登记此参数");
            }
        }

        internal void CreateForCondition(MissionConfigData mission, int index)
        {
            var table = CurrentMissionConfig;
            if (!DomainInspectorFields.CanEditEntry(mission, table) ||
                index >= mission.conditions.Count || index >= 0 && mission.conditions[index] == null)
            {
                return;
            }
            int id = mission.id;
            var parent = mission.parent;
            var original = mission.conditions.ToArray();
            string missing = index >= 0 ? original[index].paramName : null;
            if (!CanLocate(table, mission, id) || !SwitchPage(true))
            {
                return;
            }
            _returnMission = mission;
            _parameters.SetSelection(Array.Empty<int>());
            _creatingParameter = true;
            UpdateParameter(false);
            _view.ShowEntry("新建参数", "", null);
            _view.ShowDetails(true);
            var details = _view.Details;
            AddReturnButton(details, mission);
            var form = new VisualElement();
            form.AddToClassList("yl-card");
            details.Add(form);
            var review = new VisualElement();
            var name = new TextField("名称") { name = "parameter-new-name" };
            YLEditorForm.AddField(form, name, missing ?? "", _ => review.Clear());
            var type = new YLEditorMenu.SelectField<MissionParamType>("类型",
                Enum.GetValues(typeof(MissionParamType)).Cast<MissionParamType>().ToList(), MissionParamType.Int,
                MissionParameterInspector.GetTypeLabel)
            {
                name = "parameter-new-type"
            };
            YLEditorForm.AddField(form, type, MissionParamType.Int, _ => review.Clear());
            var hint = new Label("新建时会保存当前配表。");
            hint.AddToClassList("yl-card-copy");
            form.Add(hint);
            var issue = YLEditorForm.AddIssue(form, "parameter-new-error");
            var save = new Button(Create) { name = "parameter-new-save", text = "新建并保存" };
            save.AddToClassList("yl-primary");
            save.style.alignSelf = Align.FlexEnd;
            form.Add(save);
            form.Add(review);
            name.schedule.Execute(() =>
            {
                name.Focus();
                name.SelectAll();
            });

            bool Current() => CanLocate(table, mission, id) && _returnMission == mission && showParameters &&
                ReferenceEquals(mission.parent, parent) && DomainInspectorFields.CanEditEntry(mission, table) &&
                mission.conditions.SequenceEqual(original) && (index < 0 || original[index].paramName == missing);

            void Create()
            {
                if (!Current() || form.panel == null || !_view.CommitFields())
                {
                    YLEditorForm.SetIssue(issue, "原任务已变化，请返回后重试。");
                    return;
                }
                string requested = name.value;
                if (string.IsNullOrWhiteSpace(requested) || table.parameters.Any(item => item?.name == requested))
                {
                    YLEditorForm.SetIssue(issue, "名称须非空且在表内唯一。");
                    return;
                }
                YLEditorForm.SetIssue(issue, null);
                var kind = type.value;
                var request = new MissionParameters.ParameterChange(table, null, -1, kind, requested);
                ParameterFields.Review(review, request, () =>
                {
                    if (form.panel == null || !Current() || name.value != requested || type.value != kind)
                    {
                        YLEditorForm.SetIssue(issue, "输入或原任务已变化，请重新核对。");
                        return;
                    }
                    var parameter = _values.Create(kind, requested, request);
                    if (parameter == null)
                    {
                        YLEditorForm.SetIssue(issue, "参数或引用已变化，请重新核对。");
                        return;
                    }
                    ShowParameters(new[] { table.parameters.IndexOf(parameter) });
                    if (missing != requested)
                    {
                        var use = new Button { name = "mission-use-parameter", text = "绑定并返回任务" };
                        use.AddToClassList("yl-primary");
                        use.clicked += () =>
                        {
                            if (use.panel == null || !_view.CommitFields() || !Current() || _parameter != parameter ||
                                parameter.type != kind || MissionParameters.Resolve(table, requested) != parameter ||
                                MissionParameters.Resolve(table, missing) != null)
                            {
                                ShowNotification(new GUIContent("参数或原任务已变化，请返回后重新选择。"));
                                return;
                            }
                            if (index < 0)
                            {
                                SelectParamPopWindow.Append(mission, parameter);
                            }
                            else
                            {
                                using var owner = new SerializedObject(mission);
                                using var items = owner.FindProperty(nameof(mission.conditions));
                                using var target = items.GetArrayElementAtIndex(index);
                                SelectParamPopWindow.Apply(target, parameter);
                            }
                            ShowCondition(mission, index < 0 ? original.Length : index);
                        };
                        details.Insert(1, use);
                    }
                }, restoreName: true);
            }
        }

        private void CreateParameterMenu(Button anchor)
        {
            var menu = new YLEditorMenu();
            AddParameterChoices(menu, "");
            menu.Open(anchor);
        }

        private void AddParameterChoices(YLEditorMenu menu, string prefix)
        {
            var entries = _parameters;
            var table = CurrentMissionConfig;
            foreach (var type in new[] { MissionParamType.Int, MissionParamType.Float, MissionParamType.Bool })
            {
                menu.Add(prefix + MissionParameterInspector.GetTypeLabel(type), () =>
                {
                    if (entries == _parameters && entries.IsCurrent() && DomainRootInspectorGUI.CanEdit(table))
                    {
                        _values.Create(type);
                        ShowParameters(new[] { table.parameters.Count - 1 });
                    }
                });
            }
        }

        private void ParameterMenu(int slot, Vector2 point)
        {
            if (!_view.CommitFields() || !_parameters.IsCurrent())
            {
                return;
            }
            var entries = _parameters;
            var table = CurrentMissionConfig;
            var query = _parameterState.searchString;
            var menu = new YLEditorMenu();
            var rows = table.parameters;
            int[] slots = slot < 0 ? Array.Empty<int>() : entries.VisibleSelection.Contains(slot)
                ? entries.VisibleSelection.ToArray() : new[] { slot };
            var targets = slots.Select(i => rows[i]).ToArray();
            var names = targets.Select(item => item.name).ToArray();
            bool IsCurrent()
            {
                if (entries != _parameters || !entries.IsCurrent() || _parameterState.searchString != query ||
                    !ReferenceEquals(table.parameters, rows))
                {
                    return false;
                }
                for (int i = 0; i < slots.Length; i++)
                {
                    // 外部刷新可能已经缩短同一个列表。确认旧槽位仍在当前视图后才能读取。
                    if (!entries.VisibleSlots.Contains(slots[i]))
                    {
                        return false;
                    }
                    var item = rows[slots[i]];
                    if (!ReferenceEquals(item, targets[i]) || !MatchesParameter(item) || item.name != names[i])
                    {
                        return false;
                    }
                }
                return true;
            }
            bool CanWrite() => IsCurrent() && DomainRootInspectorGUI.CanEdit(table);

            string reason = CanWrite() ? null : "当前配表不可编辑";
            if (reason == null)
            {
                AddParameterChoices(menu, "新建 · ");
                menu.AddSeparator();
            }
            if (targets.Length > 0)
            {
                menu.Add("创建副本", () => Duplicate(targets), reason);
                menu.Add("复制", () =>
                {
                    if (IsCurrent())
                    {
                        MissionParameters.Copy(targets);
                    }
                });
            }
            menu.Add("粘贴", () =>
            {
                if (!CanWrite())
                {
                    return;
                }
                var pasted = MissionParameters.ReadClipboard();
                if (pasted == null)
                {
                    YLEditorFeedback.ShowToast(_view.Status, "参数内容无效，请重新复制", YLEditorFeedback.FeedbackKind.Error);
                    return;
                }
                Duplicate(pasted);
            }, reason ?? (GUIUtility.systemCopyBuffer.StartsWith(ParamListTree.ParameterCopyFlag,
                StringComparison.Ordinal) ? null : "请先复制参数"));
            if (targets.Length > 0)
            {
                menu.AddSeparator();
                menu.Add("删除…", () =>
                {
                    if (CanWrite() && _values.ConfirmDelete(targets, EditorUtility.DisplayDialog, CanWrite))
                    {
                        entries.SetSelection(Array.Empty<int>());
                        RefreshParameters();
                    }
                }, reason, isDangerous: true);
            }
            menu.Open(_list, point);

            void Duplicate(IEnumerable<MissionParameter> sources)
            {
                if (!CanWrite())
                {
                    return;
                }
                int first = rows.Count;
                foreach (var item in sources)
                {
                    _values.Duplicate(item);
                }
                AssetDatabase.SaveAssetIfDirty(table);
                ShowParameters(Enumerable.Range(first, rows.Count - first).ToArray());
            }
        }

        private sealed class ParameterRow : VisualElement
        {
            private readonly Label _name = new() { enableRichText = false };
            private readonly Label _type = new();
            private readonly Label _value = new();
            internal int Slot { get; private set; } = -1;

            internal ParameterRow()
            {
                AddToClassList("gameplay-entry-row");
                _name.AddToClassList("gameplay-row-name");
                _type.style.width = 54;
                _type.style.flexShrink = 0;
                _value.style.width = Length.Percent(30);
                _value.style.minWidth = 56;
                _value.style.maxWidth = 150;
                _value.style.overflow = Overflow.Hidden;
                _value.style.textOverflow = TextOverflow.Ellipsis;
                _value.style.whiteSpace = WhiteSpace.NoWrap;
                YLEditorInteraction.ShowClippedText(_value, _value);
                Add(_name);
                Add(_type);
                Add(_value);
            }

            internal void ShowHeader()
            {
                style.flexGrow = 0;
                style.flexBasis = 28;
                _name.text = "参数名称";
                _type.text = "类型";
                _value.text = "运行值";
                _value.style.display = Application.isPlaying ? DisplayStyle.Flex : DisplayStyle.None;
            }

            internal void Bind(int slot, MissionParameter item, MissionParameters values)
            {
                Slot = slot;
                _name.text = item.name;
                _type.text = MissionParameterInspector.GetTypeLabel(item.type);
                _value.style.display = Application.isPlaying ? DisplayStyle.Flex : DisplayStyle.None;
                tooltip = $"{item.name}\n{item.description}".TrimEnd();
                ShowValue(item, values);
            }

            internal void ShowValue(MissionParameter item, MissionParameters values)
            {
                if (Application.isPlaying)
                {
                    _value.text = item != null ? values.GetRuntimeValue(item) ?? "—" : "—";
                }
            }

            internal int Binding
            {
                get; private set;
            }

            internal void ClearItem()
            {
                Binding++;
                Slot = -1;
                _name.text = _type.text = _value.text = string.Empty;
                tooltip = _value.tooltip = null;
            }
        }
    }
}
