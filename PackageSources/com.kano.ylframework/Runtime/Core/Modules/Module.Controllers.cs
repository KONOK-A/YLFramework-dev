using System;

namespace YLFramework.Core
{
    public abstract partial class Module
    {
        #region Controller

        /// <summary>接管外部构造的 Controller 并调用初始化。重复传入本模块已完成登记的同一实例时直接返回。</summary>
        /// <param name="controller">尚未归属其他模块的实例。初始化失败时调用退出钩子、解除归属并重抛原异常。</param>
        /// <exception cref="ArgumentNullException">实例为 null。</exception>
        /// <exception cref="InvalidOperationException">模块不接受登记、同型对象正在构造或已占用登记，或实例属于其他模块或正在初始化、退出。</exception>
        public void AddController(Controller controller)
        {
            ControllerManager.AddController(this, controller);
        }

        /// <summary>退出本模块登记的指定实例。即使退出钩子抛错，也会解除归属。</summary>
        /// <param name="controller">传入 null、未登记在本模块或正在退出的实例时无操作。</param>
        /// <exception cref="InvalidOperationException">实例还在初始化。</exception>
        public void RemoveController(Controller controller)
        {
            ControllerManager.RemoveController(this, controller);
        }

        /// <summary>按具体类型查询本模块的 Controller，不创建实例或转移归属。</summary>
        /// <param name="controllerType">要精确匹配的 Controller 类型。</param>
        /// <returns>当前登记的实例，未找到时为 null。初始化和退出钩子中仍能查到。</returns>
        /// <exception cref="ArgumentNullException">类型为 null。</exception>
        /// <exception cref="ArgumentException">类型不属于 Controller 体系。</exception>
        public Controller GetController(Type controllerType)
        {
            return ControllerManager.GetController(this, controllerType);
        }

        /// <summary>查询本模块已登记的 Controller，不自动创建。</summary>
        /// <typeparam name="T">要精确匹配的 Controller 类型。</typeparam>
        /// <returns>已登记的实例，包括正在初始化或退出的对象。没有登记时返回 null。</returns>
        public T GetController<T>() where T : Controller
        {
            return GetController(typeof(T)) as T;
        }

        /// <summary>
        /// 移除本模块精确类型的 Controller；缺失时无操作，不影响其他模块。
        /// </summary>
        /// <param name="controllerType">要结束登记的具体 Controller 类型。</param>
        /// <exception cref="ArgumentNullException">类型为 null。</exception>
        /// <exception cref="ArgumentException">类型不属于 Controller 体系。</exception>
        /// <exception cref="InvalidOperationException">匹配实例还在初始化。</exception>
        public void RemoveController(Type controllerType)
        {
            ControllerManager.RemoveController(this, controllerType);
        }

        /// <summary>
        /// 取得本模块 Controller，缺失时才创建；初始化期间返回临时注册对象，退出期间拒绝获取。
        /// </summary>
        /// <param name="controllerType">精确匹配的类型。需要创建时必须有公开无参构造函数。</param>
        /// <returns>当前登记的实例或完成初始化的新实例。</returns>
        /// <exception cref="ArgumentNullException">类型为 null。</exception>
        /// <exception cref="ArgumentException">类型不属于 Controller 体系，或需要创建但类型不可构造。</exception>
        /// <exception cref="InvalidOperationException">已登记实例正在退出、递归构造、模块拒绝创建或新登记在交付前失效。</exception>
        /// <exception cref="System.Reflection.TargetInvocationException">构造函数抛出异常。</exception>
        public Controller GetOrCreateController(Type controllerType)
        {
            return ControllerManager.GetOrCreateController(this, controllerType);
        }

        /// <summary>逐项退出快照中的 Controller，保留回调中的新登记。退出抛错时停止，未处理项仍保留。</summary>
        /// <exception cref="InvalidOperationException">尝试移除仍在初始化的对象。</exception>
        public void ClearController()
        {
            ControllerManager.ClearController(this);
        }

        /// <summary>
        /// 取得本模块 Controller，缺失时才创建；初始化期间返回临时注册对象，退出期间拒绝获取。
        /// </summary>
        /// <typeparam name="T">精确匹配的类型。需要创建时必须是有公开无参构造函数的具体类型。</typeparam>
        /// <returns>当前登记的实例或完成初始化的新实例。</returns>
        /// <exception cref="ArgumentException">需要创建但类型不可构造。</exception>
        /// <exception cref="InvalidOperationException">已登记实例正在退出、递归构造、模块拒绝创建或新登记在交付前失效。</exception>
        /// <exception cref="System.Reflection.TargetInvocationException">构造函数抛出异常。</exception>
        public T GetOrCreateController<T>() where T : Controller
        {
            return (T)GetOrCreateController(typeof(T));
        }

        /// <summary>
        /// 移除本模块精确类型的 Controller；缺失时无操作。
        /// </summary>
        /// <typeparam name="T">要结束登记的具体 Controller 类型。</typeparam>
        /// <exception cref="InvalidOperationException">匹配实例还在初始化。</exception>
        public void RemoveController<T>() where T : Controller
        {
            RemoveController(typeof(T));
        }


        /// <summary>新建本模块的 Controller。已登记同一类型时在构造前拒绝。</summary>
        /// <typeparam name="T">有公开无参构造函数的具体 Controller 类型。</typeparam>
        /// <returns>完成初始化并仍属于本模块的新实例。</returns>
        /// <exception cref="ArgumentException">类型不可构造。</exception>
        /// <exception cref="InvalidOperationException">同型对象已登记或正在构造、模块拒绝创建或新登记在交付前失效。</exception>
        /// <exception cref="System.Reflection.TargetInvocationException">构造函数抛出异常。</exception>
        public T CreateController<T>() where T : Controller
        {
            return (T)CreateController(typeof(T));
        }

        /// <summary>按运行时类型创建并登记本模块的 Controller。已有同型实例时不会复用或替换。</summary>
        /// <param name="type">有公开无参构造函数的具体 Controller 类型。</param>
        /// <returns>完成初始化并仍属于本模块的新实例。</returns>
        /// <exception cref="ArgumentNullException">类型为 null。</exception>
        /// <exception cref="ArgumentException">类型不属于 Controller 体系或不可构造。</exception>
        /// <exception cref="InvalidOperationException">同型对象已登记或正在构造、模块拒绝创建或新登记在交付前失效。</exception>
        /// <exception cref="System.Reflection.TargetInvocationException">构造函数抛出异常。</exception>
        public Controller CreateController(Type type)
        {
            return ControllerManager.CreateController(this, type);
        }

        #endregion
    }
}
