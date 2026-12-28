using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using YLFramework.StateMachine;

namespace YLFramework.Editor.StateMachine
{
    public partial class FsmEditorWindow
    {
        private VisualElement _identity;
        private FsmGraphIcon _stateIcon;
        private Button _enterLayer;
        private Button _backToNode;
        private Button _inspect;
        private Foldout _linkedStates;
        private Foldout _relations;
        private Foldout _parameterLinks;
        private ScrollView _linkScroll;
        private FsmParameterData _linkedParameter;
        private int? _parameterLinkVersion;
        private int? _linksVersion;
        private bool _detailsBound;

        // 结构操作可能在下一次窗口刷新前已保存。此时脏计数会恢复，选中对象也可能保持不变。
        internal static void InvalidateLinks(RuntimeFsmController owner)
        {
            if (_instance && _instance._controller == owner)
            {
                _instance._linksVersion = null;
                _instance._parameterLinkVersion = null;
            }
        }

        // 同一帧保存后，脏计数和条件数都可能不变。按引用定位受影响的边，不干扰其他条件的输入。
        internal static void RefreshConditionBinding(FsmConditionData condition, bool refreshDetails = true)
        {
            if (!_instance || !_instance._controller || _instance._graphGui == null)
            {
                return;
            }

            var canvas = _instance._graphGui.Transition;
            foreach (var path in canvas.Paths)
            {
                var edge = path.Edge;
                if (edge.conditions?.Contains(condition) == true ||
                    edge.groupConditions?.Exists(group => group?.conditions?.Contains(condition) == true) == true)
                {
                    path.CaptionFor = null;
                    canvas.MarkDirtyRepaint();
                }
            }
            if (refreshDetails && _instance._detailEditor is FsmTransitionInspector inspector)
            {
                inspector.RefreshConditionBinding(_instance._controller, condition);
            }
        }

        private void BuildDetailsPane()
        {
            _details = CreatePane("fsm-details");
            TrackActivePage(_details, Page.Details);
            _details.RegisterCallback<FocusOutEvent>(evt =>
            {
                if (evt.relatedTarget is not VisualElement next || !_details.Contains(next))
                {
                    CommitStateNameEdit();
                }
            });
            _detailHeader = new VisualElement { name = "fsm-detail-header" };
            _backToNode = IconButton(_detailHeader, "fsm-return-node", "arrow-left",
                "返回上次选择的节点  Esc", () => _graphGui.ReturnFromTransition());
            _stateIcon = new FsmGraphIcon(FsmGlyph.State, 21) { name = "fsm-detail-icon" };
            _detailHeader.Add(_stateIcon);
            _identity = new VisualElement { name = "fsm-identity-text" };
            _detailHeader.Add(_identity);
            _detailTitle = new Label { name = "fsm-detail-title", enableRichText = false };
            YLEditorInteraction.ShowClippedText(_detailTitle, _detailTitle);
            _enterLayer = AddButton(_detailHeader, "fsm-enter-layer", "进入", () =>
            {
                if (_selectedState != null && _graphGui.GetNode(_selectedState.name) is { } node &&
                    node.Data == _selectedState)
                {
                    _graphGui.EnterLayer(node);
                    ShowCanvas();
                }
            });
            YLEditorIcon.Trailing(_enterLayer, "chevron-right");
            _enterLayer.tooltip = "进入子状态机";
            _inspect = IconButton(_detailHeader, "fsm-inspector", "external-link",
                "在 Inspector 打开当前选择", OpenInInspector);
            _details.Add(_detailHeader);
            _detailHint = new Label { name = "fsm-detail-hint" };
            _details.Add(_detailHint);
            _detailScroll = new ScrollView { name = "fsm-detail-scroll" };
            _detailScroll.contentContainer.name = "fsm-detail-content";
            _details.Add(_detailScroll);
            _sidebar.Add(_details);
        }

        private void ShowCanvas()
        {
            if (!_isWide)
            {
                _lastActivePage = _page = Page.Canvas;
                ApplyLayout();
            }
            _graphGui.Focus();
        }

        private void SetDetailHeader()
        {
            bool hasEdge = _selectedTransition != null;
            bool hasState = _selectedState != null;
            bool multiple = _selectionCount > 1;
            bool show = _controller && !multiple;
            SetVisible(_detailHeader, show);
            SetVisible(_detailScroll, show);
            SetVisible(_detailHint, !show);
            _detailHint.text = multiple ? $"已选择 {_selectionCount} 个状态。单选时可编辑详情。" : "请先选择状态机配置。";
            SetVisible(_inspect, hasEdge || hasState);
            SetVisible(_backToNode, hasEdge);
            SetVisible(_stateIcon, !hasEdge);
            SetVisible(_enterLayer, hasState && _selectedState.isSubStateMachine);
            _stateIcon.SetGlyph(hasState ? FsmGraphIcon.Kind(_selectedState) : FsmGlyph.Graph);
            _details.EnableInClassList("fsm-transition", hasEdge);
            if (show && !hasState && !hasEdge)
            {
                _detailTitle.text = string.IsNullOrEmpty(_parentLayer) ? "基础层" : _parentLayer;
                _identity.Add(_detailTitle);
                _identity.Add(new Label("当前层") { name = "fsm-state-info" });
            }
        }

        private void OpenInInspector()
        {
            CommitStateNameEdit();
            // 每次选择使用新代理，锁定的 Inspector 仍持有原代理。Unity 在解除引用后可回收它。
            const HideFlags Flags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild;
            ScriptableObject inspection;
            if (_controller && _selectedState != null && _controller.states.Contains(_selectedState))
            {
                var target = CreateInstance<FsmStateInspectorHelper>();
                target.hideFlags = Flags;
                target.name = StateMachineEditorTools.GetStateLabel(_selectedState);
                target.controller = _controller;
                target.node = _selectedState;
                inspection = target;
            }
            else if (_controller && _selectedTransition != null && _controller.transitions.Contains(_selectedTransition))
            {
                var target = CreateInstance<FsmTransitionInspectorHelper>();
                target.hideFlags = Flags;
                target.name = $"{_selectedTransition.fromStateName} → {_selectedTransition.toStateName}";
                target.controller = _controller;
                target.transition = _selectedTransition;
                inspection = target;
            }
            else
            {
                return;
            }

            _inspectorSelection = inspection;
            Selection.activeObject = inspection;
            EditorApplication.ExecuteMenuItem("Window/General/Inspector");
        }

        private void RefreshDetails(bool isUndo)
        {
            FsmStateNodeData state = null;
            FsmTransitionData transition = null;
            int count = 0;
            if (_controller)
            {
                foreach (var item in _graphGui.selection)
                {
                    if (item is FsmNodeView node && _graphGui.GetNode(node.Data.name) == node &&
                        _controller.states.Contains(node.Data))
                    {
                        count++;
                        state = node.Data;
                    }
                }

                if (count != 1)
                {
                    state = null;
                }

                var edge = _graphGui.Transition.Selection;
                if (count == 0 && edge != null && Context.Instance.GetCurrentShowTransitionData()?.Contains(edge) == true)
                {
                    transition = edge;
                }
            }

            if (_detailsBound && !isUndo && count == _selectionCount && state == _selectedState &&
                transition == _selectedTransition)
            {
                return;
            }

            if (!isUndo)
            {
                CommitStateNameEdit();
            }

            ClearDetails();
            _selectionCount = count;
            _selectedState = state;
            _selectedTransition = transition;
            if (state != null)
            {
                _stateTarget = CreateInstance<FsmStateInspectorHelper>();
                _stateTarget.hideFlags = HideFlags.HideAndDontSave;
                _stateTarget.controller = _controller;
                _stateTarget.node = state;
                _stateTarget.grap = _graphGui;
                UnityEditor.Editor.CreateCachedEditor(_stateTarget, null, ref _detailEditor);
            }
            else if (transition != null)
            {
                _transitionTarget = CreateInstance<FsmTransitionInspectorHelper>();
                _transitionTarget.hideFlags = HideFlags.HideAndDontSave;
                _transitionTarget.controller = _controller;
                _transitionTarget.transition = transition;
                UnityEditor.Editor.CreateCachedEditor(_transitionTarget, null, ref _detailEditor);
            }

            var content = _detailScroll.contentContainer;
            SetDetailHeader();
            if (_detailEditor is FsmTransitionInspector transitionEditor)
            {
                transitionEditor.BuildDetails(content, this, _identity);
            }
            else if (_controller && count <= 1)
            {
                _linkedStates = DetailSection(content, "fsm-detail-states");
                if (_detailEditor is FsmStateInspector stateEditor)
                {
                    stateEditor.BuildDetails(content, _identity);
                    _relations = DetailSection(content, "fsm-detail-relations");
                }
                RefreshLinks(force: true);
            }
            _detailsBound = true;

            if (!isUndo && _isWide && !_keepParameters && (count > 0 || transition != null))
            {
                _sidebarPage = Page.Details;
                ApplyLayout();
            }

            Repaint();
        }

        private void ClearDetails()
        {
            if (_detailEditor)
            {
                if (_detailEditor is FsmStateInspector state)
                {
                    state.CancelNameEdit();
                }

                DestroyImmediate(_detailEditor);
            }

            if (_stateTarget)
            {
                DestroyImmediate(_stateTarget);
            }

            if (_transitionTarget)
            {
                DestroyImmediate(_transitionTarget);
            }

            _detailEditor = null;
            _stateTarget = null;
            _transitionTarget = null;
            _selectedState = null;
            _selectedTransition = null;
            _selectionCount = 0;
            _identity?.Clear();
            _linkedStates = null;
            _relations = null;
            _detailsBound = false;
            if (_detailScroll != null)
            {
                _detailScroll.Clear();
                _detailScroll.scrollOffset = Vector2.zero;
            }
        }

        internal static Foldout DetailSection(VisualElement parent, string name)
        {
            var section = new Foldout { name = name, value = true };
            section.AddToClassList("yl-card");
            section.AddToClassList("fsm-section");
            parent.Add(section);
            return section;
        }

        private void RefreshLinks(bool force)
        {
            if (_linkedStates == null || !_controller)
            {
                return;
            }
            int version = EditorUtility.GetDirtyCount(_controller);
            if (!force && _linksVersion == version)
            {
                return;
            }
            _linksVersion = version;
            var selected = _selectedState;
            bool entry = selected?.IsEntryState == true;
            bool nested = selected?.isSubStateMachine == true;
            int count = 0;
            if ((selected == null || nested || entry) && _controller.states != null)
            {
                string parent = nested ? selected.name : _parentLayer;
                foreach (var state in _controller.states)
                {
                    if (state != null && !state.isBuiltInState && state.Parent == parent &&
                        (!entry || state.isDefaultState))
                    {
                        BindStateRow(_linkedStates.contentContainer, count++, state, nested);
                    }
                }
            }
            TrimRows(_linkedStates.contentContainer, count);
            _linkedStates.text = entry ? "默认状态" : (nested ? "子状态  " : "状态  ") + count;
            SetVisible(_linkedStates, count > 0);
            if (_relations == null)
            {
                return;
            }

            int edges = 0;
            var transitions = Context.Instance.GetCurrentShowTransitionData();
            if (transitions != null)
            {
                // 保留配置内顺序，先列去向再列来源。旧资产的自环只在去向出现一次。
                foreach (var edge in transitions)
                {
                    if (edge?.fromStateName == selected.name)
                    {
                        BindRelation(_relations.contentContainer, edges++, edge, "转到", DisplayName(edge.toStateName));
                    }
                }
                foreach (var edge in transitions)
                {
                    if (edge?.toStateName == selected.name && edge.fromStateName != selected.name)
                    {
                        BindRelation(_relations.contentContainer, edges++, edge, "来自", DisplayName(edge.fromStateName));
                    }
                }
            }
            TrimRows(_relations.contentContainer, edges);
            _relations.text = "过渡  " + edges;
            SetVisible(_relations, edges > 0);
        }

        private string DisplayName(string name) => _graphGui.GetNode(name) is { } node
            ? StateMachineEditorTools.GetStateLabel(node.Data) : name;

        private static void TrimRows(VisualElement parent, int count)
        {
            while (parent.childCount > count)
            {
                parent.RemoveAt(parent.childCount - 1);
            }
        }

        private static Button LinkRow(VisualElement parent, int index, object data, string className)
        {
            var row = new Button { userData = data };
            row.AddToClassList("fsm-link");
            row.AddToClassList(className);
            if (index < parent.childCount)
            {
                parent.RemoveAt(index);
            }
            parent.Insert(index, row);
            return row;
        }

        private static Label LinkText(Button row, string className)
        {
            var label = new Label { enableRichText = false, pickingMode = PickingMode.Ignore };
            label.AddToClassList(className);
            row.Add(label);
            return label;
        }

        private void BindStateRow(VisualElement parent, int index, FsmStateNodeData state, bool child)
        {
            var row = index < parent.childCount ? (Button)parent[index] : null;
            if (row?.userData != state)
            {
                row = LinkRow(parent, index, state, "fsm-state-link");
                row.Add(new FsmGraphIcon(FsmGraphIcon.Kind(state), 14));
                LinkText(row, "fsm-link-title");
                row.Add(new FsmGraphIcon(FsmGlyph.Default, 10) { name = "fsm-default-diamond" });
                LinkText(row, "fsm-link-default").text = "默认";
                row.Add(new FsmGraphIcon(FsmGlyph.Next, 12));
                row.clicked += () =>
                {
                    if (row.panel == null || !_controller || !_controller.states.Contains(state))
                    {
                        return;
                    }
                    if (child && _selectedState != null && _graphGui.GetNode(_selectedState.name) is { } node &&
                        node.Data == _selectedState)
                    {
                        _graphGui.EnterLayer(node, state);
                        ShowCanvas();
                    }
                    else if (!child)
                    {
                        SelectState(state);
                    }
                };
            }

            string title = StateMachineEditorTools.GetStateLabel(state);
            row.tooltip = (child ? "进入并选择 " : "选择 ") + title;
            ((Label)row[1]).text = title;
            SetVisible(row[2], state.isDefaultState);
            SetVisible(row[3], state.isDefaultState);
        }

        internal void SelectState(FsmStateNodeData state)
        {
            if (_graphGui.GetNode(state.name) is not { } node || node.Data != state)
            {
                return;
            }
            _graphGui.SelectAndReveal(node);
            ShowCanvas();
        }

        internal void SelectParameter(RuntimeFsmController owner, FsmParameterData parameter = null)
        {
            if (_controller != owner || !owner || parameter != null && owner.parameters?.Contains(parameter) != true)
            {
                return;
            }
            _keepParameters = true;
            _lastActivePage = _sidebarPage = _page = Page.Parameters;
            ApplyLayout();
            _paramLayer.Refresh(false);
            if (parameter != null)
            {
                _paramLayer.Select(parameter);
            }
            RefreshParameterLinks(true);
        }

        private void RefreshParameterLinks(bool force)
        {
            var parameter = _paramLayer.Selected;
            int version = _controller ? EditorUtility.GetDirtyCount(_controller) : 0;
            if (!force && parameter == _linkedParameter && version == _parameterLinkVersion)
            {
                return;
            }
            _parameterLinkVersion = version;
            _linkedParameter = parameter;
            int count = 0;
            if (parameter != null && StateMachineEditorTools.UniqueParameter(_controller, parameter.name) == parameter &&
                Context.Instance.GetCurrentShowTransitionData() is { } transitions)
            {
                foreach (var edge in transitions)
                {
                    if (edge != null && !FsmTransitionInspector.MissingGroups(edge) &&
                        (edge.conditions.Exists(Uses) || edge.groupConditions.Exists(group => group.conditions.Exists(Uses))))
                    {
                        string title = $"{DisplayName(edge.fromStateName)} → {DisplayName(edge.toStateName)}";
                        BindRelation(_parameterLinks.contentContainer, count++, edge, "", title);
                    }
                }
            }
            TrimRows(_parameterLinks.contentContainer, count);
            _parameterLinks.text = "关联过渡  " + count;
            SetVisible(_linkScroll, count > 0);
            _paramLayer.ShowRelatedLinks(count > 0);

            bool Uses(FsmConditionData item) => item?.parameterName == parameter.name;
        }

        private void BindRelation(VisualElement parent, int index, FsmTransitionData edge, string direction, string title)
        {
            var row = index < parent.childCount ? (Button)parent[index] : null;
            if (row?.userData != edge)
            {
                row = LinkRow(parent, index, edge, "fsm-relation");
                var icon = new FsmGraphIcon(FsmGlyph.Relation, 13);
                if (direction == "来自")
                {
                    icon.AddToClassList("fsm-incoming");
                }
                row.Add(icon);
                var prefix = LinkText(row, "fsm-link-direction");
                prefix.text = direction;
                SetVisible(prefix, direction.Length > 0);
                LinkText(row, "fsm-link-title");
                LinkText(row, "fsm-link-condition");
                row.clicked += () =>
                {
                    if (row.panel != null && _graphGui.IsTransitionVisible(edge))
                    {
                        _keepParameters = false;
                        _sidebarPage = Page.Details;
                        _page = Page.Details;
                        _graphGui.SelectTransition(edge);
                        ApplyLayout();
                    }
                };
                // 与画布的 MouseLeave 使用同一组事件，否则稍后到达的兼容事件会清掉刚建立的联动。
                row.RegisterCallback<MouseEnterEvent>(_ =>
                {
                    if (_graphGui.IsTransitionVisible(edge))
                    {
                        _graphGui.Transition.Highlight(edge);
                    }
                });
                row.RegisterCallback<MouseLeaveEvent>(_ => ClearRelation());
                row.RegisterCallback<DetachFromPanelEvent>(_ => ClearRelation());

                void ClearRelation()
                {
                    if (_graphGui?.Transition.Hovered == edge)
                    {
                        _graphGui.Transition.Highlight(null);
                    }
                }
            }
            string condition = FsmTransitionBackground.ConditionDetails(_controller, edge);
            ((Label)row[2]).text = title;
            ((Label)row[3]).text = direction.Length > 0 ? FsmTransitionBackground.ConditionCaption(_controller, edge) : "";
            SetVisible(row[3], direction.Length > 0);
            row.tooltip = $"{DisplayName(edge.fromStateName)} → {DisplayName(edge.toStateName)}\n{condition}";
            row.EnableInClassList("fsm-highlight", _graphGui.Transition.Hovered == edge);
        }

        internal void HighlightTransitionRow(FsmTransitionData edge)
        {
            ShowHighlight(_relations);
            ShowHighlight(_parameterLinks);

            void ShowHighlight(Foldout group)
            {
                if (group == null)
                {
                    return;
                }
                foreach (var row in group.contentContainer.Children())
                {
                    row.EnableInClassList("fsm-highlight", row.userData == edge);
                }
            }
        }
    }
}
