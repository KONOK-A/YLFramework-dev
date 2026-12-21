using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;


namespace YLFramework.Core.RoslynAnalyzers
{

    /// <summary>限制指定调用方修改受保护类型的实例字段、属性和索引器。YL0006 默认对写入发出警告。</summary>
    /// <remarks>写入包括赋值、自增减、解构、ref/out 及暴露可写引用。允许读取、只读引用以及受保护类型和派生类自身的修改。
    /// 沿结构体值链检查外层成员，修改引用对象内部状态不算改写外层引用。
    /// 不检查静态成员、后续引用别名的使用或任意被调用方的副作用，也不执行运行时拦截。</remarks>
    [AttributeUsage(AttributeTargets.Class, Inherited = true)]
    public class ProtectedHierarchyAttribute : Attribute
    {

        /// <summary>
        /// 禁止写入的调用方类型名单；YL0006 沿调用方的基类与接口层级匹配这些类型。
        /// </summary>
        /// <remarks>保留构造时传入的数组引用，不复制名单，也不在运行时拦截修改。</remarks>
        public Type[] ForbiddenModifiers
        {
            get;
        }

        /// <summary>保存作为禁止调用方层级起点的类型名单。</summary>
        /// <param name="forbiddenModifiers">禁止写入的类型、基类或接口；分析器忽略 null 名单和 null 项。</param>
        public ProtectedHierarchyAttribute(params Type[] forbiddenModifiers)
        {
            ForbiddenModifiers = forbiddenModifiers;
        }



    }

}
