using System;

namespace YLFramework.Excel
{
    /// <summary>让 Excel 作者工具在导入和导出时跳过此字段。</summary>
    /// <remarks>不改变 Unity 或 JSON 序列化器对该字段的处理。</remarks>
    public class ExcelIgnore : Attribute
    {
    }
}
