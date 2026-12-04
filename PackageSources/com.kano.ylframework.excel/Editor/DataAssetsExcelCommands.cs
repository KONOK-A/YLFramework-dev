using System;
using System.Linq;
using UnityEditor;
using YLFramework.DataAssets;
using YLFramework.Editor.DataAssets;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>只在可选Excel程序集依赖普通DataAssets作者工具，不建立反向依赖。</summary>
    public static class DataAssetsExcelCommands
    {
        /// <summary>校验 DataAssets 根及其绑定类型，为本根拥有的定义资产创建导入预览。</summary>
        /// <param name="root">已保存的 YL DataAssets 主资产根。</param>
        /// <param name="path">待读取的 .xlsx 工作簿路径。</param>
        /// <returns>包含诊断的一次性计划；根校验失败也以计划错误返回，不立即写入资产。</returns>
        public static ExcelImportPlan PreviewImport(ScriptableObjectConfigs root, string path)
        {
            try
            {
                var type = RequireValidRoot(root);
                return ExcelAuthoring.PreviewScriptableObjects(path, root.configs, root,
                    ScriptableObjectConfigsController.GetDataPath(root), initialize: item => item.parent = root, dataType: type);
            }
            catch (Exception e)
            {
                var plan = new ExcelImportPlan();
                plan.Error(e.Message);
                return plan;
            }
        }

        /// <summary>按根绑定的数据类型导出全部定义，成功后按根 GUID 记住工作簿路径。</summary>
        /// <param name="root">绑定类型和条目所有权均有效的已保存 DataAssets 主资产根。</param>
        /// <param name="path">父目录已存在的 .xlsx 输出路径，将替换整个工作簿。</param>
        /// <remarks>最近路径保存在编辑器偏好中，不序列化进运行时配置资产。</remarks>
        public static void Export(ScriptableObjectConfigs root, string path)
        {
            var type = RequireValidRoot(root);
            ExcelAuthoring.ScriptableObjectToExcel(root.configs, path, dataType: type);
            DataAssetsWorkbookMemory.Remember(root, path);
        }

        internal static bool IsSavedRoot(ScriptableObjectConfigs root) =>
            root && AssetDatabase.IsMainAsset(root) &&
            AssetDatabase.GetAssetPath(root).StartsWith("Assets/", StringComparison.Ordinal);

        // 验证已保存的根、可用绑定类型及现有条目所有权，返回实际导出或导入基类型。
        private static Type RequireValidRoot(ScriptableObjectConfigs root)
        {
            if (!IsSavedRoot(root))
            {
                throw new InvalidOperationException("Select a saved YL DataAssets root under Assets/.");
            }

            var type = root.GetDataType();
            if (type != typeof(ScriptableObjectData) && !TypeCache.GetTypesDerivedFrom<ScriptableObjectData>().Contains(type))
            {
                throw new InvalidOperationException("Bound data type is unavailable in TypeCache: " + type.FullName);
            }

            var diagnostics = ScriptableObjectConfigsController.Validate(root);
            if (diagnostics.Count != 0)
            {
                throw new InvalidOperationException(string.Join("\n", diagnostics.Select(d => "Row " + d.Row + ": " + d.Message)));
            }

            foreach (var item in root.configs)
            {
                if (!ScriptableObjectConfigsController.IsOwned(root, item))
                {
                    throw new InvalidOperationException("Entry is not owned by this root: " + AssetDatabase.GetAssetPath(item));
                }
            }

            return type;
        }
    }
}
