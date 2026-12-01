using UnityEditor;
using UnityEditor.AddressableAssets.Settings;

namespace YLFramework.Editor.Resource
{
    /// <summary>在工作台中定位选中的官方资源设置或分组。</summary>
    public static class ResourceWorkbenchAssetsMenu
    {
        private const string MenuPath = "Assets/YLFramework/在资源工作台中定位";

        [MenuItem(MenuPath)]
        public static void OpenWorkbench()
        {
            var selection = Selection.activeObject;
            if (selection is AddressableAssetSettings || selection is AddressableAssetGroup)
            {
                ResourceWorkbenchWindow.OpenForSelection(selection);
                return;
            }

            ResourceWorkbenchWindow.OpenWorkbench();
        }

        [MenuItem(MenuPath, true)]
        private static bool ValidateWorkbench() => Selection.objects.Length == 1 &&
            (Selection.activeObject is AddressableAssetSettings || Selection.activeObject is AddressableAssetGroup);
    }
}
