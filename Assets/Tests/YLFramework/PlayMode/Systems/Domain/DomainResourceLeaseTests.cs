using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine.TestTools;
using YLFramework.Buff;
using YLFramework.Mission;
using YLFramework.Resource;
using YLFramework.Skill;

namespace YLFramework.Tests.Extensions.Domain
{
    [Category("YL.Resource.Addressables.Regression")]
    public class DomainResourceLeaseTests
    {
        private AddressablesDomainResourceFixture _fixture;
        private bool _ownsManagers;

        [UnityEngine.Scripting.Preserve]
        public sealed class RegistrationMission : MissionBase
        {
            internal static Action Construct;
            public RegistrationMission() => Construct?.Invoke();
        }

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _ownsManagers = false;
            _fixture = null;
            Assert.That(ResourceSystem.Current, Is.Null, "Do not take over another resource authority.");
            Assert.That(SkillManager.ConfigCount + BuffManager.ConfigCount + MissionManager.ConfigCount, Is.Zero);
            _ownsManagers = true;
            _fixture = new AddressablesDomainResourceFixture();
            yield return _fixture.Start();
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (!_ownsManagers)
                yield break;
            _ownsManagers = false;
            RegistrationMission.Construct = null;
            SkillManager.Shutdown();
            BuffManager.Shutdown();
            MissionManager.Shutdown();
            if (_fixture != null)
                yield return _fixture.Close();
        }

        [UnityTest]
        public IEnumerator ClosingDuringProvideCancelsOnlyOldRequestsAndAllowsANewSharedWaiter()
        {
            var root = _fixture.New<SkillsConfig>("shared");
            var resources = _fixture.Resources;
            var address = _fixture.Address("shared");
            _fixture.Provider.Delay = true;
            _fixture.Provider.Providing = () =>
            {
                _fixture.Provider.Providing = null;
                SkillManager.Shutdown();
            };

            var first = _fixture.Track(SkillManager.LoadConfigAsync(resources, address));
            var second = _fixture.Track(SkillManager.LoadConfigAsync(resources, address));
            using var independent = resources.AcquireAssetAsync<SkillsConfig>(address);
            yield return AddressablesDomainResourceFixture.Wait(() => first.IsCompleted && second.IsCompleted,
                "cancel both old waits before the provider completes");
            Assert.That(first.IsCanceled && second.IsCanceled, Is.True);
            Assert.That(independent.IsDone, Is.False);
            Assert.That(SkillManager.ConfigCount, Is.Zero);
            var next = _fixture.Track(SkillManager.LoadConfigAsync(resources, address));
            _fixture.Provider.Delay = false;
            _fixture.Provider.FinishPending();
            yield return AddressablesDomainResourceFixture.Wait(() => next.IsCompleted && independent.IsDone,
                "new manager generation and independent root");
            Assert.That(next.IsCompletedSuccessfully, Is.True, next.Exception?.ToString());
            Assert.That(next.Result, Is.SameAs(root));
            Assert.That(SkillManager.GetConfig(root.name), Is.SameAs(root));
            using var lease = independent.TakeResult();
            Assert.That(resources.GetDiagnostics().LeaseCount, Is.EqualTo(2));
            SkillManager.Shutdown();
            Assert.That(lease.Asset, Is.SameAs(root));
            Assert.That(resources.GetDiagnostics().LeaseCount, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator MissionConstructorCannotLoadAnUnfinishedRegistration()
        {
            var root = _fixture.New<MissionsConfig>("building");
            var row = _fixture.New<MissionConfigData>();
            row.parent = root;
            row.id = 1;
            row.missionTypeClassFullName = typeof(RegistrationMission).FullName;
            root.missions.Add(row);
            root.missions.Add(null);
            var system = _fixture.Resources;
            var address = _fixture.Address("building");
            using var request = system.AcquireAssetAsync<MissionsConfig>(address);
            yield return AddressablesDomainResourceFixture.Wait(() => request.IsDone, "preload mission root");
            var independent = _fixture.Hold(request.TakeResult());
            Exception reentrantError = null;
            int calls = 0;
            RegistrationMission.Construct = () =>
            {
                calls++;
                try
                {
                    MissionManager.LoadConfig(system, address);
                }
                catch (Exception error)
                {
                    reentrantError = error;
                }
            };

            Assert.Throws<InvalidOperationException>(() => MissionManager.LoadConfig(system, address));
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(reentrantError, Is.TypeOf<InvalidOperationException>());
            Assert.That(MissionManager.GetConfig(root.name), Is.Null);
            Assert.That(system.GetDiagnostics().LeaseCount, Is.EqualTo(1));

            RegistrationMission.Construct = null;
            root.missions.RemoveAt(1);
            Assert.That(MissionManager.LoadConfig(system, address), Is.SameAs(root));
            Assert.That(MissionManager.LoadConfig(system, address), Is.SameAs(root));
            Assert.That(MissionManager.GetMission(root.name, row.id), Is.Not.Null);
            Assert.That(system.GetDiagnostics().LeaseCount, Is.EqualTo(2));
            MissionManager.RemoveConfig(root.name);
            independent.Dispose();
            yield return AddressablesDomainResourceFixture.Wait(() => _fixture.Provider.Releases == 1, "mission release");
            AddressablesDomainResourceFixture.AssertQuiescent(system);
        }

        [Test]
        public void MissionConstructorCannotBorrowEarlierRowsBeforeRegistrationCommits()
        {
            var root = _fixture.New<MissionsConfig>("not-yet-ready");
            var first = _fixture.New<MissionConfigData>();
            first.id = 1;
            first.parent = root;
            first.missionTypeClassFullName = typeof(MissionBase).FullName;
            first.conditions.Add(new MissionCondition { paramName = "amount", target = 1 });
            root.parameters.Add(new MissionParameter { name = "amount", type = MissionParamType.Int });
            root.missions.Add(first);
            var second = _fixture.New<MissionConfigData>();
            second.id = 2;
            second.parent = root;
            second.missionTypeClassFullName = typeof(RegistrationMission).FullName;
            root.missions.Add(second);
            int key = MissionManager.StringToHash(root.name);
            int count = -1;
            MissionsConfig exposed = null;
            MissionBase earlier = null;
            int parameters = -1;
            RegistrationMission.Construct = () =>
            {
                count = MissionManager.ConfigCount;
                exposed = MissionManager.GetConfig(key);
                earlier = MissionManager.GetMission(root.name, first.id);
                parameters = MissionManager.GetAllParameters(root.name).Count;
            };

            Assert.That(MissionManager.AddConfig(root), Is.True);
            Assert.That(count, Is.Zero);
            Assert.That(exposed, Is.Null);
            Assert.That(earlier, Is.Null);
            Assert.That(parameters, Is.Zero);
            Assert.That(MissionManager.ConfigCount, Is.EqualTo(1));
            Assert.That(MissionManager.GetConfig(root.name), Is.SameAs(root));
            var mission = MissionManager.GetMission(key, first.id);
            Assert.That(mission.MissionConfig.conditions[0].Param, Is.SameAs(MissionManager.GetAllParameters(key)[0]));
        }

        [UnityTest]
        public IEnumerator MissionLeaseFollowsItsRegistrationWhenAConstructorRenamesTheSource()
        {
            var original = _fixture.New<MissionsConfig>("original");
            var other = _fixture.New<MissionsConfig>("other");
            var registeredName = original.name;
            Assert.That(MissionManager.AddConfig(other), Is.True);
            Assert.That(MissionManager.AddConfig(other), Is.False);
            var row = _fixture.New<MissionConfigData>();
            row.parent = original;
            row.id = 1;
            row.missionTypeClassFullName = typeof(RegistrationMission).FullName;
            original.missions.Add(row);
            RegistrationMission.Construct = () => original.name = other.name;

            var load = _fixture.Track(MissionManager.LoadConfigAsync(_fixture.Resources, _fixture.Address("original")));
            yield return AddressablesDomainResourceFixture.Wait(() => load.IsCompleted, "mission registration");
            Assert.That(load.IsCompletedSuccessfully, Is.True, load.Exception?.ToString());
            Assert.That(load.Result, Is.SameAs(original));
            Assert.That(original.name, Is.EqualTo(other.name));
            MissionManager.RemoveConfig(other.name);
            Assert.That(MissionManager.GetConfig(registeredName), Is.SameAs(original));
            Assert.That(_fixture.Resources.GetDiagnostics().LeaseCount, Is.EqualTo(1));
            MissionManager.RemoveConfig(registeredName);
            yield return AddressablesDomainResourceFixture.Wait(() => _fixture.Provider.Releases == 1, "mission release");
            AddressablesDomainResourceFixture.AssertQuiescent(_fixture.Resources);
        }

        [UnityTest]
        public IEnumerator LoadingADirectRegistrationDoesNotTransferItsOwnership()
        {
            var root = _fixture.New<SkillsConfig>("external");
            Assert.That(SkillManager.AddConfig(root), Is.True);
            var load = _fixture.Track(SkillManager.LoadConfigAsync(_fixture.Resources, _fixture.Address("external")));
            yield return AddressablesDomainResourceFixture.Wait(() => load.IsCompleted, "direct root lookup");
            Assert.That(load.IsCompletedSuccessfully, Is.True, load.Exception?.ToString());
            Assert.That(load.Result, Is.SameAs(root));
            yield return AddressablesDomainResourceFixture.Wait(() => _fixture.Provider.Releases == 1, "duplicate lease");
            Assert.That(SkillManager.GetConfig(root.name), Is.SameAs(root));
            Assert.That(_fixture.Resources.GetDiagnostics().LeaseCount, Is.Zero);
            SkillManager.RemoveConfig(root);
            Assert.That(SkillManager.GetConfig(root.name), Is.Null);
        }

        [UnityTest]
        public IEnumerator ManagersOwnOnlyTheirRootLeasesAndReturnThemOnShutdown()
        {
            var skill = _fixture.New<SkillsConfig>("skill");
            var buff = _fixture.New<BuffsConfig>("buff");
            var mission = _fixture.New<MissionsConfig>("mission");
            var system = _fixture.Resources;
            using var request = system.AcquireAssetAsync<SkillsConfig>(_fixture.Key("skill"));
            yield return AddressablesDomainResourceFixture.Wait(() => request.IsDone, "independent skill root");
            Assert.That(request.Status, Is.EqualTo(ResourceRequestStatus.Succeeded), request.Error?.ToString());
            var independent = _fixture.Hold(request.TakeResult());
            Assert.That(SkillManager.LoadConfig(system, _fixture.Address("skill")), Is.SameAs(skill));
            Assert.That(SkillManager.LoadConfig(system, _fixture.Address("skill")), Is.SameAs(skill));
            var buffLoad = _fixture.Track(BuffManager.LoadConfigAsync(system, _fixture.Address("buff")));
            var missionLoad = _fixture.Track(MissionManager.LoadConfigAsync(system, _fixture.Address("mission")));
            yield return AddressablesDomainResourceFixture.Wait(() => buffLoad.IsCompleted && missionLoad.IsCompleted, "domain root registration");
            Assert.That(buffLoad.IsCompletedSuccessfully, Is.True, buffLoad.Exception?.ToString());
            Assert.That(missionLoad.IsCompletedSuccessfully, Is.True, missionLoad.Exception?.ToString());
            Assert.That(buffLoad.Result, Is.SameAs(buff));
            Assert.That(missionLoad.Result, Is.SameAs(mission));
            Assert.That(SkillManager.AddConfig(skill), Is.False);
            Assert.That(BuffManager.AddConfig(buff), Is.False);
            Assert.That(MissionManager.AddConfig(mission), Is.False);
            Assert.That(BuffManager.GetConfig(buff.name), Is.SameAs(buff));
            Assert.That(MissionManager.GetConfig(mission.name), Is.SameAs(mission));
            Assert.That(system.GetDiagnostics().LeaseCount, Is.EqualTo(4), "Repeated registration must not retain an extra manager lease.");
            SkillManager.Shutdown();
            Assert.That(SkillManager.GetConfig(skill.name), Is.Null);
            Assert.That(independent.Asset, Is.SameAs(skill));
            Assert.That(_fixture.Provider.Releases, Is.Zero, "An independent lease still owns the skill root.");
            independent.Dispose();
            yield return AddressablesDomainResourceFixture.Wait(() => _fixture.Provider.Releases == 1, "independent skill release");
            BuffManager.Shutdown();
            MissionManager.Shutdown();
            yield return AddressablesDomainResourceFixture.Wait(() => _fixture.Provider.Releases == 3 && AddressablesDomainResourceFixture.IsQuiescent(system), "domain root cleanup");
            AddressablesDomainResourceFixture.AssertQuiescent(system);
            Assert.That(ResourceSystem.Current, Is.SameAs(system), "Domain shutdown must not stop the resource authority.");
            Assert.That(system.IsAvailable, Is.True);
        }
    }
}
