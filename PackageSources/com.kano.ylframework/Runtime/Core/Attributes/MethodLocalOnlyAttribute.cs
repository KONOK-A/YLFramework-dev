using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;


namespace YLFramework.Core.RoslynAnalyzers
{
    /// <summary>标记只在方法内借用的类型。YL0005 默认对通过显式字段或属性保存该类型的行为发出警告。</summary>
    /// <remarks>检查数组、已知容器和自定义泛型的实际实例存储。仅出现在签名、委托、事件或无实例存储的类型参数中不算持有。
    /// 分析器不追踪局部变量、参数或返回值的后续去向。仅特定的 Core 参数池和在途请求成员有豁免。
    /// 借用期限和回收由实际实现及调用方负责。</remarks>
    public class MethodLocalOnlyAttribute : Attribute
    {

        /// <summary>声明类型仅供方法借用窗口使用，不在构造时执行持有检查。</summary>
        public MethodLocalOnlyAttribute()
        {
        }

        /// <summary>声明附带说明文本的借用标记。</summary>
        /// <param name="message">写入 Attribute 元数据的说明；当前 YL0005 诊断不读取此文本。</param>
        public MethodLocalOnlyAttribute(string message)
        {
        }

    }
}
