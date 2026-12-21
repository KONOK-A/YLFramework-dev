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
        /// <summary>启动中。登记后可查询，此时不能主动关闭。</summary>
        Starting,
        /// <summary>OnStart 成功结束，重复启动不会再次执行生命周期钩子。</summary>
        Running,
        /// <summary>正在结束业务对象与在途表现请求；此时仍可查到模块注册。</summary>
        Closing,
        /// <summary>模块已注销。所属对象的索引清空后可显式重启同一实例。</summary>
        Closed,
        /// <summary>启动失败的过渡状态，回滚完成后进入 Closed。</summary>
        StartFailed
    }

    /// <summary>管理本模块 Model、Controller 与 View 的业务归属，并提供启动、关闭及加载入口。</summary>
    /// <remarks>
    /// 在 Unity 主线程通过 ModuleManager 启动。只查询时可借用其他模块登记的对象，退出责任仍归原模块。
    /// 同步 LoadView 只返回已初始化的实例，参数、资源或初始化错误直接抛出。
    /// 有效的 LoadViewArgs 一经接管，即使入口拒绝也由本次调用归还。回调只可借读。
    /// 异步 View 请求相互独立，Abort 只取消本次请求。关闭模块使在途请求失效。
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

        /// <summary>由 ModuleManager 维护的生命周期状态。能查到模块时，它可能还在启动或已经开始关闭。</summary>
        public ModuleState State { get; internal set; } = ModuleState.Created;

        // 业务回调中不能关闭模块。等待表现输入的过程中允许关闭，但启动回滚要等归还完成。
        internal bool HasObjectTransactions => _objectTransactions != 0 || ViewTransactions != 0;
        internal bool MustDeferStartupRollback => HasObjectTransactions || _presentationInputs != 0;

        /// <summary>资源地址的项目标识，默认使用模块的类型短名。官方 Provider 按 projectId/path 查找。</summary>
        /// <remarks>可在启动前赋值或重写。启动流程只在需要配表或场景时读取一次。</remarks>
        public virtual string ProjectName
        {
            get => _projectName ?? GetType().Name; set => _projectName = value;
        }


        /// <summary>
        /// 决定本次登记是否属于基础模块，仅在注册时读取一次。
        /// 基础模块由 ModuleManager.Shutdown 或启动失败回滚结束。
        /// </summary>
        public virtual bool IsBaseModule => false;

        /// <summary>启动时预加载的配表，键为项目内的资产名，值为一维 Model 数组类型。null 或空字典表示跳过。</summary>
        /// <remarks>
        /// 使用官方适配器时，复制文本并归还本次读取的租约后才解析 JSON 和初始化 Model。空数组合法，缺少文本或格式无效会导致启动失败。
        /// 不保证不同表的初始化顺序。启动回滚只清理所属对象，不会撤销外部副作用或还原已切换的场景。
        /// </remarks>

        public virtual Dictionary<string, Type> PreloadConfigTables => null;

        /// <summary>在 OnRegister 之后以 Single 模式加载的项目内场景地址。返回 null 或空字符串可跳过加载和场景挂接。</summary>
        /// <remarks>非空时需要绑定 Core 资源服务并使用异步启动。模块退出不会自动卸载场景。</remarks>
        public virtual string DefaultStartUpScene => string.Empty;

        #endregion

        #region 方法

        /// <summary>可选配表加载后登记本轮业务依赖。此时尚未加载默认场景或挂接其中的 View。</summary>
        /// <remarks>基类实现为空。抛出异常会触发启动回滚。</remarks>
        protected virtual void OnRegister()
        {
        }

        /// <summary>默认场景与挂接处理后开始业务。正常返回且本轮登记仍有效时进入 Running。</summary>
        /// <remarks>基类实现为空。抛出异常会触发启动回滚。</remarks>
        protected virtual void OnStart()
        {
        }

        internal void InvokeRegister() => OnRegister();

        internal void InvokeStart() => OnStart();

        /// <summary>进入 Closing 后、所属业务对象退出前清理模块自己的外部依赖。</summary>
        /// <remarks>启动失败也可能调用，应允许初始化尚未完成。基类实现为空，钩子抛错后框架仍会尝试清理所属对象。</remarks>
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

        /// <summary>关闭当前登记的普通模块。实例未登记或已在关闭时直接返回。</summary>
        /// <exception cref="InvalidOperationException">基础模块、启动中、处于 MVC 生命周期操作中，或全局关闭期间尝试关闭其他模块。</exception>
        /// <exception cref="AggregateException">模块已注销，但有清理步骤失败。</exception>
        public void Close()
        {
            ModuleManager.CloseModule(this);
        }

        #endregion

    }
}
