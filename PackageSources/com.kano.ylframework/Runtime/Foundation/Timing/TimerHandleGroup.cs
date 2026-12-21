using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using YLFramework.Pooling;

namespace YLFramework.Timing
{
    /// <summary>
    /// 收集已有精确句柄的非拥有式取消组，仅主线程使用。
    /// 不转移任务 Scope、不占名称、不创建 Timer 或参与推进。
    /// </summary>
    public sealed class TimerHandleGroup
    {
        private List<TimerHandle> _handles;

        /// <summary>记录一个已有句柄；默认值、终态及重复句柄允许记录，取消不会改写其终态。</summary>
        /// <param name="handle">需要随本组取消的任务。相同句柄可记录多次。</param>
        public void Add(TimerHandle handle) => (_handles ??= ListPool<TimerHandle>.Allocate()).Add(handle);

        /// <summary>从组中移除第一条匹配记录，不取消任务，也不改变它所属的作用域。</summary>
        /// <param name="handle">要移除的一条记录，按任务和代次匹配。</param>
        /// <returns>找到并移除一条记录时返回 true，否则返回 false。</returns>
        public bool Remove(TimerHandle handle) => _handles != null && _handles.Remove(handle);

        /// <summary>取消并释放当前收集的旧句柄；回调中新加入的句柄保留到下一轮。</summary>
        /// <exception cref="AggregateException">多个取消通知抛错。仅一个失败时抛出原异常。</exception>
        public void CancelAll() => Clear();

        /// <summary>
        /// 取出组中的所有句柄并逐一取消。回调即使抛错也会继续处理其余句柄。
        /// 清理后再报告异常。组仍可继续使用，回调中新加入的句柄留待下次清理。
        /// </summary>
        /// <exception cref="AggregateException">多个取消通知抛错。仅一个失败时抛出原异常。</exception>
        public void Clear()
        {
            var snapshot = _handles;
            if (snapshot == null)
            {
                return;
            }

            _handles = null;
            List<Exception> errors = null;
            try
            {
                foreach (var handle in snapshot)
                {
                    try
                    {
                        handle.Cancel();
                    }
                    catch (Exception error)
                    {
                        (errors ??= new List<Exception>()).Add(error);
                    }
                }
            }
            finally
            {
                ListPool<TimerHandle>.Recycle(snapshot);
            }
            if (errors == null)
            {
                return;
            }

            if (errors.Count == 1)
            {
                ExceptionDispatchInfo.Capture(errors[0]).Throw();
            }

            throw new AggregateException(errors);
        }
    }
}
