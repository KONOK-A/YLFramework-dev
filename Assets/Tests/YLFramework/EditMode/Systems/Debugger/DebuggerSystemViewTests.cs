#if UNITY_EDITOR || DEVELOPMENT_BUILD
using NUnit.Framework;
using YLFramework.Diagnostics;

namespace YLFramework.Tests.Diagnostics
{
    public sealed class DebuggerSystemViewTests
    {
        [Test]
        public void RealTimeIntervalsExcludeHiddenFramesAndSampleManagedMemoryOncePerSecond()
        {
            var view = new DebuggerSystemView();
            Assert.That(view.Sample(10, 100), Is.True);
            Assert.That(view.HasFrameRate, Is.False);
            Assert.That(view.Sample(10.25, 104), Is.False);
            Assert.That(view.Sample(10.5, 115), Is.False);
            Assert.That(view.HasFrameRate, Is.True);
            Assert.That(view.FramesPerSecond, Is.EqualTo(30).Within(0.001));
            Assert.That(view.FrameMilliseconds, Is.EqualTo(1000d / 30).Within(0.001));
            Assert.That(view.Sample(11, 145), Is.True);
            Assert.That(view.FramesPerSecond, Is.EqualTo(60).Within(0.001));
            view.ResetInterval();
            Assert.That(view.HasFrameRate, Is.False);
            Assert.That(view.Sample(600, 9000), Is.True);
            Assert.That(view.HasFrameRate, Is.False);
            Assert.That(view.Sample(601, 9020), Is.True);
            Assert.That(view.FramesPerSecond, Is.EqualTo(20).Within(0.001));
            Assert.That(view.FrameMilliseconds, Is.EqualTo(50).Within(0.001));
        }

        [Test]
        public void RefreshReadsTheCurrentDisplayAndManagedHeap()
        {
            var view = new DebuggerSystemView();
            view.Refresh();
            Assert.That(view.ScreenSize, Is.Not.Empty);
            Assert.That(view.UnityVersion, Is.EqualTo(UnityEngine.Application.unityVersion));
            Assert.That(view.HasMemorySample, Is.True);
            Assert.That(view.ManagedBytes, Is.GreaterThan(0));
            Assert.That(view.SceneName, Is.Not.Null);
        }
    }
}
#endif
