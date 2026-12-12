using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Audio;
using YLFramework.Audio;
using YLFramework.Resource;

namespace YLFramework.Core.Tests
{
    /// <summary>4.5 Editor/Mono Player 共用的窄音频验收入口，不参与框架分发。</summary>
    [UnityEngine.Scripting.Preserve]
    public sealed class AudioAcceptanceEntry : MonoBehaviour
    {
        [global::UnityEngine.Serialization.FormerlySerializedAs("Group")]
        public AudioGroupPlayer group;
        [global::UnityEngine.Serialization.FormerlySerializedAs("Signal")]
        public AudioClip signal;
        [global::UnityEngine.Serialization.FormerlySerializedAs("SecondSignal")]
        public AudioClip secondSignal;
        [global::UnityEngine.Serialization.FormerlySerializedAs("MixerConfig")]
        public AudioMixerConfig mixerConfig;
        [global::UnityEngine.Serialization.FormerlySerializedAs("ResourceKey")]
        public string resourceKey = "yl-audio-acceptance/signal";
        public string contentHash;
        public string ownedPlayerDirectory;
        public string runToken;
        public AudioEmitter emitter;
        public AudioMusicPlayer musicPlayer;
        public static string Result;
        public static string Stage;
        private AudioHandle _exitHandle;
        private AudioPlayRequest _exitPending;
        private Provider _exitProvider;
        private bool _ownsAudioSession;
        private bool _audioBusinessClosed;
        private readonly float[] _samples = new float[2048];
        private readonly JObject _measurements = new JObject();
        private string _resultPath;
        private string _runtimeError;
        private ResourceSystem _resources;
        private ResourceStartup _startup;
        private ResourceScope _preload;
        private Task _cleanup;
        private Exception _cleanupError;
        private int _preloadLeaseCount;
        public Task ShutdownCompletion => _cleanup;

        private sealed class Owner : IDisposable
        {
            internal int Releases;
            public void Dispose()
            {
                Releases++;
            }
        }
        private sealed class Provider : IAudioClipProvider
        {
            internal AudioClip Clip;
            internal Action<AudioClipLease, Exception> Complete;
            internal readonly Owner Owner = new Owner();
            public bool CanCache => false;
            public AudioClipLease Load(string key) => new AudioClipLease(Clip, Owner);
            public void LoadAsync(string key, Action<AudioClipLease, Exception> completed, Action<float> progress)
            {
                Complete = completed;
                progress(.2f);
            }
        }

        private IEnumerator Start()
        {
            Result = "RUNNING";
            if (!Application.isEditor)
            {
                PreparePlayerResult();
                Application.logMessageReceived += CaptureRuntimeError;
            }
            DontDestroyOnLoad(gameObject);
            var stack = new Stack<IEnumerator>();
            stack.Push(RunAudio());
            Exception failure = null;
            try
            {
                while (stack.Count > 0)
                {
                    object current = null;
                    bool next = false;
                    try
                    {
                        next = stack.Peek().MoveNext();
                        if (next)
                        {
                            current = stack.Peek().Current;
                        }
                    }
                    catch (Exception error)
                    {
                        failure = error;
                    }
                    if (failure != null)
                    {
                        break;
                    }
                    if (!next)
                    {
                        (stack.Pop() as IDisposable)?.Dispose();
                        continue;
                    }
                    if (current is IEnumerator nested)
                    {
                        stack.Push(nested);
                    }
                    else
                    {
                        yield return current;
                    }
                }
            }
            finally
            {
                while (stack.Count > 0)
                {
                    try
                    {
                        (stack.Pop() as IDisposable)?.Dispose();
                    }
                    catch (Exception cleanup)
                    {
                        failure = failure == null ? cleanup : new AggregateException(failure, cleanup);
                    }
                }

                if (_ownsAudioSession && failure != null)
                {
                    Application.quitting -= VerifyQuit;
                    try
                    {
                        StopOwnedAudio();
                    }
                    catch (Exception cleanup)
                    {
                        failure = new AggregateException(failure, cleanup);
                    }
                    Debug.Log("AUDIO45 FAILURE_CLEANUP");
                }
            }
            // A result file and process exit are not allowed to precede the actual owned shutdown.
            _cleanup ??= CloseResourcesAsync();
            while (!_cleanup.IsCompleted)
            {
                yield return null;
            }
            try
            {
                _cleanup.GetAwaiter().GetResult();
                if (!string.IsNullOrEmpty(_runtimeError))
                {
                    throw new InvalidOperationException(_runtimeError);
                }
            }
            catch (Exception cleanup)
            {
                failure = failure == null ? cleanup : new AggregateException(failure, cleanup);
            }
            if (failure != null)
            {
                Application.quitting -= VerifyQuit;
                if (_ownsAudioSession)
                {
                    try
                    {
                        StopOwnedAudio();
                    }
                    catch (Exception cleanup)
                    {
                        failure = new AggregateException(failure, cleanup);
                    }
                }
                Result = "FAILED: " + failure;
                Debug.LogError("AUDIO45 " + Result);
                if (!Application.isEditor)
                {
                    WritePlayerResult(false);
                    Application.Quit(1);
                }
                yield break;
            }
            Result = "AUDIO_PASS";
            Debug.Log("AUDIO45 " + Result);
            if (!Application.isEditor)
            {
                Application.Quit(0);
            }
        }

        private IEnumerator RunAudio()
        {
            var keys = new[] { "KEY_AUDIO_MANAGER_MUSIC_ON", "KEY_AUDIO_MANAGER_VOICE_ON", "KEY_AUDIO_MANAGER_SOUND_ON",
                "KEY_AUDIO_MANAGER_MUSIC_VOLUME", "KEY_AUDIO_MANAGER_VOICE_VOLUME", "KEY_AUDIO_MANAGER_SOUND_VOLUME" };
            var existed = new bool[6];
            var values = new float[6];
            for (var i = 0; i < 6; i++)
            {
                existed[i] = PlayerPrefs.HasKey(keys[i]);
                values[i] = i < 3 ? PlayerPrefs.GetInt(keys[i]) : PlayerPrefs.GetFloat(keys[i]);
            }
            var scale = Time.timeScale;
            ResourceSystem resources = null;
            var completed = false;
            try
            {
                Check(signal && secondSignal && group && mixerConfig, "formal serialized fixture dependencies");
                Check(!AudioKit.Music.IsValid && !AudioKit.Voice.IsValid && AudioKit.SoundCount == 0 &&
                    AudioKit.SoundStats.OwnedSourceCount == 0, "fresh isolated audio fixture");
                Check(ResourceSystem.Current == null, "fresh isolated Resource fixture");
                Check(resourceKey == "yl-audio-acceptance/signal", "explicit official Audio address, not a physical source locator");
                _startup = new ResourceStartup(new ResourceConfiguration(), bindCoreResourceProvider: false,
                    audioProjects: new[] { "yl-audio-acceptance" });
                using (var initialized = _startup.StartAsync())
                {
                    yield return Wait(() => initialized.IsDone, "official Resource startup completed");
                    Check(ReferenceEquals(initialized.TakeResult(), _startup), "single Startup owner");
                    resources = _startup.Resources;
                    _resources = resources;
                }
                _preload = resources.CreateScope("AudioAcceptance/hot-input");
                using (var loaded = _preload.LoadAssetAsync<AudioClip>(resourceKey))
                {
                    yield return Wait(() => loaded.IsDone, "official Audio preload completed");
                    Check(loaded.TakeResult(), "formally built AudioClip preloaded before synchronous named playback");
                }
                _preloadLeaseCount = resources.GetDiagnostics().LeaseCount;

                _ownsAudioSession = true;
                AudioKit.Settings.IsOn = true;
                AudioKit.Settings.MusicVolume.Value = 1;
                AudioKit.Settings.VoiceVolume.Value = 1;
                AudioKit.Settings.SoundVolume.Value = 1;
                AudioKit.PlaySoundMode = AudioKit.PlaySoundModes.EveryOne;
                AudioKit.PrewarmSounds(3);
                group.Play();
                yield return Wait(() => group.LastHandle.IsPlaying, "formal GroupPlayer submission after explicit AA preload");
                Check(group.LastRequest.IsAssetReady && group.LastRequest.IsDataReady, "named asset/data readiness");
                double audible = 0;
                yield return Measure("group-signal", value => audible = value);
                Check(audible > .001, "nonzero real listener output for recognizable PCM");
                var playing = group.LastHandle;
                var source = FindSource();
                Check(source && source.loop, "real Source loop");
                group.Channel.Volume = .5f;
                double half = 0;
                yield return Measure("half-volume", value => half = value);
                Check(half > audible * .35 && half < audible * .65, "channel volume changes actual output");
                group.Channel.Volume = 1;
                group.Channel.IsMuted = true;
                var time = playing.Time;
                double silence = 1;
                yield return Measure("muted", value => silence = value);
                Check(playing.Time > time && silence < .00001, "mute silences output without pausing");
                group.Channel.IsMuted = false;
                playing.Pause();
                time = playing.Time;
                yield return Measure("paused", value => silence = value);
                Check(playing.IsPaused && Mathf.Abs(playing.Time - time) < .02f && silence < .00001, "pause freezes time and output");
                playing.Resume();
                yield return Measure("resumed", value => Check(value > .001, "resume restores output"));
                playing.FadeOut(.25f, false);
                yield return new WaitForSecondsRealtime(.35f);
                yield return Measure("faded-out", value => Check(value < .00001 && playing.IsValid, "fade silence keeps original lease"));
                playing.FadeIn(.25f);
                yield return new WaitForSecondsRealtime(.35f);
                yield return Measure("faded-in", value => Check(value > .001, "fade-in restores output"));
                group.Stop();
                Check(!playing.IsValid, "component Stop terminates original handle");
                yield return Measure("stopped", value => Check(value < .00001, "Stop silences output"));

                var address = new AudioClipAddress(resources.GetAudioClipProvider("yl-audio-acceptance"), "signal");
                var loop = AudioSoundOptions.MusicDefaults;
                var first = AudioKit.PlayMusicNamed(address, loop);
                var namedClip = FindSource().clip;
                Check(first.IsPlaying && resources.GetDiagnostics().LeaseCount > _preloadLeaseCount, "sync hot playback holds an independent lease beyond the preload Scope");
                AudioKit.ApplyMixerConfig(mixerConfig);
                Check(FindSource().outputAudioMixerGroup == mixerConfig.MusicGroup, "formal Mixer inherited route");
                double mixerFull = 0, mixerHalf = 0;
                yield return Measure("mixer-full", value => mixerFull = value);
                Check(AudioMixerControl.TrySetVolume(mixerConfig.Mixer, "MusicVolume", .5f), "native exposed Mixer write");
                yield return Measure("mixer-half", value => mixerHalf = value);
                Check(mixerHalf > mixerFull * .35 && mixerHalf < mixerFull * .65, "native Mixer changes actual output");
                AudioMixerControl.TryClearFloat(mixerConfig.Mixer, "MusicVolume");
                var second = AudioKit.CrossFadeMusic(secondSignal, .4f);
                yield return new WaitForSecondsRealtime(.12f);
                Check(first.IsValid && second.IsPlaying && resources.GetDiagnostics().LeaseCount > _preloadLeaseCount, "two real crossfade voices retain tail resource");
                yield return Measure("crossfade", value => Check(value > .001, "crossfade has real output"), .1f);
                yield return new WaitForSecondsRealtime(.45f);
                Check(!first.IsValid && second.IsPlaying && resources.GetDiagnostics().LeaseCount == _preloadLeaseCount, "tail completion returns its independent lease, preserving only the explicit preload");
                Check(namedClip, "the explicit preload Scope still owns the borrowed Clip");
                second.Stop();
                AudioKit.ClearMixerRouting();

                var spatial = AudioKit.PlaySoundAt(signal, new Vector3(0, 0, 1), loop);
                source = FindSource(signal);
                Check(source && source.spatialBlend == 1f, "real spatial Source");
                double near = 0, far = 0;
                yield return Measure("spatial-near", value => near = value);
                // 固定点请求每帧保持其提交位置；移动本 fixture 的 Listener，而非改写框架自有 Source。
                transform.position = new Vector3(0, 0, 1000);
                yield return Measure("spatial-far", value => far = value);
                Check(near > .001 && far < near * .1, "distance affects actual output");
                transform.position = Vector3.zero;
                spatial.Stop();
                var canceled = AudioKit.PlaySoundAsync(address, loop);
                canceled.Cancel();
                yield return null;
                yield return null;
                Check(canceled.IsDone && !canceled.Handle.IsValid && canceled.EndReason == AudioPlayEnd.Canceled, "named async logical cancel");
                var async = AudioKit.PlaySoundAsync(address, loop);
                yield return Wait(() => async.Handle.IsPlaying, "real named async retry");
                namedClip = FindSource().clip;
                Check(resources.GetDiagnostics().LeaseCount > _preloadLeaseCount, "async resource kept while playing");
                async.Cancel();
                Check(resources.GetDiagnostics().LeaseCount == _preloadLeaseCount, "cancel returns playback ownership and preserves only the preload");
                Check(namedClip, "cancel does not unload the explicitly retained preload Clip");
                var old = AudioKit.PlaySound(signal, loop);
                old.Stop();
                var current = AudioKit.PlaySound(signal, loop);
                old.Stop();
                Check(current.IsPlaying, "pool reuse rejects old generation Stop");
                current.Stop();
                if (!Application.isEditor)
                {
                    Stage = "current serialized component policies";
                    Check(emitter && musicPlayer, "current serialized Emitter and Music input references");
                    AudioKit.StopAllSound();
                    AudioKit.StopMusic();
                    AudioKit.PlaySoundMode = AudioKit.PlaySoundModes.IgnoreSameSoundInGlobalFrames;
                    emitter.Play();
                    emitter.Play();
                    Check(AudioKit.SoundCount == 2, "saved explicit false preserves the EveryOne emitter override");
                    emitter.Stop();
                    AudioKit.StopAllSound();
                    AudioKit.Settings.MusicVolume.Value = 1f;
                    musicPlayer.Play();
                    var savedOutgoing = AudioKit.Music;
                    var savedOutgoingSource = FindSource(signal);
                    yield return new WaitForSecondsRealtime(1.1f);
                    Check(savedOutgoing.IsValid && savedOutgoingSource && Mathf.Abs(savedOutgoingSource.volume - 1f) < .01f,
                        "saved Music completes its configured initial fade-in before the overlap measurement");
                    musicPlayer.Play();
                    var savedIncoming = AudioKit.Music;
                    var savedIncomingSource = FindSource(signal, savedOutgoingSource);
                    Check(savedOutgoing.IsValid && savedIncoming.IsValid && !savedOutgoing.Equals(savedIncoming) && savedOutgoingSource && savedIncomingSource,
                        "saved current Music drives two leases");
                    yield return new WaitForSecondsRealtime(.35f);
                    Check(savedOutgoing.IsValid && savedIncoming.IsValid && savedIncomingSource.volume > .1f && savedIncomingSource.volume < .9f,
                        "saved Linear transition is in progress");
                    _measurements["saved-linear-outgoing-gain"] = savedOutgoingSource.volume;
                    _measurements["saved-linear-incoming-gain"] = savedIncomingSource.volume;
                    Check(Mathf.Abs(savedOutgoingSource.volume + savedIncomingSource.volume - 1f) < .04f,
                        "saved explicit Linear preserves amplitude math rather than using the creation default");
                    musicPlayer.Stop();
                    Check(!savedOutgoing.IsValid && !savedIncoming.IsValid, "saved Music stops its target and owned tail");
                    AudioKit.PlaySoundMode = AudioKit.PlaySoundModes.EveryOne;
                }
                AudioKit.Shutdown();
                _audioBusinessClosed = true;
                Check(AudioKit.SoundStats.OwnedSourceCount == 0, "Shutdown releases owned Source pool");
                _exitProvider = new Provider { Clip = signal };
                _exitHandle = AudioKit.PlaySoundNamed(new AudioClipAddress(_exitProvider, "active"), loop);
                _exitPending = AudioKit.PlayVoiceAsync(new AudioClipAddress(_exitProvider, "pending"));
                Application.quitting += VerifyQuit;
                completed = true;
            }
            finally
            {
                try
                {
                    if (!completed && _ownsAudioSession)
                    {
                        StopOwnedAudio();
                    }
                    if (mixerConfig && mixerConfig.Mixer)
                    {
                        AudioMixerControl.TryClearFloat(mixerConfig.Mixer, "MusicVolume");
                    }
                }
                finally
                {
                    try
                    {
                        // The owned Task survives iterator disposal. Its actual completion remains observable.
                        _cleanup ??= CloseResourcesAsync();
                    }
                    finally
                    {
                        Time.timeScale = scale;
                        for (var i = 0; i < 6; i++)
                        {
                            if (!existed[i])
                            {
                                PlayerPrefs.DeleteKey(keys[i]);
                            }
                            else if (i < 3)
                            {
                                PlayerPrefs.SetInt(keys[i], (int)values[i]);
                            }
                            else
                            {
                                PlayerPrefs.SetFloat(keys[i], values[i]);
                            }
                        }
                    }
                }
            }
        }

        private async Task CloseResourcesAsync()
        {
            try
            {
                if (_ownsAudioSession && !_audioBusinessClosed)
                {
                    StopOwnedAudio();
                }
                if (_preload != null)
                {
                    await _preload.CloseAsync();
                    _preload = null;
                }
                if (_startup != null)
                {
                    await _startup.StopAsync();
                }
                if (_resources != null)
                {
                    var report = _resources.GetDiagnostics();
                    Check(report.State == ResourceSystemState.Closed && report.LeaseCount == 0 && report.ScopeCount == 0 &&
                        report.RequestCount == 0 && report.PendingWorkCount == 0 && report.DrainingHandleCount == 0 && report.Errors.Count == 0,
                        "actual Resource shutdown and zero YL responsibility ledger");
                }
            }
            catch (Exception error)
            {
                _cleanupError = error;
                var report = _resources?.GetDiagnostics();
                Debug.LogError("AUDIO45 Resource cleanup incomplete: " + error + "\n" +
                    (report == null ? "Startup did not publish a ResourceSystem." :
                        string.Join("\n", report.Leases.Select(lease => lease.Kind + " key=" + lease.Key + " owner=" + lease.Owner)) + "\n" +
                        string.Join("\n", report.Scopes.Select(scope => "Scope owner=" + scope.Owner + " error=" + scope.Error))));
                throw;
            }
        }

        private void StopOwnedAudio()
        {
            if (group)
            {
                group.Stop();
            }
            AudioKit.Shutdown();
            _audioBusinessClosed = true;
        }

        private void VerifyQuit()
        {
            Application.quitting -= VerifyQuit;
            var rejected = false;
            try
            {
                AudioKit.PlaySound(signal);
            }
            catch (InvalidOperationException)
            {
                rejected = true;
            }
            var passed = rejected && !_exitHandle.IsValid && _exitPending.IsDone &&
                _exitPending.EndReason == AudioPlayEnd.Shutdown && _exitProvider.Owner.Releases == 1 && AudioKit.SoundStats.OwnedSourceCount == 0 &&
                ResourceSystem.Current == null && string.IsNullOrEmpty(_runtimeError) && _cleanup != null && _cleanup.IsCompleted &&
                !_cleanup.IsFaulted && !_cleanup.IsCanceled && _cleanupError == null;
            if (passed)
            {
                Debug.Log("AUDIO45 QUIT_PASS");
                WritePlayerResult(true);
            }
            else
            {
                Result = "FAILED: real quit cleanup";
                Debug.LogError("AUDIO45 QUIT_FAILED");
                WritePlayerResult(false);
                // quitting 已不可撤销；Mono fixture 的失败必须以非零码结束，不能被先前 Quit(0) 覆盖。
                if (!Application.isEditor)
                {
                    Environment.Exit(1);
                }
            }
        }

        private void PreparePlayerResult()
        {
            var args = Environment.GetCommandLineArgs();
            var index = Array.IndexOf(args, "-ylFeatureResult");
            Check(index > 0 && index + 1 < args.Length, "shared fixture result argument");
            var player = Path.GetFullPath(Path.GetDirectoryName(Application.dataPath));
            var output = Path.GetFullPath(args[index + 1]);
            Check(Guid.TryParseExact(runToken, "N", out _) &&
                string.Equals(player, Path.GetFullPath(ownedPlayerDirectory), StringComparison.OrdinalIgnoreCase), "serialized owned Player identity");
            Check(string.Equals(Path.GetDirectoryName(output), player, StringComparison.OrdinalIgnoreCase) &&
                (Path.GetFileName(output) == "result-1.json" || Path.GetFileName(output) == "result-2.json") &&
                !File.Exists(output) && !Directory.Exists(output), "new result inside the owned Player");
            for (var parent = new DirectoryInfo(player); parent != null; parent = parent.Parent)
            {
                Check((parent.Attributes & FileAttributes.ReparsePoint) == 0, "unlinked owned Player ancestry");
            }
            Check(Array.IndexOf(args, "-nographics") < 0 &&
                SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null, "real graphical Player device");
            Check(!string.IsNullOrEmpty(contentHash) && contentHash.Length == 64 && contentHash == InstalledContentHash(),
                "actual installed official AA content matches the frozen build fingerprint");
            _resultPath = output;
        }

        private static string InstalledContentHash()
        {
            var directory = Path.Combine(Application.streamingAssetsPath, "aa");
            Check(Directory.Exists(directory), "official Player AA content exists");
            var files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Select(path =>
            {
                for (var cursor = path; cursor != null; cursor = Path.GetDirectoryName(cursor))
                {
                    Check((File.GetAttributes(cursor) & FileAttributes.ReparsePoint) == 0, "unlinked official content");
                }
                using var stream = File.OpenRead(path);
                using var sha = SHA256.Create();
                return new
                {
                    Path = path.Substring(directory.TrimEnd('/', '\\').Length + 1).Replace('\\', '/'),
                    Hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant()
                };
            }).OrderBy(file => file.Path, StringComparer.Ordinal).Select(file => file.Path + "=" + file.Hash);
            using var digest = SHA256.Create();
            return BitConverter.ToString(digest.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", files)))).Replace("-", "").ToLowerInvariant();
        }

        private void CaptureRuntimeError(string message, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Assert || type == LogType.Exception)
            {
                _runtimeError = message + "\n" + stack;
            }
        }

        private void WritePlayerResult(bool passed)
        {
            if (Application.isEditor || string.IsNullOrEmpty(_resultPath))
            {
                return;
            }
            var diagnostics = _resources?.GetDiagnostics();
            var report = new JObject
            {
                ["schemaVersion"] = 2,
                ["status"] = passed ? "Passed" : "Failed",
                ["error"] = passed ? null : Result + "\n" + _runtimeError,
                ["unityVersion"] = Application.unityVersion,
                ["platform"] = Application.platform.ToString(),
                ["isEditor"] = Application.isEditor,
                ["runtimeAssembly"] = typeof(AudioKit).Assembly.GetName().Name,
                ["catalogDigest"] = "",
                ["contentHash"] = contentHash,
                ["ledgerMeasured"] = diagnostics != null,
                ["resourceState"] = diagnostics?.State.ToString(),
                ["pid"] = System.Diagnostics.Process.GetCurrentProcess().Id,
                ["leaseCount"] = diagnostics?.LeaseCount ?? -1,
                ["scopeCount"] = diagnostics?.ScopeCount ?? -1,
                ["requestCount"] = diagnostics?.RequestCount ?? -1,
                ["pendingWorkCount"] = diagnostics?.PendingWorkCount ?? -1,
                ["drainingHandleCount"] = diagnostics?.DrainingHandleCount ?? -1,
                ["token"] = runToken,
                ["graphicsDevice"] = SystemInfo.graphicsDeviceType.ToString(),
                ["audioSampleRate"] = AudioSettings.outputSampleRate,
                ["measurements"] = _measurements
            };
            using var stream = new FileStream(_resultPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false));
            writer.Write(report.ToString());
        }
        private static AudioSource FindSource(AudioClip clip = null, AudioSource except = null)
        {
            foreach (var source in FindObjectsOfType<AudioSource>())
            {
                if (source != except && (!clip || source.clip == clip) && source.isPlaying)
                {
                    return source;
                }
            }

            return null;
        }
        private IEnumerator Measure(string label, Action<double> consume, float duration = .2f)
        {
            // Listener 混音输出不等于 OS loopback，更不等于人工听感。
            Stage = label;
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-audio45-listen") >= 0)
            {
                duration = Mathf.Max(duration, .8f);
            }

            yield return new WaitForSecondsRealtime(.15f);
            double energy = 0;
            var count = 0;
            var deadline = Time.realtimeSinceStartup + duration;
            do
            {
                AudioListener.GetOutputData(_samples, 0);
                foreach (var sample in _samples)
                {
                    energy += sample * sample;
                }

                count += _samples.Length;
                yield return null;
            } while (Time.realtimeSinceStartup < deadline);
            var rms = Math.Sqrt(energy / count);
            _measurements[label] = rms;
            Debug.Log("AUDIO45 OUTPUT " + label + " rms=" + rms.ToString("G9", System.Globalization.CultureInfo.InvariantCulture));
            consume(rms);
        }
        private void OnGUI() => GUI.Box(new Rect(10, 10, 900, 45), "AUDIO45 " + Stage + " / " + Result);
        private static IEnumerator Wait(Func<bool> ready, string label)
        {
            var deadline = Time.realtimeSinceStartup + 15;
            while (!ready() && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }

            Check(ready(), label);
        }
        private static void Check(bool value, string label)
        {
            if (!value)
            {
                throw new InvalidOperationException("Audio45 contract: " + label);
            }

            Debug.Log("AUDIO45 CHECK " + label);
        }
    }
}
