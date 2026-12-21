using System;
using UnityEngine;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>生成预览摘要。截取文本不改变提交内容。</summary>
    internal static class ExcelPreviewText
    {
        private const int PreviewLineLimit = 200;
        private const int PreviewCharacterLimit = 16000;

        internal static string ErrorSummary(string error, GUIContent source)
        {
            int lineEnd = error.IndexOf('\n');
            string summary = lineEnd < 0 ? error : error.Substring(0, lineEnd).TrimEnd('\r');
            if (source != null && summary.StartsWith(source.tooltip, StringComparison.OrdinalIgnoreCase))
            {
                summary = source.text + summary.Substring(source.tooltip.Length);
            }

            int separator = summary.IndexOf(": ", StringComparison.Ordinal);
            if (separator > 0 && summary.Substring(0, separator).EndsWith("Exception", StringComparison.Ordinal))
            {
                summary = summary.Substring(separator + 2);
            }

            if (string.IsNullOrWhiteSpace(summary))
            {
                return "未提供错误详情。";
            }

            const int SummaryCharacterLimit = 400;
            if (summary.Length <= SummaryCharacterLimit)
            {
                return summary;
            }

            int length = SummaryCharacterLimit;
            // 截断位置按 UTF-16 代码单元计算，避免把代理项对从中间切开。
            if (char.IsHighSurrogate(summary[length - 1]))
            {
                length--;
            }

            return summary.Substring(0, length) + "…";
        }

        internal static (string Text, bool IsLimited) CreateExcerpt(string json)
        {
            if (json == null)
            {
                return (string.Empty, false);
            }

            int length = Mathf.Min(json.Length, PreviewCharacterLimit);
            int lines = 1;
            for (int i = 0; i < length; i++)
            {
                if (json[i] == '\n' && lines++ == PreviewLineLimit && i + 1 < json.Length)
                {
                    length = i;
                    break;
                }
            }

            if (length == json.Length)
            {
                return (json, false);
            }

            if (length > 0 && char.IsHighSurrogate(json[length - 1]))
            {
                length--;
            }

            return (json.Substring(0, length).TrimEnd('\r'), true);
        }
    }
}
