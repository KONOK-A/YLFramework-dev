using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Core;

namespace YLFramework.Core.Editor.Tests
{
    [Category("YL.UPM.Generators")]
    public class CoreModuleGenerationTests
    {
        private const string ExampleNamespace = "YLFramework.Core.Examples";
        private string _outputRoot;

        [SetUp]
        public void ReserveBusinessDirectory()
        {
            _outputRoot = "Assets/YLModuleTest_" + Guid.NewGuid().ToString("N");
            Assert.That(Directory.Exists(_outputRoot) || File.Exists(_outputRoot) || File.Exists(_outputRoot + ".meta"), Is.False);
            Directory.CreateDirectory(_outputRoot);
        }

        [TearDown]
        public void RemoveOwnedBusinessDirectory() => DeleteOwnedDirectory(_outputRoot);

        private static void AssertModuleDocumentation(string source, int expectedCount)
        {
            var lines = source.Split('\n').Select(line => line.Trim()).ToArray();
            var declarations = 0;
            for (var index = 0; index < lines.Length; index++)
            {
                if (!lines[index].StartsWith("public ", StringComparison.Ordinal) &&
                    !lines[index].StartsWith("protected ", StringComparison.Ordinal))
                {
                    continue;
                }

                declarations++;
                var comment = lines[index - 1];
                Assert.That(comment, Does.StartWith("/// "), lines[index]);
                var summary = XElement.Parse(comment.Substring(4));
                Assert.That(summary.Name.LocalName, Is.EqualTo("summary"));
                Assert.That(summary.Value, Does.Match(@"[\u4e00-\u9fff]"), lines[index]);
            }
            Assert.That(declarations, Is.EqualTo(expectedCount));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("Project")]
        public void DefaultOutputUsesBusinessDirectoryAndOptionalProject(string project)
        {
            string name = "YLCoreEditorTest_" + Guid.NewGuid().ToString("N");
            CreateModuleCommand.CreateModule(name, _outputRoot, "Game.Business", projectName: project);
            Assert.That(Directory.GetFiles(_outputRoot).Select(Path.GetFileName), Is.EqualTo(new[] { name + ".cs" }));
            var source = File.ReadAllText(_outputRoot + "/" + name + ".cs");
            Assert.That(source, Does.Contain("protected override void OnRegister()")
                .And.Contain("protected override void OnStart()").And.Not.Contain("ResourceStartup"));
            Assert.That(source.Contains("ProjectName =>"), Is.EqualTo(!string.IsNullOrEmpty(project)));
            AssertModuleDocumentation(source, string.IsNullOrEmpty(project) ? 3 : 4);
            Assert.That(source, Does.Contain("namespace Game.Business").And.Not.Contain("DefaultStartUpScene"));
        }

        [TestCase("")]
        [TestCase("Bad..Namespace")]
        [TestCase("Business.class")]
        [TestCase("Game;Injected")]
        public void InvalidNamespaceDoesNotWrite(string namespaceName)
        {
            Assert.Throws<ArgumentException>(() => CreateModuleCommand.CreateModule("MainModule", _outputRoot, namespaceName));
            Assert.That(SnapshotOutputFiles(), Is.Empty);
        }

        [Test]
        public void MissingReferenceDoesNotRewriteBusinessAssembly()
        {
            var definition = _outputRoot + "/Game.asmdef";
            const string Original = "{\"name\":\"Game\",\"references\":[]}";
            File.WriteAllText(definition, Original);
            var error = Assert.Throws<IOException>(() => CreateModuleCommand.CreateModule("MainModule", _outputRoot, "Business"));
            Assert.That(error.Message, Does.Contain("Game").And.Contain("YLFramework.Runtime"));
            Assert.That(File.ReadAllText(definition), Is.EqualTo(Original));
            Assert.That(SnapshotOutputFiles().Length, Is.EqualTo(1));
        }

        [Test]
        public void ExistingScriptAndOrphanMetaAtAnyLevelAreNeverClaimed()
        {
            var ancestor = _outputRoot + "/Absent";
            var file = _outputRoot + "/MainModule.cs";
            File.WriteAllText(ancestor + ".meta", "ancestor");
            File.WriteAllText(file + ".meta", "script");
            Assert.Throws<InvalidOperationException>(() => CreateModuleCommand.CreateModule("MainModule", ancestor + "/Game", "Game"));
            Assert.Throws<IOException>(() => CreateModuleCommand.CreateModule("MainModule", _outputRoot, "Game"));
            Assert.That(Directory.Exists(ancestor) || File.Exists(file), Is.False);
            File.WriteAllText(file, "// owned");
            Assert.Throws<IOException>(() => CreateModuleCommand.CreateModule("MainModule", _outputRoot, "Game"));
            Assert.That(File.ReadAllText(ancestor + ".meta"), Is.EqualTo("ancestor"));
            Assert.That(File.ReadAllText(file + ".meta"), Is.EqualTo("script"));
            Assert.That(File.ReadAllText(file), Is.EqualTo("// owned"));
        }

        [Test]
        public void FailedSecondWriteLeavesNeitherHalfAnAssemblyNorUndo()
        {
            var output = new CreateModuleCommand.ModuleOutput("MainModule", _outputRoot, "Business", true);
            int writes = 0;
            int undo = Undo.GetCurrentGroup();
            Assert.Throws<IOException>(() => CreateModuleCommand.Publish(output, "source", "definition", (path, content) =>
            {
                File.WriteAllText(path, content);
                if (++writes == 2)
                {
                    throw new IOException("second write failed");
                }
            }));
            Assert.That(writes, Is.EqualTo(2));
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(undo));
            Assert.That(SnapshotOutputFiles(), Is.Empty);
        }

#if UNITY_EDITOR_WIN
        [Test]
        public void IndependentModuleSurvivesABriefReaderOfItsStagedFiles()
        {
            var output = new CreateModuleCommand.ModuleOutput("MainModule", _outputRoot, "Business", true);
            int writes = 0;
            System.Threading.Tasks.Task release = null;
            try
            {
                CreateModuleCommand.Publish(output, "source", "definition", (path, content) =>
                {
                    File.WriteAllText(path, content);
                    if (++writes == 2)
                    {
                        // 模拟索引工具短暂读取新文件，未允许重命名所在目录。
                        var reader = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        release = System.Threading.Tasks.Task.Run(() =>
                        {
                            System.Threading.Thread.Sleep(20);
                            reader.Dispose();
                        });
                    }
                });
            }
            finally
            {
                release?.GetAwaiter().GetResult();
            }

            Assert.That(writes, Is.EqualTo(2));
            Assert.That(File.ReadAllText(Path.Combine(output.Directory, output.SourceFile)), Is.EqualTo("source"));
            Assert.That(File.ReadAllText(Path.Combine(output.Directory, output.AssemblyFile)), Is.EqualTo("definition"));
            Assert.That(Directory.GetDirectories(_outputRoot), Has.Length.EqualTo(1));
        }
#endif

        [TestCase(false)]
        [TestCase(true)]
        public void OccupiedDuringStagingDoesNotOverwriteUserContent(bool independent)
        {
            var output = new CreateModuleCommand.ModuleOutput("MainModule", _outputRoot, "Business", independent);
            var path = independent ? output.Directory + ".meta" : _outputRoot + "/MainModule.cs";
            Assert.Throws<IOException>(() => CreateModuleCommand.Publish(output, "source", "asmdef", (temporary, content) =>
            {
                File.WriteAllText(temporary, content);
                if (!File.Exists(path))
                {
                    File.WriteAllText(path, "owned");
                }
            }));
            Assert.That(File.ReadAllText(path), Is.EqualTo("owned"));
            Assert.That(SnapshotOutputFiles().Length, Is.EqualTo(1));
        }

        [TestCase("SingletonModule")]
        [TestCase("UnityEngine")]
        public void TemplateQualifiesFrameworkAndUnityTypesForLegalShadowingNames(string name)
        {
            var field = typeof(CreateModuleCommand).GetField("ModuleTemplate", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            // Inspect in memory; actual file generation must retain a unique random directory name.
            string source = ((string)field.GetRawConstantValue()).Replace("{ModuleName}", name);
            Assert.That(source, Does.Contain("class " + name + " : global::YLFramework.Core.SingletonModule<" + name + ">"));
            Assert.That(source, Does.Not.Contain("Debug.Log"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ModuleUsesIndependentNamespaceAssemblyAndEscapedLiteralData(bool baseModule)
        {
            string name = "YLCoreEditorTest_" + Guid.NewGuid().ToString("N");
            string directory = _outputRoot + "/" + name;
            const string Project = "quote\" slash\\\r\n\t\0{BaseModule}{ModuleName}{ProjectName}{DefaultStartUpScene}";
            const string Scene = "scene\"; injected(); //\\\n{ModuleName}{BaseModule}{DefaultStartUpScene}{ProjectName}";
            try
            {
                CreateModuleCommand.CreateModule(name, _outputRoot, ExampleNamespace, true, Project, baseModule, Scene);
                Assert.That(Directory.GetFiles(global::YLFramework.Testing.PackageTestPaths.Physical(directory)).Select(Path.GetFileName), Is.EquivalentTo(new[]
                {
                    name + ".cs", name + ".asmdef"
                }));
                string source = File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(directory + "/" + name + ".cs"));
                Assert.That(source, Does.Contain("namespace YLFramework.Core.Examples"));
                Assert.That(source, Does.Contain("class " + name + " : global::YLFramework.Core.SingletonModule<" + name + ">"));
                Assert.That(source, Does.Not.Contain("Debug.Log"));
                Assert.That(source, Does.Contain("ProjectName => \"quote\\\" slash\\\\\\r\\n\\t\\u0000{BaseModule}{ModuleName}{ProjectName}{DefaultStartUpScene}\";"));
                Assert.That(source, Does.Contain("DefaultStartUpScene => \"scene\\\"; injected(); //\\\\\\n{ModuleName}{BaseModule}{DefaultStartUpScene}{ProjectName}\";"));
                Assert.That(source.Contains("IsBaseModule => true;"), Is.EqualTo(baseModule));
                AssertModuleDocumentation(source, baseModule ? 6 : 5);
                Assert.That(source, Does.Not.Contain("using "));
                Assert.That(source, Does.Not.Contain("namespace Project.Game"));
                Assert.That(source, Does.Not.Contain("OnExit"));
                Assert.That(source, Does.Not.Contain("ClassObjectPoolManager"));
                Assert.That(source, Does.Not.Contain("AllModules"));
                Assert.That(source, Does.Not.Contain("AllBaseModules"));
                var definition = CoreEditorIdentityTests.ReadDefinition(directory + "/" + name + ".asmdef");
                Assert.That(definition.name, Is.EqualTo("YLFramework.Core.Examples." + name));
                Assert.That(definition.rootNamespace, Is.EqualTo(ExampleNamespace));
                Assert.That(definition.references, Is.EqualTo(new[] { "YLFramework.Runtime" }));
                Assert.That(definition.autoReferenced, Is.False);
                Assert.That(definition.includePlatforms ?? new string[0], Is.Empty);
            }
            finally
            {
                DeleteOwnedDirectory(directory);
            }
        }

        [TestCase(null)]
        [TestCase("")]
        public void EmptyDefaultSceneUsesInheritedEmptyValue(string scene)
        {
            string name = "YLCoreEditorTest_" + Guid.NewGuid().ToString("N");
            string directory = _outputRoot + "/" + name;
            try
            {
                CreateModuleCommand.CreateModule(name, _outputRoot, ExampleNamespace, true, defaultStartUpScene: scene);
                Assert.That(File.ReadAllText(global::YLFramework.Testing.PackageTestPaths.Physical(directory + "/" + name + ".cs")),
                    Does.Not.Contain("DefaultStartUpScene"));
            }
            finally
            {
                DeleteOwnedDirectory(directory);
            }
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase(" ")]
        [TestCase("class")]
        [TestCase("namespace")]
        [TestCase("__arglist")]
        [TestCase("__makeref")]
        [TestCase("__reftype")]
        [TestCase("__refvalue")]
        [TestCase("9Module")]
        [TestCase("Module Name")]
        [TestCase("../Escape")]
        [TestCase("..\\Escape")]
        [TestCase("Assets/Games/Injected")]
        [TestCase("C:\\Injected")]
        [TestCase("Module\n")]
        [TestCase("OnRegister")]
        [TestCase("OnStart")]
        [TestCase("ProjectName")]
        [TestCase("IsBaseModule")]
        [TestCase("DefaultStartUpScene")]
        public void IllegalNamesPathsAndGeneratedMemberNamesAreRejectedWithoutWriting(string name)
        {
            var before = SnapshotOutputFiles();
            Assert.Throws<ArgumentException>(() => CreateModuleCommand.CreateModule(name, _outputRoot, ExampleNamespace, true));
            Assert.That(SnapshotOutputFiles(), Is.EqualTo(before));
        }

        [Test]
        public void WindowsNamesThatCannotProduceBothFilesAreRejectedBeforeWriting()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor)
            {
                Assert.Ignore("Windows file system constraints");
            }

            var before = SnapshotOutputFiles();
            foreach (string name in new[] { "Nul", "COM1", new string('A', 250) })
            {
                Assert.Throws<ArgumentException>(() => CreateModuleCommand.CreateModule(name, _outputRoot, ExampleNamespace, true));
            }

            Assert.That(SnapshotOutputFiles(), Is.EqualTo(before));
        }

        [TestCase(" \t\r\n")]
        public void WhitespaceProjectNameIsRejectedBeforeCreatingOutput(string project)
        {
            string name = "YLCoreEditorTest_" + Guid.NewGuid().ToString("N");
            string directory = _outputRoot + "/" + name;
            try
            {
                Assert.Throws<ArgumentException>(() => CreateModuleCommand.CreateModule(name, _outputRoot, ExampleNamespace, true, project));
                Assert.That(Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(directory)), Is.False);
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(directory)), Is.False);
            }
            finally
            {
                DeleteOwnedDirectory(directory);
            }
        }

        [Test]
        public void RepeatedGenerationRefusesToOverwriteSourceAssemblyOrMetadata()
        {
            string name = "YLCoreEditorTest_" + Guid.NewGuid().ToString("N");
            string directory = _outputRoot + "/" + name;
            try
            {
                CreateModuleCommand.CreateModule(name, _outputRoot, ExampleNamespace, true, "YLCoreEditorTestProject", false, "FirstScene");
                string source = directory + "/" + name + ".cs";
                string assembly = directory + "/" + name + ".asmdef";
                File.WriteAllText(global::YLFramework.Testing.PackageTestPaths.Physical(source + ".meta"), "fileFormatVersion: 2\nguid: " + Guid.NewGuid().ToString("N") + "\n");
                File.WriteAllText(global::YLFramework.Testing.PackageTestPaths.Physical(assembly + ".meta"), "fileFormatVersion: 2\nguid: " + Guid.NewGuid().ToString("N") + "\n");
                byte[] sourceBefore = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(source));
                byte[] assemblyBefore = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(assembly));
                byte[] sourceMetaBefore = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(source + ".meta"));
                byte[] assemblyMetaBefore = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(assembly + ".meta"));
                DateTime sourceTime = File.GetLastWriteTimeUtc(source);
                DateTime assemblyTime = File.GetLastWriteTimeUtc(assembly);
                Assert.Throws<IOException>(() => CreateModuleCommand.CreateModule(name, _outputRoot, ExampleNamespace, true, "ChangedProject", true, "ChangedScene"));
                Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(source)), Is.EqualTo(sourceBefore));
                Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(assembly)), Is.EqualTo(assemblyBefore));
                Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(source + ".meta")), Is.EqualTo(sourceMetaBefore));
                Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(assembly + ".meta")), Is.EqualTo(assemblyMetaBefore));
                Assert.That(File.GetLastWriteTimeUtc(source), Is.EqualTo(sourceTime));
                Assert.That(File.GetLastWriteTimeUtc(assembly), Is.EqualTo(assemblyTime));
            }
            finally
            {
                DeleteOwnedDirectory(directory);
            }
        }

        [TestCase("Assets/YLFramework/Examples/Core/Modules")]
        [TestCase("Assets/RelocatedYLModules")]
        public void ExistingAssemblyAtLegacyOrRelocatedPathRejectsBeforeCreatingNewOutput(string originalRoot)
        {
            string name = "YLCoreEditorTest_" + Guid.NewGuid().ToString("N");
            string original = originalRoot + "/" + name;
            string target = _outputRoot + "/" + name;
            var absentParents = new System.Collections.Generic.List<string>();
            for (var parent = originalRoot; parent != "Assets"; parent = Path.GetDirectoryName(parent).Replace('\\', '/'))
            {
                if (!Directory.Exists(parent) && !File.Exists(parent) && !File.Exists(parent + ".meta"))
                {
                    absentParents.Add(parent);
                }
            }
            bool hadOutputRoot = Directory.Exists(_outputRoot);
            var outputBefore = SnapshotOutputFiles();
            Assert.That(Directory.Exists(original) || File.Exists(original) || File.Exists(original + ".meta"), Is.False);
            Assert.That(Directory.Exists(target) || File.Exists(target) || File.Exists(target + ".meta"), Is.False);
            try
            {
                Directory.CreateDirectory(original);
                string source = original + "/" + name + ".cs";
                string assembly = original + "/" + name + ".asmdef";
                File.WriteAllText(source, "// Existing project-owned module source.\n");
                File.WriteAllText(assembly, "{\"name\":\"YLFramework.Core.Examples." + name + "\",\"rootNamespace\":\"YLFramework.Core.Examples\",\"references\":[\"YLFramework.Runtime\"],\"autoReferenced\":false}");
                AssetDatabase.ImportAsset(original, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ImportRecursive);
                Assert.That(AssetDatabase.LoadAssetAtPath<UnityEditorInternal.AssemblyDefinitionAsset>(assembly), Is.Not.Null);
                var paths = new[] { source, assembly, source + ".meta", assembly + ".meta", original + ".meta" };
                var bytes = paths.Select(File.ReadAllBytes).ToArray();
                var times = paths.Select(File.GetLastWriteTimeUtc).ToArray();

                var error = Assert.Throws<IOException>(() => CreateModuleCommand.CreateModule(name, _outputRoot, ExampleNamespace, true, "ChangedProject", true, "ChangedScene"));

                Assert.That(error.Message, Does.Contain(assembly));
                Assert.That(Directory.Exists(target) || File.Exists(target) || File.Exists(target + ".meta"), Is.False);
                Assert.That(Directory.Exists(_outputRoot), Is.EqualTo(hadOutputRoot));
                Assert.That(SnapshotOutputFiles(), Is.EqualTo(outputBefore));
                for (int index = 0; index < paths.Length; index++)
                {
                    Assert.That(File.ReadAllBytes(paths[index]), Is.EqualTo(bytes[index]), paths[index]);
                    Assert.That(File.GetLastWriteTimeUtc(paths[index]), Is.EqualTo(times[index]), paths[index]);
                }
            }
            finally
            {
                AssetDatabase.DeleteAsset(original);
                DeleteOwnedDirectory(original);
                DeleteOwnedDirectory(target);
                foreach (var parent in absentParents)
                {
                    if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                    {
                        AssetDatabase.DeleteAsset(parent);
                        DeleteOwnedDirectory(parent);
                    }
                }
            }
        }

        [Test]
        public void SingleFileMayUseAnAssemblyWithTheSameNameAsTheNewType()
        {
            string name = "YLCoreEditorTest_" + Guid.NewGuid().ToString("N");
            string assembly = _outputRoot + "/Business.asmdef";
            string definition = "{\"name\":\"Game." + name + "\",\"references\":[\"YLFramework.Runtime\"]}";
            File.WriteAllText(assembly, definition);
            try
            {
                AssetDatabase.ImportAsset(assembly, ImportAssetOptions.ForceSynchronousImport);
                Assert.That(AssetDatabase.LoadAssetAtPath<UnityEditorInternal.AssemblyDefinitionAsset>(assembly), Is.Not.Null);
                var error = Assert.Throws<IOException>(() => CreateModuleCommand.CreateModule(name, _outputRoot, "Game", true));
                Assert.That(error.Message, Does.Contain(assembly));
                CreateModuleCommand.CreateModule(name, _outputRoot, "Game");
                Assert.That(File.ReadAllText(_outputRoot + "/" + name + ".cs"), Does.Contain("class " + name));
                Assert.That(File.ReadAllText(assembly), Is.EqualTo(definition));
                Assert.That(Directory.Exists(_outputRoot + "/" + name), Is.False);
            }
            finally
            {
                AssetDatabase.DeleteAsset(assembly);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LoadedTypeIdentityRejectsBeforeCreatingAnyOutputAndIdentifiesItsAssembly(bool independent)
        {
            const string Name = "ModuleGenerationLoadedIdentityProbe";
            string target = _outputRoot + "/" + Name;
            bool hadOutputRoot = Directory.Exists(_outputRoot);
            var before = SnapshotOutputFiles();
            Assert.That(Directory.Exists(target) || File.Exists(target) || File.Exists(target + ".meta"), Is.False);
            try
            {
                var error = Assert.Throws<IOException>(() => CreateModuleCommand.CreateModule(Name, _outputRoot, ExampleNamespace, independent));
                Assert.That(error.Message, Does.Contain(typeof(global::YLFramework.Core.Examples.ModuleGenerationLoadedIdentityProbe).Assembly.Location));
                Assert.That(Directory.Exists(target) || File.Exists(target) || File.Exists(target + ".meta"), Is.False);
                Assert.That(Directory.Exists(_outputRoot), Is.EqualTo(hadOutputRoot));
                Assert.That(SnapshotOutputFiles(), Is.EqualTo(before));
            }
            finally
            {
                DeleteOwnedDirectory(target);
            }
        }

        [TestCase("directory")]
        [TestCase("file")]
        [TestCase("orphanMeta")]
        public void ExistingOutputOrOrphanMetadataIsNeverOverwritten(string existingKind)
        {
            string name = "YLCoreEditorTest_" + Guid.NewGuid().ToString("N");
            string directory = _outputRoot + "/" + name;
            string sentinel = existingKind == "orphanMeta" ? directory + ".meta" : directory;
            try
            {
                Directory.CreateDirectory(global::YLFramework.Testing.PackageTestPaths.Physical(_outputRoot));
                if (existingKind == "directory")
                {
                    Directory.CreateDirectory(global::YLFramework.Testing.PackageTestPaths.Physical(directory));
                    sentinel += "/owned-test-sentinel.txt";
                }
                File.WriteAllText(global::YLFramework.Testing.PackageTestPaths.Physical(sentinel), "YL test owns this sentinel.");
                byte[] before = File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(sentinel));
                DateTime timestamp = File.GetLastWriteTimeUtc(sentinel);
                Assert.Throws<IOException>(() => CreateModuleCommand.CreateModule(name, _outputRoot, ExampleNamespace, true));
                Assert.That(File.ReadAllBytes(global::YLFramework.Testing.PackageTestPaths.Physical(sentinel)), Is.EqualTo(before));
                Assert.That(File.GetLastWriteTimeUtc(sentinel), Is.EqualTo(timestamp));
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(directory + "/" + name + ".cs")), Is.False);
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(directory + "/" + name + ".asmdef")), Is.False);
            }
            finally
            {
                DeleteOwnedDirectory(directory);
            }
        }

        private string[] SnapshotOutputFiles()
        {
            return Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(_outputRoot))
                ? Directory.GetFileSystemEntries(global::YLFramework.Testing.PackageTestPaths.Physical(_outputRoot), "*", SearchOption.AllDirectories)
                    .OrderBy(path => path, StringComparer.Ordinal).ToArray()
                : new string[0];
        }

        private static void DeleteOwnedDirectory(string directory)
        {
            if (string.IsNullOrEmpty(directory))
            {
                return;
            }
            if (Directory.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(directory)))
            {
                Directory.Delete(global::YLFramework.Testing.PackageTestPaths.Physical(directory), true);
            }

            if (File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(directory)))
            {
                File.Delete(global::YLFramework.Testing.PackageTestPaths.Physical(directory));
            }

            if (File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(directory + ".meta")))
            {
                File.Delete(global::YLFramework.Testing.PackageTestPaths.Physical(directory + ".meta"));
            }
        }
    }
}

namespace YLFramework.Core.Examples
{
    internal sealed class ModuleGenerationLoadedIdentityProbe
    {
    }
}
