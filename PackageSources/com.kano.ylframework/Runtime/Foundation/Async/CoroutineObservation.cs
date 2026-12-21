using System;
using System.Collections;
using UnityEngine;

namespace YLFramework.Async
{
    /// <summary>
    /// 在主线程观察已有协程。Dispose 只停止用于观察的等待协程，不停止被观察的协程。
    /// </summary>
    /// <remarks>
    /// 回调表示 Unity 原生等待结束，不保证业务成功、未取消或资源已释放。
    /// 被观察协程停止或其宿主被销毁时，遵循 Unity 的原生等待行为。
    /// 已有其他等待者时观察可能无法启动，须检查 IsStarted。观察宿主失效时不自动恢复或补发通知。
    /// </remarks>
    public sealed class CoroutineObservation : IDisposable
    {
        private Coroutine _wrapper;
        private Action _callback;
        private bool _isEnded;

        /// <summary>保存本次观察的完成回调，等待协程由 Observe 另行启动。</summary>
        private CoroutineObservation(Action callback) => _callback = callback;

        /// <summary>
        /// Starter 是否返回了有效观察句柄；false 明确表示未取得可运行观察，不代表 producer 已结束。
        /// 此值记录启动结果，不承诺后续宿主存活。
        /// </summary>
        public bool IsStarted
        {
            get; private set;
        }

        /// <summary>通过 CoroutineStarter 启动独立等待协程，不取得 producer 的所有权；参数无效时不创建宿主。</summary>
        /// <param name="producer">借用的协程句柄，不能为 null。</param>
        /// <param name="callback">原生等待结束后同步调用的回调，不能为 null；异常不在观察器内隔离。</param>
        /// <returns>由调用方释放的观察器。即使未启动也会返回实例，此时 IsStarted 为 false。</returns>
        /// <exception cref="ArgumentNullException">被观察的协程或回调为 null。</exception>
        public static CoroutineObservation Observe(Coroutine producer, Action callback)
        {
            if (producer == null)
            {
                throw new ArgumentNullException(nameof(producer));
            }

            if (callback == null)
            {
                throw new ArgumentNullException(nameof(callback));
            }

            var observation = new CoroutineObservation(callback);
            var wrapper = CoroutineStarter.Start(observation.Wait(producer));
            observation.IsStarted = wrapper != null;
            if (wrapper == null)
            {
                observation._isEnded = true;
                observation._callback = null;
            }
            else if (observation._isEnded)
            {
                // 首步可能在 Start 返回前结束观察，不能再把返回的句柄写回已结束的观察器。
                CoroutineStarter.Stop(wrapper);
            }
            else
            {
                observation._wrapper = wrapper;
            }

            return observation;
        }

        /// <summary>等待借用协程的原生等待结束，先提交观察终止并清空引用，再同步调用完成回调。</summary>
        private IEnumerator Wait(Coroutine producer)
        {
            yield return producer;
            if (_isEnded)
            {
                yield break;
            }

            _isEnded = true;
            _wrapper = null;
            var callback = _callback;
            _callback = null;
            callback();
        }

        /// <summary>幂等释放观察及 callback；不取消 producer，不创建或查找替代 Starter 宿主。</summary>
        public void Dispose()
        {
            if (_isEnded)
            {
                return;
            }

            _isEnded = true;
            _callback = null;
            var wrapper = _wrapper;
            _wrapper = null;
            CoroutineStarter.Stop(wrapper);
        }
    }
}
