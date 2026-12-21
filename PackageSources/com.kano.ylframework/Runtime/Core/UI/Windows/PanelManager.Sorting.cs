using System;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Core
{
    public partial class PanelManager
    {
        private static readonly Unity.Profiling.ProfilerMarker _reconcileProfile = new Unity.Profiling.ProfilerMarker("YL.UI.Reconcile");
        private static readonly Unity.Profiling.ProfilerMarker _displayProfile = new Unity.Profiling.ProfilerMarker("YL.UI.Display");
        private ulong _displayRevision;
        internal static ulong DisplayRevision => _instance?._displayRevision ?? 0;

        /// <summary>按根生成顺序预案并检查层与排序空间；可代入拟修改值，但不写回面板状态。</summary>
        private List<KeyValuePair<PanelState, int>> BuildOrders(PanelBase changed = null,
            PanelConfig? settings = null, long? proposedSequence = null)
        {
            var panels = new List<PanelState>();
            foreach (var state in _states.Values)
            {
                if (IsCurrent(state))
                {
                    panels.Add(state);
                }
            }

            PanelConfig Settings(PanelState state) =>
                state.Panel == changed && settings.HasValue ? settings.Value : state.Panel.EffectiveSettings;
            long Sequence(PanelState state) =>
                state.Panel == changed && proposedSequence.HasValue ? proposedSequence.Value : state.Sequence;

            foreach (var state in panels)
            {
                state.Root.GetLayer(Settings(state).layer);
            }

            panels.Sort((left, right) =>
            {
                if (left.Root != right.Root)
                {
                    return left.Root.GetInstanceID().CompareTo(right.Root.GetInstanceID());
                }

                return PanelConfig.Compare(Settings(left), Sequence(left), Settings(right), Sequence(right));
            });

            var orders = new List<KeyValuePair<PanelState, int>>(panels.Count);
            UIRootContext root = null;
            long order = 0;
            foreach (var state in panels)
            {
                if (state.Root != root)
                {
                    root = state.Root;
                    order = root.Canvas.sortingOrder;
                }
                // 每个模态预留前一格给遮罩，不能用业务 Priority 直接占用 Canvas 顺序空间。
                order += Settings(state).modal ? 2 : 1;
                if (order < short.MinValue || order > short.MaxValue)
                {
                    throw new ArgumentOutOfRangeException(nameof(settings), "该根的 Panel/模态遮罩耗尽 Canvas 排序空间。");
                }

                orders.Add(new KeyValuePair<PanelState, int>(state, (int)order));
            }
            return orders;
        }

        /// <summary>在打开或重开前检查目标层与所需排序空间，不预先创建面板或遮罩。</summary>
        private void ValidateOpen(UIRootContext root, PanelConfig settings, PanelBase existing = null)
        {
            settings.Validate();
            if (existing)
            {
                // BuildOrders 按本次目标设置校验所有参与排序的层。
                BuildOrders(existing, settings);
                return;
            }
            root.GetLayer(settings.layer);
            long count = settings.modal ? 2 : 1;
            foreach (var state in _states.Values)
            {
                if (IsCurrent(state) && state.Root == root)
                {
                    count += state.Panel.EffectiveSettings.modal ? 2 : 1;
                }
            }

            if (root.Canvas.sortingOrder + count > short.MaxValue || root.Canvas.sortingOrder < short.MinValue)
            {
                throw new ArgumentOutOfRangeException(nameof(settings), "该根的 Panel/模态遮罩耗尽 Canvas 排序空间。");
            }
        }

        /// <summary>为初始化中的精确会话登记输入与排序状态，并让首次排序通知参与打开失败处理。</summary>
        internal static void Prepare(PanelBase panel)
        {
            var manager = Instance;
            PanelInputState.ValidateHierarchy(panel);
            manager.ValidateOpen(panel.Root, panel.EffectiveSettings);
            var operation = panel.InitialOpen;
            var state = new PanelState
            {
                Panel = panel,
                Session = panel.Session,
                Root = panel.Root,
                Sequence = operation != null ? operation.Sequence : checked(++manager._sequence),
                IntentSequence = operation?.Sequence ?? 0,
                Source = operation?.Prefab,
                Input = new PanelInputState(panel)
            };
            if (operation?.Name != null)
            {
                state.SourceNames.Add(operation.Name);
            }

            manager._states.Add(panel, state);
            manager._registeredRoots.Add(state.Root);
            manager.Reconcile(panel);
            if (manager.IsCurrent(state))
            {
                panel.NotifySortingOrder();
            }
        }

        /// <summary>检查显示命令的调用阶段并取得当前会话记录；结束会话不创建协调器。</summary>
        private static bool TryDisplay(PanelBase panel, out PanelManager manager, out PanelState state)
        {
            panel.EnsureDisplayAllowed();
            manager = _instance;
            state = null;
            return manager != null && manager._states.TryGetValue(panel, out state) && manager.IsCurrent(state);
        }
        /// <summary>预检排序后修改显示意图，不通过启停 GameObject 来结束或重开 View 事件。</summary>
        internal static void SetVisible(PanelBase panel, bool value)
        {
            if (!TryDisplay(panel, out var manager, out var state))
            {
                return;
            }

            manager.BuildOrders();
            state.WantsVisible = value;
            manager.Reconcile(mutationTarget: panel);
        }
        /// <summary>刷新平局序号以在原配置分组内置顶，预检失败时不消耗新序号。</summary>
        internal static void BringToFront(PanelBase panel)
        {
            if (!TryDisplay(panel, out var manager, out var state))
            {
                return;
            }

            long proposedSequence = checked(manager._sequence + 1);
            manager.BuildOrders(panel, proposedSequence: proposedSequence);
            manager._sequence = proposedSequence;
            state.Sequence = proposedSequence;
            manager.Reconcile(mutationTarget: panel);
        }
        /// <summary>校验五字段显示覆盖，预检通过后提交配置与可能的切层，不执行打开数据钩子。</summary>
        internal static void UpdateDisplay(PanelBase panel, PanelOverrides changes)
        {
            panel.EnsureDisplayAllowed();
            changes.ValidateDisplay();
            if (!TryDisplay(panel, out var manager, out var state))
            {
                return;
            }

            var settings = changes.ApplyTo(panel.EffectiveSettings);
            manager.BuildOrders(panel, settings);
            if (!manager.CommitDisplay(state, settings, visible: null, sequence: null))
            {
                return;
            }

            manager.Reconcile(mutationTarget: panel);
        }
        /// <summary>提交逻辑显示意图后切层，原生回调可提交后续意图，旧调用不再写回。</summary>
        private bool CommitDisplay(PanelState state, PanelConfig settings, bool? visible, long? sequence)
        {
            if (!IsCurrent(state))
            {
                return false;
            }

            var panel = state.Panel;
            int layer = settings.layer;
            var parent = panel.EffectiveSettings.layer != layer ? state.Root.GetLayer(layer) : null;
            panel.CommitSettings(settings);
            if (visible.HasValue)
            {
                state.WantsVisible = visible.Value;
            }

            if (sequence.HasValue)
            {
                state.Sequence = sequence.Value;
            }

            while (parent && IsCurrent(state))
            {
                // SetParent(false) 保留局部布局，不把 CoversRoot 当作拉伸指令。
                PanelInputGate.Reparent(panel, parent);
                if (!IsCurrent(state) || panel.EffectiveSettings.layer == layer)
                {
                    break;
                }

                layer = panel.EffectiveSettings.layer;
                parent = state.Root.GetLayer(layer);
                if (PanelInputGate.GetMountParent(panel) == parent)
                {
                    break;
                }
            }

            return IsCurrent(state);
        }

        /// <summary>沿每根从上到下推导状态，覆盖和模态均依据上方活动窗口的显示意图。</summary>
        private void DeriveDisplay(List<KeyValuePair<PanelState, int>> orders, ulong revision)
        {
            using var profile = _displayProfile.Auto();
            UIRootContext root = null;
            bool covered = false;
            bool modalAbove = false;
            for (int i = orders.Count - 1; i >= 0; i--)
            {
                var state = orders[i].Key;
                if (root != state.Root)
                {
                    root = state.Root;
                    covered = false;
                    modalAbove = false;
                }

                bool active = IsActive(state);
                bool wantsVisible = active && state.WantsVisible;
                bool visible = wantsVisible && !covered;
                if (state.IsVisible != visible)
                {
                    state.VisibilityRevision = revision;
                }

                state.IsActive = active;
                state.IsVisible = visible;
                state.IsBlocked = !visible || modalAbove;
                if (wantsVisible)
                {
                    var settings = state.Panel.EffectiveSettings;
                    covered |= _cullCoveredPanels && settings.coversRoot;
                    modalAbove |= settings.modal;
                }
            }
        }

        /// <summary>应用当前 Canvas 属性；原生回调触发新一轮协调后不继续应用旧结果。</summary>
        private void ApplyCanvas(PanelState state, ulong revision)
        {
            var canvas = state.Panel.Canvas;
            var rootCanvas = state.Root ? state.Root.Canvas : null;
            if (!rootCanvas)
            {
                return;
            }

            bool visible = state.IsVisible;
            bool CanContinue() => _displayRevision == revision && IsCurrent(state) && canvas && rootCanvas;

            // 首次启用会重建原生 Canvas 关系；显示时先启用再提交，隐藏时在禁绘前保留排序。
            if (visible && !canvas.enabled)
            {
                canvas.enabled = true;
                if (!CanContinue())
                {
                    return;
                }
            }

            if (!canvas.overrideSorting)
            {
                canvas.overrideSorting = true;
                if (!CanContinue())
                {
                    return;
                }
            }

            if (canvas.sortingLayerID != rootCanvas.sortingLayerID)
            {
                canvas.sortingLayerID = rootCanvas.sortingLayerID;
                if (!CanContinue())
                {
                    return;
                }
            }

            if (canvas.sortingOrder != state.Order)
            {
                canvas.sortingOrder = state.Order;
                if (!CanContinue())
                {
                    return;
                }
            }

            if (!visible && canvas.enabled)
            {
                canvas.enabled = false;
            }
        }

        /// <summary>从会话快照派生排序、绘制、遮罩和输入，再通知变化；通知前复核身份以避开旧结果。</summary>
        private void Reconcile(PanelBase preparing = null, PanelBase mutationTarget = null)
        {
            using var profile = _reconcileProfile.Auto();
            if (_isReleased)
            {
                return;
            }

            var snapshot = new List<PanelState>(_states.Values);
            foreach (var state in snapshot)
            {
                if (!IsCurrent(state))
                {
                    continue;
                }

                if (!state.Root || !state.Root.HasValidStructure || !state.Panel.Canvas ||
                    state.Panel.GetComponentInParent<UIRootContext>(true) != state.Root || !AreResourcesValid(state))
                {
                    if (state.Panel.IsInitializing)
                    {
                        throw new InvalidOperationException("Panel 准备期间根、Canvas 或资源责任失效。");
                    }

                    Notify(state.Panel.Close);
                }
            }
            if (_isReleased)
            {
                return;
            }

            var orders = BuildOrders();
            var sorting = new List<KeyValuePair<PanelState, int>>();
            foreach (var pair in orders)
            {
                var state = pair.Key;
                if (state.Order != pair.Value)
                {
                    sorting.Add(pair);
                }

                state.Order = pair.Value;
            }

            ulong revision = ++_displayRevision;
            DeriveDisplay(orders, revision);

            var visibility = new List<KeyValuePair<PanelState, bool>>();
            foreach (var state in snapshot)
            {
                if (!IsCurrent(state))
                {
                    continue;
                }

                if (state.VisibilityRevision == revision)
                {
                    visibility.Add(new KeyValuePair<PanelState, bool>(state, state.IsVisible));
                }

                if (_displayRevision == revision && state.Panel.Canvas)
                {
                    ApplyCanvas(state, revision);
                }
            }
            foreach (var root in new List<UIRootContext>(_registeredRoots))
            {
                if (_displayRevision != revision)
                {
                    break;
                }

                if (root)
                {
                    root.RefreshMasks();
                }
            }

            if (_displayRevision == revision)
            {
                RefreshInput();
            }
            if (_displayRevision == revision)
            {
                RefreshPanelInput(snapshot);
                SyncLateSubscription();
            }

            // 输入和 Canvas 回调可能已触发新一轮排序。旧通知只交给仍匹配的会话，准备中的自身错误才参与回滚。
            foreach (var pair in sorting)
            {
                if (pair.Key.Panel != preparing && IsCurrent(pair.Key) && pair.Key.Order == pair.Value)
                {
                    if (pair.Key.Panel == mutationTarget && pair.Key.Panel.IsInitializing)
                    {
                        pair.Key.Panel.NotifySortingOrder();
                    }
                    else
                    {
                        Notify(pair.Key.Panel.NotifySortingOrder);
                    }
                }
            }

            foreach (var pair in visibility)
            {
                if (IsCurrent(pair.Key) && pair.Key.VisibilityRevision == revision && pair.Key.IsVisible == pair.Value)
                {
                    if (pair.Key.Panel == preparing || (pair.Key.Panel == mutationTarget && pair.Key.Panel.IsInitializing))
                    {
                        pair.Key.Panel.NotifyVisible(pair.Value);
                    }
                    else
                    {
                        Notify(() => pair.Key.Panel.NotifyVisible(pair.Value));
                    }
                }
            }
        }
        /// <summary>View 开放事件时同步 Panel 状态，普通 View 不参与 UI 协调。</summary>
        internal static void ActivateView(View view)
        {
            if (view is PanelBase panel)
            {
                _instance?.Reconcile(mutationTarget: panel);
            }
        }
        /// <summary>View 暂停事件时重新评估 Panel 可用性，不据此直接删除会话。</summary>
        internal static void DeactivateView(View view)
        {
            if (view is PanelBase panel)
            {
                _instance?.Reconcile(mutationTarget: panel);
            }
        }
        internal static void LateUpdate() => _instance?.Reconcile();
    }
}
