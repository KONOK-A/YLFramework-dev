using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace YLFramework.Extensions
{
    /// <summary>提供字符串判空、拼接、格式化以及数值和日期解析等扩展操作。</summary>
    /// <remarks>ToInt、ToLong、ToFloat 和 ToDateTime 使用当前区域设置解析，解析失败时返回指定的默认值。</remarks>
    public static class SystemStringExtension
    {

        /// <summary>判断字符串是否缺失或长度为零。</summary>
        /// <param name="selfStr">待检查的字符串，允许为 null。</param>
        /// <returns>仅 null 和空串返回 true，纯空白串返回 false。</returns>
        public static bool IsNullOrEmpty(this string selfStr)
        {
            return string.IsNullOrEmpty(selfStr);
        }

        /// <summary>判断字符串是否至少含一个字符。</summary>
        /// <param name="selfStr">待检查的字符串，允许为 null。</param>
        /// <returns>非空引用且长度大于零时为 true，空白字符也计入。</returns>
        public static bool IsNotNullAndEmpty(this string selfStr)
        {
            return !string.IsNullOrEmpty(selfStr);
        }


        /// <summary>忽略首尾空白判断字符串是否为空。</summary>
        /// <param name="selfStr">待检查的字符串，允许为 null。</param>
        /// <returns>null、空串或纯空白串返回 true。</returns>
        public static bool IsTrimNullOrEmpty(this string selfStr)
        {
            return selfStr == null || string.IsNullOrEmpty(selfStr.Trim());
        }

        /// <summary>判断字符串是否含有非空白字符。</summary>
        /// <param name="selfStr">待检查的字符串，允许为 null。</param>
        /// <returns>去除首尾空白后仍有字符时为 true，null 返回 false。</returns>
        public static bool IsTrimNotNullAndEmpty(this string selfStr)
        {
            return selfStr != null && !string.IsNullOrEmpty(selfStr.Trim());
        }


        /// <summary>按单个字符拆分文本，保留分隔符之间及首尾的空项。</summary>
        /// <param name="selfStr">待拆分的文本。</param>
        /// <param name="splitSymbol">作为分隔符的单个字符。</param>
        /// <returns>按原顺序排列的片段，无分隔符时仅含原文本。</returns>
        /// <remarks>.NET Standard 2.1 优先绑定实例方法，显式调用可用 <c>SystemStringExtension.Split(s, splitSymbol)</c>。</remarks>
        /// <exception cref="NullReferenceException">输入文本为 null。</exception>
        public static string[] Split(this string selfStr, char splitSymbol)
        {
            // 每次调用单独分配，避免共享静态数组在并发/重入时互相污染
            return selfStr.Split(new[] { splitSymbol });
        }

        /// <summary>按当前区域设置填充复合格式字符串。</summary>
        /// <param name="selfStr">包含从 0 开始的占位符索引的格式串。</param>
        /// <param name="args">按占位符索引取用的值。</param>
        /// <returns>完成替换后的文本。</returns>
        /// <exception cref="ArgumentNullException">格式串或实参数组为 null。</exception>
        /// <exception cref="FormatException">格式无效或占位符索引超出实参数组范围。</exception>
        public static string FillFormat(this string selfStr, params object[] args)
        {
            return string.Format(selfStr, args);
        }


        /// <summary>用当前文本创建独立的可变字符缓冲区。</summary>
        /// <param name="selfStr">初始内容，null 按空串处理。</param>
        /// <returns>调用方可继续修改的新 StringBuilder。</returns>
        public static StringBuilder Builder(this string selfStr)
        {
            return new StringBuilder(selfStr);
        }


        /// <summary>在原缓冲区开头插入文本。</summary>
        /// <param name="self">接收前缀的缓冲区。</param>
        /// <param name="prefixString">要插入的文本，null 或空串不改变内容。</param>
        /// <returns>原缓冲区。</returns>
        public static StringBuilder AddPrefix(this StringBuilder self, string prefixString)
        {
            self.Insert(0, prefixString);
            return self;
        }

        /// <summary>按当前区域设置解析 32 位有符号整数。</summary>
        /// <param name="selfStr">整数字符串，null 或越界时解析失败。</param>
        /// <param name="defaultValue">解析失败时的替代值，默认为 0。</param>
        /// <returns>解析结果，失败时返回指定的替代值。</returns>
        public static int ToInt(this string selfStr, int defaultValue = 0)
        {
            return int.TryParse(selfStr, out var retValue) ? retValue : defaultValue;
        }

        /// <summary>按当前区域设置解析 64 位有符号整数。</summary>
        /// <param name="selfStr">整数字符串，null 或越界时解析失败。</param>
        /// <param name="defaultValue">解析失败时的替代值，默认为 0。</param>
        /// <returns>解析结果，失败时返回指定的替代值。</returns>
        public static long ToLong(this string selfStr, long defaultValue = 0)
        {
            return long.TryParse(selfStr, out var retValue) ? retValue : defaultValue;
        }
        /// <summary>按当前区域设置解析日期和时间。</summary>
        /// <param name="selfStr">日期时间文本，null 时解析失败。</param>
        /// <param name="defaultValue">失败时的替代日期，默认为 DateTime.MinValue。</param>
        /// <returns>解析结果，失败时返回指定的替代日期。</returns>
        public static DateTime ToDateTime(this string selfStr, DateTime defaultValue = default)
        {
            return DateTime.TryParse(selfStr, out var retValue) ? retValue : defaultValue;
        }

        /// <summary>按当前区域设置解析单精度浮点数。</summary>
        /// <param name="selfStr">数值文本，null 时解析失败。</param>
        /// <param name="defaultValue">解析失败时的替代值，默认为 0。</param>
        /// <returns>解析结果，失败时返回指定的替代值。</returns>
        public static float ToFloat(this string selfStr, float defaultValue = 0)
        {
            return float.TryParse(selfStr, out var retValue) ? retValue : defaultValue;
        }
        /// <summary>检查是否包含 U+4E00 到 U+9FA5 范围内的字符。</summary>
        /// <param name="input">待检查的文本。</param>
        /// <returns>至少一个字符落在该闭区间内时为 true，不涵盖全部汉字。</returns>
        /// <exception cref="ArgumentNullException">输入为 null。</exception>
        public static bool HasChinese(this string input)
        {
            return Regex.IsMatch(input, @"[\u4e00-\u9fa5]");
        }

        /// <summary>仅检查普通半角空格 U+0020。</summary>
        /// <param name="input">待检查的文本。</param>
        /// <returns>含普通空格时为 true，制表符和换行符不计。</returns>
        /// <exception cref="NullReferenceException">输入为 null。</exception>
        public static bool HasSpace(this string input)
        {
            return input.Contains(" ");
        }

        /// <summary>按固定规则清理候选类名，不保证结果是合法的 C# 标识符。</summary>
        /// <param name="className">待清理的名称。</param>
        /// <returns>去除 / @ ! &amp; - ( ) # 等指定字符并将普通空格替换为下划线后的文本。</returns>
        /// <remarks>只在移除 &amp; - ( ) # 之前对连续下划线做三轮两两折叠，结果仍可能含有连续下划线。</remarks>
        /// <exception cref="NullReferenceException">输入为 null。</exception>
        public static string RemoveInvalidCharsFromClassName(this string className)
        {
            return className
                .Replace("/", "")
                .Replace("@", "")
                .Replace("!", "")
                .Replace(" ", "_")
                .Replace("__", "_")
                .Replace("__", "_")
                .Replace("__", "_")
                .Replace("&", "")
                .Replace("-", "")
                .Replace("(", "")
                .Replace(")", "")
                .Replace("#", "");
        }

        /// <summary>依次按区分大小写的序号比较移除各个目标子串。</summary>
        /// <param name="str">起始文本，有替换目标时须为非空引用。</param>
        /// <param name="targets">按顺序应用的目标，每个目标均不可为 null 或空串。</param>
        /// <returns>每轮在上轮结果上移除全部匹配项后的文本，无目标时返回原值。</returns>
        /// <exception cref="ArgumentNullException">目标数组或其中的目标为 null。</exception>
        /// <exception cref="ArgumentException">任一目标为空串。</exception>
        /// <exception cref="NullReferenceException">起始文本为 null 且存在替换目标。</exception>
        public static string RemoveString(this string str, params string[] targets)
        {
            return targets.Aggregate(str, (current, t) => current.Replace(t, string.Empty));
        }

        /// <summary>按枚举顺序在各项之间插入分隔符。</summary>
        /// <param name="self">待连接的字符串序列，null 元素按空串处理。</param>
        /// <param name="separator">相邻元素之间的文本，null 按空串处理。</param>
        /// <returns>拼接结果，空序列返回空串。</returns>
        /// <exception cref="ArgumentNullException">序列为 null。</exception>
        public static string StringJoin(this IEnumerable<string> self, string separator)
        {
            return string.Join(separator, self);
        }
    }
}
