using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>生成预览摘要。截取文本不改变提交内容。</summary>
    internal static class ExcelPreviewText
    {
        private const int PreviewLineLimit = 200;
        private const int PreviewCharacterLimit = 16000;

        // 仅接受 ExcelAuthoring 生成的同类型、单层快照。原始字符串始终留给复制和计划校验。
        internal static List<(string Field, string Before, string After)> CompareFields(
            ExcelChange change, int lengthLimit, out string fallback)
        {
            var differences = new List<(string, string, string)>();
            string previousType = SnapshotType(change.Before);
            string nextType = SnapshotType(change.After);
            if (previousType == null || nextType == null)
            {
                fallback = "缺少完整的类型与对象信息，请核对原文。";
                return differences;
            }
            // 同一 ID 换型仍计为更新。SO 提交会移除原对象，即使快照含有嵌套字段也要先提示。
            if (previousType != nextType)
            {
                fallback = "条目类型已变更，原引用可能失效。请核对原文。";
                return differences;
            }
            if (change.Before.Length > lengthLimit || change.After.Length > lengthLimit)
            {
                fallback = "快照过长，请复制全文核对。";
                return differences;
            }

            int start = previousType.Length + 1;
            if (!TryReadFields(change.Before.Substring(start), out var before, out fallback) ||
                !TryReadFields(change.After.Substring(start), out var after, out fallback))
            {
                return differences;
            }

            const string Missing = "（缺失）";
            foreach (var property in before.Properties())
            {
                string previous = property.Value.ToString(Formatting.None);
                string next = after[property.Name]?.ToString(Formatting.None) ?? Missing;
                if (previous != next)
                {
                    differences.Add((property.Name, previous, next));
                }
            }
            foreach (var property in after.Properties())
            {
                if (before[property.Name] == null)
                {
                    differences.Add((property.Name, Missing, property.Value.ToString(Formatting.None)));
                }
            }
            if (differences.Count == 0)
            {
                fallback = "未发现顶层字段值变化，请核对原文顺序和格式。";
            }
            return differences;
        }

        private static string SnapshotType(string snapshot)
        {
            if (string.IsNullOrEmpty(snapshot) || snapshot[^1] != '}' ||
                (!char.IsLetter(snapshot[0]) && snapshot[0] != '_'))
            {
                return null;
            }
            int separator = snapshot.IndexOf(":{", StringComparison.Ordinal);
            if (separator <= 0)
            {
                return null;
            }
            string prefix = snapshot.Substring(0, separator);
            return prefix.IndexOfAny(new[] { ':', '"', '{', '}', '\r', '\n' }) < 0 ? prefix : null;
        }

        internal static string ReadName(string snapshot, string fieldName)
        {
            string type = SnapshotType(snapshot);
            if (type == null)
            {
                return null;
            }

            try
            {
                // 普通列表用 Name 或 name。适配器指定字段时严格按原字段名取值，不猜嵌套名称。
                // 这里只取字符串，其他字段的合法浮点值可能超出 decimal 范围。
                var fields = ReadObject(snapshot.Substring(type.Length + 1), FloatParseHandling.Double);
                var comparison = fieldName == null ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                JToken name = null;
                foreach (var property in fields.Properties())
                {
                    if (!string.Equals(property.Name, fieldName ?? "Name", comparison))
                    {
                        continue;
                    }
                    if (name != null)
                    {
                        return null;
                    }
                    name = property.Value;
                }
                return name?.Type == JTokenType.String ? (string)name : null;
            }
            catch (JsonException)
            {
                // 非标准快照仍可通过键找到，原文始终保留在变更详情中。
                return null;
            }
        }

        private static JObject ReadObject(string json, FloatParseHandling floatParsing)
        {
            using var reader = new JsonTextReader(new StringReader(json))
            {
                DateParseHandling = DateParseHandling.None,
                FloatParseHandling = floatParsing
            };
            var fields = JObject.Load(reader, new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
            });
            if (reader.Read())
            {
                throw new JsonReaderException("快照包含多余内容。");
            }
            return fields;
        }

        private static bool TryReadFields(string json, out JObject fields, out string reason)
        {
            fields = null;
            try
            {
                fields = ReadObject(json, FloatParseHandling.Decimal);
                if (fields.Count > PreviewLineLimit)
                {
                    reason = "字段过多，请复制全文核对。";
                    return false;
                }
                foreach (var property in fields.Properties())
                {
                    if (string.IsNullOrWhiteSpace(property.Name))
                    {
                        reason = "字段名为空，请核对原文。";
                        return false;
                    }
                    if (property.Value is not JValue)
                    {
                        reason = "含嵌套对象或数组，请核对原文。";
                        return false;
                    }
                }
                if (fields.ToString(Formatting.None) != json)
                {
                    reason = "数值精度或格式无法无损还原，请核对原文。";
                    return false;
                }
                reason = null;
                return true;
            }
            catch (JsonException)
            {
                reason = "字段名重复或快照格式有误，请核对原文。";
                return false;
            }
        }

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

        internal static (string Text, bool IsLimited) CreateExcerpt(string json,
            int characterLimit = PreviewCharacterLimit, int lineLimit = PreviewLineLimit)
        {
            if (json == null)
            {
                return (string.Empty, false);
            }

            int length = Mathf.Min(json.Length, characterLimit);
            int lines = 1;
            for (int i = 0; i < length; i++)
            {
                if (json[i] == '\n' && lines++ == lineLimit && i + 1 < json.Length)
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
