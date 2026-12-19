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
            Assert.That(SkillManager.GetConfig(root.name), Is.SameAs(root));
            using var lease = independent.TakeResult();
            Assert.That(resources.GetDiagnostics().LeaseCount, Is.EqualTo(2));
            SkillManager.Shutdown();
            Assert.That(lease.Asset, Is.SameAs(root));
            Assert.That(resources.GetDiagnostics().LeaseCount, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator MissionLeaseFollowsItsRegistrationWhenAConstructorRenamesTheSource()
        {
            var original = _fixture.New<MissionsConfig>("original");
            var other = _fixture.New<MissionsConfig>("other");
            var registeredName = original.name;
            MissionManager.AddConfig(other);
            var row = _fixture.New<MissionConfigData>();
            row.parent = original;
            row.id = 1;
            row.missionTypeClassFullName = typeof(RegistrationMission).FullName;
            original.missions.Add(row);
            RegistrationMission.Construct = () => original.name = other.name;

            var load = _fixture.Track(MissionManager.LoadConfigAsync(_fixture.Resources, _fixture.Address("original")));
            yield return AddressablesDomainResourceFixture.Wait(() => load.IsCompleted, "mission registration");
            Assert.That(load.IsCompletedSuccessfully, Is.True, load.Exception?.ToString());
            Assert.That(original.name, Is.EqualTo(other.name));
            MissionManager.RemoveConfig(other.name);
            Assert.That(MissionManager.GetConfig(registeredName), Is.SameAs(original));
            Assert.That(_fixture.Resources.GetDiagnostics().LeaseCount, Is.EqualTo(1));
            MissionManager.RemoveConfig(registeredName);
            yield return AddressablesDomainResourceFixture.Wait(() => _fixture.Provider.Releases == 1, "mission release");
            AddressablesDomainResourceFixture.AssertQuiescent(_fixture.Resources);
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
            SkillManager.LoadConfig(system, _fixture.Address("skill"));
            SkillManager.LoadConfig(system, _fixture.Address("skill"));
            var buffLoad = _fixture.Track(BuffManager.LoadConfigAsync(system, _fixture.Address("buff")));
            var missionLoad = _fixture.Track(MissionManager.LoadConfigAsync(system, _fixture.Address("mission")));
            yield return AddressablesDomainResourceFixture.Wait(() => buffLoad.IsCompleted && missionLoad.IsCompleted, "domain root registration");
            Assert.That(buffLoad.IsCompletedSuccessfully, Is.True, buffLoad.Exception?.ToString());
            Assert.That(missionLoad.IsCompletedSuccessfully, Is.True, missionLoad.Exception?.ToString());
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
