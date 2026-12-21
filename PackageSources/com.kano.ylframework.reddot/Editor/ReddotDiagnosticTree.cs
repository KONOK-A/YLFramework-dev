using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
#if UNITY_6000_2_OR_NEWER
using TreeView = UnityEditor.IMGUI.Controls.TreeView<int>;
using TreeViewItem = UnityEditor.IMGUI.Controls.TreeViewItem<int>;
using TreeViewState = UnityEditor.IMGUI.Controls.TreeViewState<int>;
#endif

namespace YLFramework.RedDots.Editor
{
    /// <summary>以规范路径维持 TreeView 行身份，从同一份快照投影筛选树和完整的直接子节点。</summary>
    internal sealed class ReddotDiagnosticTree : TreeView
    {
        private const float RowInset = 6f;
        private readonly Dictionary<int, Node> _nodesById = new();
        private readonly List<Node> _nodes = new();
        private readonly List<int> _expandedNodeIdsBeforeFilter = new();
        private readonly GUIContent _pathHint = new();
        private readonly GUIContent _valueContent = new();
        private Dictionary<string, Node> _nodesByPath = new(StringComparer.Ordinal);
        private HashSet<int> _includedNodeIds = new();
        private HashSet<int> _nextIncludedNodeIds = new();
        private HashSet<int> _filterBranchIds = new();
        private HashSet<int> _nextFilterBranchIds = new();
        private IReadOnlyList<ReddotDiagnosticNode> _snapshotNodes;
        private string _filter = string.Empty;
        private bool _isPositiveOnly;
        private int _lastId;
        private int _maxDepth;
        private float _valueWidth;
        private GUIStyle _valueStyle;
        private GUIStyle _zeroStyle;

        internal event Action NodeActivated;

        internal int MatchCount
        {
            get; private set;
        }

        internal Node SelectedNode
        {
            get
            {
                var selection = GetSelection();
                return selection.Count == 1 && _nodesById.TryGetValue(selection[0], out var node) ? node : null;
            }
        }

        private bool HasFilter => _filter.Length > 0 || _isPositiveOnly;

        internal ReddotDiagnosticTree() : base(new TreeViewState())
        {
            rowHeight = 22f;
            showAlternatingRowBackgrounds = true;
            Reload();
        }

        internal void SetSnapshot(IReadOnlyList<ReddotDiagnosticNode> nodes, string filter, bool isPositiveOnly)
        {
            bool hadFilter = HasFilter;
            bool isQueryChanged = !string.Equals(_filter, filter, StringComparison.Ordinal) ||
                _isPositiveOnly != isPositiveOnly;
            _filter = filter;
            _isPositiveOnly = isPositiveOnly;
            bool hasFilter = HasFilter;
            // 筛选时临时展开匹配节点的祖先。只在进入筛选时保存原展开状态，连续改词不会覆盖它。
            if (!hadFilter && hasFilter)
            {
                _expandedNodeIdsBeforeFilter.AddRange(GetExpanded());
            }

            bool isTreeChanged = UpdateNodes(nodes);
            if (hasFilter)
            {
                UpdateFilter();
            }
            else
            {
                MatchCount = _nodes.Count;
            }

            if (!isTreeChanged && !isQueryChanged && (!hasFilter || _includedNodeIds.SetEquals(_nextIncludedNodeIds)))
            {
                return;
            }

            if (hasFilter)
            {
                var expanded = isQueryChanged ? new HashSet<int>() : new HashSet<int>(GetExpanded());
                foreach (int branchId in _nextFilterBranchIds)
                {
                    if (isQueryChanged || !_filterBranchIds.Contains(branchId))
                    {
                        expanded.Add(branchId);
                    }
                }

                (_includedNodeIds, _nextIncludedNodeIds) = (_nextIncludedNodeIds, _includedNodeIds);
                (_filterBranchIds, _nextFilterBranchIds) = (_nextFilterBranchIds, _filterBranchIds);
                Reload();
                SetExpanded(new List<int>(expanded));
            }
            else
            {
                _includedNodeIds.Clear();
                _filterBranchIds.Clear();
                Reload();
                if (hadFilter)
                {
                    SetExpanded(_expandedNodeIdsBeforeFilter.ToArray());
                    _expandedNodeIdsBeforeFilter.Clear();
                }
            }

            var selected = SelectedNode;
            if (selected == null || hasFilter && !_includedNodeIds.Contains(selected.id))
            {
                SetSelection(Array.Empty<int>());
            }
        }

        private bool UpdateNodes(IReadOnlyList<ReddotDiagnosticNode> nodes)
        {
            if (ReferenceEquals(nodes, _snapshotNodes))
            {
                return false;
            }

            _snapshotNodes = nodes;
            if (nodes.Count == _nodes.Count)
            {
                int index = 0;
                for (; index < nodes.Count && nodes[index].Path == _nodes[index].Data.Path; index++)
                {
                    _nodes[index].Data = nodes[index];
                }

                if (index == nodes.Count)
                {
                    return false;
                }
            }

            var oldNodes = _nodesByPath;
            _nodesByPath = new Dictionary<string, Node>(nodes.Count, StringComparer.Ordinal);
            _nodesById.Clear();
            _nodes.Clear();
            _maxDepth = 0;
            // 快照按规范路径排序，父路径一定先于自己的任何子节点。
            foreach (var data in nodes)
            {
                var path = data.Path;
                int parentEnd = path.LastIndexOf('/', path.Length - 2);
                var parent = parentEnd >= 0 ? _nodesByPath[path.Substring(0, parentEnd + 1)] : null;
                var name = path.Substring(parentEnd + 1, path.Length - parentEnd - 2);
                int id = oldNodes.TryGetValue(path, out var old) ? old.id : ++_lastId;
                var node = new Node(data, id, name, parent);
                _nodes.Add(node);
                _nodesByPath.Add(path, node);
                _nodesById.Add(id, node);
                parent?.DirectChildren.Add(node);
                _maxDepth = Math.Max(_maxDepth, node.depth);
            }

            return true;
        }

        private void UpdateFilter()
        {
            _nextIncludedNodeIds.Clear();
            _nextFilterBranchIds.Clear();
            MatchCount = 0;
            foreach (var node in _nodes)
            {
                if (_isPositiveOnly && node.Data.Value == 0 ||
                    node.Data.Path.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                MatchCount++;
                _nextIncludedNodeIds.Add(node.id);
                for (var parent = node.ParentNode; parent != null && _nextFilterBranchIds.Add(parent.id);
                    parent = parent.ParentNode)
                {
                    _nextIncludedNodeIds.Add(parent.id);
                }
            }
        }

        protected override TreeViewItem BuildRoot()
        {
            var root = new TreeViewItem(0, -1) { children = new List<TreeViewItem>() };
            foreach (var node in _nodes)
            {
                node.children = null;
                node.parent = null;
                if (!HasFilter || _includedNodeIds.Contains(node.id))
                {
                    (node.ParentNode as TreeViewItem ?? root).AddChild(node);
                }
            }

            return root;
        }

        internal float GetValueRightInset(float viewportHeight) =>
            RowInset + (totalHeight > viewportHeight ? GUI.skin.verticalScrollbar.fixedWidth : 0f);

        internal void Draw(Rect rect)
        {
            _valueStyle ??= new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleRight };
            _zeroStyle ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };
            if (_valueWidth == 0f)
            {
                _valueContent.text = long.MaxValue.ToString(CultureInfo.InvariantCulture);
                _valueWidth = Mathf.Max(74f, Mathf.Ceil(_valueStyle.CalcSize(_valueContent).x));
            }

            // 深层路径在窄栏也要给折叠箭头、节点名和值各留出可操作区域。
            depthIndentWidth = Mathf.Min(14f, Mathf.Max(0f, rect.width - _valueWidth - 76f) / Math.Max(1, _maxDepth));
            OnGUI(rect);
        }

        protected override void RowGUI(RowGUIArgs args)
        {
            var node = (Node)args.item;
            var row = args.rowRect;
            var value = new Rect(row.xMax - _valueWidth - RowInset, row.y, _valueWidth, row.height);
            var name = row;
            name.xMin += GetContentIndent(node);
            name.xMax = Mathf.Max(name.xMin, value.xMin - RowInset);
            DefaultGUI.Label(name, node.displayName, args.selected, args.focused);
            _pathHint.tooltip = node.Data.Path;
            GUI.Label(name, _pathHint, GUIStyle.none);
            _valueContent.text = node.Data.Value.ToString(CultureInfo.InvariantCulture);
            GUI.Label(value, _valueContent, node.Data.Value == 0 ? _zeroStyle : _valueStyle);
        }

        protected override bool CanMultiSelect(TreeViewItem item) => false;

        protected override void SingleClickedItem(int id) => NodeActivated?.Invoke();

        protected override void KeyEvent()
        {
            var current = Event.current;
            if (SelectedNode != null && current.type == EventType.KeyDown &&
                (current.keyCode == KeyCode.Return || current.keyCode == KeyCode.KeypadEnter))
            {
                NodeActivated?.Invoke();
                current.Use();
                return;
            }

            base.KeyEvent();
        }

        internal sealed class Node : TreeViewItem
        {
            internal ReddotDiagnosticNode Data
            {
                get; set;
            }

            internal Node ParentNode
            {
                get;
            }

            internal List<Node> DirectChildren { get; } = new();

            internal Node(ReddotDiagnosticNode data, int id, string name, Node parent)
                : base(id, parent == null ? 0 : parent.depth + 1, name)
            {
                Data = data;
                ParentNode = parent;
            }
        }
    }
}
