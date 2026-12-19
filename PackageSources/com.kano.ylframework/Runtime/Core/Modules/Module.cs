using System;
using System.Collections.Generic;
using UnityEngine;
using YLFramework.Foundation;

namespace YLFramework.Core
{
    /// <summary>
    /// 模块生命周期；启动失败复用关闭管线结束逻辑所有权后才报告。
    /// </summary>
    public enum ModuleState
    {
        /// <summary>新建且尚未由启动管线推进的实例。</summary>
        Created,
        /// <summary>已发布启动请求和注册，允许查询，拒绝关闭。</summary>
        Starting,
        /// <summary>OnStart成功结束；重复启动不再次执行生命周期。</summary>
        Running,
        /// <summary>正在结束业务对象与在途表现请求；此时仍可查到模块注册。</summary>
        Closing,
        /// <summary>已解除注册且核心对象索引无残留，允许显式重启同一实例。</summary>
        Closed,
        /// <summary>启动失败的内部过渡状态；回滚完成后进入Closed。</summary>
        StartFailed
    }

    /// <summary>管理本模块 Model、Controller 与 View 的业务归属，并提供启动、关闭及加载入口。</summary>
    /// <remarks>
    /// 同步LoadView只返回已完成初始化的实例，参数、资源或初始化错误直接抛出。
    /// LoadViewArgs接管成功即由本次操作负责归还，入口拒绝也消耗参数；回调只借读，不得保存容器。
    /// 异步View请求独立创建；Abort为逻辑取消，所属模块关闭后失效，终态与原始Exception只提交一次。
    /// </remarks>
    public abstract partial class Module
    {

        #region 字段
        /// <summary>
        /// 按 Model 类型与实例标识建立数据索引。
        /// </summary>
        internal Dictionary<Type, Dictionary<long, Model>> Models = new Dictionary<Type, Dictionary<long, Model>>();
        /// <summary>
        /// 按资源名称与实例标识建立视图索引。
        /// </summary>
        internal Dictionary<string, Dictionary<int, View>> Views = new Dictionary<string, Dictionary<int, View>>();

        // 不依赖资源名的完整归属索引，包含显式挂载的场景 View。
        internal Dictionary<int, View> OwnedViews = new Dictionary<int, View>();
        internal int ViewTransactions;
        internal StartUpModuleRequest PendingStartup;
        private int _objectTransactions;
        private int _presentationInputs;
        // 每次模块注册都换新，防止旧请求在同一模块实例重启后提交结果。
        internal object Registration;
        internal readonly HashSet<IPendingViewRequest> PendingViews = new HashSet<IPendingViewRequest>();

        /// <summary>
        /// 存放 所有的业务逻辑
        /// </summary>
        internal Dictionary<Type, Controller> Controllers = new Dictionary<Type, Controller>();

        internal long NextModelId = 1;
        internal HashSet<Type> CreatingModels = new HashSet<Type>();
        internal HashSet<Type> CreatingControllers = new HashSet<Type>();


        private string _projectName;

        #endregion

        #region 属性
        /// <summary>
        /// 模块具体类型的完整名称，用作 ModuleManager 的注册键，与资源项目名分离。
        /// </summary>
        public string ModuleName => GetType().FullName;

        /// <summary>
        /// 由ModuleManager维护的生命周期状态；注册可见不代表已经Running。
        /// </summary>
        public ModuleState State { get; internal set; } = ModuleState.Created;

        // 业务回调中不能关闭模块。等待表现输入的过程中允许关闭，但启动回滚要等归还完成。
        internal bool HasObjectTransactions => _objectTransactions != 0 || ViewTransactions != 0;
        internal bool MustDeferStartupRollback => HasObjectTransactions || _presentationInputs != 0;

        /// <summary>
        /// 资源地址的项目标识，默认使用类型短名。官方 Provider 按 projectId/path 查找。
        /// 可在启动前赋值或重写。请求在启动需要资源时读取一次，无资源启动不访问此属性。
        /// </summary>
        public virtual string ProjectName
        {
            get => _projectName ?? GetType().Name; set => _projectName = value;
        }


        /// <summary>
        /// 决定本次登记是否属于基础模块，仅在注册时读取一次。
        /// 基础模块由 ModuleManager.Shutdown 或启动失败回滚结束。
        /// </summary>
        public virtual bool IsBaseModule => false;

        /// <summary>
        /// 内置启动配表（资产名到 Model 数组类型）；null 或空字典不读表，空数组合法，缺失或无效文本导致启动失败。
        /// Provider 复制文本并归还本次请求的资产租约后，再执行 JSON 构造与 Model 初始化；不影响其他调用者的共享租约。
        /// 不承诺跨表初始化顺序，启动失败的清理不包含外部副作用回滚或恢复已切换场景。
        /// </summary>

        public virtual Dictionary<string, Type> PreloadConfigTables => null;

        /// <summary>
        /// 默认启动的场景(在启动模块时自动加载的场景名称)
        /// </summary>
        public virtual string DefaultStartUpScene => string.Empty;

        #endregion

        #region 方法

        /// <summary>可选配表加载后登记本轮业务依赖。此时尚未加载默认场景或挂接其中的 View。</summary>
        protected virtual void OnRegister()
        {
        }

        /// <summary>默认场景与挂接处理后开始业务。正常返回且本轮登记仍有效时进入 Running。</summary>
        protected virtual void OnStart()
        {
        }

        internal void InvokeRegister() => OnRegister();

        internal void InvokeStart() => OnStart();

        /// <summary>
        /// 进入Closing后、业务对象清理前触发；无需调用base即可完成框架收尾。
        /// </summary>
        protected virtual void OnClose()
        {
        }

        /// <summary>由统一关闭管线调用业务关闭钩子，不在此清理对象索引。</summary>
        internal void Exit() => OnClose();

        internal void BeginPresentationInput() => _presentationInputs++;

        internal void EndPresentationInput()
        {
            _presentationInputs--;
            PendingStartup?.TryFinishInvalidated();
        }

        /// <summary>覆盖 Model 和 Controller 的构造、初始化、退出及嵌套回滚。</summary>
        internal void BeginObjectTransaction() => _objectTransactions++;

        internal void EndObjectTransaction()
        {
            _objectTransactions--;
            PendingStartup?.TryFinishInvalidated();
        }

        /// <summary>结束一层 View 事务；外层输入责任和嵌套事务均释放后才续接原启动。</summary>
        internal void EndViewTransaction()
        {
            ViewTransactions--;
            PendingStartup?.TryFinishInvalidated();
        }

        /// <summary>仅本轮登记中的启动或运行阶段可以接管业务对象。</summary>
        internal void EnsureCanAddObjects()
        {
            if ((State != ModuleState.Starting && State != ModuleState.Running) || !ModuleManager.IsRegistered(this, Registration))
            {
                throw new InvalidOperationException($"Cannot add objects to Module in state {State}: {ModuleName}");
            }
        }

        /// <summary>
        /// 关闭当前注册的自身实例；Starting期间拒绝关闭，不作为启动取消。
        /// </summary>
        public void Close()
        {
            ModuleManager.CloseModule(this);
        }

        #endregion

    }
}
