using System;
using UnityEditor;
using YLFramework.DataAssets;
using YLFramework.Integrations.Excel.Editor;

namespace YLFramework.Editor.Localization.Excel
{
    /// <summary>在已有 DataAssets 工作簿流程中处理官方本地化引用，不持有配置根或导入计划。</summary>
    [InitializeOnLoad]
    internal sealed class LocalizationExcelCommands : IDataAssetWorkbookReferences
    {
        static LocalizationExcelCommands()
        {
            DataAssetsExcelCommands.References = new LocalizationExcelCommands();
        }

        public bool HasReferences(Type type) => LocalizationReferenceAuthoring.HasReferences(type);

        public void Normalize(ScriptableObjectData copy) => LocalizationReferenceAuthoring.NormalizeObject(copy);

        public void Validate(ScriptableObjectData copy)
        {
            var errors = LocalizationReferenceAuthoring.ValidateObject(copy);
            if (errors.Count != 0)
            {
                throw new InvalidOperationException(string.Join("\n", errors));
            }
        }
    }
}
