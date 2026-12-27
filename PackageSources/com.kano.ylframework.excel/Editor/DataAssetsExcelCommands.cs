using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.DataAssets;
using YLFramework.Editor.DataAssets;

namespace YLFramework.Integrations.Excel.Editor
{
    // 只有安装对应选装包时才需要额外的引用检查。根、文件和提交始终由工作簿入口持有。
    internal interface IDataAssetWorkbookReferences
    {
        bool HasReferences(Type type);
        void Normalize(ScriptableObjectData copy);
        void Validate(ScriptableObjectData copy);
    }

    /// <summary>为 DataAssets 工作簿提供统一入口，选装适配只处理引用字段。</summary>
    public static class DataAssetsExcelCommands
    {
        internal static IDataAssetWorkbookReferences References
        {
            get; set;
        }

        /// <summary>校验 DataAssets 根及其绑定类型，为本根拥有的定义资产创建导入预览。</summary>
        /// <param name="root">已保存的 YL DataAssets 主资产根。</param>
        /// <param name="path">待读取的 .xlsx 工作簿路径。</param>
        /// <returns>包含诊断的一次性计划；根校验失败也以计划错误返回，不立即写入资产。</returns>
        /// <remarks>预览不写入根，调用方须提交、取消或释放计划。确认后删除工作簿缺少的旧条目，新条目写入根 GUID 目录，应用后清除根的查询缓存。</remarks>
        public static ExcelImportPlan PreviewImport(ScriptableObjectConfigs root, string path)
        {
            ExcelImportPlan plan = null;
            try
            {
                var type = RequireValidRoot(root);
                var references = References;
                var staged = new List<ScriptableObjectData>();
                plan = ExcelAuthoring.PreviewScriptableObjects(path, root.configs, root,
                    ScriptableObjectConfigsController.GetDataPath(root), null, row => row.parent = root, type, row =>
                    {
                        // 只检查转换后的暂存值，允许工作簿修复源条目中已失效的引用。
                        if (references != null && references.HasReferences(row.GetType()))
                        {
                            references.Normalize(row);
                            staged.Add(row);
                        }
                    });
                plan.PreviewNameField = nameof(ScriptableObjectData.configName);
                if (plan.CanCommit && staged.Count > 0)
                {
                    plan.AddValidation(() =>
                    {
                        foreach (var row in staged)
                        {
                            references.Validate(row);
                        }
                    });
                }
                plan.InvalidateAfterApply(root.ClearCache);
                return plan;
            }
            catch (Exception error)
            {
                plan ??= new ExcelImportPlan();
                plan.Error(error.Message);
                return plan;
            }
        }

        /// <summary>按根绑定的数据类型导出全部定义，成功后按根 GUID 记住工作簿路径。</summary>
        /// <param name="root">绑定类型和条目所有权均有效的已保存 DataAssets 主资产根。</param>
        /// <param name="path">父目录已存在的 .xlsx 输出路径，将替换整个工作簿。</param>
        /// <remarks>最近路径保存在编辑器偏好中，不序列化进运行时配置资产。</remarks>
        /// <exception cref="InvalidOperationException">根无效、类型绑定失效、条目校验不通过或条目归属不符。</exception>
        /// <exception cref="FormatException">输出扩展名不符或引用无法按要求导出。</exception>
        /// <exception cref="System.IO.DirectoryNotFoundException">输出目录不存在。</exception>
        public static void Export(ScriptableObjectConfigs root, string path) =>
            ExportWorkbook(root, new ExcelOutput(path));

        internal static void ExportWorkbook(ScriptableObjectConfigs root, ExcelOutput output)
        {
            var type = RequireValidRoot(root);
            var references = References;
            var copies = new List<ScriptableObjectData>();
            try
            {
                ExcelAuthoring.ExportScriptableObjects(root.configs.Select(Prepare), output, dataType: type);
                DataAssetsWorkbookMemory.Remember(root, output.Path);
            }
            finally
            {
                foreach (var copy in copies)
                {
                    if (copy)
                    {
                        UnityEngine.Object.DestroyImmediate(copy);
                    }
                }
            }

            ScriptableObjectData Prepare(ScriptableObjectData row)
            {
                if (references == null || !references.HasReferences(row.GetType()))
                {
                    return row;
                }

                // 引用规范化可能改写字段，只在副本上执行，避免导出改变原始配置。
                var copy = UnityEngine.Object.Instantiate(row);
                copies.Add(copy);
                copy.hideFlags = HideFlags.HideAndDontSave;
                references.Normalize(copy);
                return copy;
            }
        }

        internal static bool IsSavedRoot(ScriptableObjectConfigs root) =>
            root && AssetDatabase.IsMainAsset(root) &&
            AssetDatabase.GetAssetPath(root).StartsWith("Assets/", StringComparison.Ordinal);

        // 验证已保存的根、可用绑定类型及现有条目所有权，返回实际导出或导入基类型。
        private static Type RequireValidRoot(ScriptableObjectConfigs root)
        {
            if (!IsSavedRoot(root))
            {
                throw new InvalidOperationException("请选择已保存到 Assets/ 下的 YL 通用数据配置根。");
            }

            var type = root.GetDataType();
            if (type != typeof(ScriptableObjectData) && !TypeCache.GetTypesDerivedFrom<ScriptableObjectData>().Contains(type))
            {
                throw new InvalidOperationException("在 TypeCache 中找不到绑定的数据类型：" + type.FullName);
            }

            var diagnostics = ScriptableObjectConfigsController.Validate(root);
            if (diagnostics.Count != 0)
            {
                throw new InvalidOperationException(string.Join("\n",
                    diagnostics.Select(d => d.Row >= 0 ? $"第 {d.Row + 1} 行：{d.Message}" : d.Message)));
            }

            foreach (var item in root.configs)
            {
                if (!ScriptableObjectConfigsController.IsOwned(root, item))
                {
                    throw new InvalidOperationException("条目不归当前配置根所有：" + AssetDatabase.GetAssetPath(item));
                }
            }

            return type;
        }
    }
}
