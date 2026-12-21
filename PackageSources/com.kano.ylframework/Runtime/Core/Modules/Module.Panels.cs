using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Core
{
    public abstract partial class Module
    {
        internal PanelRuleSnapshot PanelRules = PanelRuleSnapshot.Empty;

        /// <summary>之后接受的 Panel 请求的默认根。null 清除绑定；已销毁的绑定不会回退到宿主默认根。</summary>
        public UIRootContext PanelRoot
        {
            get; set;
        }

        /// <summary>完整复制并校验已解析规则后原子替换。枚举或校验失败保留旧快照；null/空集合清除可选规则。</summary>
        /// <param name="rules">按项目内路径或 Prefab 引用匹配的规则。只影响后续请求。</param>
        /// <exception cref="System.ArgumentException">规则来源缺失、重复或已销毁，或覆盖值无效。</exception>
        public void BindPanelRules(IEnumerable<PanelRule> rules) => PanelRules = PanelRuleSnapshot.Capture(rules);

        /// <summary>从 Prefab 根组件同步打开无参 Panel。</summary>
        /// <typeparam name="TPanel">Prefab 根上不接收展示参数的窗口类型。</typeparam>
        /// <param name="prefab">存活的窗口模板组件，直接使用其 GameObject，无需资源服务。</param>
        /// <param name="root">实际显示根。为 null 时先用模块绑定，再用宿主默认根。</param>
        /// <param name="overrides">只覆盖本次打开指定的字段，优先于模块规则和 Prefab 默认值。</param>
        /// <returns>已展示的窗口。同模块、同根、同来源的 Single 窗口可复用原会话。</returns>
        /// <exception cref="System.ArgumentException">模板无效或覆盖值错误。</exception>
        /// <exception cref="System.InvalidOperationException">模块或根不可用、在同模块 OnOpen 中重入，或已有 Single 异步首开在途。</exception>
        /// <exception cref="System.InvalidCastException">模板或借出的实例缺少匹配的根窗口。</exception>
        public TPanel OpenPanel<TPanel>(TPanel prefab, UIRootContext root = null, PanelOverrides overrides = default)
            where TPanel : Panel
            => PanelManager.Load<TPanel>(this, null, prefab, PanelOpenData.None, root, overrides);

        /// <summary>从 Prefab 根组件同步打开 Panel 并传入强类型参数。</summary>
        /// <typeparam name="TPanel">根上接收本次展示参数的窗口类型。</typeparam>
        /// <typeparam name="TArgs">与窗口声明一致的参数类型，传入 null 时也按声明类型匹配。</typeparam>
        /// <param name="prefab">存活的窗口模板组件，直接引用无需资源服务。</param>
        /// <param name="args">传给本次 OnOpen 的值。重开 Single 窗口时也会传入新值。</param>
        /// <param name="root">实际显示根。为 null 时先用模块绑定，再用宿主默认根。</param>
        /// <param name="overrides">本次显式字段优先于模块规则和模板默认值。</param>
        /// <inheritdoc cref="OpenPanel{TPanel}(TPanel, UIRootContext, PanelOverrides)"/>
        public TPanel OpenPanel<TPanel, TArgs>(TPanel prefab, TArgs args, UIRootContext root = null,
            PanelOverrides overrides = default) where TPanel : Panel<TArgs>
            => PanelManager.Load<TPanel>(this, null, prefab, new PanelOpenData<TArgs>(args), root, overrides);

        /// <summary>按项目内路径同步打开资源已就绪的无参 Panel。</summary>
        /// <typeparam name="TPanel">根上不接收展示参数的窗口类型。</typeparam>
        /// <param name="assetPath">项目内的非空白地址。先查模块项目，再按绑定顺序尝试备用项目。</param>
        /// <param name="root">实际显示根。为 null 时先用模块绑定，再用宿主默认根。</param>
        /// <param name="overrides">本次显式字段优先于模块规则和模板默认值。</param>
        /// <returns>已展示的窗口。不同路径若解析到同一模板，也可能复用同一 Single 会话。</returns>
        /// <exception cref="System.ArgumentException">路径或覆盖值无效，或已证实同源的地址命中不同规则。</exception>
        /// <exception cref="CoreResourceException">未绑定资源服务或资源无法立即交付等不可回退的错误。</exception>
        /// <exception cref="System.InvalidOperationException">未找到资源、模块或根不可用、在 OnOpen 中重入或 Single 异步首开仍在途。</exception>
        /// <exception cref="System.InvalidCastException">来源或实例没有匹配的根窗口。</exception>
        public TPanel OpenPanel<TPanel>(string assetPath, UIRootContext root = null, PanelOverrides overrides = default)
            where TPanel : Panel
            => PanelManager.Load<TPanel>(this, assetPath, null, PanelOpenData.None, root, overrides);

        /// <summary>按项目内路径同步打开资源已就绪的 Panel，并传入强类型参数。</summary>
        /// <typeparam name="TPanel">根上接收本次展示参数的窗口类型。</typeparam>
        /// <typeparam name="TArgs">与窗口声明一致的参数类型，传入 null 时也按声明类型匹配。</typeparam>
        /// <param name="assetPath">项目内非空白路径。先查模块项目，再按绑定顺序尝试备用项目。</param>
        /// <param name="args">传给本次 OnOpen 的值。重开 Single 窗口时也会传入新值。</param>
        /// <param name="root">实际显示根。为 null 时先用模块绑定，再用宿主默认根。</param>
        /// <param name="overrides">本次显式字段优先于模块规则和模板默认值。</param>
        /// <inheritdoc cref="OpenPanel{TPanel}(string, UIRootContext, PanelOverrides)"/>
        public TPanel OpenPanel<TPanel, TArgs>(string assetPath, TArgs args, UIRootContext root = null,
            PanelOverrides overrides = default) where TPanel : Panel<TArgs>
            => PanelManager.Load<TPanel>(this, assetPath, null, new PanelOpenData<TArgs>(args), root, overrides);

        /// <summary>从 Prefab 根组件异步打开无参 Panel。</summary>
        /// <typeparam name="TPanel">Prefab 根上不接收展示参数的窗口类型。</typeparam>
        /// <param name="prefab">存活的模板组件，直接引用无需资源服务。等待期间需保持模板有效。</param>
        /// <param name="root">接受请求时固定的显示根，null 时依次取模块绑定、宿主默认根。</param>
        /// <param name="overrides">本次请求指定的字段优先于接受时的模块规则。</param>
        /// <returns>可独立取消的请求。成功后通过 Handle 操作本次展示。较早的 Single 请求可能被较新的有效请求取代。</returns>
        /// <remarks>异步请求不会在接受帧执行 OnOpen。接受后发生的加载和展示错误通过请求报告。</remarks>
        /// <exception cref="System.ArgumentException">模板或覆盖值无效。</exception>
        /// <exception cref="System.InvalidOperationException">模块或根不可用，或在同模块 OnOpen 中重入。</exception>
        public OpenPanelRequest<TPanel> OpenPanelAsync<TPanel>(TPanel prefab, UIRootContext root = null,
            PanelOverrides overrides = default) where TPanel : Panel
            => PanelManager.Start<TPanel>(this, null, prefab, PanelOpenData.None, root, overrides);

        /// <summary>从 Prefab 根组件异步打开 Panel 并传入强类型参数。</summary>
        /// <typeparam name="TPanel">根上接收本次展示参数的窗口类型。</typeparam>
        /// <typeparam name="TArgs">与窗口声明一致的参数类型。</typeparam>
        /// <param name="prefab">存活的模板组件，等待期间需保持模板有效。</param>
        /// <param name="args">交给 OnOpen 的值，引用类型不深拷贝。同源 Single 以提交时选中的请求为准。</param>
        /// <param name="root">实际显示根。为 null 时先用模块绑定，再用宿主默认根。</param>
        /// <param name="overrides">本次显式字段优先于模块规则和模板默认值。</param>
        /// <inheritdoc cref="OpenPanelAsync{TPanel}(TPanel, UIRootContext, PanelOverrides)"/>
        public OpenPanelRequest<TPanel> OpenPanelAsync<TPanel, TArgs>(TPanel prefab, TArgs args, UIRootContext root = null,
            PanelOverrides overrides = default) where TPanel : Panel<TArgs>
            => PanelManager.Start<TPanel>(this, null, prefab, new PanelOpenData<TArgs>(args), root, overrides);

        /// <summary>按项目内路径异步解析和打开无参 Panel。</summary>
        /// <typeparam name="TPanel">根上不接收展示参数的窗口类型。</typeparam>
        /// <param name="assetPath">项目内非空白地址。请求固定当前资源服务、模块项目和备用项目顺序。</param>
        /// <param name="root">实际显示根。为 null 时先用模块绑定，再用宿主默认根。</param>
        /// <param name="overrides">本次请求指定的字段优先于接受时的模块规则。</param>
        /// <returns>可独立取消的请求。缺少资源服务或解析失败时检查请求的状态和异常。</returns>
        /// <remarks>同源 Single 请求可能共用先取得的资源，只有选中的请求交付本次展示句柄。</remarks>
        /// <exception cref="System.ArgumentException">路径或覆盖值无效。</exception>
        /// <exception cref="System.InvalidOperationException">模块项目、模块或根不可用，或在同模块 OnOpen 中重入。</exception>
        public OpenPanelRequest<TPanel> OpenPanelAsync<TPanel>(string assetPath, UIRootContext root = null,
            PanelOverrides overrides = default) where TPanel : Panel
            => PanelManager.Start<TPanel>(this, assetPath, null, PanelOpenData.None, root, overrides);

        /// <summary>按项目内路径异步解析和打开 Panel，并传入强类型参数。</summary>
        /// <typeparam name="TPanel">根上接收本次展示参数的窗口类型。</typeparam>
        /// <typeparam name="TArgs">与窗口声明一致的参数类型。</typeparam>
        /// <param name="assetPath">项目内非空白地址。服务和项目顺序在接受请求时固定。</param>
        /// <param name="args">交给 OnOpen 的值，引用类型不深拷贝。较新的有效 Single 请求可取代较早的展示数据。</param>
        /// <param name="root">实际显示根。为 null 时先用模块绑定，再用宿主默认根。</param>
        /// <param name="overrides">本次显式字段优先于模块规则和模板默认值。</param>
        /// <inheritdoc cref="OpenPanelAsync{TPanel}(string, UIRootContext, PanelOverrides)"/>
        public OpenPanelRequest<TPanel> OpenPanelAsync<TPanel, TArgs>(string assetPath, TArgs args, UIRootContext root = null,
            PanelOverrides overrides = default) where TPanel : Panel<TArgs>
            => PanelManager.Start<TPanel>(this, assetPath, null, new PanelOpenData<TArgs>(args), root, overrides);

        /// <summary>原位挂载已有场景的无参 Panel，使用它所在的实际 UI 根。</summary>
        /// <typeparam name="TPanel">不接收展示参数的场景窗口类型。</typeparam>
        /// <param name="panel">已加载场景中位于 UIRootContext 下的组件，不改变激活状态。</param>
        /// <returns>原组件。重复挂载本模块的同一会话不会再次调用 OnOpen。</returns>
        /// <exception cref="System.ArgumentNullException">窗口为空或已销毁。</exception>
        /// <exception cref="System.ArgumentException">对象不属于已加载的场景。</exception>
        /// <exception cref="System.InvalidOperationException">模块、登记或实际 UI 根不满足挂载条件，或正在执行同模块 OnOpen。</exception>
        public TPanel AttachPanel<TPanel>(TPanel panel) where TPanel : Panel
        {
            ViewManager.AttachPanel(this, panel, PanelOpenData.None);
            return panel;
        }

        /// <summary>为已有场景 Panel 提供首次展示数据，并原位挂载到它所在的实际 UI 根。</summary>
        /// <typeparam name="TPanel">接收首次展示数据的场景窗口类型。</typeparam>
        /// <typeparam name="TArgs">与窗口声明一致的参数类型。</typeparam>
        /// <param name="panel">已加载场景中位于 UIRootContext 下的组件，不改变激活状态。</param>
        /// <param name="args">首次挂载时传给 OnOpen 的数据。重复挂载同一会话不刷新数据。</param>
        /// <inheritdoc cref="AttachPanel{TPanel}(TPanel)"/>
        public TPanel AttachPanel<TPanel, TArgs>(TPanel panel, TArgs args) where TPanel : Panel<TArgs>
        {
            ViewManager.AttachPanel(this, panel, new PanelOpenData<TArgs>(args));
            return panel;
        }
    }
}
