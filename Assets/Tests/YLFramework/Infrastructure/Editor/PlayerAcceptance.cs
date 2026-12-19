using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace YLFramework.Testing.Editor
{
    /// <summary>限定独立 Player 的宿主、构建目录和回执归属。构建配置与报告语义由各模块提供。</summary>
    public static class PlayerAcceptance
    {
        private static string PlayerRoot => Path.Combine(Directory.GetParent(Application.dataPath).FullName, "P");

        public static string CreatePlayerDirectory(string output, string locator, string id = null)
        {
            RequireOutput(output);
            Assert.That(Path.GetFileName(locator), Is.EqualTo(locator));
            id ??= Guid.NewGuid().ToString("N");
            Assert.That(Guid.TryParseExact(id, "N", out _), Is.True);
            Directory.CreateDirectory(PlayerRoot);
            PlayerProcess.RequireUnlinkedPath(PlayerRoot);
            string player = Path.Combine(PlayerRoot, id.Substring(0, 8));
            Assert.That(Directory.Exists(player) || File.Exists(player), Is.False);
            Directory.CreateDirectory(player);
            PlayerProcess.RequireUnlinkedPath(player);
            Assert.That(Directory.GetFileSystemEntries(player), Is.Empty);
            using var file = new FileStream(Path.Combine(output, locator), FileMode.CreateNew, FileAccess.Write);
            using var writer = new StreamWriter(file);
            writer.Write(player);
            return player;
        }

        public static (string Path, string FolderGuid, string SceneGuid) SaveScene(Scene scene, string prefix)
        {
            YLTestEntry.RequireOwnedRunOutput();
            Assert.That(Path.GetFileName(prefix), Is.EqualTo(prefix));
            string name = "__YL" + prefix + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string folder = "Assets/" + name;
            Assert.That(Directory.Exists(folder) || File.Exists(folder) || File.Exists(folder + ".meta"), Is.False);
            string folderGuid = AssetDatabase.CreateFolder("Assets", name);
            RequireAsset(folder, folderGuid);
            Assert.That(Directory.GetFileSystemEntries(folder), Is.Empty);
            string path = folder + "/Player.unity";
            Assert.That(EditorSceneManager.SaveScene(scene, path), Is.True);
            string sceneGuid = AssetDatabase.AssetPathToGUID(path);
            RequireAsset(path, sceneGuid);
            return (path, folderGuid, sceneGuid);
        }

        public static void DeleteScene((string Path, string FolderGuid, string SceneGuid) scene)
        {
            YLTestEntry.RequireOwnedRunOutput();
            string folder = Path.GetDirectoryName(scene.Path).Replace('\\', '/');
            Assert.That(folder, Does.StartWith("Assets/__YL"));
            RequireAsset(folder, scene.FolderGuid);
            RequireAsset(scene.Path, scene.SceneGuid);
            CollectionAssert.AreEquivalent(new[] { Path.GetFullPath(scene.Path), Path.GetFullPath(scene.Path + ".meta") },
                Directory.GetFileSystemEntries(Path.GetFullPath(folder)));
            Assert.That(AssetDatabase.DeleteAsset(folder), Is.True);
        }

        private static void RequireAsset(string path, string guid)
        {
            Assert.That(Guid.TryParseExact(guid, "N", out _), Is.True);
            Assert.That(AssetDatabase.GUIDToAssetPath(guid), Is.EqualTo(path));
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
            PlayerProcess.RequireUnlinkedPath(path);
            PlayerProcess.RequireUnlinkedPath(path + ".meta");
        }

        public static BuildReport Build(BuildPlayerOptions options)
        {
            string root = YLTestEntry.RequireOwnedRunOutput();
            RequirePlayerDirectory(options.locationPathName);
            var target = UnityEditor.Build.NamedBuildTarget.Standalone;
            string backend = PlayerSettings.GetScriptingBackend(target).ToString();
            var clock = Stopwatch.StartNew();
            try
            {
                return BuildPipeline.BuildPlayer(options);
            }
            finally
            {
                RecordTime(root, "Build", backend, 0, clock);
            }
        }

        public static (int ProcessId, string ReportPath, int ExitCode) Run(string executable, string output, string resultOption,
            string evidencePrefix, int round, ScriptingImplementation backend, bool graphics = false, string logPrefix = null,
            bool windowed = false)
        {
            string root = RequireOutput(output);
            string player = RequirePlayerDirectory(executable);
            PlayerProcess.RequireUnlinkedPath(executable);
            var start = new ProcessStartInfo(executable) { WorkingDirectory = player };
            var clock = Stopwatch.StartNew();
            try
            {
                return PlayerProcess.Run(start, output, resultOption, evidencePrefix, round, graphics, logPrefix, windowed: windowed);
            }
            finally
            {
                RecordTime(root, "Run", backend.ToString(), round, clock);
            }
        }

        private static string RequirePlayerDirectory(string executable)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(executable));
            Assert.That(Path.GetDirectoryName(directory), Is.EqualTo(PlayerRoot).IgnoreCase);
            PlayerProcess.RequireUnlinkedPath(directory);
            return directory;
        }

        private static string RequireOutput(string output)
        {
            string root = YLTestEntry.RequireOwnedRunOutput();
            string path = Path.GetFullPath(output);
            // ResourceCurrent 把证据归档在本次结果根，其他模块使用模式目录或其子目录。
            Assert.That(path.Equals(Path.GetDirectoryName(root), StringComparison.OrdinalIgnoreCase) ||
                path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), Is.True);
            Assert.That(Directory.Exists(path), Is.True);
            PlayerProcess.RequireUnlinkedPath(path);
            return root;
        }

        [Serializable]
        private sealed class Timing
        {
            public string phase;
            public string backend;
            public int round;
            public long elapsedMs;
        }

        private const string IncompleteKey = "YLTesting.PlayerTimingsIncomplete";

        internal static bool HasIncompleteTimings => SessionState.GetBool(IncompleteKey, false);

        private static void RecordTime(string root, string phase, string backend, int round, Stopwatch clock)
        {
            clock.Stop();
            var timing = new Timing { phase = phase, backend = backend, round = round, elapsedMs = clock.ElapsedMilliseconds };
            if (!PlayerProcess.TryAppendTiming(root, () => JsonUtility.ToJson(timing)))
            {
                // 同一 Editor 进程内可能发生脚本重载，状态随本次宿主会话结束。
                SessionState.SetBool(IncompleteKey, true);
                UnityEngine.Debug.LogWarning($"[YLTesting] Missing Player timing for {backend} {phase} round {round}.");
            }
        }
    }
}
