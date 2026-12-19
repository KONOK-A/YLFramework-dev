using System;
using UnityEngine;

namespace YLFramework.Core
{
    /// <summary>Core 请求保留最先失败的异常，后续释放与诊断异常按发生顺序附加。</summary>
    internal static class RequestErrors
    {
        internal const string CleanupKey = "YLFramework.Core.CleanupException";

        internal static void AttachCleanupError(Exception primary, Exception cleanup)
        {
            if (cleanup == null || ReferenceEquals(primary, cleanup))
            {
                return;
            }

            try
            {
                var data = primary.Data;
                data[CleanupKey] = data[CleanupKey] is Exception previous
                    ? new AggregateException("Core request cleanup failed.", previous, cleanup)
                    : cleanup;
            }
            catch (Exception attachmentError)
            {
                // 自定义异常可能不允许写入 Data，不能再调用其 ToString 或阻断完成通知。
                Debug.LogError($"Cannot attach {cleanup.GetType().FullName} to {primary.GetType().FullName}: " +
                    attachmentError.GetType().FullName);
            }
        }

        internal static void Record(ref Exception primary, Exception failure)
        {
            if (primary == null)
            {
                primary = failure;
            }
            else
            {
                AttachCleanupError(primary, failure);
            }
        }
    }
}
