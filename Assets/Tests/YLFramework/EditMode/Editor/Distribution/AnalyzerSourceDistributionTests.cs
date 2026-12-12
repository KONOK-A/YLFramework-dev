using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using UnityEngine;

namespace YLFramework.Tests
{
    /// <summary>Source-repository build gates, not prerequisites imposed on a bare consuming project.</summary>
    [Category("YL.Author.SourceGate")]
    public class AnalyzerSourceDistributionTests
    {
        [Serializable]
        private sealed class AnalyzerBuildInput
        {
            public string Path;
            public string Sha256;
        }

        [Serializable]
        private sealed class AnalyzerBuildReceipt
        {
            public string DllSha256;
            public AnalyzerBuildInput[] Inputs;
        }

        private static string Tools => Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Tools/YLFramework.Analyzers");

        private static AnalyzerBuildReceipt ReadReceipt()
        {
            var receiptPath = Path.Combine(Tools, "build-info.json");
            Assert.That(File.Exists(receiptPath), Is.True, "Run the Analyzer build with -VerifyDeployment before Special/AnalyzerSource.");
            var receipt = JsonUtility.FromJson<AnalyzerBuildReceipt>(File.ReadAllText(receiptPath));
            Assert.That(receipt, Is.Not.Null);
            Assert.That(receipt.Inputs, Is.Not.Null);
            return receipt;
        }

        private static void AssertInputSet(AnalyzerBuildReceipt receipt)
        {
            var tools = Tools;
            var expectedInputs = new[]
            {
                "global.json", "Directory.Build.props", "build.ps1", "Analyzer/YLFramework.Analyzers.csproj",
                "Analyzer/packages.lock.json", "../../PackageSources/com.kano.ylframework/Editor/Core/Analyzers/AnalyzerRuleCatalog.cs"
            }.Concat(Directory.GetFiles(Path.Combine(tools, "Analyzer"), "*.cs", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(tools, path).Replace('\\', '/'))).ToArray();
            Assert.That(receipt.Inputs.Select(input => input.Path), Is.EquivalentTo(expectedInputs), "Verified source input set changed.");
        }

        [Test]
        public void DeployedAnalyzerMatchesTheLastVerifiedSourceBuild()
        {
            var receipt = ReadReceipt();
            AssertInputSet(receipt);
            var deployed = YLFramework.Editor.Common.FrameworkPackagePaths.FullPath(typeof(YLFrameworkRoot).Assembly,
                "Runtime/Core/Analyzers/YLFramework.Analyzers.dll");
            using var sha = SHA256.Create();
            Assert.That(BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(deployed))).Replace("-", ""), Is.EqualTo(receipt.DllSha256));
            foreach (var input in receipt.Inputs)
            {
                var path = Path.GetFullPath(Path.Combine(Tools, input.Path));
                Assert.That(BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", ""), Is.EqualTo(input.Sha256), input.Path);
            }
        }

        [Test]
        public void SourceBuildGateRejectsAFileAddedAfterTheVerifiedBuild()
        {
            // 只在独立测试宿主的源码副本里增加探针，不写作者仓库。
            global::YLFramework.Testing.Editor.YLTestEntry.RequireOwnedRunOutput();
            var receipt = ReadReceipt();
            AssertInputSet(receipt);
            var probe = Path.Combine(Tools, "Analyzer", "InputSetProbe-" + Guid.NewGuid().ToString("N") + ".cs");
            using (File.Open(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
            }
            try
            {
                Assert.Throws<AssertionException>(() => AssertInputSet(receipt));
            }
            finally
            {
                File.Delete(probe);
            }
        }
    }
}
