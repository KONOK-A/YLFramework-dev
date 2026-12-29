using System.Collections.Generic;
using UnityEngine;
using YLFramework.UI;

namespace YLFramework.Editor.Core
{
    public static partial class UIPanelAssetValidator
    {
        private static void CheckControls(GameObject target, List<string> issues)
        {
            foreach (var list in target.GetComponentsInChildren<UIList>(true))
            {
                var error = list.GetConfigurationError();
                if (error != null)
                {
                    AddIssue(issues, list.gameObject, nameof(UIList), error);
                }
            }

            foreach (var dialog in target.GetComponentsInChildren<DialogPanel>(true))
            {
                var error = dialog.GetConfigurationError();
                if (error != null)
                {
                    AddIssue(issues, dialog.gameObject, nameof(DialogPanel), error);
                }
            }
        }

        private static void ValidateControlAssets(List<string> issues)
        {
            var dialog = Required(UIWindowTemplates.ControlsRoot + "Dialog.prefab");
            var list = Required(UIWindowTemplates.ControlsRoot + "UIList.prefab");
            var item = Required(UIWindowTemplates.ControlsRoot + "UIListItem.prefab");
            if (!dialog.GetComponent<DialogPanel>())
            {
                AddIssue(issues, dialog, nameof(DialogPanel), "根节点缺少对话框组件。");
            }
            if (!list.TryGetComponent<UIList>(out var control) || control.itemPrefab != item.transform)
            {
                AddIssue(issues, list, "UIList.itemPrefab", "随包列表应引用随包条目的根 RectTransform。");
            }
            CollectIssues(dialog, issues);
            CollectIssues(list, issues);
            CollectIssues(item, issues);
        }
    }
}
