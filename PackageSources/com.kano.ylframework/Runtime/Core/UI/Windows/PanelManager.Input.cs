using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using YLFramework.Events;
using YLFramework.Singletons;
using ApplicationTool = YLFramework.Foundation.ApplicationTool;
using UpdateManager = YLFramework.Update.UpdateManager;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace YLFramework.Core
{
    public partial class PanelManager
    {
        private readonly List<BaseInputModule> _inputModules = new List<BaseInputModule>();
        private List<UnityEngine.Object> _ownedInputResources;
        private EventSystem _servingSystem;
        private bool _isEndingInput;
        private readonly Dictionary<UIRootContext, PanelInputState> _backgrounds = new Dictionary<UIRootContext, PanelInputState>();
        private UIRootContext _selectionRoot;

        /// <summary>对已有协调器执行一次 EventSystem 发现与借用检查。</summary>
        private static void RefreshEventSystem()
        {
            _instance?.RefreshInput(discover: true);
        }

        /// <summary>先放下自有系统引用，再停用并销毁该对象；不释放借用的外部 EventSystem。</summary>
        private void ReleaseOwnedInput()
        {
            var owned = _eventSystem;
            _eventSystem = null;
            var resources = _ownedInputResources;
            _ownedInputResources = null;
            if (!owned)
            {
                InputSystemBridge.ReleaseInputResources(resources);
                return;
            }

            try
            {
                owned.SetActive(false);
            }
            finally
            {
                if (Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(owned);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(owned);
                }
                InputSystemBridge.ReleaseInputResources(resources);
            }
        }

        /// <summary>有可用根时优先借用外部 active 系统，否则按需创建自有系统；无需求时只撤销自有系统。</summary>
        private void RefreshInput(bool discover = false)
        {
            if (_isReleased || _isEndingInput || !ApplicationTool.IsPlaying)
            {
                return;
            }

            _registeredRoots.RemoveWhere(root => !root || !root.HasValidStructure);
            bool needed = false;
            foreach (var root in _registeredRoots)
            {
                if (root.IsAvailable)
                {
                    needed = true;
                    break;
                }
            }

            if (!needed)
            {
                _servingSystem = null;
                ReleaseOwnedInput();
                SyncLateSubscription();
                return;
            }
            var external = InputSystemBridge.FindExternalSystem(_eventSystem, _inputModules, out int externalCount);
            var nextSystem = external;
            if (!external)
            {
                nextSystem = _eventSystem ? _eventSystem.GetComponent<EventSystem>() : null;
            }

            if (_servingSystem && _servingSystem != nextSystem)
            {
                var previous = _servingSystem;
                if (previous.alreadySelecting)
                {
                    return;
                }

                _isEndingInput = true;
                try
                {
                    foreach (var state in new List<PanelState>(_states.Values))
                    {
                        state.Input.EndCaptures(previous);
                    }
                    foreach (var background in new List<PanelInputState>(_backgrounds.Values))
                    {
                        background.EndCaptures(previous);
                    }
                    var selected = previous ? previous.currentSelectedGameObject : null;
                    if (selected && (previous.gameObject == _eventSystem ||
                        _registeredRoots.Contains(selected.GetComponentInParent<UIRootContext>(true))))
                    {
                        if (selected.TryGetComponent<Selectable>(out var field))
                        {
                            InputSystemBridge.CancelPendingTextActivation(field);
                        }
                        previous.SetSelectedGameObject(null);
                    }
                }
                finally
                {
                    _isEndingInput = false;
                }
                // Deselect / EndEdit 可以改系统、设备及场景。重新选择，保留回调中新设的焦点。
                _servingSystem = null;
                RefreshInput(discover);
                return;
            }
            if (!_hasWarnedInputConfiguration && (externalCount > 1 || (externalCount != 0 && !external)))
            {
                _hasWarnedInputConfiguration = true;
                Debug.LogWarning("[PanelManager] 检测到多个外部 EventSystem 或没有可用输入模块。现有外部对象和组件保持原配置，只借用可用系统。");
            }

            if (external)
            {
                _servingSystem = external;
                if (EventSystem.current != external)
                {
                    EventSystem.current = external;
                }
                ReleaseOwnedInput();
                return;
            }
            if (_eventSystem)
            {
                var owned = _eventSystem.GetComponent<EventSystem>();
                _servingSystem = owned;
                if (EventSystem.current != owned)
                {
                    EventSystem.current = owned;
                }

                return;
            }

            if (!_hasWarnedInputConfiguration && (discover || !EventSystem.current) &&
                UnityEngine.Object.FindObjectsByType<EventSystem>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length != 0)
            {
                _hasWarnedInputConfiguration = true;
                Debug.LogWarning("[PanelManager] 仅检测到未启用的外部 EventSystem，创建新输入系统。");
            }

            var prefab = Resources.Load<GameObject>("YLFramework/Core/EventSystem");
            if (!prefab)
            {
                throw new InvalidOperationException("Core EventSystem prefab is unavailable.");
            }

            var created = UnityEngine.Object.Instantiate(prefab);
            List<UnityEngine.Object> resources = null;
            try
            {
                created.name = "EventSystem(Created By YLFramework.Core)";
                created.SetActive(false);
                var system = created.GetComponent<EventSystem>();
                resources = InputSystemBridge.EnsureEventSystemInputModule(system);
                UnityEngine.Object.DontDestroyOnLoad(created);
                _eventSystem = created;
                _ownedInputResources = resources;
                created.SetActive(true);
                EventSystem.current = system;
                _servingSystem = system;
                SyncLateSubscription();
            }
            catch
            {
                _eventSystem = null;
                _ownedInputResources = null;
                created.SetActive(false);
                UnityEngine.Object.Destroy(created);
                InputSystemBridge.ReleaseInputResources(resources);
                throw;
            }
        }

        /// <summary>同步各会话的物理门禁与选择状态，选择回调后仅继续处理仍有效的候选。</summary>
        private void RefreshPanelInput(List<PanelState> snapshot)
        {
            var system = EventSystem.current;
            FinishPendingSelectionRelease(system);

            var revision = _displayRevision;
            var previousSelection = system ? system.currentSelectedGameObject : null;
            RestoreDepartedBindings(snapshot);
            ApplyPanelInput(snapshot, system);
            if (_isReleased || revision != _displayRevision)
            {
                return;
            }

            foreach (var root in new List<UIRootContext>(_registeredRoots))
            {
                if (!root || !root.IsAvailable)
                {
                    continue;
                }

                if (!_backgrounds.TryGetValue(root, out var background))
                {
                    background = new PanelInputState(root);
                    _backgrounds.Add(root, background);
                }

                bool blocked = ApplyBackgroundInput(snapshot, root, background, system, previousSelection);
                if (_isReleased || revision != _displayRevision)
                {
                    return;
                }

                if (blocked && system && !system.alreadySelecting && background.Owns(system.currentSelectedGameObject))
                {
                    _selectionRoot = root;
                    system.SetSelectedGameObject(null);
                }
            }

            RestoreSelection(snapshot, system);
        }

        private void FinishPendingSelectionRelease(EventSystem system)
        {
            if (_pendingSelectionRelease == null || !system || system.alreadySelecting)
            {
                return;
            }

            var ended = _pendingSelectionRelease;
            var target = _releasedSelection;
            var targetSystem = _releasedSelectionSystem;
            _pendingSelectionRelease = null;
            _releasedSelection = null;
            _releasedSelectionSystem = null;
            if (system == targetSystem && system.currentSelectedGameObject == target &&
                (!ended.Panel || ended.Panel.Session == null || ReferenceEquals(ended.Panel.Session, ended.Session)))
            {
                system.SetSelectedGameObject(null);
            }
        }

        private void RestoreDepartedBindings(List<PanelState> snapshot)
        {
            // 移出原窗口的组件先解除旧门禁绑定，再由新窗口绑定；不能由枚举顺序决定归属。
            foreach (var state in snapshot)
            {
                if (IsCurrent(state))
                {
                    state.Input.RestoreDeparted();
                }
            }

            foreach (var pair in new List<KeyValuePair<UIRootContext, PanelInputState>>(_backgrounds))
            {
                if (!pair.Key || !_registeredRoots.Contains(pair.Key))
                {
                    _backgrounds.Remove(pair.Key);
                    pair.Value.Restore(endSession: true);
                }
                else
                {
                    pair.Value.RestoreDeparted();
                }
            }
        }

        private void ApplyPanelInput(List<PanelState> snapshot, EventSystem system)
        {
            foreach (var state in snapshot)
            {
                if (!IsCurrent(state))
                {
                    continue;
                }

                var input = state.Input;
                if (state.IsBlocked && !input.IsBlocked && system && input.Owns(system.currentSelectedGameObject))
                {
                    _selectionRoot = state.Root;
                    input.Selection = system.currentSelectedGameObject;
                    input.SelectionSystem = system;
                }

                try
                {
                    input.Apply(state.IsBlocked);
                }
                catch (Exception error)
                {
                    if (state.Panel.IsInitializing)
                    {
                        throw;
                    }
                    // 动态业务层级使物理门禁失效时结束该会话，不能让标准控件在仅逻辑阻挡下继续接收输入。
                    Debug.LogException(error);
                    state.Panel.DiscardOnExit = true;
                    if (IsCurrent(state))
                    {
                        Notify(state.Panel.Close);
                    }
                }
            }
        }

        private bool ApplyBackgroundInput(List<PanelState> snapshot, UIRootContext root,
            PanelInputState background, EventSystem system, GameObject previousSelection)
        {
            background.ClearPresentations();
            bool blocked = false;
            foreach (var state in snapshot)
            {
                if (state.Root == root && IsCurrent(state))
                {
                    background.ExcludePresentationsOf(state.Input);
                    blocked |= state.IsActive && state.WantsVisible && state.Panel.EffectiveSettings.modal;
                }
            }

            if (blocked && !background.IsBlocked)
            {
                background.Selection = system && background.Owns(previousSelection) ? previousSelection : null;
                background.SelectionSystem = system;
                if (background.Selection)
                {
                    _selectionRoot = root;
                }
            }

            background.Apply(blocked);
            return blocked;
        }

        private void RestoreSelection(List<PanelState> snapshot, EventSystem system)
        {
            if (!system || !system.isActiveAndEnabled || system.alreadySelecting)
            {
                return;
            }

            foreach (var state in snapshot)
            {
                if (IsCurrent(state) && state.IsBlocked && state.Input.Owns(system.currentSelectedGameObject))
                {
                    system.SetSelectedGameObject(null);
                    break;
                }
            }

            // Select/Deselect 可关闭、销毁或重开窗口。只允许仍匹配的会话恢复，且不覆盖外部或新选择。
            if (_isReleased || EventSystem.current != system)
            {
                return;
            }
            if (system.currentSelectedGameObject)
            {
                _selectionRoot = null;
                return;
            }

            var preferredRoot = _selectionRoot;
            _selectionRoot = null;

            snapshot.Sort((a, b) => Compare(b, a));
            foreach (var state in snapshot)
            {
                if ((preferredRoot && preferredRoot != state.Root) || !IsActive(state) ||
                    state.IsBlocked || GetFocusedPanel(state.Root) != state.Panel)
                {
                    continue;
                }

                var input = state.Input;
                var selection = input.Selection;
                if (CanRestoreSelection(input, selection, system))
                {
                    input.Selection = null;
                    system.SetSelectedGameObject(selection);
                    return;
                }
                if (state.Panel.EffectiveSettings.modal)
                {
                    selection = input.FirstSelection();
                    if (selection)
                    {
                        system.SetSelectedGameObject(selection);
                        return;
                    }
                }
            }

            if (preferredRoot && _backgrounds.TryGetValue(preferredRoot, out var hud))
            {
                if (hud.IsBlocked)
                {
                    // 空模态同样保留焦点归属，直到最后一层退出或用户显式选中别处。
                    _selectionRoot = preferredRoot;
                    return;
                }
                var target = hud.Selection;
                hud.Selection = null;
                if (CanRestoreSelection(hud, target, system))
                {
                    system.SetSelectedGameObject(target);
                }
            }
        }

        private static bool CanRestoreSelection(PanelInputState input, GameObject target, EventSystem system) =>
            target && input.SelectionSystem == system && input.Owns(target) && target.activeInHierarchy &&
            target.TryGetComponent<Selectable>(out var selectable) && selectable.isActiveAndEnabled &&
            selectable.IsInteractable();

        /// <summary>在任何退出回调前固定本次 Single 关闭所影响的消费者，包括来源稍后才解析的别名。</summary>
        internal static void MarkRequestsBeforeClose(PanelBase panel, object session)
        {
            var manager = _instance;
            if (manager == null || !manager._states.TryGetValue(panel, out var state) ||
                !ReferenceEquals(state.Session, session) || !state.Source || panel.EffectiveSettings.instanceMode != PanelInstanceMode.Single)
            {
                return;
            }
            foreach (var pending in panel.Module.PendingViews)
            {
                if (pending is PanelOperation operation)
                {
                    operation.AddClosedScope(state.Source, state.Root);
                }
            }
        }

        /// <summary>撤销精确 Panel 记录、捕获与选择，并交还来源 pin 列表给 View 的实例收尾流程。</summary>
        internal static void ReleaseView(View view, out List<CorePrefabLease> sources)
        {
            sources = null;
            var manager = _instance;
            if (!(view is PanelBase panel))
            {
                return;
            }
            // 来源责任随 Core 实例会话保存；协调器先 reset 也不能先于 instance discard 释放它。
            sources = panel.SourcePins;
            if (sources.Count != 0)
            {
                view.DiscardOnExit = true;
            }

            if (manager == null)
            {
                return;
            }

            if (manager._states.TryGetValue(panel, out var state))
            {
                manager._states.Remove(panel);
                var system = EventSystem.current;
                if (system && state.Input.Owns(system.currentSelectedGameObject))
                {
                    manager._selectionRoot = state.Root;
                    if (system.alreadySelecting)
                    {
                        manager._pendingSelectionRelease = state;
                        manager._releasedSelection = system.currentSelectedGameObject;
                        manager._releasedSelectionSystem = system;
                    }
                    else
                    {
                        system.SetSelectedGameObject(null);
                    }
                }
                state.Input.Restore(endSession: true);
            }
            manager.Reconcile();
        }

        internal static bool IsVisible(PanelBase panel) => _instance != null && panel &&
            _instance._states.TryGetValue(panel, out var state) && _instance.IsActive(state) && state.IsVisible;
        internal static bool IsInputBlocked(PanelBase panel) => !IsVisible(panel) || _instance._states[panel].IsBlocked;

        private enum PanelQuery
        {
            Top,
            Modal,
            Focused
        }

        /// <summary>只在指定根的有效可见会话中，按模态、焦点或 Top 资格选取排序最高项。</summary>
        private static PanelBase Query(UIRootContext root, PanelQuery query)
        {
            var manager = _instance;
            if (manager == null || !root)
            {
                return null;
            }

            PanelState top = null;
            foreach (var state in manager._states.Values)
            {
                var settings = state.Panel.EffectiveSettings;
                if (!manager.IsActive(state) || !state.IsVisible || state.Root != root)
                {
                    continue;
                }

                bool matches = query switch
                {
                    PanelQuery.Top => settings.participatesInTop,
                    PanelQuery.Modal => settings.modal,
                    PanelQuery.Focused => !state.IsBlocked && (settings.participatesInTop || settings.modal),
                    _ => false
                };
                if (matches && (top == null || Compare(state, top) > 0))
                {
                    top = state;
                }
            }
            return top?.Panel;
        }

        /// <summary>指定实际根中参与 Top 的最高有效可见 Panel，可包含模态；不创建 Manager 或宿主。</summary>
        /// <param name="root">要查询的实际 UI 根，不自动回退到宿主默认根。</param>
        /// <returns>最高的可见参与者，即使被更高模态阻挡也可能返回。根无效或没有候选时为 null。</returns>
        public static PanelBase GetTopPanel(UIRootContext root) => Query(root, PanelQuery.Top);
        /// <summary>指定根最高的有效可见模态 Panel，包含不参与 Top 的模态。</summary>
        /// <param name="root">要查询的实际 UI 根。</param>
        /// <returns>排序最高的可见模态窗口，根无效或没有可见模态窗口时为 null。</returns>
        public static PanelBase GetModalPanel(UIRootContext root) => Query(root, PanelQuery.Modal);
        /// <summary>指定根当前的有效焦点候选，不创建根或 Manager。</summary>
        /// <param name="root">要查询的实际 UI 根。</param>
        /// <returns>未被阻挡且参与 Top 或声明模态的最高可见窗口。没有候选时返回 null，不代表原生控件选择。</returns>
        public static PanelBase GetFocusedPanel(UIRootContext root) => Query(root, PanelQuery.Focused);

        /// <summary>取得指定层最高的有效可见模态，供该层遮罩使用，不受 Top 参与资格限制。</summary>
        internal static PanelBase GetLayerModal(UIRootContext root, int layer)
        {
            if (_instance == null)
            {
                return null;
            }

            PanelState top = null;
            foreach (var state in _instance._states.Values)
            {
                if (_instance.IsActive(state) && state.IsVisible && state.Root == root && state.Panel.EffectiveSettings.modal &&
                    state.Panel.EffectiveSettings.layer == layer && (top == null || Compare(state, top) > 0))
                {
                    top = state;
                }
            }

            return top?.Panel;
        }

        /// <summary>清空并填充指定根的全部有效会话，包含隐藏和停用会话；不承诺枚举排序。</summary>
        /// <param name="root">要查询的实际 UI 根，无效时只清空列表。</param>
        /// <param name="results">调用方提供的可复用列表，原内容会被清除。</param>
        /// <exception cref="ArgumentNullException">结果列表为 null。</exception>
        public static void GetAllPanels(UIRootContext root, List<PanelBase> results)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            results.Clear();
            var manager = _instance;
            if (manager == null || !root || !root.HasValidStructure)
            {
                return;
            }

            foreach (var state in manager._states.Values)
            {
                if (manager.IsCurrent(state) && state.Root == root && AreResourcesValid(state))
                {
                    results.Add(state.Panel);
                }
            }
        }

    }
}
