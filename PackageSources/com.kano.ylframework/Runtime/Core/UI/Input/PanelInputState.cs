using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace YLFramework.Core
{
    /// <summary>一个精确 Panel 会话的输入门禁、捕获撤销与选择恢复状态。</summary>
    /// <remarks>门禁只写自有组件，不保存或恢复业务的 interactable/enabled/raycastTarget。</remarks>
    internal sealed class PanelInputState
    {
        private const int MaxApplyPasses = 32;
        private readonly PanelBase _panel;
        private readonly object _session;
        private readonly UIRootContext _root;
        private readonly List<UIBehaviour> _nodeComponents = new List<UIBehaviour>();
        private readonly List<Graphic> _backgroundGraphics = new List<Graphic>();
        private readonly HashSet<GameObject> _presentations = new HashSet<GameObject>();
        private readonly HashSet<GameObject> _nativePopupContent = new HashSet<GameObject>();
        private bool _hasEnded;
        private bool _isApplying;
        private bool _shouldCancelCaptures;
        private GameObject _pendingSelection;
        private EventSystem _pendingSelectionSystem;
        private readonly Dictionary<Selectable, PanelInputGate> _groups = new Dictionary<Selectable, PanelInputGate>();
        private readonly List<Selectable> _selectables = new List<Selectable>();
        private readonly List<Selectable> _focusCandidates = new List<Selectable>();
        private readonly List<Canvas> _canvases = new List<Canvas>();
        private readonly List<PanelRaycastGate> _gates = new List<PanelRaycastGate>();
        private readonly List<UIBehaviour> _targets = new List<UIBehaviour>();
        private readonly HashSet<PanelInputCapture> _captures = new HashSet<PanelInputCapture>();
        internal bool IsBlocked;
        internal GameObject Selection;
        internal EventSystem SelectionSystem;

        /// <summary>固定输入状态所属的会话，防止同一面板组件复用后接收旧状态。</summary>
        internal PanelInputState(PanelBase panel)
        {
            this._panel = panel;
            _session = panel.Session;
            _root = panel.Root;
        }
        internal PanelInputState(UIRootContext root) => _root = root;
        internal UIRootContext Root => _root;
        internal bool HasIdentity => !_hasEnded &&
            (ReferenceEquals(_panel, null) ? _root : _panel && ReferenceEquals(_panel.Session, _session));
        private bool HasCurrentSession => HasIdentity && (ReferenceEquals(_panel, null) || (!_panel.IsRemoving &&
            _panel.Module != null && _panel.Module.State != ModuleState.Closing));
        internal bool IsCurrent => HasCurrentSession;
        internal bool BlocksInput => !IsCurrent || (_panel ? _panel.IsInputBlocked : IsBlocked || !_root.IsAvailable);

        /// <summary>拒绝跨 Panel 的 Selectable 祖先链，避免独立子面板继承另一会话的控件门禁。</summary>
        internal static void ValidateHierarchy(PanelBase owner)
        {
            foreach (var selectable in owner.GetComponentsInChildren<Selectable>(true))
            {
                if (selectable.GetComponentInParent<PanelBase>(true) != owner)
                {
                    continue;
                }

                for (var parent = selectable.transform.parent; parent; parent = parent.parent)
                {
                    if (parent.TryGetComponent<Selectable>(out var ancestor) && ancestor.GetComponentInParent<PanelBase>(true) != owner)
                    {
                        throw new InvalidOperationException("独立子 Panel 不能位于另一 Panel 的 Selectable 子树中。请将子 Panel 移到该控件之外的同级容器。");
                    }
                }
            }
        }

        /// <summary>更新阻挡意图并安装门禁；首次转为阻挡时先撤销手势及输入框激活，再关闭交互。</summary>
        internal void Apply(bool blocked)
        {
            _shouldCancelCaptures |= blocked && !IsBlocked;
            IsBlocked = blocked;
            if (!HasCurrentSession || _isApplying)
            {
                return;
            }

            _isApplying = true;
            try
            {
                // CanvasGroup 修改会同步调用业务 OnCanvasGroupChanged，回调里的新模态意图在返回前落实。
                for (int pass = 0; pass < MaxApplyPasses; pass++)
                {
                    blocked = IsBlocked;
                    ApplyCurrentInput(blocked);
                    if (!HasCurrentSession || (IsBlocked == blocked && !_shouldCancelCaptures))
                    {
                        return;
                    }
                }

                throw new InvalidOperationException("CanvasGroup 输入门禁回调未能收敛到稳定的阻挡状态。");
            }
            finally
            {
                _isApplying = false;
            }
        }

        private void ApplyCurrentInput(bool blocked)
        {
            if (blocked && _shouldCancelCaptures)
            {
                InputSystemBridge.CancelBlockedScroll(this);
            }
            FinishPendingSelection();
            if (!HasCurrentSession || IsBlocked != blocked)
            {
                return;
            }

            EnsureGates();
            if (!HasCurrentSession || IsBlocked != blocked)
            {
                return;
            }

            if (_shouldCancelCaptures)
            {
                _shouldCancelCaptures = false;
                foreach (var capture in new List<PanelInputCapture>(_captures))
                {
                    if (capture && Owns(capture.gameObject))
                    {
                        capture.Invalidate(this);
                    }

                    if (!HasCurrentSession)
                    {
                        return;
                    }
                }

                if (IsBlocked != blocked)
                {
                    return;
                }

                if (blocked)
                {
                    ReleaseBlockedSelection();
                    if (!HasCurrentSession || !IsBlocked)
                    {
                        return;
                    }
                }
            }
            if (blocked)
            {
                foreach (var selectable in _selectables)
                {
                    if (selectable && Owns(selectable.gameObject))
                    {
                        PanelDropdownPopup.Close(selectable);
                        if (!HasCurrentSession || !IsBlocked)
                        {
                            return;
                        }
                    }
                }
            }
            foreach (var pair in _groups)
            {
                bool bound = !pair.Value || pair.Value.Apply(this, blocked);
                if (!HasCurrentSession || IsBlocked != blocked)
                {
                    return;
                }

                if (bound && blocked && pair.Key && pair.Key.isActiveAndEnabled && pair.Key.IsInteractable())
                {
                    throw new InvalidOperationException("实际 UGUI 布局跳过了独立门禁（例如同对象更早的 CanvasGroup.ignoreParentGroups）。请调整控件层级；不会改写业务字段作为回退。");
                }
            }
        }

        private void ReleaseBlockedSelection()
        {
            // 原生输入框的 Deselect/EndEdit 必须在 IsInteractable 仍合法时执行。
            var system = EventSystem.current;
            foreach (var input in _groups.Keys)
            {
                if (!input || !Owns(input.gameObject))
                {
                    continue;
                }

                InputSystemBridge.CancelPendingTextActivation(input);
                if (InputSystemBridge.IsTextFocused(input) &&
                    (!system || system.alreadySelecting || system.currentSelectedGameObject != input.gameObject))
                {
                    input.OnDeselect(new BaseEventData(system));
                }

                if (!HasCurrentSession || !IsBlocked)
                {
                    return;
                }
            }
            if (system && Owns(system.currentSelectedGameObject))
            {
                if (system.alreadySelecting)
                {
                    _pendingSelection = system.currentSelectedGameObject;
                    _pendingSelectionSystem = system;
                    // 保留 EventSystem 的锁和真实 Deselect 通知，物理门禁仍须在本调用内生效。
                }
                else
                {
                    system.SetSelectedGameObject(null);
                }
            }
        }

        /// <summary>等待 EventSystem 选择锁释放后清除原选择，不清掉后来替换的系统或选择。</summary>
        private void FinishPendingSelection()
        {
            var system = _pendingSelectionSystem;
            if (!_pendingSelection || !system || EventSystem.current != system || !Owns(_pendingSelection))
            {
                _pendingSelection = null;
                _pendingSelectionSystem = null;
                return;
            }
            if (system.alreadySelecting)
            {
                return;
            }

            var selected = _pendingSelection;
            _pendingSelection = null;
            _pendingSelectionSystem = null;
            if (system.currentSelectedGameObject == selected)
            {
                system.SetSelectedGameObject(null);
            }
        }

        /// <summary>为最近归属本 Panel 的 Canvas、控件和拖动目标补齐门禁，纳入运行时新增层级。</summary>
        private void EnsureGates()
        {
            if (_panel)
            {
                ValidateHierarchy(_panel);
                _panel.GetComponentsInChildren(true, _canvases);
                _panel.GetComponentsInChildren(true, _targets);
                _panel.GetComponentsInChildren(true, _selectables);
                CollectNativePopupContent();
                foreach (var canvas in _canvases)
                {
                    if (canvas && Owns(canvas.gameObject) && !IsNativePopupContent(canvas.gameObject))
                    {
                        BindRaycastGate(canvas.gameObject);
                        if (!HasCurrentSession)
                        {
                            return;
                        }
                    }
                }
            }
            else
            {
                _targets.Clear();
                _selectables.Clear();
                _backgroundGraphics.Clear();
                CollectBackground(_root.transform);
                CollectNativePopupContent();
                if (IsBlocked)
                {
                    foreach (var graphic in _backgroundGraphics)
                    {
                        if (graphic && graphic.raycastTarget && Owns(graphic.gameObject) && !IsNativePopupContent(graphic.gameObject))
                        {
                            BindRaycastGate(graphic.gameObject);
                        }
                    }
                }
            }
            foreach (var target in _targets)
            {
                if (!target || (!(target is IDragHandler) && !(target is Selectable)) || !Owns(target.gameObject) ||
                    IsNativePopupContent(target.gameObject))
                {
                    continue;
                }

                var capture = target.GetComponent<PanelInputCapture>();
                if (!capture)
                {
                    capture = target.gameObject.AddComponent<PanelInputCapture>();
                }

                if (target is IDragHandler && !target.GetComponent<PanelDragCapture>())
                {
                    target.gameObject.AddComponent<PanelDragCapture>();
                }

                if (!HasCurrentSession)
                {
                    return;
                }

                capture.Bind(this);
                _captures.Add(capture);
            }
            foreach (var selectable in _selectables)
            {
                if (!selectable || !Owns(selectable.gameObject) || IsNativePopupContent(selectable.gameObject) ||
                    (!_panel && !IsBlocked && !_groups.ContainsKey(selectable)))
                {
                    continue;
                }

                _groups.TryGetValue(selectable, out var owned);
                if (!owned)
                {
                    owned = selectable.GetComponent<PanelInputGate>();
                    if (!owned)
                    {
                        owned = selectable.gameObject.AddComponent<PanelInputGate>();
                    }

                    if (!HasCurrentSession)
                    {
                        return;
                    }

                    _groups[selectable] = owned;
                }
                if (!owned.Bind(this, selectable) || !HasCurrentSession)
                {
                    return;
                }
            }
        }

        private void CollectNativePopupContent()
        {
            _nativePopupContent.Clear();
            foreach (var control in _selectables)
            {
                if (!control || !Owns(control.gameObject))
                {
                    continue;
                }

                var template = PanelDropdownPopup.GetTemplate(control);
                PanelDropdownPopup.GetPresentation(control, out var list, out var blocker);
                if (template)
                {
                    _nativePopupContent.Add(template.gameObject);
                }
                if (list)
                {
                    _nativePopupContent.Add(list);
                }
                if (blocker)
                {
                    _nativePopupContent.Add(blocker);
                }
            }
        }

        // 原生下拉靠选项 Toggle 的直接兄弟位置计算值。模板和临时内容交由 Dropdown 自身管理。
        private bool IsNativePopupContent(GameObject target)
        {
            if (_nativePopupContent.Count == 0)
            {
                return false;
            }
            for (var node = target.transform; node; node = node.parent)
            {
                if (_nativePopupContent.Contains(node.gameObject))
                {
                    return true;
                }
            }
            return false;
        }

        private void BindRaycastGate(GameObject target)
        {
            if (!target.TryGetComponent<PanelRaycastGate>(out var gate))
            {
                gate = target.AddComponent<PanelRaycastGate>();
            }
            gate.Bind(this);
            if (!_gates.Contains(gate))
            {
                _gates.Add(gate);
            }
        }

        // 只遍历根直接拥有的 UI。Panel、嵌套根、模态遮罩和由控件生成的外置弹层各有自己的归属。
        private void CollectBackground(Transform node)
        {
            if (node != _root.transform && (node.TryGetComponent<PanelBase>(out _) ||
                node.TryGetComponent<UIRootContext>(out _) || IsReserved(node.gameObject)))
            {
                return;
            }
            node.GetComponents(_nodeComponents);
            foreach (var component in _nodeComponents)
            {
                if (component is Selectable selectable)
                {
                    _selectables.Add(selectable);
                }
                if (component is Graphic graphic)
                {
                    _backgroundGraphics.Add(graphic);
                }
                if (component is IDragHandler || component is Selectable)
                {
                    _targets.Add(component);
                }
            }
            for (int index = 0; index < node.childCount; index++)
            {
                CollectBackground(node.GetChild(index));
            }
        }

        internal void ClearPresentations() => _presentations.Clear();

        internal void EndCaptures(EventSystem system)
        {
            foreach (var capture in new List<PanelInputCapture>(_captures))
            {
                if (capture)
                {
                    capture.Invalidate(this, system);
                }
            }
        }

        internal void ExcludePresentationsOf(PanelInputState panel)
        {
            foreach (var control in panel._selectables)
            {
                if (control && panel.Owns(control.gameObject))
                {
                    PanelDropdownPopup.GetPresentation(control, out var list, out var blocker);
                    if (list)
                    {
                        _presentations.Add(list);
                    }
                    if (blocker)
                    {
                        _presentations.Add(blocker);
                    }
                }
            }
        }

        private bool IsReserved(GameObject target) => _presentations.Contains(target) || _root.IsMask(target);

        /// <summary>释放本会话绑定；会话结束时还撤销捕获、选择等待和射线绑定，保留可复用物理组件。</summary>
        internal void Restore(bool endSession = false)
        {
            if (endSession && HasIdentity)
            {
                foreach (var control in new List<Selectable>(_selectables))
                {
                    if (HasIdentity && control && Owns(control.gameObject))
                    {
                        PanelDropdownPopup.Close(control);
                    }
                }
            }
            if (endSession && _captures.Count != 0)
            {
                var captures = new List<PanelInputCapture>(_captures);
                _captures.Clear();
                foreach (var capture in captures)
                {
                    if (capture)
                    {
                        capture.Release(this);
                    }
                }
            }
            foreach (var group in new List<PanelInputGate>(_groups.Values))
            {
                if (group)
                {
                    group.Release(this);
                }
            }

            if (!endSession)
            {
                return;
            }

            _pendingSelection = null;
            _pendingSelectionSystem = null;
            foreach (var selectable in _groups.Keys)
            {
                if (selectable && HasIdentity && Owns(selectable.gameObject))
                {
                    InputSystemBridge.CancelPendingTextActivation(selectable);
                }
            }
            _groups.Clear();
            foreach (var gate in _gates)
            {
                if (gate)
                {
                    gate.Release(this);
                }
            }

            _gates.Clear();
            _hasEnded = true;
        }

        /// <summary>在新归属应用门禁前释放已移出本 Panel 的组件绑定，不追随业务对象到新父级。</summary>
        internal void RestoreDeparted()
        {
            if (_isApplying)
            {
                return;
            }

            List<PanelInputCapture> departedCaptures = null;
            foreach (var capture in _captures)
            {
                if (capture && Owns(capture.gameObject))
                {
                    continue;
                }

                (departedCaptures ??= new List<PanelInputCapture>()).Add(capture);
            }
            if (departedCaptures != null)
            {
                foreach (var capture in departedCaptures)
                {
                    _captures.Remove(capture);
                    if (capture)
                    {
                        capture.Release(this);
                    }
                }
            }

            var departed = new List<Selectable>();
            foreach (var pair in _groups)
            {
                if (!pair.Key || !Owns(pair.Key.gameObject))
                {
                    departed.Add(pair.Key);
                }
            }

            foreach (var selectable in departed)
            {
                var group = _groups[selectable];
                _groups.Remove(selectable);
                if (group)
                {
                    group.Release(this);
                }
            }
            for (int i = _gates.Count - 1; i >= 0; i--)
            {
                var gate = _gates[i];
                if (!gate || !Owns(gate.gameObject))
                {
                    if (gate)
                    {
                        gate.Release(this);
                    }
                    _gates.RemoveAt(i);
                }
            }
        }

        internal bool Owns(GameObject target)
        {
            if (!target)
            {
                return false;
            }
            if (!ReferenceEquals(_panel, null))
            {
                return _panel && target.GetComponentInParent<PanelBase>(true) == _panel && target.GetComponentInParent<UIRootContext>(true) == _root;
            }
            for (var node = target.transform; node; node = node.parent)
            {
                if (node.TryGetComponent<PanelBase>(out _) || !_root || IsReserved(node.gameObject))
                {
                    return false;
                }
                if (node.TryGetComponent<UIRootContext>(out var root))
                {
                    return root == _root;
                }
            }
            return false;
        }

        /// <summary>按组件枚举顺序寻找本面板内启用且可交互的首个控件，不选择独立子 Panel 的控件。</summary>
        internal GameObject FirstSelection()
        {
            if (!_panel || IsBlocked)
            {
                return null;
            }

            _panel.GetComponentsInChildren(false, _focusCandidates);
            foreach (var selectable in _focusCandidates)
            {
                if (selectable && Owns(selectable.gameObject) && !IsNativePopupContent(selectable.gameObject) &&
                    selectable.isActiveAndEnabled && selectable.IsInteractable() && selectable.navigation.mode != Navigation.Mode.None)
                {
                    return selectable.gameObject;
                }
            }

            return null;
        }
    }
}
