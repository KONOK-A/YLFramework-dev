using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace YLFramework.Tests
{
    public class DevelopmentHostBoundaryTests
    {
        private const string ScenePath = "Assets/Scenes/YLFrameworkDev.unity";
        private const string FrameworkPrefabPath = "Packages/com.kano.ylframework/Prefabs/YLFramework.prefab";
        private const string GameRoot = "Assets/Games/MainModule";
        private static readonly string[] _ownedPackageNames =
        {
            "com.kano.ylframework", "com.kano.ylframework.data-assets", "com.kano.ylframework.localization", "com.kano.ylframework.save", "com.kano.ylframework.state-machine", "com.kano.ylframework.movement2d", "com.kano.ylframework.gameplay", "com.kano.ylframework.reddot", "com.kano.ylframework.excel",
            "com.kano.ylframework.hybridclr", "com.kano.ylframework.overlap", "com.kano.ylframework.resource-encryption"
        };

        // 本机可额外安装编辑器工具。公开清单由 Git 索引检查约束，隔离宿主仅接受框架和通用依赖。
        private static readonly string[] _localToolPackageNames =
        {
            "com.ivanmurzak.unity.mcp", "com.ivanmurzak.unity.mcp.animation", "com.ivanmurzak.unity.mcp.cinemachine",
            "com.ivanmurzak.unity.mcp.inputsystem", "com.ivanmurzak.unity.mcp.probuilder",
            "com.ivanmurzak.unity.mcp.particlesystem", "com.ivanmurzak.unity.mcp.navigation",
            "com.ivanmurzak.unity.mcp.tilemap", "com.ivanmurzak.unity.mcp.timeline", "extensions.unity.playerprefsex"
        };

        private static readonly string[] _allowedPackageNames =
        {
            "com.code-philosophy.hybridclr",
            "com.unity.2d.animation", "com.unity.2d.aseprite", "com.unity.2d.common", "com.unity.2d.pixel-perfect",
            "com.unity.2d.psdimporter", "com.unity.2d.sprite", "com.unity.2d.spriteshape", "com.unity.2d.tilemap",
            "com.unity.2d.tilemap.extras", "com.unity.2d.tooling", "com.unity.burst", "com.unity.cinemachine", "com.unity.collections",
            "com.unity.ext.nunit", "com.unity.feature.2d", "com.unity.ide.rider", "com.unity.ide.visualstudio",
            "com.unity.inputsystem", "com.unity.mathematics", "com.unity.nuget.newtonsoft-json", "com.unity.probuilder",
            "com.unity.localization", "com.unity.addressables", "com.unity.scriptablebuildpipeline", "com.unity.profiling.core",
            "com.unity.multiplayer.center", "com.unity.nuget.mono-cecil", "com.unity.test-framework.performance",
            "com.unity.render-pipelines.core", "com.unity.render-pipelines.universal", "com.unity.render-pipelines.universal-config",
            "com.unity.searcher", "com.unity.settings-manager", "com.unity.shadergraph", "com.unity.splines",
            "com.unity.test-framework", "com.unity.timeline", "com.unity.ugui", "com.unity.visualscripting", "com.unity.ai.navigation",
            "com.unity.modules.accessibility", "com.unity.modules.adaptiveperformance", "com.unity.modules.hierarchycore",
            "com.unity.modules.ai", "com.unity.modules.androidjni", "com.unity.modules.animation", "com.unity.modules.assetbundle",
            "com.unity.modules.audio", "com.unity.modules.cloth", "com.unity.modules.director", "com.unity.modules.imageconversion",
            "com.unity.modules.imgui", "com.unity.modules.jsonserialize", "com.unity.modules.particlesystem", "com.unity.modules.physics",
            "com.unity.modules.physics2d", "com.unity.modules.screencapture", "com.unity.modules.subsystems", "com.unity.modules.terrain",
            "com.unity.modules.terrainphysics", "com.unity.modules.tilemap", "com.unity.modules.ui", "com.unity.modules.uielements",
            "com.unity.modules.umbra", "com.unity.modules.unityanalytics", "com.unity.modules.unitywebrequest",
            "com.unity.modules.unitywebrequestassetbundle", "com.unity.modules.unitywebrequestaudio",
            "com.unity.modules.unitywebrequesttexture", "com.unity.modules.unitywebrequestwww", "com.unity.modules.vehicles",
            "com.unity.modules.vectorgraphics", "com.unity.modules.video", "com.unity.modules.vr", "com.unity.modules.wind", "com.unity.modules.xr"
        };

        internal static string SourcePath(string relative)
        {
            var profile = JObject.Parse(File.ReadAllText(".yl-development-host.json"));
            Assert.That((string)profile["purpose"], Is.EqualTo("YLTesting.DevelopmentHost"));
            Assert.That((string)profile["sourceProfile"], Is.EqualTo("YLFrameworkDev-6000.3.27f1_672d562a42a7"));
            Assert.That(profile["sourceRoot"]?.Type, Is.EqualTo(JTokenType.String));
            return Path.Combine((string)profile["sourceRoot"], relative);
        }

        [Test]
        public void DevelopmentHostDeclaresOnlyApprovedPackageDependencies()
        {
            var dependencies = (JObject)JObject.Parse(File.ReadAllText(SourcePath("Packages/manifest.json")))["dependencies"];
            var locked = (JObject)JObject.Parse(File.ReadAllText(SourcePath("Packages/packages-lock.json")))["dependencies"];
            Assert.That(dependencies, Is.Not.Null);
            Assert.That(locked, Is.Not.Null);
            var sharedPackages = _ownedPackageNames.Concat(_allowedPackageNames).ToArray();
            var sourcePackages = sharedPackages.Concat(_localToolPackageNames).ToArray();
            Assert.That(dependencies.Properties().Select(property => property.Name), Is.SubsetOf(sourcePackages));
            Assert.That(locked.Properties().Select(property => property.Name), Is.SubsetOf(sourcePackages));
            Assert.That((string)dependencies["com.unity.nuget.newtonsoft-json"], Is.EqualTo("3.2.2"));
            Assert.That((string)locked["com.unity.nuget.newtonsoft-json"]?["version"], Is.EqualTo("3.2.2"));
            foreach (var name in _ownedPackageNames.Where(name => dependencies[name] != null))
            {
                var declaration = "file:../PackageSources/" + name;
                Assert.That((string)dependencies[name], Is.EqualTo(declaration), name);
                Assert.That((string)locked[name]?["source"], Is.EqualTo("local"), name);
                Assert.That((string)locked[name]?["version"], Is.EqualTo(declaration), name);
                var manifest = JObject.Parse(File.ReadAllText(SourcePath("PackageSources/" + name + "/package.json")));
                Assert.That((string)manifest["name"], Is.EqualTo(name));
            }
            Assert.That((string)dependencies["com.kano.ylframework"], Is.EqualTo("file:../PackageSources/com.kano.ylframework"));

            var packages = UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages();
            Assert.That(packages.Select(package => package.name), Is.SubsetOf(sharedPackages));
            var jsonPackage = packages.Single(package => package.name == "com.unity.nuget.newtonsoft-json");
            Assert.That(jsonPackage.version, Is.EqualTo("3.2.2"));
            Assert.That(jsonPackage.source, Is.EqualTo(UnityEditor.PackageManager.PackageSource.Registry));
            Assert.That(jsonPackage.isDirectDependency, Is.True);
            Assert.That(packages.Any(package => package.source == UnityEditor.PackageManager.PackageSource.Embedded), Is.False);
            Assert.That(packages.Single(package => package.name == "com.kano.ylframework").source,
                Is.EqualTo(UnityEditor.PackageManager.PackageSource.Local));
            foreach (var package in packages.Where(package => _ownedPackageNames.Contains(package.name)))
            {
                Assert.That(package.source, Is.EqualTo(UnityEditor.PackageManager.PackageSource.Local), package.name);
                Assert.That(package.assetPath, Is.EqualTo("Packages/" + package.name));
                Assert.That(Path.GetFullPath(package.resolvedPath), Is.EqualTo(Path.GetFullPath("PackageSources/" + package.name)).IgnoreCase);
            }
            Assert.That(Directory.GetDirectories(SourcePath("Packages")), Is.Empty, "The source development host has no embedded package overrides.");
        }

        [Test]
        public void DevelopmentHostResourcesAndSettingsHaveExplicitOwners()
        {
            Assert.That(Directory.GetFiles(SourcePath("Assets/Resources"), "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(SourcePath(""), path).Replace('\\', '/')), Is.SubsetOf(new[]
                {
                    "Assets/Resources/DOTweenSettings.asset", "Assets/Resources/DOTweenSettings.asset.meta"
                }));
            var allowedSettings = new[]
            {
                "AudioManager.asset", "BurstAotSettings_StandaloneOSX.json", "BurstAotSettings_StandaloneWindows.json",
                "ClusterInputManager.asset", "CommonBurstAotSettings.json", "DynamicsManager.asset", "EditorBuildSettings.asset",
                "EditorSettings.asset", "GraphicsSettings.asset", "HybridCLRSettings.asset", "InputManager.asset", "MemorySettings.asset",
                "MultiplayerManager.asset", "NavMeshAreas.asset", "NetworkManager.asset", "PackageManagerSettings.asset", "Packages",
                "Physics2DSettings.asset", "PresetManager.asset", "ProjectSettings.asset", "ProjectVersion.txt", "QualitySettings.asset",
                "SceneTemplateSettings.json", "ShaderGraphSettings.asset", "TagManager.asset", "TimelineSettings.asset", "TimeManager.asset",
                "UnityConnectSettings.asset", "URPProjectSettings.asset", "VersionControlSettings.asset", "VFXManager.asset", "XRSettings.asset",
                "VisualScriptingSettings.asset", "YLFramework"
            };
            Assert.That(Directory.GetFileSystemEntries(SourcePath("ProjectSettings")).Select(Path.GetFileName), Is.SubsetOf(allowedSettings));

            foreach (var path in AssetDatabase.GetDependencies(ScenePath, true))
            {
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
                Assert.That(path == ScenePath ||
                    (package != null && package.name == "com.kano.ylframework" && path.StartsWith("Packages/com.kano.ylframework/", StringComparison.Ordinal)) ||
                    path == "Resources/unity_builtin_extra" || path == "Library/unity default resources" ||
                    (package != null && new[] { "com.unity.ugui", "com.unity.render-pipelines.core",
                        "com.unity.render-pipelines.universal" }.Contains(package.name)), Is.True, path);
            }
        }

        [Test]
        public void DefaultBuildEntryAndIdentityBelongToFrameworkDevelopmentHost()
        {
            Assert.That(PlayerSettings.companyName, Is.EqualTo("TANGENT LINE"));
            Assert.That(PlayerSettings.productName, Is.EqualTo("YLFrameworkDev"));
            Assert.That(PlayerSettings.GetApplicationIdentifier(BuildTargetGroup.Standalone),
                Is.EqualTo("com.tangentline.ylframeworkdev"));
            CollectionAssert.AreEqual(new[] { ScenePath },
                EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path));
        }

        [Test]
        public void DevelopmentHostHasNoMainGameDependencies()
        {
            var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath);
            Assert.That(scene, Is.Not.Null, "The real development scene must exist before inspecting its closure.");
            var dependencies = AssetDatabase.GetDependencies(ScenePath, true);
            CollectionAssert.Contains(dependencies, ScenePath);
            CollectionAssert.Contains(dependencies, FrameworkPrefabPath);
            Assert.That(dependencies.Any(path => path.StartsWith(GameRoot, StringComparison.Ordinal)), Is.False);
            Assert.That(AssetDatabase.IsValidFolder(GameRoot), Is.False);
            Assert.That(Directory.Exists(SourcePath(GameRoot)), Is.False);
            Assert.That(File.Exists(SourcePath(GameRoot + ".meta")), Is.False);
            Assert.That(File.Exists(SourcePath("Assets/Scenes/Main.unity")), Is.False);
            Assert.That(File.Exists(SourcePath("Assets/Scenes/Main.unity.meta")), Is.False);
            Assert.That(Directory.Exists(SourcePath("Assets/StreamingAssets/MainModule")), Is.False);
            Assert.That(Directory.Exists(SourcePath("Assets/Atlas(AutoGenerate)/MainModule")), Is.False);
            Assert.That(Directory.Exists(SourcePath("AssetBundles/MainModule")), Is.False);

            foreach (var profile in new[] { AssembliesType.Editor, AssembliesType.Player })
            {
                Assert.That(CompilationPipeline.GetAssemblies(profile)
                    .Any(assembly => assembly.name.StartsWith("Project.Game.MainModule", StringComparison.Ordinal)),
                    Is.False, profile.ToString());
            }

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()
                .Where(value => value.GetName().Name.StartsWith("YLFramework", StringComparison.Ordinal)))
            {
                Assert.That(assembly.GetReferencedAssemblies()
                    .Any(reference => reference.Name.StartsWith("Project.Game.", StringComparison.Ordinal)),
                    Is.False, assembly.FullName);
            }
        }

        [Test]
        public void DevelopmentSceneUsesOneBoundFrameworkPrefabAndHasNoMissingScripts()
        {
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath), Is.Not.Null);
            var previous = SceneManager.GetActiveScene();
            var scene = SceneManager.GetSceneByPath(ScenePath);
            var opened = !scene.IsValid() || !scene.isLoaded;
            if (opened)
            {
                scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Additive);
            }

            try
            {
                var objects = scene.GetRootGameObjects().SelectMany(root =>
                    root.GetComponentsInChildren<Transform>(true)).Select(transform => transform.gameObject).ToArray();
                var roots = objects.SelectMany(value => value.GetComponents<YLFrameworkRoot>()).ToArray();
                Assert.That(roots, Has.Length.EqualTo(1));
                Assert.That(AssetDatabase.GetAssetPath(
                    PrefabUtility.GetCorrespondingObjectFromSource(roots[0].gameObject)),
                    Is.EqualTo(FrameworkPrefabPath));
                using var rootData = new SerializedObject(roots[0]);
                Assert.That(rootData.FindProperty("panelRoot").objectReferenceValue, Is.Not.Null);
                Assert.That(objects.SelectMany(value => value.GetComponents<Camera>())
                    .Any(camera => camera.enabled && camera.gameObject.activeInHierarchy &&
                        camera.CompareTag("MainCamera")), Is.True);
                foreach (var value in objects)
                {
                    Assert.That(GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(value), Is.Zero, value.name);
                }
            }
            finally
            {
                if (opened)
                {
                    EditorSceneManager.CloseScene(scene, true);
                    if (previous.IsValid() && previous.isLoaded)
                    {
                        SceneManager.SetActiveScene(previous);
                    }
                }
            }
        }

        [Test]
        public void DevelopmentPlayerSettingsHaveNoGameBrandingReferences()
        {
            using var settings = new SerializedObject(
                AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset")[0]);
            var property = settings.GetIterator();
            while (property.Next(true))
            {
                if (property.propertyType != SerializedPropertyType.ObjectReference || !property.objectReferenceValue)
                {
                    continue;
                }

                Assert.That(AssetDatabase.GetAssetPath(property.objectReferenceValue)
                    .StartsWith(GameRoot, StringComparison.Ordinal), Is.False, property.propertyPath);
            }
        }
    }
}
