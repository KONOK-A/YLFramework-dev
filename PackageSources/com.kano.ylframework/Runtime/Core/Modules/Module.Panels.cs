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
        public void BindPanelRules(IEnumerable<PanelRule> rules) => PanelRules = PanelRuleSnapshot.Capture(rules);

        /// <summary>从 Prefab 根组件同步打开无参 Panel。</summary>
        public TPanel OpenPanel<TPanel>(TPanel prefab, UIRootContext root = null, PanelOverrides overrides = default)
            where TPanel : Panel
            => PanelManager.Load<TPanel>(this, null, prefab, PanelOpenData.None, root, overrides);

        /// <summary>从 Prefab 根组件同步打开 Panel 并传入强类型参数。</summary>
        public TPanel OpenPanel<TPanel, TArgs>(TPanel prefab, TArgs args, UIRootContext root = null,
            PanelOverrides overrides = default) where TPanel : Panel<TArgs>
            => PanelManager.Load<TPanel>(this, null, prefab, new PanelOpenData<TArgs>(args), root, overrides);

        /// <summary>按项目内路径同步打开资源已就绪的无参 Panel。</summary>
        public TPanel OpenPanel<TPanel>(string assetPath, UIRootContext root = null, PanelOverrides overrides = default)
            where TPanel : Panel
            => PanelManager.Load<TPanel>(this, assetPath, null, PanelOpenData.None, root, overrides);

        /// <summary>按项目内路径同步打开资源已就绪的 Panel，并传入强类型参数。</summary>
        public TPanel OpenPanel<TPanel, TArgs>(string assetPath, TArgs args, UIRootContext root = null,
            PanelOverrides overrides = default) where TPanel : Panel<TArgs>
            => PanelManager.Load<TPanel>(this, assetPath, null, new PanelOpenData<TArgs>(args), root, overrides);

        /// <summary>从 Prefab 根组件异步打开无参 Panel。</summary>
        public OpenPanelRequest<TPanel> OpenPanelAsync<TPanel>(TPanel prefab, UIRootContext root = null,
            PanelOverrides overrides = default) where TPanel : Panel
            => PanelManager.Start<TPanel>(this, null, prefab, PanelOpenData.None, root, overrides);

        /// <summary>从 Prefab 根组件异步打开 Panel 并传入强类型参数。</summary>
        public OpenPanelRequest<TPanel> OpenPanelAsync<TPanel, TArgs>(TPanel prefab, TArgs args, UIRootContext root = null,
            PanelOverrides overrides = default) where TPanel : Panel<TArgs>
            => PanelManager.Start<TPanel>(this, null, prefab, new PanelOpenData<TArgs>(args), root, overrides);

        /// <summary>按项目内路径异步解析和打开无参 Panel。</summary>
        public OpenPanelRequest<TPanel> OpenPanelAsync<TPanel>(string assetPath, UIRootContext root = null,
            PanelOverrides overrides = default) where TPanel : Panel
            => PanelManager.Start<TPanel>(this, assetPath, null, PanelOpenData.None, root, overrides);

        /// <summary>按项目内路径异步解析和打开 Panel，并传入强类型参数。</summary>
        public OpenPanelRequest<TPanel> OpenPanelAsync<TPanel, TArgs>(string assetPath, TArgs args, UIRootContext root = null,
            PanelOverrides overrides = default) where TPanel : Panel<TArgs>
            => PanelManager.Start<TPanel>(this, assetPath, null, new PanelOpenData<TArgs>(args), root, overrides);

        /// <summary>原位挂载已有场景的无参 Panel，使用它所在的实际 UI 根。</summary>
        public TPanel AttachPanel<TPanel>(TPanel panel) where TPanel : Panel
        {
            ViewManager.AttachPanel(this, panel, PanelOpenData.None);
            return panel;
        }

        /// <summary>为已有场景 Panel 提供首次展示数据，并原位挂载到它所在的实际 UI 根。</summary>
        public TPanel AttachPanel<TPanel, TArgs>(TPanel panel, TArgs args) where TPanel : Panel<TArgs>
        {
            ViewManager.AttachPanel(this, panel, new PanelOpenData<TArgs>(args));
            return panel;
        }
    }
}
