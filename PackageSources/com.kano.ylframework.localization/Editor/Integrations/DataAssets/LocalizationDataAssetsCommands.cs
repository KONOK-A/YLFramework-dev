using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using YLFramework.DataAssets;
using YLFramework.Editor.DataAssets;

namespace YLFramework.Editor.Localization.DataAssets
{
    /// <summary>只检查所选业务根的官方引用，不改变 DataAssets 的运行时依赖。</summary>
    public static class LocalizationDataAssetsCommands
    {
        /// <summary>返回含根/行/字段上下文的只读诊断；不修改或保存资产。</summary>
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
                var location = diagnostic.Row < 0 ? root.name : $"{root.name} 的第 {diagnostic.Row} 行";
                errors.Add($"{location}：{diagnostic.Message}");
            }
            if (root.configs == null)
                return errors;
            foreach (var row in root.configs)
            {
                if (!row)
                    continue;
                if (!ScriptableObjectConfigsController.IsOwned(root, row))
                    errors.Add($"{root.name} 中 ID 为 {row.id} 的条目不归当前配置根所有。");
                foreach (var error in LocalizationReferenceAuthoring.ValidateObject(row))
                    errors.Add($"{root.name} 中 ID 为 {row.id} 的条目有问题。{error}");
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
                Debug.Log("本地化引用校验通过：" + root.name, root);
            else
                foreach (var error in errors)
                    Debug.LogError(error, root);
        }

        [MenuItem(ValidateMenu, true)]
        private static bool CanValidateSelected() => Selection.activeObject is ScriptableObjectConfigs;
    }
}
