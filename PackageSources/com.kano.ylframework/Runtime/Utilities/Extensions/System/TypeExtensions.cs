using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;


namespace YLFramework.Extensions
{
    /// <summary>
    /// 将类型与其泛型参数整理为委托风格的可读名称，不用于解析或还原类型。
    /// </summary>
    public static class TypeExtensions
    {
        /// <summary>按类型名和泛型实参生成带括号的显示名称，支持开放或部分构造的泛型。</summary>
        /// <param name="type">待显示的类型，可以是泛型形参。</param>
        /// <param name="fullName">默认优先使用类型定义的 FullName，取不到或传 false 时使用 Name。</param>
        /// <returns>去除泛型元数的名称，括号内按顺序列出实参的 Name，非泛型保留空括号。</returns>
        /// <exception cref="ArgumentNullException">输入类型为 null。</exception>
        public static string GetDelegateDisplayName(this Type type, bool fullName = true)
        {

            if (type == null)
            {
                throw new ArgumentNullException(nameof(type));
            }

            Type definition = type.IsGenericType ? type.GetGenericTypeDefinition() : type;
            string name = fullName ? definition.FullName ?? definition.Name : definition.Name;
            // 只移除每一段的泛型元数，保留嵌套类型名称；构造类型不展示程序集限定参数文本。
            var display = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                if (name[i] == '`')
                {
                    while (i + 1 < name.Length && char.IsDigit(name[i + 1]))
                    {
                        i++;
                    }
                }
                else
                {
                    display.Append(name[i]);
                }
            }
            name = display.ToString();
            Type[] args = type.IsGenericType ? type.GetGenericArguments() : Type.EmptyTypes;
            if (args.Length > 0)
            {
                StringBuilder builder = new StringBuilder();
                builder.Append(name);
                builder.Append("(");

                for (int i = 0; i < args.Length; i++)
                {
                    Type t = args[i];
                    builder.Append(t.Name);
                    if (i == args.Length - 1)
                    {
                        builder.Append(")");
                    }
                    else
                    {
                        builder.Append(",");
                    }
                }

                name = builder.ToString();
            }
            else
            {
                name = string.Format("{0}()", name);
            }

            return name;
        }



    }

}
