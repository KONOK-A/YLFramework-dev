using System;
using System.Reflection;

namespace YLFramework.Excel
{
    /// <summary>让字段通过自定义特性接管 Excel 单元格的导入、赋值和导出。</summary>
    /// <remarks>作者工具导入时先调用 Import，再把结果交给 SetValue。导出时只调用 Export。转换器应只处理当前行，工作簿读写和资产提交由工具负责。</remarks>
    public abstract class CustomExcelFieldImportAndExport : Attribute
    {
        /// <summary>将输入单元值转换为领域字段所需的数据。</summary>
        /// <param name="scriptableObject">所属行数据；资产预览导入时为作者工具准备的暂存副本。</param>
        /// <param name="value">工作簿读取后传入的原始单元格值。</param>
        /// <param name="type">表头声明的字段种类，由转换器解释。</param>
        /// <returns>交给 SetValue 的转换结果，不要求与单元格值同类型。</returns>
        public abstract object Import(object scriptableObject, object value, ExcelFieldsType type);

        /// <summary>将领域字段转换为作者工具可写入的值。</summary>
        /// <param name="scriptableObject">被导出的所属行数据，不转移其所有权。</param>
        /// <param name="value">从目标字段读取的当前值。</param>
        /// <param name="type">作者工具根据字段类型确定的种类。</param>
        /// <returns>用于写入单元格的值；例如把领域引用列表转换为 ID JSON 文本。</returns>
        public abstract object Export(object scriptableObject, object value, ExcelFieldsType type);

        /// <summary>将 Import 的结果写入目标行，必要时由实现解析领域引用。</summary>
        /// <param name="scriptableObject">接收赋值的行对象，预览时可能是暂存副本。</param>
        /// <param name="fieldInfo">待写入的字段，工具不会在回调后再次自动赋值。</param>
        /// <param name="value">本字段的 Import 返回值。</param>
        public abstract void SetValue(object scriptableObject, FieldInfo fieldInfo, object value);
    }
}
