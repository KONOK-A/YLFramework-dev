using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Foundation;
using YLFramework.Serialization;

namespace YLFramework.Editor.Foundation
{
    /// <summary>在 Inspector 中诊断并编辑序列化字典的原始键值行，保留重复或无效的行供修复。</summary>
    /// <remarks>单选时可调整列表结构。多选时各目标单独诊断，仅当行数和字段结构匹配时可编辑相同位置的字段。</remarks>
    [CustomPropertyDrawer(typeof(SerializedDictionary<,>), true)]
    public class SerializedDictionaryDrawer : PropertyDrawer
    {
        private const string ShowIssues = "查看问题";
        private const string HideIssues = "收起问题";
        private const string MultiEdit = "多对象仅编辑同行字段，禁止批量增删/重排。";
        private const string MultiReadOnly = "各目标结构或长度不同，禁止批量编辑；请单独选择目标修复。";
        private const string PendingIssueEdit = "Inspector 有待提交的修改，问题行暂不可编辑。";
        private const string SelectIssueRowHint = "点击选中并展开键值，再点当前行收起。";
        private const float Spacing = 2f;
        private const float IssueFrameBorder = 1f;
        private const float IssueFramePadding = 4f;
        private const float IssueFrameInset = IssueFramePadding + IssueFrameBorder;
        private const float IssueFrameTopGap = 3f;
        private const float IssueFrameBottomGap = 6f;
        private const float IssueRowPadding = 4f;
        private const float IssueRowHoverWidth = 2f;
        private static float IssueFrameHeight => EditorGUIUtility.singleLineHeight * 6 + IssueFrameInset * 2;
        private static Color IssueFrameBackground => EditorGUIUtility.isProSkin
            ? new Color32(45, 45, 45, 255)
            : new Color32(186, 186, 186, 255);
        private static Color IssueFrameOutline => EditorGUIUtility.isProSkin
            ? new Color32(30, 30, 30, 255)
            : new Color32(148, 148, 148, 255);
        private static Color IssueRowSelected => EditorGUIUtility.isProSkin
            ? new Color32(56, 87, 116, 255)
            : new Color32(157, 190, 219, 255);
        private static Color IssueRowIndicator => EditorGUIUtility.isProSkin
            ? new Color32(138, 138, 138, 255)
            : new Color32(97, 97, 97, 255);
        private static int _undoVersion;
        private readonly ConditionalWeakTable<SerializedObject, Dictionary<string, IssueView>> _imguiViews = new();
        private Type _keyType;
        private KeyComparer _keyComparer;

        static SerializedDictionaryDrawer()
        {
            Undo.undoRedoPerformed += () => _undoVersion++;
        }

        /// <summary>为 UI Toolkit 创建字典列表和诊断界面。单选时可直接展开问题行进行修复。</summary>
        /// <param name="property">由 Inspector 持有的字典属性。创建界面不会提交或丢弃同一缓冲中的其他编辑。</param>
        /// <returns>供 Inspector 绑定的根元素。元素离开面板时解除额外跟踪，释放自行创建的序列化视图。</returns>
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var serialized = property.serializedObject;
            var path = property.propertyPath;
            var root = new VisualElement();
            var summary = new Label { name = "dictionary-summary" };
            summary.style.whiteSpace = WhiteSpace.Normal;
            var toggle = new Button { name = "dictionary-issues-toggle", text = ShowIssues };
            var issueFrame = new VisualElement();
            var frameStyle = issueFrame.style;
            frameStyle.backgroundColor = IssueFrameBackground;
            frameStyle.borderTopWidth = IssueFrameBorder;
            frameStyle.borderBottomWidth = IssueFrameBorder;
            frameStyle.borderLeftWidth = IssueFrameBorder;
            frameStyle.borderRightWidth = IssueFrameBorder;
            frameStyle.borderTopColor = IssueFrameOutline;
            frameStyle.borderBottomColor = IssueFrameOutline;
            frameStyle.borderLeftColor = IssueFrameOutline;
            frameStyle.borderRightColor = IssueFrameOutline;
            frameStyle.paddingTop = IssueFramePadding;
            frameStyle.paddingBottom = IssueFramePadding;
            frameStyle.paddingLeft = IssueFramePadding;
            frameStyle.paddingRight = IssueFramePadding;
            frameStyle.marginTop = IssueFrameTopGap;
            frameStyle.marginBottom = IssueFrameBottomGap;
            frameStyle.marginLeft = Spacing;
            frameStyle.marginRight = Spacing;
            var diagnostics = new ScrollView(ScrollViewMode.Vertical) { name = "dictionary-issues" };
            diagnostics.style.maxHeight = 144;
            issueFrame.Add(diagnostics);
            var issueEditor = new VisualElement { name = "dictionary-issue-editor" };
            var fields = new VisualElement();
            var view = new IssueView();
            var issueButtons = new Dictionary<int, Button>();
            Button hoveredIssue = null;
            root.Add(summary);
            root.Add(toggle);
            root.Add(issueFrame);
            root.Add(issueEditor);
            root.Add(fields);

            Diagnostics previous = null;
            var previousOpenIndex = -1;
            var previousSize = -1;
            var wasEditable = false;
            uint? renderedHash = null;
            EventBase localEdit = null;
            SerializedObject issueBinding = null;
            var guardedFallbacks = new ConditionalWeakTable<IMGUIContainer, Action>();

            SerializedProperty FindCurrent()
            {
                // 借用 Inspector 的快照，不覆盖同一快照中的待提交改动。
                if (!serialized.hasModifiedProperties)
                {
                    serialized.UpdateIfRequiredOrScript();
                }

                return serialized.targetObject == null ? null : serialized.FindProperty(path);
            }

            void ReleaseIssueBinding()
            {
                var owned = issueBinding;
                issueBinding = null;
                localEdit = null;
                guardedFallbacks = new ConditionalWeakTable<IMGUIContainer, Action>();
                try
                {
                    issueEditor.Unbind();
                    issueEditor.Clear();
                }
                finally
                {
                    owned?.Dispose();
                }
            }

            void ScheduleRefresh() => root.schedule.Execute(Refresh);

            void GuardFallbacks()
            {
                var owned = issueBinding;
                if (owned == null)
                {
                    return;
                }

                issueEditor.Query<IMGUIContainer>().ForEach(container =>
                {
                    var draw = container.onGUIHandler;
                    if (container.parent is not PropertyField propertyField || draw == null ||
                        (guardedFallbacks.TryGetValue(container, out var guarded) && guarded == draw))
                    {
                        return;
                    }

                    var openedIndex = view.OpenIndex;
                    void DrawPinnedFallback()
                    {
                        if (!ReferenceEquals(issueBinding, owned) || view.OpenIndex != openedIndex)
                        {
                            return;
                        }

                        if (serialized.hasModifiedProperties)
                        {
                            ScheduleRefresh();
                            return;
                        }

                        // Unity 可重新绑定 PropertyField。回退直接使用详情拥有的原始字段。
                        owned.Update();
                        using var current = owned.FindProperty(path);
                        using var rows = current?.FindPropertyRelative("datas");
                        if (!view.MatchesAnchor(rows))
                        {
                            view.CloseRow();
                            ScheduleRefresh();
                            return;
                        }

                        using var row = rows.GetArrayElementAtIndex(openedIndex);
                        var fieldPath = propertyField.bindingPath;
                        if (string.IsNullOrEmpty(fieldPath) ||
                            !fieldPath.StartsWith(row.propertyPath + ".", StringComparison.Ordinal))
                        {
                            return;
                        }

                        using var field = owned.FindProperty(fieldPath);
                        if (field == null)
                        {
                            return;
                        }

                        using (var change = new EditorGUI.ChangeCheckScope())
                        {
                            var label = propertyField.label == null ? null : new GUIContent(propertyField.label);
                            EditorGUILayout.PropertyField(field, label, true);
                            if (change.changed && ReferenceEquals(issueBinding, owned) && view.OpenIndex == openedIndex)
                            {
                                owned.ApplyModifiedProperties();
                                using var edited = owned.FindProperty(path);
                                using var editedRows = edited?.FindPropertyRelative("datas");
                                view.AcceptLocalEdit(editedRows);
                                ScheduleRefresh();
                            }
                        }
                    }

                    guardedFallbacks.Remove(container);
                    guardedFallbacks.Add(container, DrawPinnedFallback);
                    container.onGUIHandler = DrawPinnedFallback;
                });
            }

            // 同一个快照的待提交状态不会触发序列化对象变更通知。
            IVisualElementScheduledItem pendingCheck = null;
            pendingCheck = issueEditor.schedule.Execute(() =>
            {
                if (view.OpenIndex >= 0 && (issueBinding == null) != serialized.hasModifiedProperties)
                {
                    Refresh();
                }
                else
                {
                    GuardFallbacks();
                }
            }).Every(50);
            pendingCheck.Pause();

            void UpdateIssueRowAppearance(int index)
            {
                if (issueButtons.TryGetValue(index, out var row))
                {
                    var isSelected = view.OpenIndex == index;
                    row.style.backgroundColor = isSelected ? IssueRowSelected : Color.clear;
                    row.style.borderLeftColor = !isSelected && hoveredIssue == row ? IssueRowIndicator : Color.clear;
                }
            }

            void ClearIssueRows()
            {
                hoveredIssue = null;
                issueButtons.Clear();
                diagnostics.Clear();
                renderedHash = null;
            }

            Button CreateIssueRowButton(int index, string details)
            {
                var expectedHash = renderedHash;
                var row = new Button(() =>
                {
                    Refresh();
                    using var current = serialized.FindProperty(path);
                    using var currentRows = current?.FindPropertyRelative("datas");
                    if (!CanOpenIssueRow(currentRows, index) || currentRows.contentHash != expectedHash ||
                        previous?.HasIssueAt(index) != true)
                    {
                        return;
                    }

                    view.ToggleRow(currentRows, index);
                    Refresh();
                })
                {
                    name = $"dictionary-open-issue-row-{index}",
                    tooltip = SelectableIssueTooltip(details)
                };
                row.RemoveFromClassList(Button.ussClassName);
                row.style.borderLeftWidth = IssueRowHoverWidth;
                row.style.borderLeftColor = Color.clear;
                row.RegisterCallback<PointerEnterEvent>(_ =>
                {
                    if (hoveredIssue != null && hoveredIssue != row)
                    {
                        hoveredIssue.style.borderLeftColor = Color.clear;
                    }

                    hoveredIssue = row;
                    UpdateIssueRowAppearance(index);
                });
                row.RegisterCallback<PointerLeaveEvent>(_ =>
                {
                    if (hoveredIssue == row)
                    {
                        hoveredIssue = null;
                        UpdateIssueRowAppearance(index);
                    }
                });
                row.RegisterCallback<FocusEvent>(evt =>
                {
                    row.style.borderBottomColor = evt.direction == FocusChangeDirection.unspecified
                        ? IssueFrameOutline
                        : IssueRowIndicator;
                });
                row.RegisterCallback<BlurEvent>(_ => row.style.borderBottomColor = IssueFrameOutline);
                issueButtons.Add(index, row);
                return row;
            }

            void Refresh()
            {
                using var current = FindCurrent();
                using var rows = current?.FindPropertyRelative("datas");
                var report = current == null ? null : Inspect(current, rows);
                var focus = issueEditor.focusController?.focusedElement as VisualElement;
                view.Validate(rows, report, focus != null && issueEditor.Contains(focus));

                summary.style.display = Display(report != null);
                toggle.style.display = Display(report?.HasDetails == true || view.OpenIndex >= 0);
                issueFrame.style.display = Display(view.AreIssuesOpen);
                issueEditor.style.display = Display(view.OpenIndex >= 0);
                if (report != null)
                {
                    summary.text = report.Summary;
                    summary.tooltip = report.Tooltip;
                    toggle.text = report.ToggleLabel(view.AreIssuesOpen);
                }

                if (!view.AreIssuesOpen)
                {
                    ClearIssueRows();
                }
                else if (report != null && (!report.HasSameMessages(previous) ||
                    diagnostics.contentContainer.childCount == 0 || renderedHash != rows?.contentHash))
                {
                    ClearIssueRows();
                    renderedHash = rows?.contentHash;
                    foreach (var line in report.Lines())
                    {
                        var canSelect = !serialized.isEditingMultipleObjects && CanOpenIssueRow(rows, line.Index);
                        var issueRow = canSelect
                            ? CreateIssueRowButton(line.Index, line.Details)
                            : new VisualElement { tooltip = line.Details };
                        var rowStyle = issueRow.style;
                        rowStyle.minHeight = EditorGUIUtility.singleLineHeight + Spacing * 2 + IssueFrameBorder;
                        rowStyle.justifyContent = Justify.Center;
                        rowStyle.paddingTop = Spacing;
                        rowStyle.paddingBottom = Spacing;
                        rowStyle.paddingLeft = canSelect ? IssueRowPadding - IssueRowHoverWidth : IssueRowPadding;
                        rowStyle.paddingRight = IssueRowPadding;
                        rowStyle.borderBottomWidth = IssueFrameBorder;
                        rowStyle.borderBottomColor = IssueFrameOutline;
                        var text = new Label(line.Text) { pickingMode = PickingMode.Ignore };
                        text.style.whiteSpace = WhiteSpace.Normal;
                        issueRow.Add(text);
                        diagnostics.Add(issueRow);
                    }
                }

                var canBindIssue = view.OpenIndex >= 0 && issueEditor.panel != null && !serialized.hasModifiedProperties;
                if (previousOpenIndex != view.OpenIndex || canBindIssue != (issueBinding != null))
                {
                    ReleaseIssueBinding();
                    if (view.OpenIndex >= 0)
                    {
                        issueEditor.Add(new Label(DictionaryItemDrawer.RowTitle(view.OpenIndex)));
                        if (canBindIssue)
                        {
                            // 原生 PropertyField 的 IMGUI 回退会自行 Update/Apply，必须使用独立快照。
                            issueBinding = new SerializedObject(serialized.targetObject);
                            try
                            {
                                using var ownedProperty = issueBinding.FindProperty(path);
                                using var ownedRows = ownedProperty?.FindPropertyRelative("datas");
                                if (!view.MatchesAnchor(ownedRows))
                                {
                                    ReleaseIssueBinding();
                                    view.CloseRow();
                                    ScheduleRefresh();
                                }
                                else
                                {
                                    using var row = ownedRows.GetArrayElementAtIndex(view.OpenIndex);
                                    DictionaryItemDrawer.AddFields(issueEditor, row);
                                    issueEditor.Bind(issueBinding);
                                    GuardFallbacks();
                                }
                            }
                            catch
                            {
                                ReleaseIssueBinding();
                                throw;
                            }
                        }
                        else
                        {
                            var pending = new Label(PendingIssueEdit) { name = "dictionary-issue-pending" };
                            pending.style.whiteSpace = WhiteSpace.Normal;
                            issueEditor.Add(pending);
                        }
                    }
                }

                if (view.OpenIndex >= 0 && previousOpenIndex < 0)
                {
                    pendingCheck.Resume();
                }
                else if (view.OpenIndex < 0 && previousOpenIndex >= 0)
                {
                    pendingCheck.Pause();
                }

                var size = rows?.arraySize ?? -1;
                var canEdit = report?.CanEdit == true;
                // 单选列表交给 Unity 维护。多选仅在结构或编辑资格变化时重建绑定。
                if ((previousSize < 0) != (size < 0) ||
                    (serialized.isEditingMultipleObjects && (previousSize != size || wasEditable != canEdit)))
                {
                    fields.Unbind();
                    fields.Clear();
                    if (rows != null)
                    {
                        if (serialized.isEditingMultipleObjects)
                        {
                            var foldout = new Foldout { text = current.displayName, value = current.isExpanded };
                            foldout.RegisterValueChangedCallback(evt =>
                            {
                                if (evt.target == foldout)
                                {
                                    using var fresh = serialized.FindProperty(path);
                                    if (fresh != null)
                                    {
                                        fresh.isExpanded = evt.newValue;
                                    }
                                }
                            });
                            for (int i = 0; i < size; i++)
                            {
                                using var row = rows.GetArrayElementAtIndex(i);
                                foldout.Add(DictionaryItemDrawer.CreateRow(row, DictionaryItemDrawer.RowTitle(i), canEdit));
                            }

                            fields.Add(foldout);
                        }
                        else
                        {
                            fields.Add(new PropertyField(rows, current.displayName));
                        }

                        if (root.panel != null)
                        {
                            fields.Bind(serialized);
                        }
                    }
                }

                // 仅刷新行样式，保留行控件的焦点和列表滚动位置。
                UpdateIssueRowAppearance(previousOpenIndex);
                if (view.OpenIndex != previousOpenIndex)
                {
                    UpdateIssueRowAppearance(view.OpenIndex);
                }

                previous = report;
                previousOpenIndex = view.OpenIndex;
                previousSize = size;
                wasEditable = canEdit;
            }

            void ObserveFieldEdit<T>()
            {
                issueEditor.RegisterCallback<ChangeEvent<T>>(evt =>
                {
                    if (issueBinding == null || localEdit != null || evt.target is not IBindable field ||
                        string.IsNullOrEmpty(field.bindingPath) ||
                        EqualityComparer<T>.Default.Equals(evt.previousValue, evt.newValue))
                    {
                        return;
                    }

                    if (serialized.hasModifiedProperties)
                    {
                        evt.StopImmediatePropagation();
                        ScheduleRefresh();
                        return;
                    }

                    // 捕获阶段先验证索引，再让 Unity 绑定处理字段事件。外部同步也会发出 ChangeEvent。
                    using var current = FindCurrent();
                    using var rows = current?.FindPropertyRelative("datas");
                    if (!view.MatchesAnchor(rows))
                    {
                        evt.StopImmediatePropagation();
                        view.CloseRow();
                        ScheduleRefresh();
                        return;
                    }

                    localEdit = evt;
                    var observedEdit = evt;
                    root.schedule.Execute(() =>
                    {
                        if (ReferenceEquals(localEdit, observedEdit))
                        {
                            localEdit = null;
                            Refresh();
                        }
                    });
                }, TrickleDown.TrickleDown);
                issueEditor.RegisterCallback<ChangeEvent<T>>(evt =>
                {
                    if (!ReferenceEquals(localEdit, evt))
                    {
                        return;
                    }

                    localEdit = null;
                    using var current = issueBinding?.FindProperty(path);
                    using var rows = current?.FindPropertyRelative("datas");
                    view.AcceptLocalEdit(rows);
                    ScheduleRefresh();
                });
            }

            if (!serialized.isEditingMultipleObjects)
            {
                // 延后完成的绑定和展开后创建的原生子字段也会生成回退容器。
                issueEditor.RegisterCallback<GeometryChangedEvent>(_ => GuardFallbacks());
                issueEditor.RegisterCallback<KeyDownEvent>(_ => GuardFallbacks(), TrickleDown.TrickleDown);
                issueEditor.RegisterCallback<PointerDownEvent>(_ => GuardFallbacks(), TrickleDown.TrickleDown);
                ObserveFieldEdit<string>();
                ObserveFieldEdit<bool>();
                ObserveFieldEdit<int>();
                ObserveFieldEdit<uint>();
                ObserveFieldEdit<long>();
                ObserveFieldEdit<ulong>();
                ObserveFieldEdit<float>();
                ObserveFieldEdit<double>();
                ObserveFieldEdit<Enum>();
                ObserveFieldEdit<UnityEngine.Object>();
                ObserveFieldEdit<Color>();
                ObserveFieldEdit<Vector2>();
                ObserveFieldEdit<Vector3>();
                ObserveFieldEdit<Vector4>();
                ObserveFieldEdit<Vector2Int>();
                ObserveFieldEdit<Vector3Int>();
                ObserveFieldEdit<Rect>();
                ObserveFieldEdit<RectInt>();
                ObserveFieldEdit<Bounds>();
                ObserveFieldEdit<BoundsInt>();
                ObserveFieldEdit<AnimationCurve>();
                ObserveFieldEdit<Gradient>();
                ObserveFieldEdit<Hash128>();
                ObserveFieldEdit<SerializedProperty>();
            }

            toggle.clicked += () =>
            {
                view.ToggleIssues();
                Refresh();
            };
            issueEditor.RegisterCallback<FocusOutEvent>(_ => ScheduleRefresh());
            root.RegisterCallback<AttachToPanelEvent>(evt =>
            {
                if (evt.target != root)
                {
                    return;
                }

                Undo.undoRedoPerformed += ScheduleRefresh;
                Refresh();
            });
            root.RegisterCallback<DetachFromPanelEvent>(evt =>
            {
                if (evt.target == root)
                {
                    Undo.undoRedoPerformed -= ScheduleRefresh;
                    pendingCheck.Pause();
                    view.CloseRow();
                    ReleaseIssueBinding();
                }
            });

            Refresh();
            if (!serialized.isEditingMultipleObjects)
            {
                // 绑定跟踪器会更新它持有的快照，独立观察以保留调用方的待提交改动。
                TrackTarget(root, serialized.targetObject, ScheduleRefresh);
            }
            else
            {
                foreach (var target in serialized.targetObjects)
                {
                    TrackTarget(root, target, Refresh);
                }
            }

            return root;
        }

        private static DisplayStyle Display(bool isVisible) => isVisible ? DisplayStyle.Flex : DisplayStyle.None;

        private static void TrackTarget(VisualElement root, UnityEngine.Object target, Action refresh)
        {
            // 合并对象可能看不到非首目标的独有结构变化。这里独立观察每个目标。
            var tracker = new VisualElement();
            SerializedObject tracked = null;
            root.Add(tracker);

            void Release()
            {
                var owned = tracked;
                tracked = null;
                try
                {
                    tracker.Unbind();
                }
                finally
                {
                    owned?.Dispose();
                }
            }

            tracker.RegisterCallback<AttachToPanelEvent>(evt =>
            {
                if (evt.target != tracker || target == null)
                {
                    return;
                }

                try
                {
                    tracked = new SerializedObject(target);
                    tracker.TrackSerializedObjectValue(tracked, _ => refresh());
                    refresh();
                }
                catch
                {
                    Release();
                    throw;
                }
            });
            tracker.RegisterCallback<DetachFromPanelEvent>(evt =>
            {
                if (evt.target == tracker)
                {
                    Release();
                }
            });
        }

        /// <summary>在 IMGUI 中绘制诊断摘要、可滚动的问题列表及原始行，修改由宿主 Inspector 提交。</summary>
        /// <param name="position">与 <see cref="GetPropertyHeight"/> 的计算结果对应的绘制区域。</param>
        /// <param name="property">要显示和编辑的字典属性。</param>
        /// <param name="label">原始列表的标题，也用于多选时的折叠栏。</param>
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            // 子字段的原生绘制可能复用 Unity 传入的临时 GUIContent。
            var listLabel = new GUIContent(label);
            using (new EditorGUI.PropertyScope(position, listLabel, property))
            {
                using var rows = property.FindPropertyRelative("datas");
                var report = Inspect(property, rows);
                var view = GetView(property, rows, report);
                var areIssuesOpen = view.AreIssuesOpen;
                using var issueRow = view.OpenIndex >= 0 ? rows.GetArrayElementAtIndex(view.OpenIndex) : null;
                position.height = EditorGUIUtility.singleLineHeight;
                EditorGUI.LabelField(position, new GUIContent(report.Summary, report.Tooltip));
                position.y += position.height + Spacing;
                if (report.HasDetails || issueRow != null)
                {
                    var toggleRect = EditorGUI.IndentedRect(position);
                    int toggleId = GUIUtility.GetControlID(FocusType.Keyboard, toggleRect);
                    var toggleLabel = new GUIContent(report.ToggleLabel(areIssuesOpen));
                    if (DrawViewButton(toggleRect, toggleId, toggleLabel, GUI.skin.button, out _))
                    {
                        view.ToggleIssues();
                    }

                    position.y += position.height + Spacing;
                }

                if (areIssuesOpen)
                {
                    var frame = EditorGUI.IndentedRect(position);
                    frame.y += IssueFrameTopGap;
                    frame.height = IssueFrameHeight;
                    DrawIssues(frame, report, rows, view, !property.serializedObject.isEditingMultipleObjects);
                    position.y = frame.yMax + IssueFrameBottomGap + Spacing;
                    if (issueRow != null)
                    {
                        position.height = DictionaryItemDrawer.RowHeight(issueRow, true);
                        EditorGUI.BeginChangeCheck();
                        DictionaryItemDrawer.DrawRow(position, issueRow, DictionaryItemDrawer.RowTitle(issueRow), false);
                        if (EditorGUI.EndChangeCheck() && view.OpenIndex >= 0)
                        {
                            view.AcceptLocalEdit(rows);
                            view.KeyboardControl = GUIUtility.keyboardControl;
                        }

                        position.y += position.height + Spacing;
                    }
                }

                if (rows == null)
                {
                    return;
                }

                if (!property.serializedObject.isEditingMultipleObjects)
                {
                    position.height = EditorGUI.GetPropertyHeight(rows, listLabel, true);
                    EditorGUI.PropertyField(position, rows, listLabel, true);
                    return;
                }

                position.height = EditorGUIUtility.singleLineHeight;
                var wasExpanded = property.isExpanded;
                property.isExpanded = EditorGUI.Foldout(position, wasExpanded, listLabel, true);
                if (!wasExpanded)
                {
                    return;
                }

                using (new EditorGUI.DisabledScope(!report.CanEdit))
                {
                    for (int i = 0; i < rows.arraySize; i++)
                    {
                        position.y += position.height + Spacing;
                        using var row = rows.GetArrayElementAtIndex(i);
                        position.height = DictionaryItemDrawer.RowHeight(row, true);
                        DictionaryItemDrawer.DrawRow(position, row, DictionaryItemDrawer.RowTitle(i), false);
                    }
                }
            }
        }

        /// <summary>根据诊断区、所选问题行和原始列表的展开状态计算 IMGUI 高度。</summary>
        /// <param name="property">要测量的字典属性。</param>
        /// <param name="label">传给原生列表进行布局的标题。</param>
        /// <returns>包含行间距的总高度，单位为 GUI 点。问题列表在固定高度内滚动，不随消息条数增高。</returns>
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            using var rows = property.FindPropertyRelative("datas");
            var report = Inspect(property, rows);
            var view = GetView(property, rows, report);
            var height = EditorGUIUtility.singleLineHeight;
            if (report.HasDetails || view.OpenIndex >= 0)
            {
                height += Spacing + EditorGUIUtility.singleLineHeight;
                if (view.AreIssuesOpen)
                {
                    height += Spacing + IssueFrameTopGap + IssueFrameHeight + IssueFrameBottomGap;
                    if (view.OpenIndex >= 0)
                    {
                        using var row = rows.GetArrayElementAtIndex(view.OpenIndex);
                        height += Spacing + DictionaryItemDrawer.RowHeight(row, true);
                    }
                }
            }

            if (rows == null)
            {
                return height;
            }

            if (!property.serializedObject.isEditingMultipleObjects)
            {
                return height + Spacing + EditorGUI.GetPropertyHeight(rows, label, true);
            }

            height += Spacing + EditorGUIUtility.singleLineHeight;
            if (property.isExpanded)
            {
                for (int i = 0; i < rows.arraySize; i++)
                {
                    using var row = rows.GetArrayElementAtIndex(i);
                    height += Spacing + DictionaryItemDrawer.RowHeight(row, true);
                }
            }

            return height;
        }

        private IssueView GetView(SerializedProperty property, SerializedProperty rows, Diagnostics report)
        {
            var views = _imguiViews.GetOrCreateValue(property.serializedObject);
            var path = property.propertyPath;
            if (!views.TryGetValue(path, out var view))
            {
                view = new IssueView();
                views.Add(path, view);
            }

            view.Validate(rows, report, view.KeyboardControl != 0 && view.KeyboardControl == GUIUtility.keyboardControl);
            return view;
        }

        private static void DrawIssues(Rect frame, Diagnostics report, SerializedProperty rows, IssueView view, bool canOpen)
        {
            EditorGUI.DrawRect(frame, IssueFrameOutline);
            var background = new Rect(frame.x + IssueFrameBorder, frame.y + IssueFrameBorder,
                Mathf.Max(0f, frame.width - IssueFrameBorder * 2), frame.height - IssueFrameBorder * 2);
            EditorGUI.DrawRect(background, IssueFrameBackground);

            var rect = new Rect(frame.x + IssueFrameInset, frame.y + IssueFrameInset,
                Mathf.Max(1f, frame.width - IssueFrameInset * 2), frame.height - IssueFrameInset * 2);
            var width = Mathf.Max(1, rect.width - 18);
            var textWidth = Mathf.Max(1f, width - IssueRowPadding * 2);
            var style = EditorStyles.wordWrappedLabel;
            var lineHeight = EditorGUIUtility.singleLineHeight;
            var lines = report.Lines().Select(line =>
            {
                var canSelect = canOpen && CanOpenIssueRow(rows, line.Index);
                var tooltip = canSelect ? SelectableIssueTooltip(line.Details) : line.Details;
                var content = new GUIContent(line.Text, tooltip);
                var textHeight = style.CalcHeight(content, textWidth);
                return (line.Index, Content: content, TextHeight: textHeight, CanSelect: canSelect,
                    Height: Mathf.Max(textHeight, lineHeight) + Spacing * 2);
            }).ToList();
            var openIndex = view.OpenIndex;
            var height = lines.Sum(line => line.Height + IssueFrameBorder);
            // 布局阶段可能尚未确定实际宽度，按重绘时的换行高度定位键盘焦点。
            var isRepaint = Event.current.type == EventType.Repaint;
            int focusedControl = 0;
            view.Scroll = GUI.BeginScrollView(rect, view.Scroll, new Rect(0, 0, width, height));
            try
            {
                float y = 0;
                foreach (var line in lines)
                {
                    var rowRect = new Rect(0, y, width, line.Height);
                    var dividerColor = IssueFrameOutline;
                    if (line.CanSelect)
                    {
                        var isSelected = openIndex == line.Index;
                        if (isSelected)
                        {
                            EditorGUI.DrawRect(rowRect, IssueRowSelected);
                        }
                        else if (rowRect.Contains(Event.current.mousePosition))
                        {
                            var hoverLine = new Rect(rowRect.x, rowRect.y,
                                Mathf.Min(IssueRowHoverWidth, rowRect.width), rowRect.height);
                            EditorGUI.DrawRect(hoverLine, IssueRowIndicator);
                        }

                        EditorGUIUtility.AddCursorRect(rowRect, MouseCursor.Link);
                        int id = GUIUtility.GetControlID(FocusType.Keyboard, rowRect);
                        if (DrawViewButton(rowRect, id, GUIContent.none, GUIStyle.none, out var clickedWithMouse))
                        {
                            if (clickedWithMouse)
                            {
                                view.MouseFocusedIssueControl = id;
                            }

                            view.ToggleRow(rows, line.Index);
                        }

                        if (isRepaint && GUIUtility.keyboardControl == id)
                        {
                            focusedControl = id;
                            if (view.MouseFocusedIssueControl != id)
                            {
                                dividerColor = IssueRowIndicator;
                                if (view.FocusedIssueControl != id)
                                {
                                    GUI.ScrollTo(rowRect);
                                }
                            }
                        }
                    }

                    var labelRect = new Rect(IssueRowPadding, rowRect.center.y - line.TextHeight / 2f,
                        textWidth, line.TextHeight);
                    GUI.Label(labelRect, line.Content, style);
                    y = rowRect.yMax + IssueFrameBorder;
                    EditorGUI.DrawRect(new Rect(0, rowRect.yMax, width, IssueFrameBorder), dividerColor);
                }
            }
            finally
            {
                GUI.EndScrollView();
            }

            if (isRepaint)
            {
                view.FocusedIssueControl = focusedControl;
                if (view.MouseFocusedIssueControl != focusedControl)
                {
                    view.MouseFocusedIssueControl = 0;
                }
            }
        }

        private static bool DrawViewButton(Rect rect, int id, GUIContent content, GUIStyle style, out bool clickedWithMouse)
        {
            // 选择只更新界面。复用 Unity 的键盘提交与鼠标捕获，保留本次其余字段的修改标记。
            var isMouseUp = Event.current.type == EventType.MouseUp;
            var wasChanged = GUI.changed;
            var clicked = GUI.Toggle(rect, id, false, content, style);
            GUI.changed = wasChanged;
            clickedWithMouse = clicked && isMouseUp;
            if (clickedWithMouse)
            {
                GUIUtility.keyboardControl = id;
            }

            return clicked;
        }

        private static string SelectableIssueTooltip(string details) =>
            details == null ? SelectIssueRowHint : $"{details}\n{SelectIssueRowHint}";

        private static bool CanOpenIssueRow(SerializedProperty rows, int index)
        {
            if (rows == null || index < 0 || index >= rows.arraySize)
            {
                return false;
            }

            using var row = rows.GetArrayElementAtIndex(index);
            using var key = row.FindPropertyRelative("Key");
            using var value = row.FindPropertyRelative("Value");
            return key != null && value != null;
        }

        private Diagnostics Inspect(SerializedProperty property, SerializedProperty rows)
        {
            if (_keyType == null)
            {
                var type = fieldInfo.FieldType;
                if (type.IsArray)
                {
                    type = type.GetElementType();
                }
                else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
                {
                    type = type.GetGenericArguments()[0];
                }

                while (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(SerializedDictionary<,>))
                {
                    type = type.BaseType;
                }

                _keyType = type.GetGenericArguments()[0];
                var comparer = (IEqualityComparer)typeof(EqualityComparer<>).MakeGenericType(_keyType)
                    .GetProperty("Default").GetValue(null);
                _keyComparer = new KeyComparer(comparer);
            }

            if (!property.serializedObject.isEditingMultipleObjects)
            {
                return new Diagnostics(new[] { InspectRows(rows, null) }, rows != null);
            }

            // 多选的合并属性只能提供公共部分。逐个查看每份原始列表，避免长度不同的目标被当成同一组行。
            var targets = new List<TargetDiagnostics>();
            foreach (var target in property.serializedObject.targetObjects)
            {
                if (target == null)
                {
                    targets.Add(InspectRows(null, "目标已移除"));
                    continue;
                }

                using (var serialized = new SerializedObject(target))
                {
                    using var targetProperty = serialized.FindProperty(property.propertyPath);
                    using var targetRows = targetProperty?.FindPropertyRelative("datas");
                    targets.Add(InspectRows(targetRows, target.name));
                }
            }

            var size = rows?.arraySize;
            var canEdit = size.HasValue && targets.All(target => target.Count == size && target.HasFields);
            return new Diagnostics(targets, canEdit);
        }

        private TargetDiagnostics InspectRows(SerializedProperty rows, string target)
        {
            var report = new TargetDiagnostics(target, rows?.arraySize);
            if (rows == null)
            {
                return report;
            }

            var firstRows = new Dictionary<object, int>(_keyComparer);
            for (int i = 0; i < rows.arraySize; i++)
            {
                using var row = rows.GetArrayElementAtIndex(i);
                using var keyProperty = row.FindPropertyRelative("Key");
                using var valueProperty = row.FindPropertyRelative("Value");
                report.HasFields &= keyProperty != null && valueProperty != null;
                if (keyProperty == null)
                {
                    report.Invalid++;
                    report.Issues.Add((i, "缺少条目或键，运行时跳过此行。", null));
                    continue;
                }

                object key;
                // 读取 Key 而非整行，兼容不支持装箱泛型条目的 Unity 版本。
                try
                {
                    key = keyProperty.boxedValue;
                }
                catch (Exception exception) when (exception is InvalidOperationException || exception is NotSupportedException)
                {
                    report.Unsupported++;
                    report.Issues.Add((i, "当前 Unity 无法判断此键。", "SerializedProperty.boxedValue\n" + exception.Message));
                    continue;
                }

                if (typeof(UnityEngine.Object).IsAssignableFrom(_keyType) && (key as UnityEngine.Object) == null)
                {
                    report.Uncertain++;
                    report.Issues.Add((i, "None/Missing 引用，待确认。",
                        "SerializedProperty 无法区分 CLR null 与 Unity fake-null。运行时只拒绝 CLR null。"));
                }
                else if (key == null)
                {
                    report.Invalid++;
                    report.Issues.Add((i, "空引用键，运行时跳过此行。", "CLR null"));
                }
                else
                {
                    if (_keyType.IsEnum)
                    {
                        key = Enum.ToObject(_keyType, key);
                    }

                    if (firstRows.TryGetValue(key, out var first))
                    {
                        report.Invalid++;
                        report.Issues.Add((i, $"重复键，首个有效行是 [{first}]，运行时跳过此行。", null));
                    }
                    else
                    {
                        firstRows.Add(key, i);
                        report.Valid++;
                    }
                }
            }

            return report;
        }

        private sealed class TargetDiagnostics
        {
            public readonly string Name;
            public readonly int? Count;
            public readonly List<(int Index, string Text, string Details)> Issues = new();
            public bool HasFields = true;
            public int Valid;
            public int Invalid;
            public int Uncertain;
            public int Unsupported;

            public TargetDiagnostics(string name, int? count)
            {
                Name = name;
                Count = count;
            }
        }

        private sealed class Diagnostics
        {
            private readonly IReadOnlyList<TargetDiagnostics> _targets;
            public bool CanEdit
            {
                get;
            }
            private bool HasIssues => !CanEdit || _targets.Any(target => target.Issues.Count != 0);
            public bool HasDetails => _targets.Count > 1 || HasIssues;
            public string Summary => FormatCounts(_targets);

            public string Tooltip
            {
                get
                {
                    if (_targets.Count == 1)
                    {
                        return Summary;
                    }

                    return string.Join("\n", _targets.Select(TargetSummary))
                        + "\n" + (CanEdit ? MultiEdit : MultiReadOnly + "\n" + MultiEdit);
                }
            }

            public Diagnostics(IReadOnlyList<TargetDiagnostics> targets, bool canEdit)
            {
                _targets = targets;
                CanEdit = canEdit;
            }

            public bool HasIssueAt(int index) => _targets[0].Issues.Any(issue => issue.Index == index);

            public string ToggleLabel(bool isOpen)
            {
                if (_targets.Count == 1 || HasIssues)
                {
                    return isOpen ? HideIssues : ShowIssues;
                }

                return isOpen ? "收起各目标" : "查看各目标";
            }

            public bool HasSameMessages(Diagnostics previous) =>
                previous != null && Lines().SequenceEqual(previous.Lines());

            public IEnumerable<(int Index, string Text, string Details)> Lines()
            {
                foreach (var target in _targets)
                {
                    if (target.Name != null || !target.Count.HasValue)
                    {
                        yield return (-1, TargetSummary(target), null);
                    }

                    foreach (var issue in target.Issues)
                    {
                        yield return (issue.Index, $"{DictionaryItemDrawer.RowTitle(issue.Index)}　{issue.Text}", issue.Details);
                    }
                }

                if (_targets.Count > 1)
                {
                    yield return (-1, CanEdit ? MultiEdit : MultiReadOnly, null);
                }
            }

            private static string TargetSummary(TargetDiagnostics target)
            {
                var summary = target.Count.HasValue ? FormatCounts(new[] { target }) : "缺少对应字段。";
                return target.Name == null ? summary : $"{target.Name}　{summary}";
            }

            private static string FormatCounts(IEnumerable<TargetDiagnostics> targets)
            {
                int count = 0;
                int valid = 0;
                int invalid = 0;
                int uncertain = 0;
                int unsupported = 0;
                foreach (var target in targets)
                {
                    count += target.Count ?? 0;
                    valid += target.Valid;
                    invalid += target.Invalid;
                    uncertain += target.Uncertain;
                    unsupported += target.Unsupported;
                }

                var summary = $"条目 {count} · 有效 {valid} · 无效 {invalid}";
                if (uncertain > 0)
                {
                    summary += $" · 待确认 {uncertain}";
                }

                if (unsupported > 0)
                {
                    summary += $" · 无法判断 {unsupported}";
                }

                return summary;
            }
        }

        private sealed class IssueView
        {
            private const string ArrayIndexPrefix = ".Array.data[";
            private readonly List<(string Path, int Index, uint[] Hashes)> _parents = new();
            private uint[] _rowHashes;
            private int _openedAtUndoVersion;
            public bool AreIssuesOpen
            {
                get; private set;
            }
            public int OpenIndex { get; private set; } = -1;
            public int KeyboardControl;
            public int FocusedIssueControl;
            public int MouseFocusedIssueControl;
            public Vector2 Scroll;

            public void ToggleIssues()
            {
                AreIssuesOpen = !AreIssuesOpen;
                Scroll = Vector2.zero;
                FocusedIssueControl = 0;
                MouseFocusedIssueControl = 0;
                if (!AreIssuesOpen)
                {
                    CloseRow();
                }
            }

            public void ToggleRow(SerializedProperty rows, int index)
            {
                if (OpenIndex == index)
                {
                    CloseRow();
                    return;
                }

                OpenIndex = index;
                KeyboardControl = 0;
                _openedAtUndoVersion = _undoVersion;
                _rowHashes = CaptureRows(rows);
                _parents.Clear();
                // 字典也可能在外层数组中。即使字典行数没变，父数组重排后相同的路径也可能已指向另一个字典。
                var path = rows.propertyPath;
                var position = path.IndexOf(ArrayIndexPrefix, StringComparison.Ordinal);
                while (position >= 0)
                {
                    using var parent = rows.serializedObject.FindProperty(path.Substring(0, position));
                    var start = position + ArrayIndexPrefix.Length;
                    var end = path.IndexOf(']', start);
                    var parentIndex = int.Parse(path.Substring(start, end - start));
                    _parents.Add((parent.propertyPath, parentIndex, CaptureRows(parent)));
                    position = path.IndexOf(ArrayIndexPrefix, end + 1, StringComparison.Ordinal);
                }
            }

            public void CloseRow()
            {
                OpenIndex = -1;
                KeyboardControl = 0;
                _rowHashes = null;
                _parents.Clear();
            }

            public void Validate(SerializedProperty rows, Diagnostics report, bool hasFocus)
            {
                if (OpenIndex >= 0 && (!MatchesAnchor(rows) || (!hasFocus && report?.HasIssueAt(OpenIndex) != true)))
                {
                    CloseRow();
                }

                if (report?.HasDetails != true && OpenIndex < 0)
                {
                    AreIssuesOpen = false;
                }
            }

            public bool MatchesAnchor(SerializedProperty rows) => MatchesAnchor(rows, false);

            public void AcceptLocalEdit(SerializedProperty rows)
            {
                if (!MatchesAnchor(rows, true))
                {
                    CloseRow();
                    return;
                }

                using var row = rows.GetArrayElementAtIndex(OpenIndex);
                _rowHashes[OpenIndex] = row.contentHash;
                foreach (var parent in _parents)
                {
                    using var array = rows.serializedObject.FindProperty(parent.Path);
                    using var parentRow = array.GetArrayElementAtIndex(parent.Index);
                    parent.Hashes[parent.Index] = parentRow.contentHash;
                }
            }

            private bool MatchesAnchor(SerializedProperty rows, bool isLocalEdit)
            {
                if (OpenIndex < 0 || _openedAtUndoVersion != _undoVersion || !CanOpenIssueRow(rows, OpenIndex) ||
                    !MatchesRows(rows, _rowHashes, isLocalEdit ? OpenIndex : -1))
                {
                    return false;
                }

                foreach (var parent in _parents)
                {
                    using var array = rows.serializedObject.FindProperty(parent.Path);
                    if (!MatchesRows(array, parent.Hashes, isLocalEdit ? parent.Index : -1))
                    {
                        return false;
                    }
                }

                return true;
            }

            private static uint[] CaptureRows(SerializedProperty rows)
            {
                var hashes = new uint[rows.arraySize];
                for (int i = 0; i < hashes.Length; i++)
                {
                    using var row = rows.GetArrayElementAtIndex(i);
                    hashes[i] = row.contentHash;
                }

                return hashes;
            }

            private static bool MatchesRows(SerializedProperty rows, uint[] hashes, int editedIndex)
            {
                if (rows == null || rows.arraySize != hashes.Length)
                {
                    return false;
                }

                // 只有刚才通过此详情编辑的行可更新摘要；其余变化使原索引失效。
                for (int i = 0; i < hashes.Length; i++)
                {
                    if (i == editedIndex)
                    {
                        continue;
                    }

                    using var row = rows.GetArrayElementAtIndex(i);
                    if (hashes[i] != row.contentHash)
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        private sealed class KeyComparer : IEqualityComparer<object>
        {
            private readonly IEqualityComparer _comparer;

            public KeyComparer(IEqualityComparer comparer)
            {
                _comparer = comparer;
            }

            public new bool Equals(object x, object y) => _comparer.Equals(x, y);
            public int GetHashCode(object obj) => _comparer.GetHashCode(obj);
        }
    }

    /// <summary>定制原生列表的行标题和键值字段显示名。</summary>
    [CustomPropertyDrawer(typeof(DictionaryItem<,>))]
    internal sealed class DictionaryItemDrawer : PropertyDrawer
    {
        private static readonly GUIContent _key = new GUIContent("键", "Key");
        private static readonly GUIContent _value = new GUIContent("值", "Value");

        internal static string RowTitle(int index) => $"行 [{index}]";

        internal static string RowTitle(SerializedProperty row)
        {
            var path = row.propertyPath;
            return "行 " + path.Substring(path.LastIndexOf('['));
        }

        public override VisualElement CreatePropertyGUI(SerializedProperty property) =>
            CreateRow(property, RowTitle(property));

        internal static Foldout CreateRow(SerializedProperty row, string title, bool canEdit = true)
        {
            var foldout = new Foldout { text = title, value = row.isExpanded };
            var serialized = row.serializedObject;
            var path = row.propertyPath;
            foldout.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == foldout)
                {
                    using var current = serialized.FindProperty(path);
                    if (current != null)
                    {
                        current.isExpanded = evt.newValue;
                    }
                }
            });
            AddFields(foldout, row);
            foldout.contentContainer.SetEnabled(canEdit);
            return foldout;
        }

        internal static void AddFields(VisualElement element, SerializedProperty row)
        {
            using var key = row.FindPropertyRelative("Key");
            using var value = row.FindPropertyRelative("Value");
            if (key != null)
            {
                element.Add(new PropertyField(key, _key.text));
            }

            if (value != null)
            {
                element.Add(new PropertyField(value, _value.text));
            }
        }

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label) =>
            RowHeight(property, property.isExpanded);

        internal static float RowHeight(SerializedProperty row, bool expanded)
        {
            var height = EditorGUIUtility.singleLineHeight;
            if (expanded)
            {
                using var key = row.FindPropertyRelative("Key");
                using var value = row.FindPropertyRelative("Value");
                height += FieldHeight(key, _key);
                height += FieldHeight(value, _value);
            }

            return height;
        }

        private static float FieldHeight(SerializedProperty field, GUIContent label) => field == null
            ? 0
            : EditorGUIUtility.standardVerticalSpacing + EditorGUI.GetPropertyHeight(field, label, true);

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            using (new EditorGUI.PropertyScope(position, label, property))
            {
                DrawRow(position, property, RowTitle(property), true);
            }
        }

        internal static void DrawRow(Rect position, SerializedProperty row, string title, bool foldable)
        {
            position.height = EditorGUIUtility.singleLineHeight;
            if (foldable)
            {
                var wasExpanded = row.isExpanded;
                row.isExpanded = EditorGUI.Foldout(position, wasExpanded, title, true);
                if (!wasExpanded)
                {
                    return;
                }
            }
            else
            {
                EditorGUI.LabelField(position, title);
            }

            using (new EditorGUI.IndentLevelScope())
            {
                using var key = row.FindPropertyRelative("Key");
                using var value = row.FindPropertyRelative("Value");
                DrawField(key, _key);
                DrawField(value, _value);
            }

            void DrawField(SerializedProperty field, GUIContent label)
            {
                if (field == null)
                {
                    return;
                }

                position.y += position.height + EditorGUIUtility.standardVerticalSpacing;
                position.height = EditorGUI.GetPropertyHeight(field, label, true);
                EditorGUI.PropertyField(position, field, label, true);
            }
        }
    }
}
