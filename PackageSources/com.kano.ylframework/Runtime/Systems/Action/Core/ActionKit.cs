using System;
using System.Collections;
using System.Threading.Tasks;
using YLFramework.Events;

namespace YLFramework.Actions
{
    /// <summary>
    /// YLFramework 内建的动作创建、模块生命周期和全局 Unity 消息入口。
    /// </summary>
    /// <remarks>
    /// 创建动作不会自动执行，需调用 Start、StartCurrentScene 或 StartGlobal。
    /// 动作交给标准执行器后，由执行器在完成或取消时清理。需要稍后控制时请保存 ActionHandle。
    /// 只创建或手动 Execute 的动作仍由调用方负责 Deinit。
    /// 在 Unity 运行时主线程借用全局事件，以注册返回的句柄退订。监听抛错会中断该消息的后续监听，Shutdown 统一结束事件。
    /// </remarks>
    public partial class ActionKit
    {
        /// <summary>动作分配标识的计数器；保留此公开字段，调用方不应主动重置。</summary>
        public static ulong IdGenerator = 0;

        internal static void ValidateDuration(float value, string parameter)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                throw new ArgumentOutOfRangeException(parameter, value, "Action duration must be finite.");
            }
        }

        internal static void ValidateUpdateMode(ActionUpdateModes mode)
        {
            if (mode != ActionUpdateModes.ScaledDeltaTime && mode != ActionUpdateModes.UnscaledDeltaTime)
            {
                throw new ArgumentOutOfRangeException(nameof(IActionController.UpdateMode), mode, "Unsupported action update mode.");
            }
        }

        internal static void CleanupFailedConfiguration(IAction action, Exception original)
        {
            try
            {
                action.Deinit();
            }
            catch (Exception cleanup)
            {
                original.Data["ActionKit.CleanupException"] = original.Data["ActionKit.CleanupException"] is Exception previous
                    ? new AggregateException(previous, cleanup) : cleanup;
            }
        }

        /// <summary>创建等待指定秒数后调用回调的动作。</summary>
        /// <param name="seconds">有限的等待秒数。每步先检查已有累计时间再累加，非正时在启动后的首次更新完成。</param>
        /// <param name="callback">检测到等待结束时同步调用的可选回调，取消不触发。</param>
        /// <returns>未启动的延迟动作。</returns>
        /// <exception cref="ArgumentOutOfRangeException">时长为 NaN 或无穷大。</exception>
        public static IAction Delay(float seconds, Action callback)
        {
            return global::YLFramework.Actions.Delay.Allocate(seconds, callback);
        }

        /// <summary>创建按加入顺序执行子动作的组合；即时完成的子动作可在同次推进中连续执行。</summary>
        /// <returns>尚未启动的序列。空序列启动即完成，切换子动作时不传递剩余时间。</returns>
        public static ISequence Sequence()
        {
            return global::YLFramework.Actions.Sequence.Allocate();
        }

        /// <summary>创建按 Unity 全局帧计数等待的动作，使用 Time.frameCount 计时，与 dt 无关。</summary>
        /// <param name="frameCount">启动帧之后需要经过的 Unity 帧数，不是执行钩子调用次数；非正数在启动后的首次执行完成，不按秒数换算。</param>
        /// <param name="onDelayFinish">等待结束时的回调，取消时不调用。</param>
        /// <returns>未启动的帧延迟动作。</returns>
        public static IAction DelayFrame(int frameCount, Action onDelayFinish)
        {
            return global::YLFramework.Actions.DelayFrame.Allocate(frameCount, onDelayFinish);
        }

        /// <summary>创建等待 Unity 全局帧计数增加一帧后，在首次执行中调用回调的动作。</summary>
        /// <param name="onNextFrame">跨过一个 Unity 帧后、下一次执行动作时调用的回调。</param>
        /// <returns>尚未启动的帧等待动作。暂停执行不会暂停 Unity 帧计数。</returns>
        public static IAction NextFrame(Action onNextFrame)
        {
            return global::YLFramework.Actions.DelayFrame.Allocate(1, onNextFrame);
        }

        /// <summary>创建在指定时长内从 a 线性插值到 b 的动作。</summary>
        /// <param name="a">起始值。</param>
        /// <param name="b">结束值。</param>
        /// <param name="duration">有限的插值秒数。非正时先输出起点，启动后的首次更新再输出终点。</param>
        /// <param name="onLerp">可选的插值回调，在启动时接收起点、更新时接收当前值。</param>
        /// <param name="onLerpFinish">输出终点后仍属本轮执行才调用的可选回调。</param>
        /// <returns>尚未启动的插值动作。</returns>
        /// <exception cref="ArgumentOutOfRangeException">时长为 NaN 或无穷大。</exception>
        public static IAction Lerp(float a, float b, float duration, Action<float> onLerp, Action onLerpFinish = null)
        {
            return global::YLFramework.Actions.Lerp.Allocate(a, b, duration, onLerp, onLerpFinish);
        }

        /// <summary>创建在 OnStart 中调用一次回调并立即完成的动作。</summary>
        /// <param name="callback">启动时同步调用。传入 null 则直接完成。</param>
        /// <returns>尚未执行回调的动作。交给标准执行器时可能在 Start 返回前就完成。</returns>
        public static IAction Callback(Action callback)
        {
            return CallbackAction.Allocate(callback);
        }

        /// <summary>创建在启动后的更新中检查条件、满足后完成的动作。</summary>
        /// <param name="condition">每次更新检查的条件；首次 OnStart 不检查。</param>
        /// <param name="onCondition">条件满足时调用的回调。</param>
        /// <returns>尚未启动的条件等待动作。条件为 false 时继续等待下一次更新。</returns>
        /// <exception cref="ArgumentNullException">条件委托为 null。</exception>
        public static IAction Condition(Func<bool> condition, Action onCondition = null)
        {
            return ConditionAction.Allocate(condition, onCondition);
        }

        /// <summary>创建重复执行子序列的组合。</summary>
        /// <param name="repeatCount">正数表示总轮数，-1 和 0 均表示无限重复。</param>
        /// <returns>可追加子动作的重复组合。每轮结束后等下一次推进再开始新一轮。</returns>
        /// <exception cref="ArgumentOutOfRangeException">总轮数小于 -1。</exception>
        public static IRepeat Repeat(int repeatCount = -1)
        {
            return global::YLFramework.Actions.Repeat.Allocate(repeatCount);
        }

        /// <summary>创建在同次推进中依次更新所有子动作的组合，全部完成后结束。</summary>
        /// <returns>同一线程推进的并行组合。空组合不会自动完成，完成项交换位置后执行顺序可能改变。</returns>
        public static IParallel Parallel()
        {
            return global::YLFramework.Actions.Parallel.Allocate();
        }

        /// <summary>创建自定义动作，并立即配置它的生命周期回调。</summary>
        /// <param name="customSetting">配置回调，不代表动作已经启动。</param>
        /// <returns>配置完成、尚未启动的动作。</returns>
        /// <exception cref="ArgumentNullException">配置委托为 null。</exception>
        public static IAction Custom(Action<ICustomApi<object>> customSetting)
        {
            if (customSetting == null)
            {
                throw new ArgumentNullException(nameof(customSetting));
            }
            var custom = global::YLFramework.Actions.Custom.Allocate();
            try
            {
                customSetting(custom);
                return custom;
            }
            catch (Exception original)
            {
                CleanupFailedConfiguration(custom, original);
                throw;
            }
        }

        /// <summary>创建携带指定类型数据的自定义动作，并立即配置生命周期回调。</summary>
        /// <typeparam name="TData">自定义动作持有的数据类型。</typeparam>
        /// <param name="customSetting">设置数据和生命周期回调的配置函数。</param>
        /// <returns>配置完成、尚未启动的动作。</returns>
        /// <exception cref="ArgumentNullException">配置委托为 null。</exception>
        public static IAction Custom<TData>(Action<ICustomApi<TData>> customSetting)
        {
            if (customSetting == null)
            {
                throw new ArgumentNullException(nameof(customSetting));
            }
            var custom = global::YLFramework.Actions.Custom<TData>.Allocate();
            try
            {
                customSetting(custom);
                return custom;
            }
            catch (Exception original)
            {
                CleanupFailedConfiguration(custom, original);
                throw;
            }
        }

        /// <summary>创建等待协程结束的动作；协程由模块全局宿主运行。</summary>
        /// <param name="coroutineGetter">每次动作启动时创建协程枚举器的函数。</param>
        /// <returns>尚未启动的协程动作。暂停动作不会暂停协程，取消或重置则会停止本轮协程。</returns>
        /// <remarks>请在运行时主线程启动，每轮工厂须返回可用的枚举器。</remarks>
        /// <exception cref="ArgumentNullException">协程工厂为 null。</exception>
        public static IAction Coroutine(Func<IEnumerator> coroutineGetter)
        {
            return CoroutineAction.Allocate(coroutineGetter);
        }

        /// <summary>创建等待 Task 成功完成的动作。</summary>
        /// <param name="taskGetter">每次动作启动时取得 Task 的函数。</param>
        /// <remarks>取消动作不取消外部 Task；任务取消或失败会清理动作而不正常完成，失败时记录异常。</remarks>
        /// <returns>尚未调用任务工厂的观察动作。已完成的任务可在启动时同步标记完成。</returns>
        /// <exception cref="ArgumentNullException">任务工厂为 null。</exception>
        public static IAction Task(Func<Task> taskGetter)
        {
            return TaskAction.Allocate(taskGetter);
        }

        /// <summary>随 Action 会话结束的 Update 通知。普通帧订阅可直接调用 UpdateManager.AddUpdateEvent。</summary>
        /// <remarks>自动消息复用 Foundation 公共相位，仅有效启用宿主接收；事件内部保持 fail-fast，不承诺与动作执行器的先后顺序。</remarks>
        public static EasyEvent OnUpdate => ActionGlobalHost.Instance.OnUpdateEvent;
        /// <summary>随 Action 会话结束的 FixedUpdate 通知。普通帧订阅可直接调用 UpdateManager.AddFixedUpdateEvent。</summary>
        /// <remarks>复用公共 FixedUpdate 相位，宿主停用时暂停自动通知。</remarks>
        public static EasyEvent OnFixedUpdate => ActionGlobalHost.Instance.OnFixedUpdateEvent;
        /// <summary>随 Action 会话结束的 LateUpdate 通知。普通帧订阅可直接调用 UpdateManager.AddLateUpdateEvent。</summary>
        /// <remarks>复用公共 LateUpdate 相位，Shutdown 只结束 Action 自己的消息及桥接订阅。</remarks>
        public static EasyEvent OnLateUpdate => ActionGlobalHost.Instance.OnLateUpdateEvent;
        /// <summary>全局宿主的 OnGUI 通知，同帧可能触发多次。</summary>
        public static EasyEvent OnGUI => ActionGlobalHost.Instance.OnGuiEvent;
        /// <summary>应用退出时的通知，不等同于显式 Shutdown。</summary>
        /// <remarks>通知前关闭会话创建门禁；监听中 Shutdown 后不能重建宿主，应提前保存需要注销的句柄。</remarks>
        public static EasyEvent OnApplicationQuit => ActionGlobalHost.Instance.OnApplicationQuitEvent;
        /// <summary>应用暂停状态变化通知，参数为当前是否暂停。</summary>
        public static EasyEvent<bool> OnApplicationPause => ActionGlobalHost.Instance.OnApplicationPauseEvent;
        /// <summary>应用焦点变化通知，参数为当前是否获得焦点。</summary>
        public static EasyEvent<bool> OnApplicationFocus => ActionGlobalHost.Instance.OnApplicationFocusEvent;
    }
}
