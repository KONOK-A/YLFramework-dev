using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using YLFramework.Skill;

namespace YLFramework.Tests.Extensions.Domain
{
    [Category("YL.Module.Domain")]
    public class SkillLifecycleTests
    {
        private sealed class Host : IEquippableSkill
        {
            public Dictionary<int, SkillBase> Skills { get; } = new();
            internal Func<bool> AllowRelease;
            public bool CanRelease() => AllowRelease?.Invoke() ?? true;
        }
        public sealed class Probe : SkillBase
        {
            public int Updates;
            public int Completes;
            public int Interrupts;
            protected override void OnUpdate() => Updates++;
            protected override void OnReleaseComplete() => Completes++;
            protected override void OnInterrupt() => Interrupts++;
        }
        private static void Advance(SkillBase skill, float delta) => typeof(SkillBase).GetMethod("Advance", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(skill, new object[] { delta });

        private sealed class ReentrantSkill : SkillBase
        {
            internal Action OnStartRelease;
            internal Action DuringUpdate;
            internal Action DuringCheck;
            internal Action DuringCooling;
            internal int CooldownCompletions;
            internal int Completions;
            internal int Updates;

            protected override void OnRelease() => OnStartRelease?.Invoke();

            protected override void OnUpdate()
            {
                Updates++;
                DuringUpdate?.Invoke();
            }

            protected override bool IsComplete()
            {
                DuringCheck?.Invoke();
                return true;
            }

            protected override void OnCooling() => DuringCooling?.Invoke();
            protected override void OnCooldownComplete() => CooldownCompletions++;
            protected override void OnReleaseComplete() => Completions++;
        }

        [Test]
        public void RejectedReleaseUsesTheFirstDecisionWithoutCheckingTheHostTwice()
        {
            int checks = 0;
            int starts = 0;
            var skill = new Probe { Releaser = new Host { AllowRelease = () => ++checks > 1 } };
            skill.ReleaseStarted = _ => starts++;

            Assert.That(skill.Release(), Is.EqualTo(ReleaseSkillStatus.ReleaserCannotRelease));
            Assert.That(checks, Is.EqualTo(1));
            Assert.That(starts, Is.Zero);
            Assert.That(skill.IsReleasing, Is.False);
            Assert.That(skill.IsCooldown, Is.True);

            Assert.That(skill.Release(), Is.EqualTo(ReleaseSkillStatus.Success));
            Assert.That(checks, Is.EqualTo(2));
            Assert.That(starts, Is.EqualTo(1));
            Assert.That(skill.IsReleasing, Is.True);
        }

        [TestCase("Releasing")]
        [TestCase("OnUpdate")]
        [TestCase("IsComplete")]
        public void InterruptDuringAdvanceCannotAlsoFinishNaturally(string phase)
        {
            var skill = new ReentrantSkill { Releaser = new Host(), Duration = 0 };
            int interrupted = 0;
            int completed = 0;
            skill.Interrupted += _ => interrupted++;
            skill.ReleaseCompleted += _ => completed++;
            if (phase == "Releasing")
            {
                skill.Releasing += (_, __) => skill.Interrupt();
            }
            else if (phase == "OnUpdate")
            {
                skill.DuringUpdate = skill.Interrupt;
            }
            else if (phase == "IsComplete")
            {
                skill.DuringCheck = skill.Interrupt;
            }
            else
            {
                Assert.Fail("Unknown release phase " + phase);
            }

            skill.Release();
            Advance(skill, 1);
            Assert.That(interrupted, Is.EqualTo(1));
            Assert.That(completed, Is.Zero);
            Assert.That(skill.Completions, Is.EqualTo(1));
            Assert.That(skill.Updates, Is.EqualTo(phase == "Releasing" ? 0 : 1));
            Assert.That(skill.IsReleasing, Is.False);
        }

        [Test]
        public void ReleasingCallbackCannotAdvanceTheReplacementCast()
        {
            var skill = new ReentrantSkill { Releaser = new Host(), Duration = 0 };
            skill.Releasing = (_, __) =>
            {
                skill.Releasing = null;
                skill.Interrupt();
                skill.IsCooldown = true;
                Assert.That(skill.Release(), Is.EqualTo(ReleaseSkillStatus.Success));
            };
            skill.Release();
            Advance(skill, 1);
            Assert.That(skill.IsReleasing, Is.True);
            Assert.That(skill.Updates, Is.Zero);
            Assert.That(skill.Completions, Is.EqualTo(1));
            Advance(skill, 1);
            Assert.That(skill.IsReleasing, Is.False);
            Assert.That(skill.Completions, Is.EqualTo(2));
        }

        [Test]
        public void InterruptDuringOnReleaseDoesNotAnnounceAStaleStart()
        {
            var skill = new ReentrantSkill { Releaser = new Host() };
            int started = 0;
            skill.OnStartRelease = skill.Interrupt;
            skill.ReleaseStarted += _ => started++;
            skill.Release();
            Assert.That(started, Is.Zero);
            Assert.That(skill.Completions, Is.EqualTo(1));
        }

        [Test]
        public void DetachDuringIsCompleteRejectsStaleCompletion()
        {
            var skill = new ReentrantSkill { Releaser = new Host(), Duration = 0 };
            int completed = 0;
            skill.ReleaseCompleted += _ => completed++;
            skill.DuringCheck = () => skill.Releaser = null;
            skill.Release();
            Advance(skill, 1);
            Assert.That(completed, Is.Zero);
            Assert.That(skill.Completions, Is.Zero);
        }

        [TestCase("CooldownStarted")]
        [TestCase("Cooling")]
        [TestCase("OnCooling")]
        [TestCase("CooldownCompleted")]
        public void RecastingDuringCooldownCannotAdvanceTheReplacementCast(string phase)
        {
            var skill = new ReentrantSkill { Releaser = new Host(), CoolingTime = 0 };
            int cooling = 0;
            void Recast(string current)
            {
                if (current == phase)
                {
                    skill.IsCooldown = true;
                    Assert.That(skill.Release(), Is.EqualTo(ReleaseSkillStatus.Success));
                }
            }

            skill.CooldownStarted = _ => Recast("CooldownStarted");
            skill.Cooling = (_, __) => Recast("Cooling");
            skill.DuringCooling = () =>
            {
                cooling++;
                Recast("OnCooling");
            };
            skill.CooldownCompleted = _ => Recast("CooldownCompleted");

            Assert.That(skill.Release(), Is.EqualTo(ReleaseSkillStatus.Success));
            skill.Interrupt();
            Advance(skill, 1);

            Assert.That(skill.IsReleasing, Is.True);
            Assert.That(skill.IsCooldown, Is.False);
            Assert.That(skill.CooldownTimer, Is.Zero);
            Assert.That(cooling, Is.EqualTo(phase is "CooldownStarted" or "Cooling" ? 0 : 1));
            Assert.That(skill.CooldownCompletions, Is.EqualTo(phase == "CooldownCompleted" ? 0 : 1));
        }

        [Test]
        public void ReleaseCompletionThenCooldownStaysAtOneAndCompletesOnce()
        {
            var skill = new Probe { Releaser = new Host(), Duration = 1, CoolingTime = 2 };
            var completed = 0;
            var callbacks = new List<string>();
            skill.ReleaseStarted = current =>
            {
                Assert.That(current, Is.SameAs(skill));
                callbacks.Add("release");
            };
            skill.Releasing = (current, progress) =>
            {
                Assert.That(current, Is.SameAs(skill));
                Assert.That(progress, Is.EqualTo(1));
                callbacks.Add("releasing");
            };
            skill.ReleaseCompleted = current =>
            {
                Assert.That(current, Is.SameAs(skill));
                callbacks.Add("released");
            };
            skill.CooldownStarted = current =>
            {
                Assert.That(current, Is.SameAs(skill));
                callbacks.Add("cooldown");
            };
            skill.Cooling = (current, progress) =>
            {
                Assert.That(current, Is.SameAs(skill));
                Assert.That(progress, Is.InRange(0f, 1f));
                callbacks.Add("cooling");
            };
            skill.CooldownCompleted = current =>
            {
                Assert.That(current, Is.SameAs(skill));
                completed++;
                callbacks.Add("ready");
            };
            Assert.That(skill.Release(), Is.EqualTo(ReleaseSkillStatus.Success));
            Advance(skill, 1);
            Assert.That(skill.Completes, Is.EqualTo(1));
            Advance(skill, 1);
            Assert.That(skill.CooldownProgress, Is.EqualTo(0.5f));
            Advance(skill, 1);
            Advance(skill, 10);
            Assert.That(skill.CooldownProgress, Is.EqualTo(1));
            Assert.That(completed, Is.EqualTo(1));
            Assert.That(callbacks, Is.EqualTo(new[] { "release", "releasing", "released", "cooldown", "cooling", "cooling", "ready" }));
        }

        [Test]
        public void CancellationKeepsCooldownAndInterruptCompletesExactlyOnce()
        {
            var skill = new Probe { Releaser = new Host(), Duration = 5, CoolingTime = 2, ActiveCancellation = true };
            var interrupted = 0;
            skill.Interrupted = current =>
            {
                Assert.That(current, Is.SameAs(skill));
                interrupted++;
            };
            skill.Release();
            skill.Cancel();
            skill.Interrupt();
            Assert.That(skill.IsReleasing, Is.False);
            Assert.That(skill.IsCooldown, Is.False);
            Assert.That(skill.Interrupts, Is.EqualTo(1));
            Assert.That(skill.Completes, Is.EqualTo(1));
            Assert.That(interrupted, Is.EqualTo(1));
        }

        [Test]
        public void RemovingDuringProgressDoesNotContinueOldLeaseCallbacks()
        {
            var skill = new Probe { Releaser = new Host(), Duration = 1 };
            skill.Releasing = (_, __) => typeof(SkillBase).GetMethod("ClearRuntime", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(skill, null);
            skill.Release();
            Advance(skill, 2);
            Assert.That(skill.Updates, Is.Zero);
            Assert.That(skill.Completes, Is.Zero);
            Assert.That(skill.Releaser, Is.Null);
            Assert.That(skill.Releasing, Is.Null);
        }
        [Test]
        public void SkillMustOfferRealReleaseAndShutdownBoundaries()
        {
            var assembly = typeof(SkillBase).Assembly;
            var skill = assembly.GetType("YLFramework.Skill.SkillBase");
            Assert.That(skill, Is.Not.Null, "领域释放执行器尚未承接。");
            Assert.That(skill.GetMethod("Release"), Is.Not.Null);
            var manager = assembly.GetType("YLFramework.Skill.SkillManager");
            Assert.That(manager, Is.Not.Null, "宿主/池/三相位责任尚未接入。");
            Assert.That(manager.GetMethod("Shutdown"), Is.Not.Null);
        }
    }
}
