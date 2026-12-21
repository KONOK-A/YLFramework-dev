using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace YLFramework.Core
{
    /// <summary>由模块管理的窗口会话。实现无参窗口时继承 Panel，有展示数据时继承 Panel&lt;TArgs&gt;。</summary>
    /// <remarks>
    /// 首次打开先执行 OnLoaded，再执行 OnOpen。Single 重开只更新展示，展示参数预检失败时保留原展示。
    /// 若重开时 OnOpen 抛错，框架会关闭仍由本次操作持有的原会话。Awake、排序和可见性钩子的基类实现均为空。
    /// </remarks>
    public abstract class PanelBase : View
    {
        [SerializeField] private PanelConfig settings = PanelConfig.Default;
        private PanelConfig _effective;
        private PanelConfig _openingSettings;
        private long _nextOpenGeneration;
        private long _openingGeneration;
        private long _openGeneration;
        private HashSet<long> _pendingOpenGenerations;
        internal bool DefersEvents;
        internal object OpeningSession;
        internal PanelManager.PanelOperation InitialOpen;
        internal readonly List<CorePrefabLease> SourcePins = new List<CorePrefabLease>();

        /// <summary>当前有效配置的值副本；关闭后不能通过它修改旧会话。</summary>
        public PanelConfig EffectiveSettings => _effective;
        /// <summary>本次 OnOpen 的目标配置。首开包含 OnLoaded 的合法调整，重开时实际显示在钩子返回后提交。</summary>
        /// <exception cref="InvalidOperationException">在 OnOpen 调用之外读取。</exception>
        protected PanelConfig OpeningSettings => _openingGeneration != 0 ? _openingSettings :
            throw new InvalidOperationException("OpeningSettings 只能在 OnOpen 数据钩子内读取。");
        /// <summary>当前会话固定的真实根；不会因 Module 重新绑定而迁移。</summary>
        public UIRootContext Root
        {
            get; private set;
        }
        /// <summary>本 Panel 自身 Canvas，不借用祖先 Panel 的 Canvas。</summary>
        public Canvas Canvas
        {
            get; private set;
        }
        /// <summary>由根统一生成的只读顺序，不是业务 Priority。</summary>
        public int SortingOrder => Canvas ? Canvas.sortingOrder : 0;
        /// <summary>当前会话是否可见。隐藏、根暂停或因完整覆盖而停绘时为 false。</summary>
        public bool IsVisible => PanelManager.IsVisible(this);
        /// <summary>标准 UGUI 输入是否被本会话的可见性或同根更高模态阻挡；不接管游戏 ActionMap。</summary>
        public bool IsInputBlocked => PanelManager.IsInputBlocked(this);
        /// <summary>有效导航焦点候选，不等于 EventSystem 的实际选择。</summary>
        public bool HasFocus => this && IsLoaded && Session != null && PanelManager.GetFocusedPanel(Root) == this;
        /// <summary>同根最高的有效可见且参与 Top 的 Panel；模态阻挡本身不排除 Top。</summary>
        /// <returns>当前窗口是本根中排序最高的可见参与者时为 true。未加载或已关闭时为 false。</returns>
        public bool IsTop() => this && IsLoaded && Session != null && PanelManager.GetTopPanel(Root) == this;

        internal PanelConfig Defaults => settings;
        /// <summary>在初始化时固定实际根及本会话配置，不改写 Prefab 默认值。</summary>
        internal void Configure(UIRootContext root, PanelConfig value)
        {
            Root = root;
            _effective = value;
        }
        internal void CommitSettings(PanelConfig value) => _effective = value;

        /// <summary>供派生面板准备实例级组件或事件声明；此时尚不能假定已绑定 Module 会话。</summary>
        protected virtual void Awake()
        {
        }

        internal abstract Type OpenArgsType
        {
            get;
        }

        internal void ValidateOpenData(PanelOpenData data)
        {
            if (OpenArgsType != data.ArgsType)
            {
                throw new ArgumentException("Panel 打开参数类型与根 Panel 声明不匹配。", nameof(data));
            }
        }

        internal abstract void InvokeOpen(PanelOpenData data);

        /// <summary>在数据钩子内捕获预备代次，只有打开提交后才生效。</summary>
        internal void Open(PanelOpenData data, PanelConfig settingsForOpen, out long generation)
        {
            ValidateOpenData(data);
            generation = checked(++_nextOpenGeneration);
            (_pendingOpenGenerations ??= new HashSet<long>()).Add(generation);
            OpeningSession = Session;
            _openingGeneration = generation;
            _openingSettings = settingsForOpen;
            try
            {
                InvokeOpen(data);
            }
            finally
            {
                _openingGeneration = 0;
                _openingSettings = default;
                OpeningSession = null;
            }
        }

        internal void CommitOpen(long generation)
        {
            if (_pendingOpenGenerations?.Remove(generation) == true)
            {
                _openGeneration = generation;
            }
        }

        internal void CancelOpen(long generation) => _pendingOpenGenerations?.Remove(generation);
        internal bool HasPendingOpen => _pendingOpenGenerations != null && _pendingOpenGenerations.Count != 0;

        /// <summary>捕获当前展示。Hide、Show 和显示设置变更保留该句柄，成功重开或关闭会使它失效。</summary>
        /// <returns>在 OnOpen 中取得的是待提交的展示句柄，成功提交后才有效。没有当前展示时返回无效句柄。</returns>
        public PanelHandle CaptureHandle() => new PanelHandle(this, Session,
            _openingGeneration != 0 ? _openingGeneration : _openGeneration);

        internal bool IsOpenCurrent(object session, long generation) => generation != 0 && _openGeneration == generation &&
            session != null && ReferenceEquals(Session, session) && IsLoaded && Module != null && Module.State != ModuleState.Closing;

        /// <summary>保留会话和事件，仅撤销显示意图；不重新初始化、不触发 OnOpen。</summary>
        /// <exception cref="InvalidOperationException">当前窗口正在执行 OnOpen。</exception>
        public void Hide() => PanelManager.SetVisible(this, false);
        /// <summary>恢复显示意图，仍受根、覆盖和模态规则约束；不能复活已结束会话。</summary>
        /// <exception cref="InvalidOperationException">当前窗口正在执行 OnOpen。</exception>
        public void Show() => PanelManager.SetVisible(this, true);
        /// <summary>仅在同 Layer、Modal 分组和 Priority 内置顶。</summary>
        /// <exception cref="InvalidOperationException">当前窗口正在执行 OnOpen。</exception>
        public void BringToFront() => PanelManager.BringToFront(this);
        /// <summary>预检后更新当前会话的显示配置，切层时保留局部布局，不重新调用 OnOpen。</summary>
        /// <param name="changes">只允许覆盖层、优先级、模态、完整覆盖和 Top 参与资格。未设置的字段保留当前值。</param>
        /// <exception cref="ArgumentException">指定了实例模式或缓存策略。</exception>
        /// <exception cref="ArgumentOutOfRangeException">图层或生成的排序值超出可用范围。</exception>
        /// <exception cref="InvalidOperationException">当前窗口正在执行 OnOpen，或根结构无效。</exception>
        public void UpdateDisplay(PanelOverrides changes) => PanelManager.UpdateDisplay(this, changes);

        /// <summary>拒绝 OnOpen 对当前会话追加显示命令，避免覆盖本次打开尚未提交的意图。</summary>
        internal void EnsureDisplayAllowed()
        {
            if (OpeningSession != null && ReferenceEquals(OpeningSession, Session))
            {
                throw new InvalidOperationException("OnOpen 期间不能调用当前 Panel 的显示命令；请使用打开 overrides。");
            }
        }
        /// <summary>在业务加载回调前准备独立 Canvas、射线入口及协调器状态；已有对象只认真实祖先根。</summary>
        internal override void BeforeOnLoaded()
        {
            base.BeforeOnLoaded();
            if (!Root)
            {
                Configure(PanelManager.RequireAttachedRoot(this), settings);
            }

            _effective.Validate();
            Canvas = GetComponent<Canvas>();
            if (!Canvas)
            {
                Canvas = gameObject.AddComponent<Canvas>();
            }

            if (!GetComponent<GraphicRaycaster>())
            {
                gameObject.AddComponent<GraphicRaycaster>();
            }

            Canvas.overrideSorting = true;
            PanelManager.Prepare(this);
        }

        /// <summary>生成顺序变化通知。自身准备阶段的异常使打开失败，其他会话的观察异常单独报告。</summary>
        /// <param name="sortingOrder">当前 Canvas 的实际排序值，首次准备和之后排序变化时传入。</param>
        protected virtual void OnSortingOrderChange(int sortingOrder)
        {
        }
        /// <summary>统一协调后实际变为不可见的通知，不是 Hide 命令，也不替代 OnViewDisabled。</summary>
        protected virtual void Invisible()
        {
        }
        /// <summary>统一协调后实际变为可见的通知，不是 Show 命令，也不是每次打开钩子。</summary>
        protected virtual void Visible()
        {
        }
        internal void NotifySortingOrder() => OnSortingOrderChange(SortingOrder);
        /// <summary>把协调器确认的可见性变化转发到对应业务钩子。</summary>
        internal void NotifyVisible(bool value)
        {
            if (value)
            {
                Visible();
            }
            else
            {
                Invisible();
            }
        }
        /// <summary>清除已结束会话的根、配置和打开阶段标记，不销毁可复用的物理组件。</summary>
        internal void EndPanelSession()
        {
            Root = null;
            _effective = default;
            DefersEvents = false;
            OpeningSession = null;
            _openingGeneration = 0;
            _openGeneration = 0;
            _pendingOpenGenerations?.Clear();
        }
    }
}
