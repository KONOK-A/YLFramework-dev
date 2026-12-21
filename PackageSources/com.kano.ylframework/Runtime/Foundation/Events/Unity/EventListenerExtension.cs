using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace YLFramework.Events
{
    /// <summary>
    /// <see cref="EventListener"/> 的便捷扩展：按 EventType 注册 / 注销鼠标、碰撞与 Trigger 回调，
    /// 注册类方法统一返回 <see cref="IUnregister"/>；注销类方法在组件不存在时为空操作，不会自动创建组件。
    /// </summary>
    /// <remarks>
    /// 重复委托分别注册，调用方需保存句柄或显式注销；禁用组件不会自动解绑。
    /// 此处的取消只作用于代码通道，不修改 Inspector 中的 UnityEvent；分发时序与异常规则由 EventListener 决定。
    /// </remarks>
    public static class EventListenerExtension
    {
        #region 工具方法

        /// <summary>
        /// 在同一 GameObject 上获取或添加 EventListener，再校验消息类型并注册回调。
        /// </summary>
        /// <param name="selfComponent">用来定位宿主 GameObject 的有效组件。</param>
        /// <param name="eventType">要监听的指针、碰撞或触发消息。</param>
        /// <param name="action">接收原生消息数据的回调。为 null 时仍获取或添加组件并校验消息类型。</param>
        /// <inheritdoc cref="EventListener.Register{T}"/>
        public static IUnregister RegisterEvent<T>(this Component selfComponent, EventType eventType, Action<T> action)
        {
            var owner = selfComponent.gameObject;
            var listener = owner.GetComponent<EventListener>();
            if (!listener)
            {
                listener = owner.AddComponent<EventListener>();
            }
            return listener.Register(eventType, action);
        }

        /// <summary>
        /// 在已有 EventListener 上移除最后一组匹配的代码监听，保留本轮快照。
        /// </summary>
        /// <typeparam name="T">对应该消息的 Unity 原生数据类型。</typeparam>
        /// <param name="selfComponent">用来定位监听组件的有效组件。</param>
        /// <param name="eventType">指定要查找的消息。</param>
        /// <param name="action">需要移除的委托，null 不移除任何监听。</param>
        /// <exception cref="ArgumentOutOfRangeException">存在监听组件且事件类型未定义。</exception>
        /// <exception cref="ArgumentException">存在监听组件且泛型参数与消息不匹配。</exception>
        public static void UnregisterEvent<T>(this Component selfComponent, EventType eventType, Action<T> action)
        {
            var listener = selfComponent.GetComponent<EventListener>();
            if (listener != null)
            {
                listener.Unregister(eventType, action);
            }
        }

        /// <summary>
        /// 关闭同一对象上指定消息的代码通道，正在进行的该类代码通知随之停止。
        /// </summary>
        /// <param name="selfComponent">目标组件。</param>
        /// <param name="eventType">事件类型。</param>
        public static void UnregisterEvent(this Component selfComponent, EventType eventType)
        {
            var listener = selfComponent.GetComponent<EventListener>();
            if (listener != null)
            {
                listener.Unregister(eventType);
            }
        }

        /// <summary>
        /// 关闭该对象上的全部代码通道，保留 Inspector 配置。
        /// </summary>
        /// <param name="selfComponent">目标组件。</param>
        public static void RemoveAllEvent(this Component selfComponent)
        {
            var listener = selfComponent.GetComponent<EventListener>();
            if (listener != null)
            {
                listener.UnregisterAll();
            }
        }

        #endregion

        #region 鼠标相关事件

        /// <summary>注册指针进入回调。</summary>
        /// <param name="com">在此组件所在对象上获取或添加 EventListener。</param>
        /// <param name="action">接收原始指针数据的同步回调。</param>
        /// <returns>由调用方保存并注销的句柄，只影响本次注册。传入空回调时返回空句柄。</returns>
        public static IUnregister OnMouseEnter(this Component com, Action<PointerEventData> action)
        {
            return RegisterEvent(com, EventType.OnMouseEnter, action);
        }

        /// <summary>注册指针离开回调。</summary>
        /// <inheritdoc cref="OnMouseEnter"/>
        public static IUnregister OnMouseExit(this Component com, Action<PointerEventData> action)
        {
            return RegisterEvent(com, EventType.OnMouseExit, action);
        }

        /// <summary>注册指针点击回调。</summary>
        /// <inheritdoc cref="OnMouseEnter"/>
        public static IUnregister OnClick(this Component com, Action<PointerEventData> action)
        {
            return RegisterEvent(com, EventType.OnClick, action);
        }

        /// <summary>注册指针按下回调。</summary>
        /// <inheritdoc cref="OnMouseEnter"/>
        public static IUnregister OnClickDown(this Component com, Action<PointerEventData> action)
        {
            return RegisterEvent(com, EventType.OnClickDown, action);
        }

        /// <summary>注册指针抬起回调。</summary>
        /// <inheritdoc cref="OnMouseEnter"/>
        public static IUnregister OnClickUp(this Component com, Action<PointerEventData> action)
        {
            return RegisterEvent(com, EventType.OnClickUp, action);
        }

        /// <summary>注册拖拽中回调。</summary>
        /// <inheritdoc cref="OnMouseEnter"/>
        public static IUnregister OnDrag(this Component com, Action<PointerEventData> action)
        {
            return RegisterEvent(com, EventType.OnDrag, action);
        }

        /// <summary>注册开始拖拽回调。</summary>
        /// <inheritdoc cref="OnMouseEnter"/>
        public static IUnregister OnBeginDrag(this Component com, Action<PointerEventData> action)
        {
            return RegisterEvent(com, EventType.OnBeginDrag, action);
        }

        /// <summary>注册结束拖拽回调。</summary>
        /// <inheritdoc cref="OnMouseEnter"/>
        public static IUnregister OnEndDrag(this Component com, Action<PointerEventData> action)
        {
            return RegisterEvent(com, EventType.OnEndDrag, action);
        }
        #endregion

        #region 碰撞相关事件

        /// <summary>注册 3D 碰撞进入回调。</summary>
        /// <param name="com">在此组件所在对象上获取或添加 EventListener。</param>
        /// <param name="action">接收通过层过滤的 3D 碰撞数据。</param>
        /// <returns>由调用方保存并注销的句柄，只影响本次注册。传入空回调时返回空句柄。</returns>
        public static IUnregister OnCollisionEnter(this Component com, Action<Collision> action)
        {
            return RegisterEvent(com, EventType.OnCollisionEnter, action);
        }

        /// <summary>注册 3D 碰撞保持回调。</summary>
        /// <inheritdoc cref="OnCollisionEnter"/>
        public static IUnregister OnCollisionStay(this Component com, Action<Collision> action)
        {
            return RegisterEvent(com, EventType.OnCollisionStay, action);
        }

        /// <summary>注册 3D 碰撞离开回调。</summary>
        /// <inheritdoc cref="OnCollisionEnter"/>
        public static IUnregister OnCollisionExit(this Component com, Action<Collision> action)
        {
            return RegisterEvent(com, EventType.OnCollisionExit, action);
        }

        /// <summary>注册 2D 碰撞进入回调。</summary>
        /// <param name="com">在此组件所在对象上获取或添加 EventListener。</param>
        /// <param name="action">接收通过层过滤的 2D 碰撞数据。</param>
        /// <returns>由调用方保存并注销的句柄，只影响本次注册。传入空回调时返回空句柄。</returns>
        public static IUnregister OnCollisionEnter2D(this Component com, Action<Collision2D> action)
        {
            return RegisterEvent(com, EventType.OnCollisionEnter2D, action);
        }

        /// <summary>注册 2D 碰撞保持回调。</summary>
        /// <inheritdoc cref="OnCollisionEnter2D"/>
        public static IUnregister OnCollisionStay2D(this Component com, Action<Collision2D> action)
        {
            return RegisterEvent(com, EventType.OnCollisionStay2D, action);
        }

        /// <summary>注册 2D 碰撞离开回调。</summary>
        /// <inheritdoc cref="OnCollisionEnter2D"/>
        public static IUnregister OnCollisionExit2D(this Component com, Action<Collision2D> action)
        {
            return RegisterEvent(com, EventType.OnCollisionExit2D, action);
        }
        #endregion

        #region 触发相关事件

        /// <summary>注册 3D Trigger 进入回调。</summary>
        /// <param name="com">在此组件所在对象上获取或添加 EventListener。</param>
        /// <param name="action">接收通过层过滤的对方 3D 碰撞体。</param>
        /// <returns>由调用方保存并注销的句柄，只影响本次注册。传入空回调时返回空句柄。</returns>
        public static IUnregister OnTriggerEnter(this Component com, Action<Collider> action)
        {
            return RegisterEvent(com, EventType.OnTriggerEnter, action);
        }

        /// <summary>注册 3D Trigger 保持回调。</summary>
        /// <inheritdoc cref="OnTriggerEnter"/>
        public static IUnregister OnTriggerStay(this Component com, Action<Collider> action)
        {
            return RegisterEvent(com, EventType.OnTriggerStay, action);
        }

        /// <summary>注册 3D Trigger 离开回调。</summary>
        /// <inheritdoc cref="OnTriggerEnter"/>
        public static IUnregister OnTriggerExit(this Component com, Action<Collider> action)
        {
            return RegisterEvent(com, EventType.OnTriggerExit, action);
        }

        /// <summary>注册 2D Trigger 进入回调。</summary>
        /// <param name="com">在此组件所在对象上获取或添加 EventListener。</param>
        /// <param name="action">接收通过层过滤的对方 2D 碰撞体。</param>
        /// <returns>由调用方保存并注销的句柄，只影响本次注册。传入空回调时返回空句柄。</returns>
        public static IUnregister OnTriggerEnter2D(this Component com, Action<Collider2D> action)
        {
            return RegisterEvent(com, EventType.OnTriggerEnter2D, action);
        }

        /// <summary>注册 2D Trigger 保持回调。</summary>
        /// <inheritdoc cref="OnTriggerEnter2D"/>
        public static IUnregister OnTriggerStay2D(this Component com, Action<Collider2D> action)
        {
            return RegisterEvent(com, EventType.OnTriggerStay2D, action);
        }

        /// <summary>注册 2D Trigger 离开回调。</summary>
        /// <inheritdoc cref="OnTriggerEnter2D"/>
        public static IUnregister OnTriggerExit2D(this Component com, Action<Collider2D> action)
        {
            return RegisterEvent(com, EventType.OnTriggerExit2D, action);
        }
        #endregion
    }
}
