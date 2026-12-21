using System;

namespace YLFramework.Core.RoslynAnalyzers
{

    /// <summary>要求后续重写在方法体中直接调用对应的基类实现。YL0001 默认对缺失调用发出警告。</summary>
    /// <remarks>分析器沿重写链检查。调用同名重载、仅引用方法组或在 Lambda 和局部函数中调用均不满足要求。
    /// 只检查是否存在调用，不验证每条执行路径，也不会在运行时补调。抽象层级冲突时须调整标记或重写结构。</remarks>
    public class MustCallBaseAttribute : Attribute
    {

        /// <summary>声明后续覆写须直接调用被覆写的基类方法。</summary>
        public MustCallBaseAttribute()
        {
        }

        /// <summary>声明带诊断原因的基类调用契约。</summary>
        /// <param name="message">YL0001 从 Attribute 元数据读取并附加到诊断的说明。</param>
        public MustCallBaseAttribute(string message)
        {
        }

    }

}
