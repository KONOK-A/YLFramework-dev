using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using YLFramework.Testing.Editor;

namespace YLFramework.Tests.SavePackage
{
    public class SaveStandalonePlayerTests
    {
        [Serializable]
        private sealed class Report
        {
            public string status;
            public string error;
            public string platform;
            public bool isEditor;
            public string unityVersion;
            public int pid;
            public int run;
            public string runtimeAssembly;
            public bool mainAbsent;
            public bool coldReopened;
            public bool backupRecovered;
            public bool isIL2CPP;
            public bool developmentBuild;
        }

        [TestCase(ScriptingImplementation.Mono2x)]
        [TestCase(ScriptingImplementation.IL2CPP)]
        [Category("YL.Package.SaveStandalone")]
        public void NoMainPackagePlayerPersistsAcrossProcessesAndExplicitlyRecoversBackup(ScriptingImplementation implementation)
        {
            Assert.That(Application.isBatchMode && !EditorApplication.isPlaying, Is.True);
            string output = Path.Combine(global::YLFramework.Testing.Editor.YLTestEntry.RequireOwnedRunOutput(), "SavePlayer-" + implementation);
            Assert.That(Directory.Exists(output), Is.False);
            Directory.CreateDirectory(output);
            string player = PlayerAcceptance.CreatePlayerDirectory(output, "save-player-location.txt");
            for (int index = 0; index < SceneManager.sceneCount; index++)
            {
                var empty = SceneManager.GetSceneAt(index);
                Assert.That(empty.isDirty, Is.False);
                if (empty.rootCount != 0)
                {
                    Assert.That(string.IsNullOrEmpty(empty.path), Is.True);
                    var defaults = empty.GetRootGameObjects();
                    Assert.That(defaults.Select(root => root.name), Is.EquivalentTo(new[] { "Main Camera", "Directional Light" }),
                        "Only the fresh Unity factory scene, never an arbitrary populated scene, may be replaced in this owned host.");
                    foreach (var root in defaults)
                    {
                        var components = root.GetComponents<Component>().Select(component => component.GetType()).ToArray();
                        Assert.That(components, root.name == "Main Camera"
                            ? Is.EquivalentTo(new[] { typeof(Transform), typeof(Camera), typeof(AudioListener) })
                            : Is.EquivalentTo(new[] { typeof(Transform), typeof(Light) }));
                    }
                }
                Assert.That(string.IsNullOrEmpty(empty.path) || empty.path == "Assets/YLTestingProfile/Empty.unity", Is.True);
            }
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var backend = PlayerSettings.GetScriptingBackend(BuildTargetGroup.Standalone);
            var stripping = PlayerSettings.GetManagedStrippingLevel(BuildTargetGroup.Standalone);
            string executable = Path.Combine(player, "P.exe");
            (string Path, string FolderGuid, string SceneGuid) savedScene;
            try
            {
                var type = Type.GetType("YLFramework.Tests.SavePackage.SavePlayerProbe, YLFramework.Save.Acceptance", true);
                new GameObject("StandaloneSaveProbe").AddComponent(type);
                savedScene = PlayerAcceptance.SaveScene(scene, "SaveStandalone");
                PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, implementation);
                if (implementation == ScriptingImplementation.IL2CPP)
                {
                    PlayerSettings.SetManagedStrippingLevel(BuildTargetGroup.Standalone, ManagedStrippingLevel.Medium);
                }
                var build = PlayerAcceptance.Build(new BuildPlayerOptions
                {
                    scenes = new[] { savedScene.Path },
                    locationPathName = executable,
                    target = BuildTarget.StandaloneWindows64,
                    options = BuildOptions.Development,
                    extraScriptingDefines = new[] { "YL_SAVE_ACCEPTANCE" }
                });
                Assert.That(build.summary.result, Is.EqualTo(UnityEditor.Build.Reporting.BuildResult.Succeeded));
            }
            finally
            {
                PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, backend);
                PlayerSettings.SetManagedStrippingLevel(BuildTargetGroup.Standalone, stripping);
                const string Empty = "Assets/YLTestingProfile/Empty.unity";
                if (File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(Empty)))
                {
                    EditorSceneManager.OpenScene(Empty, OpenSceneMode.Single);
                }
                else
                {
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                }
            }
            string managed = Path.Combine(player, "P_Data/Managed");
            if (implementation == ScriptingImplementation.Mono2x)
            {
                Assert.That(File.Exists(Path.Combine(managed, "YLFramework.Save.dll")), Is.True);
            }
            else
            {
                Assert.That(File.Exists(Path.Combine(player, "GameAssembly.dll")), Is.True);
            }
            Assert.That(File.Exists(Path.Combine(managed, "YLFramework.Runtime.dll")), Is.False);
            int previousPid = 0;
            for (int run = 1; run <= 2; run++)
            {
                var execution = PlayerAcceptance.Run(executable, output, "-ylSaveResult", "SavePlayer", run, implementation);
                var report = JsonUtility.FromJson<Report>(File.ReadAllText(execution.ReportPath));
                Assert.That(report.status, Is.EqualTo("Passed"), report.error);
                Assert.That(report.pid, Is.EqualTo(execution.ProcessId).And.Not.EqualTo(previousPid));
                Assert.That(report.run, Is.EqualTo(run));
                Assert.That(report.isEditor, Is.False);
                Assert.That(report.platform, Is.EqualTo("WindowsPlayer"));
                Assert.That(report.unityVersion, Is.EqualTo(Application.unityVersion));
                Assert.That(report.runtimeAssembly, Is.EqualTo("YLFramework.Save"));
                Assert.That(report.mainAbsent && report.coldReopened, Is.True);
                Assert.That(report.isIL2CPP, Is.EqualTo(implementation == ScriptingImplementation.IL2CPP));
                Assert.That(report.developmentBuild, Is.True);
                if (run == 2)
                {
                    Assert.That(report.backupRecovered, Is.True);
                }
                previousPid = execution.ProcessId;
            }
            PlayerAcceptance.DeleteScene(savedScene);
        }
    }
}
