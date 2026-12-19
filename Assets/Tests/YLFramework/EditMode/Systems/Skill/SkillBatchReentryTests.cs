using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using NUnit.Framework;
using YLFramework.Pooling;
using YLFramework.Skill;

namespace YLFramework.Tests.Extensions.Domain
{
    [Category("YL.Module.Domain")]
    public class SkillBatchReentryTests
    {
        private sealed class Host : IEquippableSkill
        {
            public Dictionary<int, SkillBase> Skills { get; } = new();
            internal Func<bool> AllowRelease;
            public bool CanRelease() => AllowRelease?.Invoke() ?? true;
        }
        public sealed class Probe : SkillBase
        {
            public Action<Probe> Removed;
            public Action<Probe> Late;
            internal Func<bool> AllowRelease;
            protected override bool CanRelease() => AllowRelease?.Invoke() ?? true;
            protected internal override void OnLateUpdate() => Late?.Invoke(this);
            protected internal override void OnRemove()
            {
                var callback = Removed;
                Removed = null;
                callback?.Invoke(this);
            }
        }
        private ObjectPool<SkillBase> _pool;
        private bool _isOwned;
        private static readonly BindingFlags _privateStatic = BindingFlags.NonPublic | BindingFlags.Static;
        private static void Reset(SkillBase skill)
        {
            skill.ClearRuntime();
            var probe = (Probe)skill;
            probe.Late = null;
            probe.AllowRelease = null;
        }

        private static void Dispatch()
        {
            try
            {
                typeof(SkillManager).GetMethod("Dispatch", _privateStatic).Invoke(null, new object[] { 2 });
            }
            catch (TargetInvocationException error)
            {
                ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                throw;
            }
        }
        [SetUp]
        public void Setup()
        {
            Assert.That(SkillManager.ConfigCount + SkillManager.HostCount, Is.Zero);
            _pool = new ObjectPool<SkillBase>(() => new Probe(), reset: Reset);
            ((Dictionary<Type, ObjectPool<SkillBase>>)typeof(SkillManager).GetField("_pools", _privateStatic).GetValue(null)).Add(typeof(Probe), _pool);
            _isOwned = true;
        }
        [TearDown]
        public void Cleanup()
        {
            if (_isOwned)
            {
                SkillManager.Shutdown();
                _isOwned = false;
            }
        }

        // 仅安排真实CLR技能和池的状态，不构造或替代任何Unity对象。
        private Probe Attach(Host host, int id, bool isReleasing = true)
        {
            var skill = (Probe)_pool.Allocate();
            skill.Releaser = host;
            typeof(SkillBase).GetField("_isRemoving", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(skill, false);
            typeof(SkillBase).GetProperty("IsReleasing").SetValue(skill, isReleasing);
            host.Skills.Add(id, skill);
            var hosts = (List<IEquippableSkill>)typeof(SkillManager).GetField("_hosts", _privateStatic).GetValue(null);
            if (!hosts.Contains(host))
            {
                hosts.Add(host);
            }

            return skill;
        }

        [TestCase(true, false)]
        [TestCase(false, false)]
        [TestCase(true, true)]
        [TestCase(false, true)]
        public void RemovalDuringReleaseChecksRejectsTheOldRequest(bool checkHost, bool reattach)
        {
            var host = new Host();
            var skill = Attach(host, 123, isReleasing: false);
            int checks = 0;
            bool RemoveDuringCheck()
            {
                checks++;
                SkillManager.RemoveSkills(host, 123);
                if (reattach)
                {
                    Assert.That(Attach(host, 123, isReleasing: false), Is.SameAs(skill));
                }
                return true;
            }

            if (checkHost)
            {
                host.AllowRelease = RemoveDuringCheck;
            }
            else
            {
                skill.AllowRelease = RemoveDuringCheck;
            }

            Assert.That(skill.Release(), Is.EqualTo(ReleaseSkillStatus.ReleaserCannotRelease));
            Assert.That(checks, Is.EqualTo(1));
            Assert.That(host.Skills.Count, Is.EqualTo(reattach ? 1 : 0));
            Assert.That(_pool.CurStoreCount, Is.EqualTo(reattach ? 0 : 1));
            Assert.That(skill.IsReleasing, Is.False);
            Assert.That(skill.IsCooldown, Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void NestedReleaseDuringSkillCheckCannotStartTwice(bool finishNestedRelease)
        {
            var host = new Host();
            var skill = Attach(host, 123, isReleasing: false);
            int starts = 0;
            skill.ReleaseStarted += _ => starts++;
            skill.AllowRelease = () =>
            {
                skill.AllowRelease = null;
                Assert.That(skill.Release(), Is.EqualTo(ReleaseSkillStatus.Success));
                if (finishNestedRelease)
                {
                    skill.Interrupt();
                    skill.IsCooldown = true;
                }
                return true;
            };

            Assert.That(skill.Release(), Is.EqualTo(finishNestedRelease
                ? ReleaseSkillStatus.ReleaserCannotRelease
                : ReleaseSkillStatus.Releasing));
            Assert.That(starts, Is.EqualTo(1));
            Assert.That(skill.IsReleasing, Is.EqualTo(!finishNestedRelease));
        }

        [Test]
        public void InterruptSnapshotCannotInterruptAnotherOwnersReplacementLease()
        {
            var first = new Host();
            var other = new Host();
            var a = Attach(first, 1);
            Attach(first, 2);
            Probe replacement = null;
            var interrupts = 0;
            a.Interrupted = _ =>
            {
                SkillManager.RemoveSkills(first, 2);
                replacement = Attach(other, 2);
                replacement.Interrupted = __ => interrupts++;
            };
            SkillManager.InterruptAllSkill(first);
            Assert.That(replacement.IsReleasing, Is.True);
            Assert.That(interrupts, Is.Zero);
        }

        [Test]
        public void BatchRemovalDoesNotConsumeNewInstanceWithSameId()
        {
            var host = new Host();
            var a = Attach(host, 1);
            Attach(host, 2);
            Probe replacement = null;
            a.Removed = _ =>
            {
                SkillManager.RemoveSkills(host, 2);
                replacement = Attach(host, 2);
            };
            SkillManager.RemoveSkills(host, new[] { 1, 2 });
            Assert.That(host.Skills.TryGetValue(2, out var current), Is.True);
            Assert.That(current, Is.SameAs(replacement));
        }

        [Test]
        public void BatchRemovalContinuesCleanupAfterBusinessException()
        {
            var host = new Host();
            var a = Attach(host, 1);
            Attach(host, 2);
            a.Removed = _ => throw new InvalidOperationException("remove-marker");
            Assert.Throws<AggregateException>(() => SkillManager.RemoveSkills(host, new[] { 1, 2 }));
            Assert.That(host.Skills, Is.Empty);
            Assert.That(SkillManager.HostCount, Is.Zero);
        }

        [Test]
        public void NestedDispatchUsesIndependentSnapshotsAndPreservesBothIterations()
        {
            var host = new Host();
            var first = Attach(host, 1);
            var second = Attach(host, 2);
            int firstCalls = 0;
            int secondCalls = 0;
            bool nested = false;
            first.Late = _ =>
            {
                firstCalls++;
                if (!nested)
                {
                    nested = true;
                    Dispatch();
                }
            };
            second.Late = _ => secondCalls++;
            Dispatch();
            Assert.That(firstCalls, Is.EqualTo(2));
            Assert.That(secondCalls, Is.EqualTo(2));
            Assert.That(host.Skills.Count, Is.EqualTo(2));
        }

        [Test]
        public void DispatchReplacementWithSameIdIsNotConsumedByTheOldSnapshot()
        {
            var host = new Host();
            var first = Attach(host, 1);
            var old = Attach(host, 2);
            int staleCalls = 0;
            int currentCalls = 0;
            Probe replacement = null;
            old.Late = _ => staleCalls++;
            first.Late = _ =>
            {
                first.Late = null;
                SkillManager.RemoveSkills(host, 2);
                Assert.That(_pool.CurStoreCount, Is.Zero, "Return is deferred until the outer dispatcher exits.");
                replacement = Attach(host, 2);
                replacement.Late = __ => currentCalls++;
            };
            Dispatch();
            Assert.That(replacement, Is.Not.SameAs(old));
            Assert.That(staleCalls + currentCalls, Is.Zero);
            Assert.That(_pool.CurStoreCount, Is.EqualTo(1));
            Dispatch();
            Assert.That(currentCalls, Is.EqualTo(1));
        }

        [Test]
        public void ClosingAnotherHostDoesNotDispatchANewHostFromTheSameSnapshot()
        {
            var firstHost = new Host();
            var oldHost = new Host();
            var newHost = new Host();
            var first = Attach(firstHost, 1);
            var old = Attach(oldHost, 1);
            Probe next = null;
            int oldCalls = 0;
            int newCalls = 0;
            old.Late = _ => oldCalls++;
            first.Late = _ =>
            {
                first.Late = null;
                SkillManager.CloseHost(oldHost);
                next = Attach(newHost, 1);
                next.Late = __ => newCalls++;
            };
            Dispatch();
            Assert.That(oldHost.Skills, Is.Empty);
            Assert.That(next, Is.Not.SameAs(old));
            Assert.That(oldCalls + newCalls, Is.Zero);
            Dispatch();
            Assert.That(newCalls, Is.EqualTo(1));
        }

        [Test]
        public void DispatchExceptionReturnsSnapshotsWithoutChangingBusinessFailure()
        {
            var host = new Host();
            var first = Attach(host, 1);
            var second = Attach(host, 2);
            var hosts = ListPool<IEquippableSkill>.Allocate();
            var skills = ListPool<(SkillBase skill, int version)>.Allocate();
            hosts.RecycleToPool();
            skills.RecycleToPool();
            var error = new InvalidOperationException("dispatch-marker");
            first.Late = _ =>
            {
                SkillManager.RemoveSkills(host, 1);
                Assert.That(_pool.CurStoreCount, Is.Zero);
                throw error;
            };
            Assert.That(Assert.Throws<InvalidOperationException>(Dispatch), Is.SameAs(error));
            Assert.That(_pool.CurStoreCount, Is.EqualTo(1));
            Assert.That(first.Releaser, Is.Null);
            var returnedHosts = ListPool<IEquippableSkill>.Allocate();
            var returnedSkills = ListPool<(SkillBase skill, int version)>.Allocate();
            Assert.That(returnedHosts, Is.SameAs(hosts));
            Assert.That(returnedSkills, Is.SameAs(skills));
            returnedHosts.RecycleToPool();
            returnedSkills.RecycleToPool();
            int calls = 0;
            second.Late = _ => calls++;
            Dispatch();
            Assert.That(calls, Is.EqualTo(1));
        }

        [Test]
        public void ShutdownInsideDispatchSkipsPeersAndFlushesOnlyAfterTheCallback()
        {
            var host = new Host();
            var first = Attach(host, 1);
            var second = Attach(host, 2);
            int peers = 0;
            second.Late = _ => peers++;
            first.Late = _ =>
            {
                SkillManager.Shutdown();
                Assert.That(_pool.CurStoreCount, Is.Zero);
            };
            Dispatch();
            Assert.That(peers, Is.Zero);
            Assert.That(host.Skills, Is.Empty);
            Assert.That(SkillManager.HostCount, Is.Zero);
            Assert.That(first.Releaser, Is.Null);
            Assert.Throws<ObjectDisposedException>(() => _pool.Allocate());
        }
    }
}
