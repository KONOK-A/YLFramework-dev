#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Build.DataBuilders;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.SceneManagement;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.Initialization;
using UnityEngine.U2D;

namespace YLFramework.Tests.Resource
{
    /// <summary>供独立测试宿主和资源用例共用。由测试入口按名称调用，不在这里声明测试用例。</summary>
    public static class ResourceAddressablesTestContent
    {
        public const string Root = "Assets/YLAddressablesOwnershipContent";

        public static void Build(bool includeImages = false)
        {
            BuildContent(includeImages, true);
        }

        internal static void BuildFastMode()
        {
            BuildContent(false, true, fastMode: true);
        }

        public static void BuildForConsumers()
        {
            BuildContent(false, false);
        }

        public static void BuildForGameplaySession()
        {
            BuildContent(false, false, stableLocalBundles: true);
        }

        internal static void UseStableLocalBundleNames(BundledAssetGroupSchema schema)
        {
            // 仅用于隔离宿主的本地全量发布。Player 每次写入新目录，内容仍按实际字节核验。
#if YL_ADDRESSABLES_5
            schema.UseDefaultSchemaSettings = false;
#endif
            schema.BundleNaming = BundledAssetGroupSchema.BundleNamingStyle.NoHash;
        }

        public static void BuildForSessions()
        {
            BuildContent(true, true, restoreSessionAnchor: true);
            var path = Path.Combine(Addressables.BuildPath, "settings.json");
            var runtime = JsonUtility.FromJson<ResourceManagerRuntimeData>(File.ReadAllText(path));
            if (runtime == null || !runtime.DisableCatalogUpdateOnStartup)
            {
                throw new InvalidDataException("The session fixture requires manual Catalog updates in " + path);
            }
        }

        private static void BuildContent(bool includeImages, bool includeAmbiguous,
            bool restoreSessionAnchor = false, bool fastMode = false, bool stableLocalBundles = false)
        {
            const string PreparationScene = "Assets/YLTestingProfile/Empty.unity";
            string project = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string owner = Path.Combine(project, ".yl-owner.json");
            if (!File.Exists(owner) || (string)JObject.Parse(File.ReadAllText(owner))["kind"] != "Host")
            {
                throw new InvalidOperationException("Addressables test content may only be built in a tool-owned host.");
            }
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                if (UnityEngine.SceneManagement.SceneManager.GetSceneAt(i).isDirty)
                {
                    throw new InvalidOperationException("Preserve the dirty owned-host scene rather than saving it implicitly.");
                }
            }
            var prepared = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(PreparationScene);
            var restorePreparation = (!includeAmbiguous || restoreSessionAnchor) &&
                prepared.IsValid() && prepared.isLoaded && prepared.rootCount == 0;
            if (AssetDatabase.IsValidFolder(Root))
            {
                if (!File.Exists(Root + "/.yl-owned"))
                {
                    throw new InvalidOperationException("Preserve the unknown fixture output.");
                }
                // 连续运行时上一轮的 Settings 和分组可能仍在导入队列中。先等隔离宿主导入完成再重建夹具。
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                if (!AssetDatabase.DeleteAsset(Root))
                {
                    throw new IOException("Could not retire the owned Addressables test fixture.");
                }
            }
            AssetDatabase.CreateFolder("Assets", "YLAddressablesOwnershipContent");
            File.WriteAllText(Root + "/.yl-owned", "YL.Resource.Addressables.NativeContent");
            var bootstrap = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            string bootstrapPath = Root + "/Bootstrap.unity";
            EditorSceneManager.SaveScene(bootstrap, bootstrapPath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(bootstrapPath, true) };
            var settings = AddressableAssetSettings.Create(Root, "Settings", true, true);
            settings.DisableCatalogUpdateOnStartup = true;
            settings.BuildAddressablesWithPlayerBuild = AddressableAssetSettings.PlayerBuildOption.DoNotBuildWithPlayer;
            // 这两个 SDK 属性只更新内存。后续创建、导入测试资产可能重载 Settings，先保存本夹具的设置。
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssetIfDirty(settings);
            if (!AssetDatabase.IsValidFolder("Assets/AddressableAssetsData"))
            {
                AssetDatabase.CreateFolder("Assets", "AddressableAssetsData");
            }
            AddressableAssetSettingsDefaultObject.Settings = settings;
            Add(settings, "Message", "ownership/message", "official addressables content");
            Add(settings, "BatchSecond", "ownership/batch-second", "second required entry");
            settings.AddLabel("ownership/batch-texts");
            foreach (var name in new[] { "Message", "BatchSecond" })
            {
                settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(Root + "/" + name + ".txt"))
                    .SetLabel("ownership/batch-texts", true);
            }
            if (includeAmbiguous)
            {
                Add(settings, "One", "ownership/ambiguous", "one");
                Add(settings, "Two", "ownership/ambiguous", "two");
                Add(settings, "Aliased", "ownership/aliased", "same entry uses both key roles");
                settings.FindAssetEntry(AssetDatabase.AssetPathToGUID(Root + "/Aliased.txt"))
                    .SetLabel("ownership/aliased", true, true);
            }
            var prefab = new GameObject("OwnershipPrefab");
            prefab.SetActive(false);
            prefab.AddComponent<YLFramework.Tests.InstanceLifecycleProbe>();
            var equipmentProbe = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType(
                    "YLFramework.Tests.Extensions.Domain.AddressablesEquipmentConsumerProbe", false))
                .SingleOrDefault(type => type != null);
            if (equipmentProbe != null)
            {
                prefab.AddComponent(equipmentProbe);
            }
            prefab.SetActive(true);
            string prefabPath = Root + "/Ownership.prefab";
            PrefabUtility.SaveAsPrefabAsset(prefab, prefabPath);
            UnityEngine.Object.DestroyImmediate(prefab);
            settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(prefabPath), settings.DefaultGroup)
                .SetAddress("ownership/prefab");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            string scenePath = Root + "/OwnedScene.unity";
            EditorSceneManager.SaveScene(scene, scenePath);
            EditorSceneManager.CloseScene(scene, true);
            settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(scenePath), settings.DefaultGroup)
                .SetAddress("ownership/scene");
            string audioPath = Root + "/Sample.wav";
            using (var file = File.Create(audioPath))
            using (var writer = new BinaryWriter(file))
            {
                const int Samples = 2205;
                writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + Samples * 2);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(22050);
                writer.Write(44100);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
                writer.Write(Samples * 2);
                for (int i = 0; i < Samples; i++)
                {
                    writer.Write((short)0);
                }
            }
            AssetDatabase.ImportAsset(audioPath);
            settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(audioPath), settings.DefaultGroup)
                .SetAddress("ownership/audio");
            if (includeImages)
            {
                AddAnimatedPrefab(settings);
                EditorSettings.spritePackerMode = SpritePackerMode.SpriteAtlasV2;
                AddAtlas(settings, "Manual", "ownership/atlas", AddAtlasSprite("Pixels", Color.cyan));
                AddAtlas(settings, "Colors", "ownership/color-atlas", AddAtlasSprite("Red", Color.red),
                    AddAtlasSprite("Blue", Color.blue));
            }
            if (bootstrap.rootCount != 0)
            {
                throw new InvalidOperationException("The generated bootstrap was unexpectedly modified.");
            }
            EditorSceneManager.SaveScene(bootstrap, bootstrapPath);
            if (stableLocalBundles)
            {
                var group = settings.DefaultGroup;
                var schema = group.GetSchema<BundledAssetGroupSchema>();
                UseStableLocalBundleNames(schema);
                // 后续切换 Player 构建后端会重载资产，先把完整的默认组条目和命名策略写入宿主。
                EditorUtility.SetDirty(schema);
                AssetDatabase.SaveAssetIfDirty(schema);
                EditorUtility.SetDirty(group);
                AssetDatabase.SaveAssetIfDirty(group);
            }
            if (fastMode)
            {
                settings.ActivePlayModeDataBuilderIndex =
                    settings.DataBuilders.IndexOf(settings.DataBuilders.OfType<BuildScriptFastMode>().Single());
            }
            else
            {
#if YL_ADDRESSABLES_5
                var builder = settings.DataBuilders.OfType<BuildScriptSchemaDriven>().Single();
#else
                var builder = settings.DataBuilders.OfType<BuildScriptPackedMode>().Single();
#endif
                settings.ActivePlayerDataBuilderIndex = settings.DataBuilders.IndexOf(builder);
                var result = builder.BuildData<AddressablesPlayerBuildResult>(
                    new AddressablesDataBuilderInput(settings));
                if (!string.IsNullOrEmpty(result.Error))
                {
                    throw new InvalidOperationException(result.Error);
                }
                settings.ActivePlayModeDataBuilderIndex =
                    settings.DataBuilders.FindIndex(value => value is BuildScriptPackedPlayMode);
            }
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssetIfDirty(settings);
            if (restorePreparation)
            {
                var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                if (UnityEngine.SceneManagement.SceneManager.sceneCount != 1 || active.path != bootstrapPath ||
                    active.isDirty || active.rootCount != 0)
                {
                    throw new InvalidOperationException("Do not replace an unexpected scene after the fixture build.");
                }
                var restored = EditorSceneManager.OpenScene(PreparationScene, OpenSceneMode.Single);
                if (restored.isDirty || restored.rootCount != 0)
                {
                    throw new InvalidOperationException("The restored owned preparation scene is not empty and clean.");
                }
            }
        }

        private static void AddAnimatedPrefab(AddressableAssetSettings settings)
        {
            const string Parameter = "OwnershipReady";
            var controllerPath = Root + "/OwnershipAnimator.controller";
            var controller = UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPath(controllerPath);
            controller.AddParameter(Parameter, AnimatorControllerParameterType.Bool);
            controller.layers[0].stateMachine.AddState("Idle");
            AssetDatabase.SaveAssetIfDirty(controller);
            var source = new GameObject("AnimatedPrefab");
            var path = Root + "/Animated.prefab";
            try
            {
                source.AddComponent<Animator>().runtimeAnimatorController = controller;
                PrefabUtility.SaveAsPrefabAsset(source, path);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(source);
            }
            settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(controllerPath), settings.DefaultGroup)
                .SetAddress("ownership/animator");
            settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), settings.DefaultGroup)
                .SetAddress("ownership/animated-prefab");
        }

        private static void Add(AddressableAssetSettings settings, string file, string key, string value)
        {
            string path = Root + "/" + file + ".txt";
            File.WriteAllText(path, value);
            AssetDatabase.ImportAsset(path);
            settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), settings.DefaultGroup).SetAddress(key);
        }

        private static Texture2D AddAtlasSprite(string name, Color color)
        {
            var path = Root + "/" + name + ".png";
            var pixels = new Texture2D(8, 8, TextureFormat.RGBA32, false);
            try
            {
                pixels.SetPixels(Enumerable.Repeat(color, 64).ToArray());
                pixels.Apply();
                File.WriteAllBytes(path, pixels.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(pixels);
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        private static void AddAtlas(AddressableAssetSettings settings, string name, string address,
            params Texture2D[] sources)
        {
            var path = Root + "/" + name + ".spriteatlasv2";
            var authoring = new SpriteAtlasAsset();
            try
            {
                authoring.Add(sources);
                var platform = authoring.GetPlatformSettings("Standalone");
                platform.overridden = true;
                platform.format = TextureImporterFormat.RGBA32;
                platform.textureCompression = TextureImporterCompression.Uncompressed;
                platform.crunchedCompression = false;
                authoring.SetPlatformSettings(platform);
                SpriteAtlasAsset.Save(authoring, path);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(authoring);
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (SpriteAtlasImporter)AssetImporter.GetAtPath(path);
            importer.includeInBuild = false;
            importer.SaveAndReimport();
            var atlas = AssetDatabase.LoadAssetAtPath<SpriteAtlas>(path);
            if (!atlas || atlas.IsIncludeInBuild() || atlas.spriteCount != sources.Length)
            {
                throw new InvalidDataException("The official Atlas importer did not pack every fixture sprite: " + path);
            }
            settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), settings.DefaultGroup).SetAddress(address);
        }
    }
}
#endif
