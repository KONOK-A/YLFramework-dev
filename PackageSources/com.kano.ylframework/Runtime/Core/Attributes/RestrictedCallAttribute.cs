using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;


namespace YLFramework.Core.RoslynAnalyzers
{

    /// <summary>限定可以直接调用被标记方法的调用者。YL0002 默认对名单以外的直接调用发出警告。</summary>
    /// <remarks>可写方法名、Type.Method 或 Namespace.Outer.Type.Method，按声明类型和名称精确匹配。
    /// Lambda 和局部函数不能借用外层方法身份。标记沿重写链生效，不合并接口声明。
    /// 分析器读取特性实参，构造函数不保存名单，也不执行运行时检查。</remarks>
    public class RestrictedCallAttribute : Attribute
    {

        /// <summary>
        /// 配置一个允许的直接调用方法；空值不表示任意调用者。
        /// </summary>
        /// <param name="callerMethod">允许的方法选择器；accessor 可使用 get_P/set_P 或限定的 Type.P，构造器可用 .ctor/.cctor。</param>
        public RestrictedCallAttribute(string callerMethod)
        {
        }

        /// <summary>
        /// 配置允许的直接调用方法集合；null/空项被忽略，没有有效项时不允许直接调用。
        /// </summary>
        /// <param name="callerMethods">允许的方法选择器，与单个选择器使用相同的名称规则。</param>
        public RestrictedCallAttribute(string[] callerMethods)
        {
        }
    }

}
