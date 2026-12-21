using System;
using System.Collections.Generic;
using System.Globalization;

namespace YLFramework.Editor.Common
{
    internal enum CSharpTokenKind
    {
        Keyword,
        Type,
        String,
        Number,
        Comment,
        Directive
    }

    internal readonly struct CSharpToken
    {
        internal readonly int Start;
        internal readonly int Length;
        internal readonly CSharpTokenKind Kind;

        internal CSharpToken(int start, int length, CSharpTokenKind kind)
        {
            Start = start;
            Length = length;
            Kind = kind;
        }
    }

    /// <summary>为只读 C# 文本提供着色区间，保留原文与 UTF-16 字符索引。</summary>
    internal static class CSharpSyntax
    {
        // 预览也要能显示尚未写完的代码。限制插值嵌套和泛型前瞻，避免缺失结束符时反复扫描后文。
        private const int MaxInterpolationDepth = 32;
        private const int MaxTypeArgumentLookahead = 256;

        private static readonly HashSet<string> _keywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const",
            "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern",
            "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface",
            "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override",
            "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
            "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof",
            "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while"
        };

        private static readonly HashSet<string> _contextualKeywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "and", "async", "await", "dynamic", "get", "global", "init", "nameof", "nint", "not", "notnull", "nuint",
            "or", "partial", "record", "set", "unmanaged", "var", "when", "where", "with", "yield"
        };

        internal static CSharpToken[] Tokenize(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return Array.Empty<CSharpToken>();
            }

            var tokens = new List<CSharpToken>();
            bool isLinePrefix = true;
            bool isTypeExpected = false;
            bool followsDot = false;
            int index = 0;
            while (index < text.Length)
            {
                char current = text[index];
                if (char.IsWhiteSpace(current) || index == 0 && current == '\uFEFF')
                {
                    isLinePrefix |= IsLineEnd(current);
                    index++;
                    continue;
                }

                int start = index;
                if (current == '#' && isLinePrefix)
                {
                    index = ReadLine(text, index + 1);
                    tokens.Add(new CSharpToken(start, index - start, CSharpTokenKind.Directive));
                    isTypeExpected = false;
                    followsDot = false;
                    isLinePrefix = false;
                    continue;
                }

                isLinePrefix = false;
                if (TryReadComment(text, index, out index))
                {
                    tokens.Add(new CSharpToken(start, index - start, CSharpTokenKind.Comment));
                    continue;
                }

                if (TryReadString(text, start, 0, out index))
                {
                    tokens.Add(new CSharpToken(start, index - start, CSharpTokenKind.String));
                }
                else if (IsDigit(current) || current == '.' && IsDigit(At(text, index + 1)))
                {
                    index = ReadNumber(text, index);
                    tokens.Add(new CSharpToken(start, index - start, CSharpTokenKind.Number));
                }
                else if (IsIdentifierStart(current) || current == '@' && IsIdentifierStart(At(text, index + 1)))
                {
                    bool isEscaped = current == '@';
                    int nameStart = isEscaped ? start + 1 : start;
                    index = ReadIdentifier(text, nameStart);
                    string name = text.Substring(nameStart, index - nameStart);
                    if (!isEscaped && (_keywords.Contains(name) || !followsDot && _contextualKeywords.Contains(name)))
                    {
                        tokens.Add(new CSharpToken(start, index - start, CSharpTokenKind.Keyword));
                        isTypeExpected = ExpectsType(name) || isTypeExpected && name == "global";
                    }
                    else
                    {
                        if (isTypeExpected || LooksLikeType(text, nameStart, index, followsDot))
                        {
                            tokens.Add(new CSharpToken(start, index - start, CSharpTokenKind.Type));
                        }

                        int next = SkipSpace(text, index);
                        isTypeExpected &= At(text, next) == '.' || At(text, next) == ':' && At(text, next + 1) == ':';
                    }

                    followsDot = false;
                    continue;
                }
                else
                {
                    bool isRange = current == '.' && At(text, index + 1) == '.';
                    index += isRange ? 2 : 1;
                    followsDot = current == '.' && !isRange;
                    isTypeExpected &= current == '(' || followsDot || current == ':';
                    continue;
                }

                isTypeExpected = false;
                followsDot = false;
            }

            return tokens.ToArray();
        }

        private static bool ExpectsType(string name) => name is "class" or "struct" or "interface" or "enum" or "record"
            or "new" or "as" or "is" or "typeof" or "sizeof" or "default" or "stackalloc";

        // 在声明或类型用法明显的位置着色，例如 List<T> items 和 AudioKit.PlaySound(...)。
        private static bool LooksLikeType(string text, int start, int end, bool followsDot)
        {
            if (!char.IsUpper(text[start]))
            {
                return false;
            }

            int index = SkipSpace(text, end);
            if (At(text, index) == '<')
            {
                index = SkipTypeArguments(text, index);
            }

            if (At(text, index) == '.')
            {
                return !followsDot;
            }

            if (At(text, index) == '?')
            {
                index = SkipSpace(text, index + 1);
            }

            while (At(text, index) == '[')
            {
                int close = SkipSpace(text, index + 1);
                while (At(text, close) == ',')
                {
                    close = SkipSpace(text, close + 1);
                }

                if (At(text, close) != ']')
                {
                    return false;
                }

                index = SkipSpace(text, close + 1);
            }

            if (At(text, index) == '@')
            {
                return IsIdentifierStart(At(text, index + 1));
            }

            if (index == end || !IsIdentifierStart(At(text, index)))
            {
                return false;
            }

            string next = text.Substring(index, ReadIdentifier(text, index) - index);
            return !_keywords.Contains(next) && !_contextualKeywords.Contains(next);
        }

        private static int SkipTypeArguments(string text, int start)
        {
            int depth = 0;
            for (int index = start; index < text.Length && index - start < MaxTypeArgumentLookahead; index++)
            {
                char current = text[index];
                if (current == '<')
                {
                    depth++;
                }
                else if (current == '>')
                {
                    if (--depth == 0)
                    {
                        return SkipSpace(text, index + 1);
                    }
                }
                else if (!IsIdentifierPart(current) && !char.IsWhiteSpace(current) &&
                    current is not (',' or '.' or ':' or '?' or '[' or ']' or '@'))
                {
                    return start;
                }
            }

            return start;
        }

        private static bool TryReadComment(string text, int start, out int end)
        {
            end = start;
            if (At(text, start) != '/')
            {
                return false;
            }

            if (At(text, start + 1) == '/')
            {
                end = ReadLine(text, start + 2);
                return true;
            }

            if (At(text, start + 1) == '*')
            {
                int close = text.IndexOf("*/", start + 2, StringComparison.Ordinal);
                end = close < 0 ? text.Length : close + 2;
                return true;
            }

            return false;
        }

        private static bool TryReadString(string text, int start, int depth, out int end)
        {
            int index = start;
            bool isInterpolated = At(text, index) == '$';
            if (isInterpolated)
            {
                index++;
            }

            bool isVerbatim = At(text, index) == '@';
            if (isVerbatim)
            {
                index++;
                if (!isInterpolated && At(text, index) == '$')
                {
                    isInterpolated = true;
                    index++;
                }
            }

            char quote = At(text, index);
            if (quote != '"' && (quote != '\'' || isVerbatim || isInterpolated))
            {
                end = start;
                return false;
            }

            for (index++; index < text.Length;)
            {
                char current = text[index++];
                if (current == quote)
                {
                    if (!isVerbatim || At(text, index) != quote)
                    {
                        break;
                    }

                    index++;
                }
                else if (!isVerbatim && current == '\\' && index < text.Length && !IsLineEnd(text[index]))
                {
                    index++;
                }
                else if (!isVerbatim && IsLineEnd(current))
                {
                    index--;
                    break;
                }
                else if (isInterpolated && current == '{')
                {
                    if (At(text, index) == '{')
                    {
                        index++;
                    }
                    else if (depth < MaxInterpolationDepth)
                    {
                        index = ReadInterpolation(text, index, depth + 1);
                    }
                }
            }

            end = index;
            return true;
        }

        private static int ReadInterpolation(string text, int index, int depth)
        {
            // 整个插值字符串只生成一个着色区间。跳过表达式内的字符串和注释，避免其中的引号或右花括号提前截断外层。
            int braces = 1;
            int brackets = 0;
            while (index < text.Length)
            {
                if (TryReadComment(text, index, out int end) || TryReadString(text, index, depth, out end))
                {
                    index = end;
                    continue;
                }

                char current = text[index++];
                switch (current)
                {
                    case '{':
                        braces++;
                        break;
                    case '}':
                        if (--braces == 0)
                        {
                            return index;
                        }

                        break;
                    case '(':
                    case '[':
                        brackets++;
                        break;
                    case ')':
                    case ']':
                        brackets--;
                        break;
                    case ':':
                        if (At(text, index) == ':')
                        {
                            index++;
                        }
                        // 排除别名限定符和嵌套表达式中的冒号后，最外层的冒号引出格式文本。
                        else if (braces == 1 && brackets == 0)
                        {
                            int close = text.IndexOf('}', index);
                            return close < 0 ? text.Length : close + 1;
                        }

                        break;
                }
            }

            return index;
        }

        private static int ReadNumber(string text, int start)
        {
            char next = At(text, start + 1);
            if (text[start] == '0' && next is 'x' or 'X' or 'b' or 'B')
            {
                int radix = next is 'x' or 'X' ? 16 : 2;
                int digits = ReadDigits(text, start + 2, radix);
                return digits > start + 2 ? ReadIntegerSuffix(text, digits) : start + 1;
            }

            int index = ReadDigits(text, start, 10);
            bool isReal = At(text, index) == '.' && IsDigit(At(text, index + 1));
            if (isReal)
            {
                index = ReadDigits(text, index + 1, 10);
            }

            if (At(text, index) is 'e' or 'E')
            {
                int digits = index + 1;
                if (At(text, digits) is '+' or '-')
                {
                    digits++;
                }

                if (IsDigit(At(text, digits)))
                {
                    index = ReadDigits(text, digits, 10);
                    isReal = true;
                }
            }

            if (At(text, index) is 'f' or 'F' or 'd' or 'D' or 'm' or 'M')
            {
                return index + 1;
            }

            return isReal ? index : ReadIntegerSuffix(text, index);
        }

        private static int ReadIntegerSuffix(string text, int index)
        {
            if (At(text, index) is 'u' or 'U')
            {
                return At(text, index + 1) is 'l' or 'L' ? index + 2 : index + 1;
            }

            if (At(text, index) is 'l' or 'L')
            {
                return At(text, index + 1) is 'u' or 'U' ? index + 2 : index + 1;
            }

            return index;
        }

        private static int ReadDigits(string text, int index, int radix)
        {
            while (index < text.Length)
            {
                char current = text[index];
                if (current != '_' && !(current >= '0' && current <= (radix == 2 ? '1' : '9')) &&
                    !(radix == 16 && (current >= 'a' && current <= 'f' || current >= 'A' && current <= 'F')))
                {
                    break;
                }

                index++;
            }

            return index;
        }

        private static int ReadIdentifier(string text, int start)
        {
            int index = start + 1;
            while (index < text.Length && IsIdentifierPart(text[index]))
            {
                index++;
            }

            return index;
        }

        private static int ReadLine(string text, int index)
        {
            while (index < text.Length && !IsLineEnd(text[index]))
            {
                index++;
            }

            return index;
        }

        private static int SkipSpace(string text, int index)
        {
            while (index < text.Length && char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            return index;
        }

        private static bool IsIdentifierStart(char current) => current == '_' || char.IsLetter(current) ||
            char.GetUnicodeCategory(current) == UnicodeCategory.LetterNumber;

        private static bool IsIdentifierPart(char current) => IsIdentifierStart(current) || char.IsDigit(current) ||
            char.GetUnicodeCategory(current) is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.Format;

        private static bool IsDigit(char current) => current >= '0' && current <= '9';

        private static bool IsLineEnd(char current) => current is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029';

        private static char At(string text, int index) => index < text.Length ? text[index] : '\0';
    }
}
