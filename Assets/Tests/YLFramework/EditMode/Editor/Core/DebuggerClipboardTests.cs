using System;
using System.Reflection;
using NUnit.Framework;
using YLFramework.Diagnostics;
using YLFramework.Testing.Editor;

namespace YLFramework.Core.Editor.Tests
{
    [Category("YL.NativeClipboard")]
    public sealed class DebuggerClipboardTests
    {
        private delegate bool Copy(string text, out string notice);

        [Test]
        public void ClipboardGuardDoesNotRestoreOverAnotherCommandDuringReadback()
        {
            // 模拟另一条命令在读回前完成复制。只能由真正的写入方恢复原内容。
            const string OtherText = "另一条命令的文本";
            using var other = new TestClipboard();
            using (var guard = new TestClipboard())
            {
                Assert.Throws<InvalidOperationException>(() =>
                    guard.Write(() => other.WriteText(OtherText), "调试器待复制的文本"));
            }
            other.RequireCurrent();
            Assert.That(other.ReadText() == OtherText, Is.True);
        }

        [Test]
        public void RuntimeClipboardPreservesMultilineDetailsFilteredResultsAndSummary()
        {
            // 本程序集只验证跨运行时与 Editor 的原生交接。范围冻结和脱敏由 Runtime 友元测试。
            var type = typeof(RuntimeDebugger).Assembly.GetType("YLFramework.Diagnostics.DebuggerReport", true);
            var method = type.GetMethod("TryCopyToClipboard", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null);
            var copy = (Copy)Delegate.CreateDelegate(typeof(Copy), method);
            using var guard = new TestClipboard();
            foreach (string sample in new[]
            {
                "#7  异常\n演示原文\n  at Demo.Load()",
                "#2  消息\n示例甲\n\n#4  消息\n示例乙\n",
                "资源持有快照\n服务状态 Ready\n请求 0 · 作用域 1 · 租约 2"
            })
            {
                bool copied = false;
                guard.Write(() => copied = copy(sample, out _), sample);
                string actual = guard.ReadText();
                Assert.That(copied, Is.True, actual == sample ? "写入成功但即时读回失败" : "写入与读回不一致");
                Assert.That(actual == sample, Is.True);
            }
            guard.RequireCurrent();
        }
    }
}
