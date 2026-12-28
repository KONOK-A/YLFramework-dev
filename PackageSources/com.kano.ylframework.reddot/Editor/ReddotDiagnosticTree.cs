using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;

namespace YLFramework.RedDots.Editor
{
    /// <summary>以规范路径维持行身份，从同一份快照投影筛选树和完整的直接子节点。</summary>
    internal sealed class ReddotDiagnosticTree
    {
        private readonly List<Node> _nodes = new();
        private readonly HashSet<int> _expandedBeforeFilter = new();
        private Dictionary<string, Node> _nodesByPath = new(StringComparer.Ordinal);
        private HashSet<int> _included = new();
        private HashSet<int> _nextIncluded = new();
        private HashSet<int> _branches = new();
        private HashSet<int> _nextBranches = new();
        private IReadOnlyList<ReddotDiagnosticNode> _snapshotNodes;
        private string _filter = string.Empty;
        private bool _isPositiveOnly;
        private int _lastId;
        private bool HasFilter => _filter.Length > 0 || _isPositiveOnly;

        internal event Action NodeActivated;

        internal int MatchCount
        {
            get; private set;
        }

        internal TreeView View
        {
            get;
        } = new()
        {
            name = "reddot-tree",
            fixedItemHeight = 26,
            selectionType = SelectionType.Single,
            showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly
        };

        internal Node SelectedNode => View.selectedIndex < 0 ? null : View.GetItemDataForIndex<Node>(View.selectedIndex);

        internal ReddotDiagnosticTree()
        {
            View.makeItem = () => new Row(this);
            View.bindItem = (element, index) => ((Row)element).Bind(View.GetItemDataForIndex<Node>(index));
            View.unbindItem = (element, _) => ((Row)element).Unbind();
            View.SetRootItems(Array.Empty<TreeViewItemData<Node>>());
            View.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (SelectedNode != null && evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
                {
                    NodeActivated?.Invoke();
                    evt.StopPropagation();
                }
            }, TrickleDown.TrickleDown);
            YLEditorInteraction.BindCollection(View);
        }

        internal void Reset()
        {
            _expandedBeforeFilter.Clear();
            _included.Clear();
            _branches.Clear();
            _nodesByPath.Clear();
            _nodes.Clear();
            _snapshotNodes = null;
            _isPositiveOnly = false;
            _filter = string.Empty;
            MatchCount = 0;
            View.SetSelectionWithoutNotify(Array.Empty<int>());
            View.CollapseAll();
            View.SetRootItems(Array.Empty<TreeViewItemData<Node>>());
            View.RefreshItems();
        }

        internal void SetSnapshot(IReadOnlyList<ReddotDiagnosticNode> nodes, string filter, bool isPositiveOnly)
        {
            bool hadFilter = HasFilter;
            bool queryChanged = _filter != filter || _isPositiveOnly != isPositiveOnly;
            _filter = filter;
            _isPositiveOnly = isPositiveOnly;
            // 筛选时临时展开匹配节点的祖先。连续改词不能覆盖进入筛选前的展开状态。
            if (!hadFilter && HasFilter)
            {
                foreach (var node in _nodes)
                {
                    if (View.IsExpanded(node.Id))
                    {
                        _expandedBeforeFilter.Add(node.Id);
                    }
                }
            }

            bool structureChanged = UpdateNodes(nodes);
            if (HasFilter)
            {
                UpdateFilter();
            }
            else
            {
                MatchCount = _nodes.Count;
            }

            if (!structureChanged && !queryChanged && (!HasFilter || _included.SetEquals(_nextIncluded)))
            {
                return;
            }

            int selectedId = SelectedNode?.Id ?? -1;
            var roots = new List<TreeViewItemData<Node>>();
            var expanded = new List<int>();
            foreach (var node in _nodes)
            {
                if (HasFilter && !_nextIncluded.Contains(node.Id))
                {
                    continue;
                }

                node.ProjectedChildren = node.DirectChildren.Count == 0 ? null : new List<TreeViewItemData<Node>>();
                var siblings = node.ParentNode?.ProjectedChildren ?? roots;
                siblings.Add(new TreeViewItemData<Node>(node.Id, node, node.ProjectedChildren));
                bool expand = !queryChanged && View.IsExpanded(node.Id);
                if (hadFilter && !HasFilter)
                {
                    expand = _expandedBeforeFilter.Contains(node.Id);
                }
                else if (HasFilter && _nextBranches.Contains(node.Id) && (queryChanged || !_branches.Contains(node.Id)))
                {
                    expand = true;
                }
                if (expand)
                {
                    expanded.Add(node.Id);
                }
            }

            if (HasFilter)
            {
                (_included, _nextIncluded) = (_nextIncluded, _included);
                (_branches, _nextBranches) = (_nextBranches, _branches);
            }
            else
            {
                _included.Clear();
                _branches.Clear();
                _expandedBeforeFilter.Clear();
            }

            // 原生集合按可见索引提供选中项。先解除旧索引，再按同代路径 ID 恢复，避免误选插入的新行。
            View.SetSelectionWithoutNotify(Array.Empty<int>());
            View.CollapseAll();
            View.SetRootItems(roots);
            foreach (int id in expanded)
            {
                View.viewController.ExpandItem(id, false, false);
            }
            View.RefreshItems();
            if (selectedId >= 0 && View.viewController.GetIndexForId(selectedId) >= 0)
            {
                View.SetSelectionByIdWithoutNotify(new[] { selectedId });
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
                    _nodes[index].Update(nodes[index]);
                }
                if (index == nodes.Count)
                {
                    return false;
                }
            }

            var oldNodes = _nodesByPath;
            _nodesByPath = new Dictionary<string, Node>(nodes.Count, StringComparer.Ordinal);
            _nodes.Clear();
            // 快照按规范路径排序，父路径一定先于自己的任何子节点。
            foreach (var data in nodes)
            {
                string path = data.Path;
                int parentEnd = path.LastIndexOf('/', path.Length - 2);
                var parent = parentEnd >= 0 ? _nodesByPath[path.Substring(0, parentEnd + 1)] : null;
                string name = path.Substring(parentEnd + 1, path.Length - parentEnd - 2);
                int id = oldNodes.TryGetValue(path, out var old) ? old.Id : ++_lastId;
                var node = new Node(data, id, name, parent);
                _nodes.Add(node);
                _nodesByPath.Add(path, node);
                parent?.DirectChildren.Add(node);
            }
            return true;
        }

        private void UpdateFilter()
        {
            _nextIncluded.Clear();
            _nextBranches.Clear();
            MatchCount = 0;
            foreach (var node in _nodes)
            {
                if (_isPositiveOnly && node.Data.Value == 0 ||
                    node.Data.Path.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                MatchCount++;
                _nextIncluded.Add(node.Id);
                for (var parent = node.ParentNode; parent != null && _nextBranches.Add(parent.Id);
                    parent = parent.ParentNode)
                {
                    _nextIncluded.Add(parent.Id);
                }
            }
        }

        internal sealed class Node
        {
            internal readonly int Id;
            internal readonly string Name;
            internal readonly Node ParentNode;
            internal readonly List<Node> DirectChildren = new();
            internal List<TreeViewItemData<Node>> ProjectedChildren;
            internal Row VisibleRow;
            internal ReddotDiagnosticNode Data
            {
                get; private set;
            }

            internal Node(ReddotDiagnosticNode data, int id, string name, Node parent)
            {
                Data = data;
                Id = id;
                Name = name;
                ParentNode = parent;
            }

            internal void Update(ReddotDiagnosticNode data)
            {
                bool changed = Data.Value != data.Value;
                Data = data;
                if (changed)
                {
                    VisibleRow?.UpdateValue(data.Value, changed: true);
                }
            }
        }

        internal sealed class Row : VisualElement
        {
            private readonly Label _name = new() { name = "reddot-node", enableRichText = false };
            private readonly Label _value = new() { name = "reddot-value" };
            private Node _node;
            private IVisualElementScheduledItem _stopHighlight;

            internal Row(ReddotDiagnosticTree tree)
            {
                AddToClassList("reddot-row");
                Add(_name);
                Add(_value);
                YLEditorInteraction.ShowClippedText(_name, _name, tooltipIncludesFullText: true);
                YLEditorInteraction.ShowClippedText(_value, _value);
                RegisterCallback<ClickEvent>(evt =>
                {
                    if (evt.button == 0 && _node != null && tree.SelectedNode == _node)
                    {
                        tree.NodeActivated?.Invoke();
                    }
                });
            }

            internal void Bind(Node node)
            {
                Unbind();
                _node = node;
                _name.text = node.Name;
                _name.tooltip = node.Data.Path;
                node.VisibleRow = this;
                UpdateValue(node.Data.Value, changed: false);
            }

            internal void UpdateValue(long value, bool changed)
            {
                _value.text = value.ToString(CultureInfo.InvariantCulture);
                _value.EnableInClassList("yl-muted", value == 0);
                // 只在可见行的值改变时短亮。首次绑定、滚动和筛选重建不播放动画。
                if (!changed || YLEditorInteraction.IsReduced(this))
                {
                    ClearHighlight();
                    return;
                }
                _value.AddToClassList("reddot-changed");
                _stopHighlight ??= _value.schedule.Execute(ClearHighlight);
                _stopHighlight.ExecuteLater(200);
            }

            private void ClearHighlight()
            {
                _value.RemoveFromClassList("reddot-changed");
            }

            internal void Unbind()
            {
                _stopHighlight?.Pause();
                ClearHighlight();
                if (_node?.VisibleRow == this)
                {
                    _node.VisibleRow = null;
                }
                _node = null;
                _name.tooltip = null;
                _name.text = string.Empty;
                _value.text = string.Empty;
            }
        }
    }
}
