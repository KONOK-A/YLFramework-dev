using System;
using System.Reflection;
using Newtonsoft.Json;
using NUnit.Framework;
using YLFramework.Mission;

namespace YLFramework.Tests.Extensions.Domain
{
    [Category("YL.Module.Domain")]
    public class MissionConditionTests
    {
        [TestCase(CompareType.Equals, 3, 3, true)]
        [TestCase(CompareType.NotEquals, 2, 3, true)]
        [TestCase(CompareType.NotEquals, 3, 3, false)]
        [TestCase(CompareType.Greater, 4, 3, true)]
        [TestCase(CompareType.Greater, 3, 3, false)]
        [TestCase(CompareType.GreaterEqual, 3, 3, true)]
        [TestCase(CompareType.Less, 2, 3, true)]
        [TestCase(CompareType.Less, 3, 3, false)]
        [TestCase(CompareType.LessEqual, 3, 3, true)]
        public void FloatComparisonUsesEveryDeclaredOperator(CompareType comparison, float value, float target, bool expected)
        {
            var parameter = new MissionParameter { type = MissionParamType.Float, Value = value };
            var condition = new MissionCondition { target = target, compareType = comparison };
            condition.UpdateState(parameter);
            Assert.That(condition.IsMet, Is.EqualTo(expected));
        }

        [Test]
        public void ResetDoesNotNotifyOldParameterSubscribers()
        {
            var parameter = new MissionParameter { Value = 2f };
            var calls = 0;
            parameter.ValueChanged += _ => calls++;
            parameter.Reset();
            Assert.That(calls, Is.Zero);
            Assert.That(parameter.Value, Is.EqualTo(0f));
            parameter.Value = 3f;
            Assert.That(calls, Is.Zero);
        }

        [TestCase(nameof(MissionCondition.Met))]
        [TestCase(nameof(MissionCondition.ProgressValueChanged))]
        public void ConditionListenersCanSubscribeButCannotReplaceMissionBindings(string notification)
        {
            var type = typeof(MissionCondition);
            Assert.That(type.GetField(notification), Is.Null);
            var change = type.GetEvent(notification);
            Assert.That(change, Is.Not.Null);
            Assert.That(change.GetAddMethod(), Is.Not.Null);
            Assert.That(change.GetRemoveMethod(), Is.Not.Null);
        }

        [Test]
        public void ProgressSubscriberSeesNewMeetStateNotPreviousState()
        {
            var parameter = new MissionParameter { type = MissionParamType.Float };
            parameter.Value = 2;
            var condition = new MissionCondition { target = 2, compareType = CompareType.GreaterEqual };
            var seen = false;
            condition.ProgressValueChanged += value => seen = value.IsMet;
            condition.UpdateState(parameter);
            Assert.That(seen, Is.True);
        }

        [Test]
        public void RebindAndDisposeReturnExactParameterSubscription()
        {
            var parameter = new MissionParameter { name = "amount", type = MissionParamType.Float };
            var condition = new MissionCondition { paramName = "amount", target = 2, compareType = CompareType.Equals };
            condition.Bind(parameter);
            condition.Bind(parameter);
            var meet = 0;
            var updates = 0;
            condition.Met += () => meet++;
            condition.ProgressValueChanged += _ => updates++;
            parameter.Value = 2;
            Assert.That(meet, Is.EqualTo(1));
            Assert.That(updates, Is.EqualTo(1));
            condition.Dispose();
            parameter.Value = 3;
            parameter.Value = 2;
            Assert.That(meet, Is.EqualTo(1));
            Assert.That(condition.Param, Is.Null);
            Assert.That(condition.IsMet, Is.False);
        }

        [Test]
        public void ReentrantDisposeStopsCompletionForOldCondition()
        {
            var parameter = new MissionParameter { name = "amount" };
            var condition = new MissionCondition { paramName = "amount", target = 2, compareType = CompareType.Equals };
            condition.Bind(parameter);
            var calls = 0;
            condition.Met += () => calls++;
            condition.ProgressValueChanged += current => current.Dispose();
            parameter.Value = 2;
            Assert.That(calls, Is.Zero);
            Assert.That(condition.Param, Is.Null);
        }

        [Test]
        public void ParameterCloneDoesNotShareValuesOrCustomData()
        {
            var source = new MissionParameter { name = "amount" };
            source.Value = 9;
            var clone = source.CloneConfiguration();
            clone.Value = 2;
            Assert.That(source.Value, Is.EqualTo(9));
            JsonConvert.PopulateObject("{\"custom_data\":[\"clone-only\"]}", clone,
                new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Reuse });
            Assert.That(clone.ContainsCustomData("clone-only"), Is.True);
            Assert.That(source.ContainsCustomData("clone-only"), Is.False);
        }

        [Test]
        public void KnownHashCollisionIsRejectedRatherThanSharingAuthority()
        {
            Assert.That(MissionManager.StringToHash("costarring"), Is.EqualTo(MissionManager.StringToHash("liquid")));
            var remember = typeof(MissionManager).GetMethod("RememberKey", BindingFlags.Static | BindingFlags.NonPublic);
            try
            {
                remember.Invoke(null, new object[] { "costarring" });
                var error = Assert.Throws<TargetInvocationException>(() => remember.Invoke(null, new object[] { "liquid" }));
                Assert.That(error.InnerException, Is.InstanceOf<InvalidOperationException>());
                Assert.That(error.InnerException.Message, Does.Contain("costarring").And.Contain("liquid"));
            }
            finally
            {
                MissionManager.Shutdown();
            }
        }
    }
}
