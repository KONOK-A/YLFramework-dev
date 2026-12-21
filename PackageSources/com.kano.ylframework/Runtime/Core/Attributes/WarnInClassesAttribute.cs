using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;


namespace YLFramework.Core.RoslynAnalyzers
{


    /// <summary>指定类型、其派生类或接口实现直接调用被标记方法时，YL0003 默认发出警告。</summary>
    /// <remarks>支持开放泛型类型族和精确闭合泛型。多条标记的原因合并为同一调用点的一条诊断。
    /// 只检查调用所在类型，普通嵌套类不自动沿用外层类的身份。null 类型或名单不匹配。
    /// 分析器从特性实参读取类型与原因，标记本身不执行运行时检查。</remarks>
    [AttributeUsage(AttributeTargets.All, AllowMultiple = true)]
    public class WarnInClassesAttribute : Attribute
    {

        /// <summary>为一个调用方类型层级声明方法调用警告。</summary>
        /// <param name="type">要匹配的类型、基类或接口，可使用开放泛型类型；null 不匹配。</param>
        /// <param name="message">该类型层级命中时，YL0003 附加到诊断的原因。</param>
        public WarnInClassesAttribute(Type type, string message)
        {
        }

        /// <summary>为多个调用方类型层级声明同一项方法调用警告。</summary>
        /// <param name="type">要匹配的类型层级名单；null 名单和 null 项不匹配。</param>
        /// <param name="message">任一类型层级命中时，YL0003 附加到诊断的原因。</param>
        public WarnInClassesAttribute(Type[] type, string message)
        {
        }

    }
}
