using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine.TestTools;
using YLFramework.Compression;

namespace YLFramework.Tests
{
    public class ZipToolSourceTests
    {
        [Test]
        public void DistributionIncludesOnlySupportedArchiveFamilies()
        {
            var runtime = typeof(ZipUtility).Assembly;
            foreach (var format in new[] { "Tar", "Lzw", "BZip2" })
            {
                string ns = "YLFramework.Utilities.ZipTool." + format;
                Assert.That(runtime.GetExportedTypes().Where(type => type.Namespace == ns), Is.Empty, ns);
            }
            Assert.That(runtime.GetType("YLFramework.Utilities.ZipTool.Zip.ZipFile"), Is.Not.Null);
        }

        [Test]
        public void ZipRoundTripPreservesEntryNamesQuotasAndStreamOwnership()
        {
            var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "YLZip." + Guid.NewGuid().ToString("N")));
            try
            {
                var source = folder.CreateSubdirectory("src");
                var zip = Path.Combine(folder.FullName, "archive.zip");
                var target = Path.Combine(folder.FullName, "out");
                const string Entry = "测试.txt";
                var bytes = new byte[] { 1, 2, 3 };
                File.WriteAllBytes(Path.Combine(source.FullName, Entry), bytes);
                File.WriteAllBytes(Path.Combine(source.FullName, "empty"), Array.Empty<byte>());
                ZipUtility.ZipFolder(source.FullName, zip);

                Assert.That(ZipUtility.VerifyArchive(zip, out var error), Is.True, error);
                Assert.That(ZipUtility.ReadEntryBytes(zip, Entry), Is.EqualTo(bytes));
                Assert.That(ZipUtility.ReadEntryBytes(zip, "empty"), Is.Empty);
                using (var stream = File.OpenRead(zip))
                {
                    var reader = new ZipArchiveReader(stream, leaveOpen: true);
                    using (reader)
                    using (var entry = reader.OpenEntryStream(Entry))
                    {
                        Assert.That(entry.ReadByte(), Is.EqualTo(1));
                    }
                    Assert.That(stream.CanRead, Is.True);
                    Assert.Throws<ObjectDisposedException>(() => reader.GetEntryNames());
                }
                var quota = new UnzipOptions { MaxTotalUncompressedBytes = 2 };
                Assert.Throws<InvalidDataException>(() => ZipUtility.UnzipToDirectory(zip, target, quota));
                Assert.That(Directory.Exists(target), Is.False);
                quota.MaxTotalUncompressedBytes = bytes.Length;
                Assert.That(ZipUtility.UnzipToDirectory(zip, target, quota), Is.EqualTo(2));
                var file = Path.Combine(target, Entry);
                File.WriteAllBytes(file, new byte[] { 4 });
                Assert.That(ZipUtility.UnzipToDirectory(zip, target, overwrite: false), Is.Zero);
                Assert.That(File.ReadAllBytes(file), Is.EqualTo(new byte[] { 4 }));
                Assert.That(ZipUtility.UnzipToDirectory(zip, target), Is.EqualTo(2));
                Assert.That(File.ReadAllBytes(file), Is.EqualTo(bytes));
                File.WriteAllBytes(zip, bytes);
                Assert.That(ZipUtility.VerifyArchive(zip, out var failure), Is.False);
                Assert.That(failure, Is.Not.Empty);
            }
            finally
            {
                folder.Delete(true);
            }
        }

        [Test]
        public void GZipRoundTripsEmptyDataAndLeavesCallerStreamsOpen()
        {
            Assert.That(GZipUtility.Decompress(GZipUtility.Compress(Array.Empty<byte>())), Is.Empty);
            var data = new byte[] { 0, 1, 2, 255 };
            using var source = new MemoryStream(data);
            using var packed = new MemoryStream();
            using var unpacked = new MemoryStream();
            GZipUtility.Compress(source, packed);
            Assert.That(source.CanRead, Is.True);
            packed.Position = 0;
            GZipUtility.Decompress(packed, unpacked);
            Assert.That(packed.CanRead, Is.True);
            Assert.That(unpacked.CanWrite, Is.True);
            Assert.That(unpacked.ToArray(), Is.EqualTo(data));
        }

        [UnityTest]
        public IEnumerator CompleteZipSourcesCompileWithOnlyTrustedBclReferences()
        {
            const string Root = "Packages/com.kano.ylframework/Runtime/Utilities/ZipTool";
            var sources = Directory.GetFiles(global::YLFramework.Testing.PackageTestPaths.Physical(Root), "*.cs", SearchOption.AllDirectories);
            Assert.That(sources, Is.Not.Empty);
            Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(Root + "/YLFramework.Utilities.ZipTool.asmdef")), Is.False);
            var folder = Path.Combine(Path.GetTempPath(), "kilo", "YLZip.SourceClosure-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(global::YLFramework.Testing.PackageTestPaths.Physical(folder));
            try
            {
                var output = Path.Combine(folder, "ZipSourceClosure.dll");
                var builder = new AssemblyBuilder(output, sources)
                {
                    flags = AssemblyBuilderFlags.DevelopmentBuild,
                    buildTarget = BuildTarget.StandaloneWindows64,
                    buildTargetGroup = BuildTargetGroup.Standalone
                };
                var contents = Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical(EditorApplication.applicationContentsPath));
                var roots = new[] { Path.Combine(contents, "MonoBleedingEdge") + Path.DirectorySeparatorChar,
                    Path.Combine(contents, "NetStandard") + Path.DirectorySeparatorChar };
                bool TrustedBcl(string path)
                {
                    var absolute = Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical(path));
                    var name = Path.GetFileName(path);
                    return roots.Any(prefix => absolute.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) &&
                        (name == "mscorlib.dll" || name == "netstandard.dll" || name == "System.dll" ||
                         name.StartsWith("System.", StringComparison.Ordinal));
                }
                builder.excludeReferences = builder.defaultReferences.Where(path => !TrustedBcl(path)).ToArray();
                var references = builder.defaultReferences.Except(builder.excludeReferences).ToArray();
                Assert.That(references, Is.Not.Empty);
                Assert.That(references.All(TrustedBcl), Is.True);
                Assert.That(builder.additionalReferences ?? Array.Empty<string>(), Is.Empty);
                CompilerMessage[] messages = null;
                builder.buildFinished += (_, result) => messages = result;
                Assert.That(builder.Build(), Is.True);
                while (builder.status != AssemblyBuilderStatus.Finished)
                {
                    yield return null;
                }

                Assert.That(messages, Is.Not.Null);
                Assert.That(messages.Where(message => message.type == CompilerMessageType.Error).Select(message => message.message), Is.Empty);
                Assert.That(File.Exists(global::YLFramework.Testing.PackageTestPaths.Physical(output)), Is.True);
                TestContext.WriteLine("Zip source files: {0}; BCL-only references:\n{1}", sources.Length, string.Join("\n", references));
            }
            finally
            {
                Directory.Delete(global::YLFramework.Testing.PackageTestPaths.Physical(folder), true);
            }
        }
    }
}
