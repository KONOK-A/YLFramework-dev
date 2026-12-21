using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;


namespace YLFramework.Core.RoslynAnalyzers
{

    /// <summary>要求使用工厂创建实例。YL0004 默认对类型外部的 new、目标类型 new() 和可确定类约束的 new T() 发出警告。</summary>
    /// <remarks>类型自身及其词法嵌套实现可构造自身。仅继承该类型或位于同一程序集不会获得豁免。
    /// 分析器不追踪反射、Activator 或无约束泛型工厂，标记不改变运行时访问权限。</remarks>
    public class DisableNewAttribute : Attribute
    {

        /// <summary>声明类型须通过正式工厂创建；构造器不改变类型的可访问性。</summary>
        public DisableNewAttribute()
        {
        }

        /// <summary>声明带诊断原因的工厂创建约束。</summary>
        /// <param name="message">YL0004 从 Attribute 元数据读取并附加到诊断的说明。</param>
        public DisableNewAttribute(string message)
        {
        }

    }
}
