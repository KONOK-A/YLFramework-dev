using UnityEngine.Localization;
using YLFramework.DataAssets;

namespace YLFramework.Localization.Samples.Data
{
    /// <summary>在业务行中引用官方本地化表项。业务行 ID 与表项 Key ID 独立，工作簿只编辑引用。</summary>
    public sealed class LocalizedItemData : ScriptableObjectData
    {
        /// <summary>必填的物品名称引用。导入时须能定位到字符串表中的有效表项。</summary>
        [LocalizedExcelReference] public LocalizedString title = new LocalizedString();
        /// <summary>可选的图标引用，工作簿中允许空单元格或 JSON null。</summary>
        [LocalizedExcelReference(AllowEmpty = true)] public LocalizedSprite picture = new LocalizedSprite();
    }
}
