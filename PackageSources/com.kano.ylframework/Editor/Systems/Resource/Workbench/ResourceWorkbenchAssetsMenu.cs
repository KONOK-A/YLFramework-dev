using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Resource
{
    /// <summary>从 Project 选区定位官方登记或打开添加表单。</summary>
    public static class ResourceWorkbenchAssetsMenu
    {
        private const string MenuPath = "Assets/YLFramework/在资源工作台中定位";
        private const string AddMenuPath = "Assets/YLFramework/添加到资源工作台…";

        /// <summary>按 Project 当前选区打开资源工作台，定位设置、分组或单个主资产所对应的登记。</summary>
        /// <remarks>继承条目定位到来源登记。由代码调用且选区无法定位时，仍会打开工作台，不会自动添加条目。</remarks>
        [MenuItem(MenuPath, false, 2090)]
        public static void OpenWorkbench()
        {
            var selection = Selection.activeObject;
            if (selection is AddressableAssetSettings || selection is AddressableAssetGroup)
            {
                ResourceWorkbenchWindow.OpenForSelection(selection);
                return;
            }

            if (Selection.objects.Length == 1 && TryFindEntry(selection, out var settings, out var entry))
            {
                ResourceWorkbenchWindow.OpenForProjectEntry(settings, entry);
                return;
            }

            ResourceWorkbenchWindow.OpenWorkbench();
        }

        [MenuItem(MenuPath, true)]
        private static bool ValidateWorkbench()
        {
            var selection = Selection.activeObject;
            return Selection.objects.Length == 1 && (selection is AddressableAssetSettings ||
                selection is AddressableAssetGroup || TryFindEntry(selection, out _, out _));
        }

        [MenuItem(AddMenuPath, false, 2091)]
        internal static void AddSelectedAssets() => ResourceWorkbenchWindow.AddProjectSelection(Selection.objects);

        [MenuItem(AddMenuPath, true)]
        internal static bool CanAddSelectedAssets() => !EditorApplication.isPlayingOrWillChangePlaymode &&
            !EditorApplication.isCompiling && !EditorApplication.isUpdating && !BuildPipeline.isBuildingPlayer &&
            Selection.objects.Any(asset => ResourceEntryEdits.TryGetRegistrationSource(asset, out _, out _, out var main) || main);

        private static bool TryFindEntry(Object asset, out AddressableAssetSettings settings, out AddressableAssetEntry entry)
        {
            settings = null;
            entry = null;
            if (!asset || !AssetDatabase.IsMainAsset(asset))
            {
                return false;
            }

            string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset), AssetPathToGUIDOptions.OnlyExistingAssets);
            if (!string.IsNullOrEmpty(guid))
            {
                settings = ResourceWorkbenchWindow.GetProjectMenuSettings();
                if (settings)
                {
                    entry = ResourceAddressablesAuthoring.FindEntryByGuid(settings, guid);
                }
            }
            return entry != null;
        }
    }
}
