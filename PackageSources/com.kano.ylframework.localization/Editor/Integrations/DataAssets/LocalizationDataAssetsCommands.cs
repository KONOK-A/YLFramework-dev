using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.DataAssets;
using YLFramework.Editor.DataAssets;

namespace YLFramework.Editor.Localization.DataAssets
{
    /// <summary>安装 DataAssets 后，在编辑器中按配置根校验业务行和本地化引用。无需安装 Excel。</summary>
    public static class LocalizationDataAssetsCommands
    {
        /// <summary>检查根结构、行归属和直接序列化的官方表项引用，不修改或保存资产。</summary>
        /// <param name="root">待检查的 DataAssets 配置根。对象缺失时也返回诊断。</param>
        /// <returns>包含配置根、行或字段上下文的问题列表。未发现问题时为空。</returns>
        public static IReadOnlyList<string> Validate(ScriptableObjectConfigs root)
        {
            var errors = new List<string>();
            if (!root)
            {
                errors.Add("请选择 YL Data Assets 配置根。");
                return errors;
            }
            foreach (var diagnostic in ScriptableObjectConfigsController.Validate(root))
            {
                var location = diagnostic.Row < 0 ? root.name : $"{root.name} 的第 {diagnostic.Row + 1} 行";
                errors.Add($"{location}：{diagnostic.Message}");
            }
            if (root.configs == null)
            {
                return errors;
            }
            foreach (var row in root.configs)
            {
                if (!row)
                {
                    continue;
                }
                if (!ScriptableObjectConfigsController.IsOwned(root, row))
                {
                    errors.Add($"{root.name} 中 ID 为 {row.id} 的条目不归当前配置根所有。");
                }
                foreach (var error in LocalizationReferenceAuthoring.ValidateObject(row))
                {
                    errors.Add($"{root.name} 中 ID 为 {row.id} 的条目有问题。{error}");
                }
            }
            return errors;
        }

        private const string ValidateMenu = "Assets/YLFramework/本地化/校验数据引用";

        [MenuItem(ValidateMenu, false, 2116)]
        private static void ValidateSelected()
        {
            var root = Selection.activeObject as ScriptableObjectConfigs;
            var errors = Validate(root);
            if (errors.Count == 0)
            {
                Debug.Log("本地化引用校验通过：" + root.name, root);
            }
            else
            {
                foreach (var error in errors)
                {
                    Debug.LogError(error, root);
                }
            }
        }

        [MenuItem(ValidateMenu, true)]
        private static bool CanValidateSelected() => Selection.activeObject is ScriptableObjectConfigs;
    }
}
