using System;
using UnityEngine;
using YLFramework.Timing.Internal;

namespace YLFramework.Timing
{
    /// <summary>决定计时任务在 GameObject 停用或销毁时是否取消。单独禁用业务组件不会停用整个对象。</summary>
    public enum TimerGameObjectLifetime
    {
        /// <summary>GameObject 停用或销毁时取消，重新启用不会恢复旧任务。</summary>
        CancelOnDisable,
        /// <summary>GameObject 销毁时取消，单纯停用不影响计时。</summary>
        CancelOnDestroy
    }

    /// <summary>使计时任务随指定 GameObject 的生命周期取消，任务仍由原调度器和作用域管理。</summary>
    public static class TimerGameObjectExtensions
    {
        /// <summary>将任务绑定到对象，重绑时先解除旧绑定。暂停中的任务也遵守此取消策略。</summary>
        /// <remarks>
        /// 绑定时若需立即取消，手动调度器的取消通知异常会传给调用方，已提交的取消不会回滚。
        /// 销毁内部监听组件也会触发取消。生命周期通知的异常由监听组件记录，未收到销毁消息时由调度器在新渲染帧复查。
        /// </remarks>
        /// <param name="handle">仍可控制的任务，包括已暂停的任务。</param>
        /// <param name="owner">提供生命周期通知的对象。传入 null 或已销毁对象会取消仍活跃的任务。</param>
        /// <param name="lifetime">默认在停用时取消，绑定时已在层级中失活则立即取消。仅销毁时取消的策略允许绑定未激活对象。</param>
        /// <returns>成功绑定返回 true，任务无效或因对象状态立即取消时返回 false。</returns>
        /// <exception cref="ArgumentOutOfRangeException">生命周期策略未定义。</exception>
        public static bool BindTo(this TimerHandle handle, GameObject owner,
            TimerGameObjectLifetime lifetime = TimerGameObjectLifetime.CancelOnDisable)
        {
            if (lifetime != TimerGameObjectLifetime.CancelOnDisable && lifetime != TimerGameObjectLifetime.CancelOnDestroy)
            {
                throw new ArgumentOutOfRangeException(nameof(lifetime));
            }

            if (!handle.IsActive)
            {
                return false;
            }

            var run = handle.Run;
            run.Binding?.Detach();
            if (!owner || (lifetime == TimerGameObjectLifetime.CancelOnDisable && !owner.activeInHierarchy))
            {
                handle.Cancel();
                return false;
            }
            var listener = owner.GetComponent<TimerLifetimeListener>();
            if (!listener)
            {
                listener = owner.AddComponent<TimerLifetimeListener>();
            }

            var binding = new TimerGameObjectBinding(handle, owner, lifetime, listener);
            run.Binding = binding;
            run.Owner.AddBinding(listener);
            listener.Add(binding);
            return true;
        }
    }
}
