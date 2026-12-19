using System;

namespace YLFramework.Core
{
    public abstract partial class Module
    {
        #region Controller

        /// <summary>
        /// 注册外部构造的本地Controller；已完成注册的同实例重复调用幂等，冲突抛出异常。
        /// </summary>
        public void AddController(Controller controller)
        {
            ControllerManager.AddController(this, controller);
        }

        /// <summary>
        /// 仅移除本模块拥有且与索引完全一致的实例；退出异常也会清除索引及归属。
        /// </summary>
        public void RemoveController(Controller controller)
        {
            ControllerManager.RemoveController(this, controller);
        }

        /// <summary>
        /// 只查询本模块已注册的精确类型Controller，不创建；缺失返回null。
        /// 跨模块共享须在明确的拥有者Module上调用查询，不改变归属或生命周期责任。
        /// </summary>
        public Controller GetController(Type controllerType)
        {
            return ControllerManager.GetController(this, controllerType);
        }

        /// <summary>
        /// 只查询本模块已注册的精确类型Controller，不创建；缺失返回null。
        /// </summary>
        public T GetController<T>() where T : Controller
        {
            return GetController(typeof(T)) as T;
        }

        /// <summary>
        /// 移除本模块精确类型的 Controller；缺失时无操作，不影响其他模块。
        /// </summary>
        /// <param name="controllerType">业务逻辑类型</param>
        public void RemoveController(Type controllerType)
        {
            ControllerManager.RemoveController(this, controllerType);
        }

        /// <summary>
        /// 取得本模块 Controller，缺失时才创建；初始化期间返回临时注册对象，退出期间拒绝获取。
        /// </summary>
        /// <param name="controllerType">业务逻辑类型</param>
        /// <returns>已有实例或完成初始化的新实例。</returns>
        public Controller GetOrCreateController(Type controllerType)
        {
            return ControllerManager.GetOrCreateController(this, controllerType);
        }

        /// <summary>
        /// 按调用时快照逐个移除本模块 Controller；某项退出抛错时停止，未处理项仍保留。
        /// </summary>
        public void ClearController()
        {
            ControllerManager.ClearController(this);
        }

        /// <summary>
        /// 取得本模块 Controller，缺失时才创建；初始化期间返回临时注册对象，退出期间拒绝获取。
        /// </summary>
        /// <typeparam name="T">要精确匹配的 Controller 类型。</typeparam>
        /// <returns>已有实例或完成初始化的新实例。</returns>
        public T GetOrCreateController<T>() where T : Controller
        {
            return (T)GetOrCreateController(typeof(T));
        }

        /// <summary>
        /// 移除本模块精确类型的 Controller；缺失时无操作。
        /// </summary>
        /// <typeparam name="T">类型</typeparam>
        public void RemoveController<T>() where T : Controller
        {
            RemoveController(typeof(T));
        }


        /// <summary>
        /// 新建并注册本地Controller；类型已注册时在构造前拒绝，不借用其他模块实例。
        /// </summary>
        public T CreateController<T>() where T : Controller
        {
            return (T)CreateController(typeof(T));
        }

        /// <summary>
        /// 新建并注册本地Controller；类型已注册时在构造前拒绝，不借用其他模块实例。
        /// </summary>
        public Controller CreateController(Type type)
        {
            return ControllerManager.CreateController(this, type);
        }

        #endregion
    }
}
