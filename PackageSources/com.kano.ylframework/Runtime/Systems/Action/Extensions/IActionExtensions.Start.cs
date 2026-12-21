using System;
using UnityEngine;

namespace YLFramework.Actions
{
    public static partial class IActionExtensions
    {
        /// <summary>在组件所属 GameObject 上启动匿名动作并返回安全执行租约。</summary>
        /// <param name="self">未被调度且未清理的动作。</param>
        /// <param name="owner">执行宿主所在的组件；停用组件不取消，销毁 GameObject 取消。</param>
        /// <param name="onFinish">正常完成且清理前通知；取消不通知。</param>
        /// <remarks>启动时同步推进一次。禁用 GameObject 暂停更新，销毁 GameObject 取消动作。</remarks>
        /// <returns>同步完成时已失效的句柄；旧句柄不能控制复用的动作或控制器。</returns>
        /// <exception cref="ArgumentNullException">动作或宿主为空，或宿主已销毁。</exception>
        /// <exception cref="InvalidOperationException">动作已清理或已调度，或执行器、模块正在关停。</exception>
        public static ActionHandle Start(this IAction self, MonoBehaviour owner, Action onFinish = null)
        {
            MonoUpdateActionExecutor.ValidateAction(self);
            if (!owner)
            {
                throw new ArgumentNullException(nameof(owner));
            }

            ActionKit.Initialize();
            return MonoUpdateActionExecutor.Find(owner.gameObject, true).StartAnonymous(self, onFinish);
        }

        /// <summary>在当前场景宿主上启动匿名动作，场景卸载时取消。</summary>
        /// <param name="self">未被调度且未清理的动作。</param>
        /// <param name="onFinish">正常完成时通知，取消不通知。</param>
        /// <returns>只控制本次执行的句柄。同步完成时，返回的句柄已失效。</returns>
        /// <remarks>优先复用可用的场景宿主，找不到时在当前活动场景创建。切换活动场景不会移动已有宿主。</remarks>
        /// <exception cref="ArgumentNullException">动作为 null。</exception>
        /// <exception cref="InvalidOperationException">动作已清理或已调度、场景宿主不可用或模块正在关停。</exception>
        public static ActionHandle StartCurrentScene(this IAction self, Action onFinish = null)
        {
            return self.Start(GetStartHost(self, false), onFinish);
        }

        /// <summary>在跨场景全局宿主上启动匿名动作，持续到结束、取消或 Shutdown。</summary>
        /// <param name="self">未被调度且未清理的动作。</param>
        /// <param name="onFinish">正常完成时通知，取消不通知。</param>
        /// <returns>只控制本次执行的句柄。同步完成时，返回的句柄已失效。</returns>
        /// <remarks>请在运行时主线程使用。</remarks>
        /// <exception cref="ArgumentNullException">动作为 null。</exception>
        /// <exception cref="InvalidOperationException">动作已清理或已调度、全局宿主不可用或模块正在关停。</exception>
        public static ActionHandle StartGlobal(this IAction self, Action onFinish = null)
        {
            return self.Start(GetStartHost(self, true), onFinish);
        }

        private static MonoBehaviour GetStartHost(IAction action, bool global)
        {
            MonoUpdateActionExecutor.ValidateAction(action);
            MonoBehaviour host = global ? (MonoBehaviour)ActionGlobalHost.Instance : ActionKitCurrentScene.SceneComponent;
            if (!host)
            {
                throw new InvalidOperationException("ActionKit start host is unavailable.");
            }
            return host;
        }

        /// <summary>暂停控制器仍匹配的动作更新，不取消动作，也不阻止首次启动。</summary>
        /// <param name="self">当前执行的控制器。</param>
        public static void Pause(this IActionController self)
        {
            if (self.Action != null && self.ActionId == self.Action.ActionId)
            {
                self.Action.IsPaused = true;
            }
        }

        /// <summary>恢复控制器仍匹配的动作更新。</summary>
        /// <param name="self">当前执行的控制器。</param>
        public static void Resume(this IActionController self)
        {
            if (self.Action != null && self.ActionId == self.Action.ActionId)
            {
                self.Action.IsPaused = false;
            }
        }
    }
}
