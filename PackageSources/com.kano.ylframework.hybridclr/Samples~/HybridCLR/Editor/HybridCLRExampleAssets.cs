using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.SceneManagement;
using UnityEngine;
using YLFramework.Integrations.HybridCLR.Editor;

namespace YLFramework.Samples.HybridCLR.Editor
{
    /// <summary>为 HybridCLR 示例创建构建配置、消息和带热更脚本的预制体，并将样例内容登记到 Addressables。</summary>
    public static class HybridCLRExampleAssets
    {
        /// <summary>在新目录下生成示例资产和 Windows 64 位构建配置，保留项目当前的 Player 后端和热更程序集名单。</summary>
        /// <param name="assetDirectory">Assets 下尚不存在的新目录，父目录须已导入，路径使用正斜杠。</param>
        /// <param name="persistentBaselineDirectory">写入构建配置的持久基线目录，后续构建时另行检查。</param>
        /// <param name="settings">已有的 Addressables 设置。方法会保存这份设置和样例分组。</param>
        /// <param name="codeGroup">同一设置下的可写代码分组。只记录到配置，待构建时登记代码产物。</param>
        /// <param name="sampleGroup">接收消息和预制体条目的可写分组，须属于同一份设置。</param>
        /// <returns>已保存的配置，包含供宿主启动时使用的项目标识和兼容标识。</returns>
        /// <remarks>先导入并编译样例的 Entry 程序集。Undo 只记录设置和样例分组，失败时可能已有文件写入。</remarks>
        /// <exception cref="ArgumentException">目录格式或分组归属不符合要求，或目标已存在。</exception>
        /// <exception cref="DirectoryNotFoundException">上级目录不是有效的项目文件夹。</exception>
        /// <exception cref="InvalidOperationException">编辑器正在运行、编译或导入，或找不到唯一的样例入口程序集。</exception>
        /// <exception cref="IOException">写入示例资源或保存预制体失败。</exception>
        public static HybridCLRBuildProfile Create(string assetDirectory, string persistentBaselineDirectory,
            AddressableAssetSettings settings, AddressableAssetGroup codeGroup, AddressableAssetGroup sampleGroup)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                throw new InvalidOperationException("请等待 Editor 空闲后再创建示例资产。");
            }
            if (!settings || !codeGroup || !sampleGroup || codeGroup.Settings != settings || sampleGroup.Settings != settings ||
                codeGroup.ReadOnly || sampleGroup.ReadOnly)
            {
                throw new ArgumentException("请选择同一 Addressables 设置下现有的可写代码分组和示例分组。");
            }

            if (string.IsNullOrEmpty(assetDirectory) || !assetDirectory.StartsWith("Assets/", StringComparison.Ordinal) ||
                assetDirectory.Contains('\\') || assetDirectory.Contains("..") || Directory.Exists(assetDirectory) || File.Exists(assetDirectory))
            {
                throw new ArgumentException("请明确指定 Assets/ 下的新目录。", nameof(assetDirectory));
            }

            var parent = Path.GetDirectoryName(assetDirectory).Replace('\\', '/');
            if (!AssetDatabase.IsValidFolder(parent))
            {
                throw new DirectoryNotFoundException(parent);
            }

            AssetDatabase.CreateFolder(parent, Path.GetFileName(assetDirectory));
            AssetDatabase.CreateFolder(assetDirectory, "Generated");
            AssetDatabase.CreateFolder(assetDirectory + "/Generated", "hybridclr");
            AssetDatabase.CreateFolder(assetDirectory, "Data");
            var textPath = assetDirectory + "/Data/message.json";
            File.WriteAllText(textPath, "[{\"Id\":1,\"Text\":\"YL Resource configuration\"}]");
            AssetDatabase.ImportAsset(textPath, ImportAssetOptions.ForceSynchronousImport);
            // 用临时预览场景构造预制体。生成结束后销毁中间对象，避免将热更组件留在用户编辑的场景里。
            var preview = EditorSceneManager.NewPreviewScene();
            GameObject source = null;
            var prefabPath = assetDirectory + "/Data/HotView.prefab";
            try
            {
                source = new GameObject("HotView") { hideFlags = HideFlags.HideAndDontSave };
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(source, preview);
                source.hideFlags = HideFlags.None;
                var entry = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "YLFramework.HybridCLR.Sample.Entry");
                source.AddComponent(entry.GetType("YLFramework.Samples.HybridCLR.HotUpdate.ExampleBehaviour", true));
                if (!PrefabUtility.SaveAsPrefabAsset(source, prefabPath))
                {
                    throw new IOException("无法保存示例的热更新脚本 Prefab。");
                }
            }
            finally
            {
                if (source)
                {
                    UnityEngine.Object.DestroyImmediate(source);
                }

                EditorSceneManager.ClosePreviewScene(preview);
            }
            var profile = UnityEngine.ScriptableObject.CreateInstance<HybridCLRBuildProfile>();
            profile.schemaVersion = 2;
            profile.addressableSettings = settings;
            profile.codeGroup = codeGroup;
            profile.projectId = "hybridclr-example-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            profile.target = BuildTarget.StandaloneWindows64;
            profile.appContentCompatibilityId = "hybridclr-aa-base-v2";
            profile.development = EditorUserBuildSettings.development;
            profile.generatedAssetDirectory = assetDirectory + "/Generated";
            profile.baselineDirectory = persistentBaselineDirectory;
            AssetDatabase.CreateAsset(profile, assetDirectory + "/Profile.asset");
            Undo.RecordObjects(new UnityEngine.Object[] { settings, sampleGroup }, "登记 HybridCLR 示例条目");
            settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(textPath), sampleGroup).SetAddress(profile.projectId + "/sample/message.json");
            settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(prefabPath), sampleGroup).SetAddress(profile.projectId + "/sample/hot-view");
            AssetDatabase.SaveAssetIfDirty(sampleGroup);
            AssetDatabase.SaveAssetIfDirty(settings);
            AssetDatabase.SaveAssetIfDirty(profile);
            return profile;
        }
    }
}
