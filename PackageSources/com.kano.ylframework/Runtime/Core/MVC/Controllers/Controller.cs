namespace YLFramework.Core
{

    /// <summary>由单个 Module 按具体类型唯一持有的业务逻辑对象，可在解除注册后再次注册。</summary>
    public abstract class Controller
    {
        internal bool IsInitializing;
        internal bool IsExiting;
        internal ulong RegistrationVersion;

        #region 属性

        /// <summary>初始化及退出期间仍可访问的所属模块。尚未登记或已解除登记时为 null。</summary>
        public Module Module
        {
            get; internal set;
        }

        #endregion

        #region 方法
        /// <summary>每次登记时初始化一次。此时可查询自身，抛错会触发 OnExit 并撤销登记。基类实现为空。</summary>
        protected virtual void OnInit()
        {
        }

        /// <summary>正常移除或初始化失败时释放本轮取得的资源。基类实现为空，抛错也会解除归属。</summary>
        protected virtual void OnExit()
        {
        }

        internal void InvokeInit() => OnInit();

        internal void InvokeExit() => OnExit();

        #endregion

    }

}
