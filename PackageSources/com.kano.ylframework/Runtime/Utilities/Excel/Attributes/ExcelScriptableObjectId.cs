using System;

namespace YLFramework.Excel
{
    /// <summary>指定 Excel 作者工具匹配数据行时优先使用的标识字段。</summary>
    /// <remarks>可用于普通行和 ScriptableObject。一个行类型只能显式指定一个标识字段，值由业务提供，标记本身不生成标识。</remarks>
    public class ExcelScriptableObjectId : Attribute
    {
    }
}
