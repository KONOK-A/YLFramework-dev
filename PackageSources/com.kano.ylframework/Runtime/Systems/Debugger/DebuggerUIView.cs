#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using YLFramework.Core;
using Object = UnityEngine.Object;

namespace YLFramework.Diagnostics
{
    // 采集结束只保留诊断值，不延长场景对象、业务参数或租约的生命周期。
    internal sealed class DebuggerUIView
    {
        internal string Summary { get; }
        internal string Selection { get; }
        internal int RootCount { get; }
        internal int PanelCount { get; }
        internal readonly List<(string Title, string Details, bool IsRoot, bool HasWarning)> Rows = new();

        internal DebuggerUIView()
        {
            var capturedUtc = DateTime.UtcNow;
            Selection = DescribeSelection();
            var panels = new List<PanelBase>();
            foreach (var root in Object.FindObjectsByType<UIRootContext>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (!root || !root.gameObject.scene.isLoaded)
                {
                    continue;
                }

                PanelManager.GetAllPanels(root, panels);
                AddRoot(root, panels.Count);
                RootCount++;
                foreach (var panel in panels)
                {
                    AddPanel(panel);
                    PanelCount++;
                }
            }
            Summary = $"{capturedUtc:HH:mm:ss} UTC    {RootCount} 个根    {PanelCount} 个窗口";
        }

        private static string DescribeSelection()
        {
            var system = EventSystem.current;
            if (!system)
            {
                return "无 EventSystem";
            }
            var selected = system.currentSelectedGameObject;
            if (!selected)
            {
                return "EventSystem 未选择对象";
            }

            // 只标记层级关系。外部控件和独立弹出层未必由最近的 Panel 接管。
            var parent = selected.GetComponentInParent<PanelBase>(true);
            return $"EventSystem 选中对象 #{selected.GetInstanceID()}    所在窗口 {PanelId(parent)}";
        }

        private static string PanelId(PanelBase panel) => panel ? $"#{panel.Id}" : "无";

        private static string State(Behaviour component) =>
            !component ? "缺失" : component.isActiveAndEnabled ? "启用" : "停用";

        private void AddRoot(UIRootContext root, int count)
        {
            var canvas = root.Canvas;
            string canvasInfo = canvas ? $"{State(canvas)} · {canvas.renderMode} · 排序 {canvas.sortingOrder}" : "缺失";
            string title = $"根 #{root.GetInstanceID()}    {State(root)}    {count} 个窗口";
            string details = $"Canvas {canvasInfo}    射线检测 {State(root.Raycaster)}";
            bool isValid = root.HasValidStructure;
            if (isValid)
            {
                details += $"\nTop {PanelId(PanelManager.GetTopPanel(root))}" +
                    $"    最高模态 {PanelId(PanelManager.GetModalPanel(root))}" +
                    $"    焦点候选 {PanelId(PanelManager.GetFocusedPanel(root))}";
            }
            else
            {
                details += "\n根组件或层配置无效，无法查询窗口";
            }
            Rows.Add((title, details, true, !isValid || !root.IsAvailable));
        }

        private void AddPanel(PanelBase panel)
        {
            var config = panel.EffectiveSettings;
            bool blocked = panel.IsInputBlocked;
            string visibility = panel.IsVisible ? "可见" : "不可见";
            string input = blocked ? "输入受阻（原因未知）" : "输入未受阻";
            string title = $"窗口 {PanelId(panel)}    {visibility}    {input}";
            string details = $"{panel.GetType().Name}    Module {panel.Module.ModuleName}\n" +
                $"层 {config.layer}    优先级 {config.priority}    排序 {panel.SortingOrder}" +
                $"    {(config.modal ? "模态" : "非模态")}    组件{State(panel)}    Canvas {State(panel.Canvas)}";
            Rows.Add((title, details, false, blocked));
        }
    }
}
#endif
