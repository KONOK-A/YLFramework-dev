using System.Collections.Generic;
using NUnit.Framework;
using YLFramework.Buff;

namespace YLFramework.Tests.Extensions.Domain
{
    [Category("YL.Module.Domain")]
    public class BuffLifecycleTests
    {
        private sealed class Host : IAddableBuff
        {
            public List<BuffBase> Buffs { get; } = new();
            public bool CanAdd(int id) => true;
            public void OnAddBuff(BuffBase buff)
            {
            }
            public void OnRemoveBuff(BuffBase buff)
            {
            }
        }

        [TestCase(0, -1)]
        [TestCase(-1, -1)]
        [TestCase(4, 0.5f)]
        public void DurationKeepsPermanentAndTimedProgress(float duration, float expected)
        {
            var buff = new BuffBase { Duration = duration };
            buff.Advance(2);
            Assert.That(buff.Progress, Is.EqualTo(expected));
        }

        [Test]
        public void PoolResetReleasesHostUserDataAndElapsedState()
        {
            var buff = new BuffBase { Duration = 5, UserData = new object(), Owner = new Host() };
            buff.Advance(3);
            Assert.That(buff.ExistedTime, Is.EqualTo(3));
            buff.ClearRuntime();
            Assert.That(buff.Owner, Is.Null);
            Assert.That(buff.UserData, Is.Null);
            Assert.That(buff.ExistedTime, Is.Zero);
            Assert.That(buff.Duration, Is.Zero);
            Assert.That(buff.BuffData, Is.Null);
        }
        [Test]
        public void BuffMustOfferDurationAndExplicitHostShutdown()
        {
            var assembly = typeof(BuffBase).Assembly;
            var buff = assembly.GetType("YLFramework.Buff.BuffBase");
            Assert.That(buff, Is.Not.Null, "Buff持续时间执行器尚未承接。");
            Assert.That(buff.GetProperty("Progress"), Is.Not.Null);
            var manager = assembly.GetType("YLFramework.Buff.BuffManager");
            Assert.That(manager, Is.Not.Null);
            Assert.That(manager.GetMethod("CloseHost"), Is.Not.Null);
        }
    }
}
