namespace YLFramework.Excel
{
    /// <summary>表示工作表第二行声明的列类型，供 Excel 作者工具和自定义字段转换器解释单元格。</summary>
    public enum ExcelFieldsType
    {
        /// <summary>未指定类型，不能用作有效列类型。</summary>
        None,
        /// <summary>整数列，支持有符号或无符号的 32 位及更小整数，赋值时受目标类型范围限制。</summary>
        Int,
        /// <summary>有限单精度浮点数。</summary>
        Float,
        /// <summary>有限双精度浮点数。</summary>
        Double,
        /// <summary>按字符串读取的文本。</summary>
        String,
        /// <summary>布尔值，空单元格按 false 解析。</summary>
        Bool,
        /// <summary>有符号或无符号 64 位整数，导出为文本以保留精度。</summary>
        Long,
        /// <summary>用 JSON 文本保存的结构化字段。</summary>
        Json,
        /// <summary>按资产 GUID 和可选的本地文件标识保存的 Unity 对象引用。</summary>
        ObjectReference,
        /// <summary>用枚举文本表示的值。</summary>
        Enum
    }
}
