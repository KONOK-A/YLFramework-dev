#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using YLFramework.Logging;
using YLFramework.Resource;

namespace YLFramework.Diagnostics
{
    internal static class DebuggerReport
    {
        // 固定字段白名单。不要格式化整个系统页、资源行或 Exception。
        internal static string Summary(DebuggerSystemView system, LogHistorySnapshot logs,
            ResourceDiagnosticsReport resources)
        {
            var text = new StringBuilder();
            text.AppendLine("YLFramework 诊断摘要");
            text.AppendLine($"生成时间 {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff} UTC");
            text.AppendLine($"应用 {VersionLabel(system.AppVersion)}  ·  Unity {VersionLabel(system.UnityVersion)}  ·  {system.Platform}");
            text.AppendLine(system.HasFrameRate
                ? FormattableString.Invariant($"帧率 {system.FramesPerSecond:F1} FPS  ·  平均帧耗时 {system.FrameMilliseconds:F2} ms")
                : "帧率与平均帧耗时 尚未采集");
            text.AppendLine(system.HasMemorySample ? $"托管内存 {system.ManagedBytes} B" : "托管内存 尚未采集");
            if (logs == null)
            {
                text.AppendLine("未启用 Logging");
            }
            else
            {
                var counts = new int[5];
                foreach (var entry in logs.Entries)
                {
                    if ((uint)entry.Type < counts.Length)
                    {
                        counts[(int)entry.Type]++;
                    }
                }
                text.AppendLine($"日志保留 {logs.Entries.Count}  ·  淘汰 {logs.Evicted}");
                text.AppendLine($"消息 {counts[(int)LogType.Log]}  ·  警告 {counts[(int)LogType.Warning]}  ·  " +
                    $"错误 {counts[(int)LogType.Error]}  ·  断言 {counts[(int)LogType.Assert]}  ·  异常 {counts[(int)LogType.Exception]}");
            }
            text.AppendLine();
            text.Append(ResourceDiagnosticsText.Summary(resources, localizedState: false));
            return text.ToString();
        }

        private static string VersionLabel(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 64)
            {
                return "未知";
            }
            foreach (char c in value)
            {
                if (!char.IsLetterOrDigit(c) && c != '.' && c != '-' && c != '+')
                {
                    return "已省略";
                }
            }
            return value;
        }

        internal static string Details(IReadOnlyList<LogEntry> entries)
        {
            var text = new StringBuilder();
            foreach (var entry in entries)
            {
                text.AppendLine($"#{entry.Sequence}  {entry.TimestampUtc:yyyy-MM-dd HH:mm:ss.fff} UTC  {entry.Type}  线程 {entry.ThreadId}");
                text.AppendLine(entry.Message);
                if (entry.StackTrace.Length != 0)
                {
                    text.AppendLine("观察时调用栈");
                    text.AppendLine(entry.StackTrace);
                }
                text.AppendLine();
            }
            return text.ToString();
        }

        internal static bool TryCopyToClipboard(string text, out string notice) =>
            TryCopy(text, value => GUIUtility.systemCopyBuffer = value, () => GUIUtility.systemCopyBuffer, out notice);

        internal static bool TryCopy(string text, Action<string> write, Func<string> read, out string notice)
        {
            try
            {
                write(text);
                string actual = read();
                if (string.IsNullOrEmpty(actual) && !string.IsNullOrEmpty(text))
                {
                    // 系统监听器可能短暂占用剪贴板。只重试空读，遇到其他文字立即停止，不再写入。
                    System.Threading.SpinWait.SpinUntil(() => !string.IsNullOrEmpty(actual = read()), 10);
                }
                if (actual == text)
                {
                    notice = "已复制到剪贴板";
                    return true;
                }
                notice = "复制失败，无法确认剪贴板内容";
            }
            catch (Exception error) when (error is InvalidOperationException || error is NotSupportedException ||
                error is UnauthorizedAccessException || error is UnityException || error is System.Security.SecurityException)
            {
                notice = $"复制失败（{error.GetType().Name}），请检查剪贴板是否可用";
            }
            return false;
        }

        internal static bool TrySave(string directory, string text, DateTime utc, out string result)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
            {
                result = "导出失败，当前平台未提供持久化目录";
                return false;
            }

            string created = null;
            try
            {
                Directory.CreateDirectory(directory);
                string file = Path.Combine(directory, $"diagnostic_{utc:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.txt");
                using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = file;
                    using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                    writer.Write(text);
                }
                result = file;
                return true;
            }
            catch (Exception error) when (IsStorageFailure(error))
            {
                result = $"导出失败（{error.GetType().Name}），请检查目录权限和可用空间";
                if (created != null)
                {
                    try
                    {
                        File.Delete(created);
                    }
                    catch (Exception cleanup) when (IsStorageFailure(cleanup))
                    {
                        result += $"。未完成的文件无法清理（{cleanup.GetType().Name}）";
                    }
                }
                return false;
            }
        }

        private static bool IsStorageFailure(Exception error) => error is IOException ||
            error is UnauthorizedAccessException || error is ArgumentException ||
            error is NotSupportedException || error is System.Security.SecurityException;
    }
}
#endif
