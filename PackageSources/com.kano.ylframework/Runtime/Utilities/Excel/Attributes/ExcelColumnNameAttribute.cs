using System;

namespace YLFramework.Excel
{
    /// <summary>为字段指定稳定的工作簿列名，独立于 C# 字段名和 Unity 序列化别名。</summary>
    [AttributeUsage(AttributeTargets.Field, AllowMultiple = false, Inherited = true)]
    public sealed class ExcelColumnNameAttribute : Attribute
    {
        /// <summary>构造时指定的列名，作者工具按大小写精确匹配。</summary>
        public string Name
        {
            get;
        }

        /// <summary>指定导入和导出共用的列名。</summary>
        /// <param name="name">要保留的列名，构造时不裁剪首尾空白。</param>
        /// <exception cref="ArgumentException">列名为 null、空串或纯空白。</exception>
        public ExcelColumnNameAttribute(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("An Excel column name must not be empty.", nameof(name));
            }
            Name = name;
        }
    }
}
