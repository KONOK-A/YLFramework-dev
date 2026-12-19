using System;
using System.Collections.Generic;
using System.Collections;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using YLFramework.Audio;
using YLFramework.Pooling;

namespace YLFramework.Tests.Audio
{
    public class AudioNamedLoadingTests
    {
        private AudioTestSettings _settings;
        private AudioClip _clip;
        private Provider _provider;
        private string _backgroundPath;

        [SetUp]
        public void SetUp()
        {
            _settings = new AudioTestSettings();
            _clip = AudioClip.Create("named", 44100, 1, 44100, false);
            _provider = new Provider(_clip);
        }
        [TearDown]
        public void TearDown()
        {
            _settings.Dispose();
            if (_backgroundPath != null)
            {
                AssetDatabase.DeleteAsset(_backgroundPath);
            }

            UnityEngine.Object.DestroyImmediate(_clip);
        }

        private sealed class Owner : IDisposable
        {
            internal int Releases;
            internal Action Release;
            public void Dispose()
            {
                Releases++;
                Release?.Invoke();
            }
        }
        private sealed class Provider : IAudioClipProvider
        {
            internal readonly Dictionary<string, Action<AudioClipLease, Exception>> Pending = new Dictionary<string, Action<AudioClipLease, Exception>>();
            internal readonly List<Owner> Owners = new List<Owner>();
            private readonly AudioClip _clip;
            internal int Loads;
            internal bool Immediate;
            internal Action OnLoad;
            public bool CanCache => true;
            internal Provider(AudioClip clip)
            {
                _clip = clip;
            }
            public AudioClipLease Load(string key)
            {
                Loads++;
                OnLoad?.Invoke();
                var owner = new Owner();
                Owners.Add(owner);
                return new AudioClipLease(_clip, owner);
            }
            public void LoadAsync(string key, Action<AudioClipLease, Exception> completed, Action<float> progress)
            {
                if (Immediate)
                {
                    completed(Load(key), null);
                    return;
                }
                Loads++;
                Pending.Add(key, completed);
                progress(.4f);
            }
            internal AudioClipLease Complete(string key, Exception error = null)
            {
                var owner = new Owner();
                Owners.Add(owner);
                var lease = error == null ? new AudioClipLease(_clip, owner) : null;
                Pending[key](lease, error);
                return lease;
            }
        }
        private AudioClipAddress Address(string key) => new AudioClipAddress(_provider, key);

        [TestCase(false)]
        [TestCase(true)]
        public void ReentrantSoundSettingsKeepLatest(bool restart)
        {
            var original = AudioKit.Settings;
            AudioHandle current = default;
            AudioPlayRequest pending = null;
            original.IsSoundOn.Register(enabled =>
            {
                if (enabled)
                {
                    return;
                }
                if (restart)
                {
                    AudioKit.Shutdown();
                }
                AudioKit.Settings.IsSoundOn.Value = true;
                current = AudioKit.PlaySound(_clip, AudioSoundOptions.MusicDefaults);
                pending = AudioKit.PlaySoundAsync(Address("reopened"), AudioSoundOptions.MusicDefaults);
            });

            var old = AudioKit.PlaySound(_clip, AudioSoundOptions.MusicDefaults);
            original.IsSoundOn.Value = false;
            Assert.That(AudioKit.Settings.IsSoundOn.Value, Is.True);
            Assert.That(current.IsValid, Is.True);
            Assert.That(old.IsValid, Is.EqualTo(!restart));
            Assert.That(pending.State, Is.EqualTo(AudioPlayState.Loading));
            _provider.Complete("reopened");
            Assert.That(pending.State, Is.EqualTo(AudioPlayState.Started));
            old.Stop();
            Assert.That(current.IsValid, Is.True);
            Assert.That(pending.Handle.IsValid, Is.True);
            pending.Cancel();
            Assert.That(_provider.Owners[0].Releases, Is.EqualTo(1));
        }

        [TestCase(AudioCategory.Sound, false)]
        [TestCase(AudioCategory.Sound, true)]
        [TestCase(AudioCategory.Voice, false)]
        [TestCase(AudioCategory.Voice, true)]
        public void ReentrantCategoryMixPreservesTheNewestValues(AudioCategory category, bool mute)
        {
            var settings = AudioKit.Settings;
            bool sound = category == AudioCategory.Sound;
            var volume = sound ? settings.SoundVolume : settings.VoiceVolume;
            var muted = sound ? settings.IsSoundMuted : settings.IsVoiceMuted;
            int notifications = 0;
            if (mute)
            {
                muted.Register(value =>
                {
                    notifications++;
                    if (value)
                    {
                        muted.Value = false;
                    }
                });
            }
            else
            {
                volume.Register(value =>
                {
                    notifications++;
                    if (value == .25f)
                    {
                        volume.Value = .75f;
                    }
                });
            }

            using var channel = AudioKit.RegisterChannel("settings", category);
            channel.Volume = .5f;
            var local = channel.Play(_clip, AudioSoundOptions.MusicDefaults);
            var standard = sound ? AudioKit.PlaySound(_clip, AudioSoundOptions.MusicDefaults) : AudioKit.PlayVoice(_clip, loop: true);
            if (mute)
            {
                muted.Value = true;
            }
            else
            {
                volume.Value = .25f;
            }

            Assert.That(notifications, Is.EqualTo(2));
            Assert.That(standard.Voice.Source.mute, Is.False);
            Assert.That(local.Voice.Source.mute, Is.False);
            Assert.That(standard.Voice.Source.volume, Is.EqualTo(mute ? 1f : .75f).Within(.0001f));
            Assert.That(local.Voice.Source.volume, Is.EqualTo(mute ? .5f : .375f).Within(.0001f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DeferredStartPreservesException(bool exclusive)
        {
            var expected = new InvalidOperationException("deferred Voice start");
            AudioKit.Settings.IsVoiceOn.Value = false;
            int starts = 0;
            int finishes = 0;
            void Start(AudioClip clip, AudioHandle handle)
            {
                starts++;
                throw expected;
            }

            using var channel = exclusive ? AudioKit.RegisterChannel("deferred", AudioCategory.Voice) : null;
            var address = Address("deferred");
            var request = exclusive
                ? channel.PlayAsync(address, onStarted: Start, onFinished: (_, __) => finishes++)
                : AudioKit.PlayVoiceAsync(address, onStarted: Start, onFinished: (_, __) => finishes++);
            _provider.Complete("deferred");
            Assert.That(request.State, Is.EqualTo(AudioPlayState.Accepted));
            Assert.That(request.HasStarted, Is.False);
            Assert.That(_provider.Owners[0].Releases, Is.Zero);
            var failure = Assert.Throws<AggregateException>(() => AudioKit.Settings.IsVoiceOn.Value = true);
            Assert.That(failure.Flatten().InnerExceptions, Has.Member(expected));
            Assert.That(request.EndReason, Is.EqualTo(AudioPlayEnd.Failed));
            Assert.That(request.HasStarted, Is.True);
            Assert.That(request.Handle.IsValid, Is.False);
            Assert.That(starts, Is.EqualTo(1));
            Assert.That(finishes, Is.Zero);
            request.Cancel();
            request.Dispose();
            Assert.That(_provider.Owners[0].Releases, Is.EqualTo(1));
            Assert.That(request.Error, Is.SameAs(expected));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DeferredMusicFailureAfterToggleEndsOriginalRequest(bool reopen)
        {
            var enabled = AudioKit.Settings.IsMusicOn;
            enabled.Value = false;
            var expected = new InvalidOperationException("deferred Music start");
            int starts = 0;
            int finishes = 0;
            var request = AudioKit.PlayMusicAsync(Address("deferred-music"), onStarted: (_, __) =>
            {
                starts++;
                enabled.Value = false;
                if (reopen)
                {
                    enabled.Value = true;
                }
                throw expected;
            }, onFinished: (_, __) => finishes++);
            _provider.Complete("deferred-music");
            Assert.That(request.State, Is.EqualTo(AudioPlayState.Accepted));
            Assert.That(_provider.Owners[0].Releases, Is.Zero);

            var failure = Assert.Throws<AggregateException>(() => enabled.Value = true);
            Assert.That(failure.Flatten().InnerExceptions, Has.Member(expected));
            Assert.That(request.Error, Is.SameAs(expected));
            Assert.That(request.EndReason, Is.EqualTo(AudioPlayEnd.Failed));
            Assert.That(request.IsDone, Is.True);
            Assert.That(request.Handle.IsValid, Is.False);
            Assert.That(_provider.Owners[0].Releases, Is.EqualTo(1));
            enabled.Value = true;
            Assert.That(AudioKit.Music.IsValid, Is.False);
            request.Cancel();
            request.Dispose();
            Assert.That(starts, Is.EqualTo(1));
            Assert.That(finishes, Is.Zero);
            Assert.That(_provider.Owners[0].Releases, Is.EqualTo(1));
        }

        [Test]
        public void DeferredMusicFailurePreservesTheNestedTransitionAndBothLeaseLifetimes()
        {
            var enabled = AudioKit.Settings.IsMusicOn;
            enabled.Value = false;
            var expected = new InvalidOperationException("nested Music start");
            int oldFinishes = 0;
            int newFinishes = 0;
            AudioHandle next = default;
            var request = AudioKit.PlayMusicAsync(Address("outgoing"), onStarted: (_, __) =>
            {
                next = AudioKit.CrossFadeMusicNamed(Address("incoming"), new MusicTransition(1f),
                    AudioSoundOptions.Defaults, onFinished: (clip, handle) => newFinishes++);
                throw expected;
            }, onFinished: (_, __) => oldFinishes++);
            _provider.Complete("outgoing");
            Assert.That(request.State, Is.EqualTo(AudioPlayState.Accepted));

            var failure = Assert.Throws<AggregateException>(() => enabled.Value = true);
            Assert.That(failure.Flatten().InnerExceptions, Has.Member(expected));
            Assert.That(request.Error, Is.SameAs(expected));
            Assert.That(AudioKit.Music, Is.EqualTo(next));
            Assert.That(next.IsValid, Is.True);
            Assert.That(request.Handle.IsValid, Is.True);
            Assert.That(_provider.Owners[0].Releases, Is.Zero);
            AudioManager.Instance.MusicPlayback.Tick(1f, 1f);
            Assert.That(request.EndReason, Is.EqualTo(AudioPlayEnd.Replaced));
            Assert.That(oldFinishes, Is.Zero);
            Assert.That(_provider.Owners[0].Releases, Is.EqualTo(1));
            Assert.That(next.IsValid, Is.True);
            Assert.That(_provider.Owners[1].Releases, Is.Zero);
            next.Voice.Source.Stop();
            next.Voice.CheckFinished();
            next.Stop();
            request.Dispose();
            Assert.That(newFinishes, Is.EqualTo(1));
            Assert.That(_provider.Owners[0].Releases, Is.EqualTo(1));
            Assert.That(_provider.Owners[1].Releases, Is.EqualTo(1));
        }

        [TestCase(nameof(AudioKit.PlaySound))]
        [TestCase(nameof(AudioKit.PlaySoundAt))]
        [TestCase(nameof(AudioKit.PlaySoundFollowing))]
        [TestCase(nameof(AudioKit.PlayRandomSound))]
        [TestCase(nameof(AudioKit.PlayWeightedRandomSound))]
        [TestCase(nameof(AudioKit.PlaySoundNamed))]
        [TestCase(nameof(AudioKit.PlaySoundAsync))]
        public void SoundCallbackSlotsFollowPlaybackOrder(string method)
        {
            var parameters = typeof(AudioKit).GetMethod(method).GetParameters();
            Assert.That(parameters[^2].Name, Is.EqualTo("onStarted"));
            Assert.That(parameters[^1].Name, Is.EqualTo("onFinished"));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void SoundCallbacksReportStartThenNaturalEndExactlyOnce(int source)
        {
            var events = new List<string>();
            void Started(AudioClip clip, AudioHandle handle)
            {
                Assert.That(clip, Is.SameAs(_clip));
                Assert.That(handle.IsValid, Is.True);
                events.Add("started");
            }
            void Finished(AudioClip clip, AudioHandle handle)
            {
                Assert.That(clip, Is.SameAs(_clip));
                Assert.That(handle.IsValid, Is.True);
                events.Add("finished");
            }

            AudioHandle handle;
            if (source == 0)
            {
                handle = AudioKit.PlaySound(_clip, onStarted: Started, onFinished: Finished);
            }
            else if (source == 1)
            {
                handle = AudioKit.PlaySoundNamed(Address("sync"), onStarted: Started, onFinished: Finished);
            }
            else
            {
                var request = AudioKit.PlaySoundAsync(Address("async"), onStarted: Started, onFinished: Finished);
                Assert.That(events, Is.Empty);
                _provider.Complete("async");
                handle = request.Handle;
            }

            Assert.That(events, Is.EqualTo(new[] { "started" }));
            handle.Voice.Source.Stop();
            handle.Voice.CheckFinished();
            handle.Stop();
            Assert.That(events, Is.EqualTo(new[] { "started", "finished" }));
            Assert.That(handle.IsValid, Is.False);
            if (source != 0)
            {
                Assert.That(_provider.Owners[0].Releases, Is.EqualTo(1));
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void NamedTransitionUsesCapturedClockCurveAndOptions(bool asynchronous)
        {
            var original = AudioKit.PlayMusic(_clip);
            var transition = new MusicTransition(2f, ignoreTimeScale: false, curve: AudioCrossfadeCurve.Linear);
            var options = AudioSoundOptions.MusicDefaults;
            options.Volume = .8f;
            int starts = 0;
            int finishes = 0;
            AudioHandle target;
            if (asynchronous)
            {
                var request = AudioKit.CrossFadeMusicAsync(Address("music"), transition, options,
                    onStarted: (_, __) => starts++, onFinished: (_, __) => finishes++);
                Assert.That(AudioKit.Music, Is.EqualTo(original));
                Assert.That(starts, Is.Zero);
                options.Volume = .2f;
                _provider.Complete("music");
                target = request.Handle;
            }
            else
            {
                target = AudioKit.CrossFadeMusicNamed(Address("music"), transition, options,
                    onStarted: (_, __) => starts++, onFinished: (_, __) => finishes++);
            }

            Assert.That(starts, Is.EqualTo(1));
            var playback = AudioManager.Instance.MusicPlayback;
            Assert.That(playback.ActiveCurve, Is.EqualTo(AudioCrossfadeCurve.Linear));
            playback.Tick(0f, 1f);
            Assert.That(target.Voice.Source.volume, Is.Zero);
            original.Pause();
            playback.Tick(1f, 1f);
            Assert.That(target.Voice.Source.volume, Is.Zero);
            original.Resume();
            playback.Tick(1f, 1f);
            Assert.That(target.Voice.Source.volume, Is.EqualTo(.4f).Within(.0001f));
            Assert.That(original.Voice.Source.volume, Is.EqualTo(.5f).Within(.0001f));
            playback.Tick(1f, 1f);
            Assert.That(original.IsValid, Is.False);
            Assert.That(_provider.Owners[0].Releases, Is.Zero);
            target.Stop();
            Assert.That(finishes, Is.Zero);
            Assert.That(_provider.Owners[0].Releases, Is.EqualTo(1));
        }

        private AudioPlayRequest Waiting(AudioCategory category, AudioChannel channel = null, Action<AudioClip, AudioHandle> started = null)
        {
            _backgroundPath = "Assets/Tests/YLFramework/Fixtures/Audio/ReentryData-" + Guid.NewGuid().ToString("N") + ".wav";
            const int Samples = 44100 * 120;
            using (var writer = new BinaryWriter(File.Create(global::YLFramework.Testing.PackageTestPaths.Physical(_backgroundPath))))
            {
                writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + Samples * 2);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(44100);
                writer.Write(88200);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
                writer.Write(Samples * 2);
                writer.Write(new byte[Samples * 2]);
            }
            AssetDatabase.ImportAsset(_backgroundPath, ImportAssetOptions.ForceSynchronousImport);
            var importer = (AudioImporter)AssetImporter.GetAtPath(_backgroundPath);
            importer.loadInBackground = true;
            var settings = importer.defaultSampleSettings;
            settings.preloadAudioData = false;
            settings.loadType = AudioClipLoadType.DecompressOnLoad;
            settings.compressionFormat = AudioCompressionFormat.PCM;
            importer.defaultSampleSettings = settings;
            importer.SaveAndReimport();
            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(_backgroundPath);
            if (clip.loadState == AudioDataLoadState.Loaded)
            {
                Assert.IsTrue(clip.UnloadAudioData());
            }

            _provider = new Provider(clip);
            var request = channel != null ? channel.PlayAsync(Address("waiting")) : category == AudioCategory.Sound ?
                AudioKit.PlaySoundAsync(Address("waiting"), onStarted: started) : AudioKit.PlayMusicAsync(Address("waiting"), onStarted: started);
            _provider.Complete("waiting");
            Assert.AreEqual(AudioPlayState.Ready, request.State, "Real background audio must remain in the data-wait phase for this synchronous reentry test.");
            return request;
        }

        [UnityTest]
        public IEnumerator UpdateSnapshotSurvivesCancellationAndNewPendingFromStarted()
            => UpdateSnapshotReentry(false, false);

        [UnityTest]
        public IEnumerator UpdateSnapshotSurvivesShutdownAndNewSessionFromStarted()
            => UpdateSnapshotReentry(true, false);

        [UnityTest]
        public IEnumerator UpdateSnapshotReturnsItsBufferWhenStartedThrows()
            => UpdateSnapshotReentry(false, true);

        private IEnumerator UpdateSnapshotReentry(bool shutdown, bool fail)
        {
            AudioKit.ClipCacheCapacity = 0;
            AudioPlayRequest peer = null;
            AudioPlayRequest created = null;
            Action update = null;
            int starts = 0;
            var first = Waiting(AudioCategory.Sound, started: (_, __) =>
            {
                starts++;
                if (shutdown)
                {
                    AudioKit.Shutdown();
                }
                else
                {
                    peer.Cancel();
                }
                created = AudioKit.PlaySoundAsync(Address("new"));
                update(); // reentrant Update must not clear or overwrite its outer snapshot.
                if (fail)
                {
                    throw new InvalidOperationException("pending-update-start-failure");
                }
            });
            peer = AudioKit.PlaySoundAsync(Address("peer"));
            var manager = AudioManager.Instance;
            update = (Action)Delegate.CreateDelegate(typeof(Action), manager,
                typeof(AudioManager).GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance));
            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(_backgroundPath);
            double timeout = EditorApplication.timeSinceStartup + 10;
            while (clip.loadState != AudioDataLoadState.Loaded && EditorApplication.timeSinceStartup < timeout)
            {
                yield return null;
            }
            Assert.That(clip.loadState, Is.EqualTo(AudioDataLoadState.Loaded), "Use the real background load, not a forged request state.");
            Assert.That(first.State, Is.EqualTo(AudioPlayState.Ready), "Editor does not automatically advance the MonoBehaviour Update.");
            var buffer = ListPool<AudioPlayRequest>.Allocate();
            buffer.RecycleToPool();
            update();
            Assert.That(starts, Is.EqualTo(1));
            if (fail)
            {
                Assert.That(first.Error, Is.TypeOf<InvalidOperationException>());
                Assert.That(first.Error.Message, Is.EqualTo("pending-update-start-failure"));
            }
            Assert.That(peer.EndReason, Is.EqualTo(shutdown ? AudioPlayEnd.Shutdown : AudioPlayEnd.Canceled));
            Assert.That(created, Is.Not.Null);
            Assert.That(created.State, Is.EqualTo(AudioPlayState.Loading));
            var returned = ListPool<AudioPlayRequest>.Allocate();
            Assert.That(returned, Is.SameAs(buffer), "Normal, exceptional and nested exits must return the original snapshot.");
            Assert.That(returned, Is.Empty);
            returned.RecycleToPool();
            AudioKit.StopAllSound();
            Assert.That(_provider.Owners[0].Releases, Is.EqualTo(1));
            Assert.That(_provider.Complete("peer").IsReleased, Is.True);
            Assert.That(_provider.Owners[1].Releases, Is.EqualTo(1));
            Assert.That(_provider.Complete("new").IsReleased, Is.True);
            Assert.That(_provider.Owners[2].Releases, Is.EqualTo(1));
        }

        [Test]
        public void StopSoundUsesEntrySnapshotsBeforePendingResourceRelease()
        {
            var pending = Waiting(AudioCategory.Sound);
            AudioHandle created = default;
            _provider.Owners[0].Release = () => created = AudioKit.PlaySound(_clip, AudioSoundOptions.MusicDefaults);
            AudioKit.StopAllSound();
            Assert.AreEqual(AudioPlayEnd.Stopped, pending.EndReason);
            Assert.IsTrue(created.IsValid);
        }

        [Test]
        public void OldStopCannotEnterSessionCreatedDuringPendingRelease()
        {
            var pending = Waiting(AudioCategory.Music);
            AudioHandle current = default;
            _provider.Owners[0].Release = () =>
            {
                AudioKit.Shutdown();
                current = AudioKit.PlayMusic(_clip);
            };
            AudioKit.StopMusic();
            Assert.IsTrue(current.IsValid);
            Assert.AreEqual(AudioPlayEnd.Stopped, pending.EndReason);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ChannelStopAndDirectReplacementDoNotOverrideReleaseReentry(bool replace)
        {
            var channel = AudioKit.RegisterChannel("pending-stop");
            var pending = Waiting(AudioCategory.Music, channel);
            AudioHandle created = default;
            _provider.Owners[0].Release = () => created = channel.Play(_clip);
            if (replace)
            {
                Assert.IsFalse(channel.Play(_clip).IsValid);
            }
            else
            {
                channel.Stop();
            }

            Assert.AreEqual(replace ? AudioPlayEnd.Replaced : AudioPlayEnd.Stopped, pending.EndReason);
            Assert.IsTrue(created.IsValid);
        }

        [Test]
        public void UnrelatedVoiceStopCannotInvalidateNewMusicLoading()
        {
            Waiting(AudioCategory.Music);
            _provider.Owners[0].Release = AudioKit.StopVoice;
            var next = AudioKit.PlayMusicAsync(Address("next"));
            Assert.AreEqual(AudioPlayState.Loading, next.State);
            Assert.IsTrue(_provider.Pending.ContainsKey("next"));
        }

        [Test]
        public void SameTopologyStopDuringReplacementCleanupInvalidatesOuterPending()
        {
            Waiting(AudioCategory.Music);
            _provider.Owners[0].Release = AudioKit.StopMusic;
            var next = AudioKit.PlayMusicAsync(Address("stopped-during-admission"));
            Assert.IsTrue(next.IsDone);
            Assert.IsFalse(_provider.Pending.ContainsKey("stopped-during-admission"));
        }

        [Test]
        public void SynchronousProducerFailureNotifiesItsReenteredWaiter()
        {
            AudioPlayRequest inner = null;
            var failure = new InvalidOperationException("sync producer failure");
            _provider.OnLoad = () =>
            {
                inner = AudioKit.PlaySoundAsync(Address("sync-failure"));
                throw failure;
            };
            Assert.AreSame(failure, Assert.Throws<InvalidOperationException>(() => AudioKit.AcquireClip(Address("sync-failure"))));
            Assert.AreEqual(AudioPlayEnd.Failed, inner.EndReason);
            Assert.AreSame(failure, inner.Error);
            Assert.IsFalse(inner.Handle.IsValid);
        }

        [Test]
        public void CancelDuringOldResourceReleasePreventsNewCommit()
        {
            AudioKit.PlayMusicNamed(Address("old"));
            var next = AudioKit.PlayMusicAsync(Address("new"));
            _provider.Owners[0].Release = next.Cancel;
            _provider.Complete("new");
            Assert.AreEqual(AudioPlayEnd.Canceled, next.EndReason);
            Assert.IsFalse(next.Handle.IsValid);
            Assert.IsFalse(next.HasStarted);
            Assert.AreEqual(1, _provider.Owners[1].Releases);
        }

        [Test]
        public void IdleEvictionCannotUnloadResourceReacquiredByEarlierRelease()
        {
            AudioKit.ClipCacheCapacity = 2;
            AudioKit.ClipCacheIdleSeconds = 100;
            AudioKit.AcquireClip(Address("one")).Dispose();
            AudioKit.AcquireClip(Address("two")).Dispose();
            AudioClipLease reentered = null;
            _provider.Owners[0].Release = () => reentered = AudioKit.AcquireClip(Address("two"));
            AudioKit.ClipCacheCapacity = 0;
            Assert.NotNull(reentered);
            Assert.AreEqual(0, _provider.Owners[1].Releases);
            reentered.Dispose();
            Assert.AreEqual(1, _provider.Owners[1].Releases);
        }

        [Test]
        public void SynchronousProducerNotifiesReenteredAsynchronousWaiter()
        {
            AudioPlayRequest inner = null;
            _provider.OnLoad = () => inner = AudioKit.PlaySoundAsync(Address("sync"), AudioSoundOptions.MusicDefaults);
            var acquired = AudioKit.AcquireClip(Address("sync"));
            Assert.AreEqual(1, _provider.Loads);
            Assert.IsTrue(inner.Handle.IsValid);
            acquired.Dispose();
            Assert.AreEqual(0, _provider.Owners[0].Releases);
            inner.Cancel();
            Assert.AreEqual(1, _provider.Owners[0].Releases);
        }

        [Test]
        public void StartedFailureKeepsStableErrorAndSharedPeerWhileEachOwnerReturnsOnce()
        {
            var expected = new InvalidOperationException("started failure");
            var failed = AudioKit.PlaySoundAsync(Address("shared-failure"), onStarted: (_, __) => throw expected);
            var peer = AudioKit.PlaySoundAsync(Address("shared-failure"), AudioSoundOptions.MusicDefaults);
            _provider.Complete("shared-failure");
            Assert.AreEqual(AudioPlayEnd.Failed, failed.EndReason);
            Assert.AreSame(expected, failed.Error);
            Assert.IsTrue(peer.Handle.IsValid);
            Assert.AreEqual(0, _provider.Owners[0].Releases);
            peer.Cancel();
            Assert.AreEqual(1, _provider.Owners[0].Releases);
        }

        [Test]
        public void DisposedChannelEndsPermanentPendingAndOriginalCategoryIdentityRemainsIndependent()
        {
            var old = AudioKit.RegisterChannel("owner");
            var pending = old.PlayAsync(Address("permanent"));
            old.Dispose();
            Assert.AreEqual(AudioPlayEnd.Stopped, pending.EndReason);
            var current = AudioKit.RegisterChannel("owner");
            var handle = current.Play(_clip);
            _provider.Complete("permanent");
            Assert.IsTrue(handle.IsValid);
            Assert.AreEqual(1, _provider.Owners[0].Releases);
        }

        [Test]
        public void ProviderAndFullKeyKeepSameClipOwnershipSeparate()
        {
            var other = new Provider(_clip);
            var first = AudioKit.PlaySoundNamed(Address("one"), AudioSoundOptions.MusicDefaults);
            var second = AudioKit.PlaySoundNamed(Address("two"), AudioSoundOptions.MusicDefaults);
            var third = AudioKit.PlaySoundNamed(new AudioClipAddress(other, "one"), AudioSoundOptions.MusicDefaults);
            first.Stop();
            Assert.AreEqual(1, _provider.Owners[0].Releases);
            Assert.AreEqual(0, _provider.Owners[1].Releases);
            Assert.AreEqual(0, other.Owners[0].Releases);
            Assert.IsTrue(second.IsValid);
            Assert.IsTrue(third.IsValid);
            second.Stop();
            third.Stop();
            Assert.AreEqual(1, other.Owners[0].Releases);
        }

        [Test]
        public void SlowExclusiveRequestCannotReplaceFastSuccessOrDirectPlayback()
        {
            var channel = AudioKit.RegisterChannel("ordered");
            var a = channel.PlayAsync(Address("a"));
            var b = channel.PlayAsync(Address("b"));
            Assert.AreEqual(AudioPlayEnd.Replaced, a.EndReason);
            _provider.Complete("b");
            Assert.IsTrue(b.Handle.IsValid);
            _provider.Complete("a");
            Assert.AreEqual(1, _provider.Owners[1].Releases);
            Assert.IsTrue(b.Handle.IsValid);
            var c = channel.PlayAsync(Address("c"));
            var direct = channel.Play(_clip);
            _provider.Complete("c");
            Assert.AreEqual(AudioPlayEnd.Replaced, c.EndReason);
            Assert.IsTrue(direct.IsValid);
        }

        [Test]
        public void OneCanceledWaiterDoesNotCancelSharedProducerOrOtherPlayback()
        {
            var a = AudioKit.PlaySoundAsync(Address("shared"));
            var b = AudioKit.PlaySoundAsync(Address("shared"));
            Assert.AreEqual(1, _provider.Loads);
            a.Cancel();
            Assert.AreEqual(AudioPlayEnd.Canceled, a.EndReason);
            Assert.IsFalse(a.Handle.IsValid);
            _provider.Complete("shared");
            Assert.IsTrue(b.Handle.IsValid);
            Assert.AreEqual(0, _provider.Owners[0].Releases);
            b.Handle.Stop();
            Assert.AreEqual(AudioPlayEnd.Stopped, b.EndReason);
            Assert.AreEqual(1, _provider.Owners[0].Releases);
        }

        [Test]
        public void ShutdownAndLateDuplicateResultCannotEnterNewSession()
        {
            var old = AudioKit.PlayMusicAsync(Address("old"));
            AudioKit.Shutdown();
            Assert.AreEqual(AudioPlayEnd.Shutdown, old.EndReason);
            var current = AudioKit.PlayMusic(_clip);
            var lease = _provider.Complete("old");
            _provider.Pending["old"](lease, null);
            Assert.AreEqual(1, _provider.Owners[0].Releases);
            Assert.IsTrue(current.IsValid);
            Assert.IsFalse(old.Handle.IsValid);
        }

        [Test]
        public void FailureDoesNotStopOldMusicAndPermanentPendingCanLogicallyExit()
        {
            var original = AudioKit.PlayMusic(_clip);
            var failed = AudioKit.PlayMusicAsync(Address("fail"));
            var error = new InvalidOperationException("load failure");
            _provider.Complete("fail", error);
            Assert.AreEqual(AudioPlayEnd.Failed, failed.EndReason);
            Assert.AreSame(error, failed.Error);
            Assert.IsTrue(original.IsValid);
            var never = AudioKit.PlayMusicAsync(Address("never"));
            AudioKit.StopMusic();
            Assert.AreEqual(AudioPlayEnd.Stopped, never.EndReason);
            Assert.IsTrue(never.IsDone);
        }

        [Test]
        public void ImmediateCompletionBindsBeforeStartedStopAndPreservesOriginalIdentity()
        {
            _provider.Immediate = true;
            AudioHandle started = default;
            var request = AudioKit.PlaySoundAsync(Address("immediate"), onStarted: (clip, handle) =>
            {
                started = handle;
                handle.Stop();
            });
            Assert.AreEqual(started, request.Handle);
            Assert.IsTrue(request.HasStarted);
            Assert.AreEqual(AudioPlayEnd.Stopped, request.EndReason);
            Assert.AreEqual(1, _provider.Owners[0].Releases);
        }

        [Test]
        public void CacheHoldsOnlyIdleOwnedEntriesAndNeverExpiresActiveLease()
        {
            AudioKit.ClipCacheCapacity = 1;
            AudioKit.ClipCacheIdleSeconds = 2;
            var handle = AudioKit.PlayMusicNamed(Address("cache"));
            AudioKit.Settings.IsMusicOn.Value = false;
            AudioManager.Instance.ClipCache.Tick(double.MaxValue);
            Assert.AreEqual(0, _provider.Owners[0].Releases);
            handle.Stop();
            Assert.AreEqual(0, _provider.Owners[0].Releases);
            var next = AudioKit.PlayMusicNamed(Address("cache"));
            Assert.AreEqual(1, _provider.Loads);
            AudioKit.ClearClipCache();
            Assert.AreEqual(0, _provider.Owners[0].Releases);
            next.Stop();
            AudioManager.Instance.ClipCache.Tick(double.MaxValue);
            Assert.AreEqual(1, _provider.Owners[0].Releases);
        }

        [Test]
        public void ExternallyDestroyedCachedAssetFailsRequestAndReturnsItsReservation()
        {
            AudioKit.ClipCacheCapacity = 1;
            AudioKit.ClipCacheIdleSeconds = 10;
            AudioKit.AcquireClip(Address("destroyed")).Dispose();
            UnityEngine.Object.DestroyImmediate(_clip);
            AudioPlayRequest request = null;
            Assert.DoesNotThrow(() => request = AudioKit.PlaySoundAsync(Address("destroyed")));
            Assert.AreEqual(AudioPlayEnd.Failed, request.EndReason);
            Assert.NotNull(request.Error);
            Assert.IsFalse(request.Handle.IsValid);
            Assert.AreEqual(1, _provider.Owners[0].Releases);
        }

        [Test]
        public void NamedLoadingHasNarrowProviderAndStableCancelableRequest()
        {
            var assembly = typeof(AudioKit).Assembly;
            Assert.NotNull(assembly.GetType("YLFramework.Audio.IAudioClipProvider"));
            Assert.NotNull(assembly.GetType("YLFramework.Audio.AudioPlayRequest"));
            Assert.NotNull(typeof(AudioKit).GetMethod("PlayMusicAsync"));
            Assert.NotNull(assembly.GetType("YLFramework.Audio.ResourceAudioClipProvider"));
        }
    }
}
