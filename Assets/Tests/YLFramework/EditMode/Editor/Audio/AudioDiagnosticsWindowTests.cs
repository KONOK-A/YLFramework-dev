using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Audio;
using YLFramework.Editor.Audio;

namespace YLFramework.Tests.Audio
{
    public sealed class AudioDiagnosticsWindowTests
    {
        private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.NonPublic;

        [Test]
        public void RebuildingAndResizingEditModeWindowDoesNotStartAudioOrResetStatistics()
        {
            var settings = AudioKit.CurrentSettings;
            var session = AudioKit.SoundSession;
            var stats = AudioKit.SoundStats;
            Assert.That(AudioManager.HasInstance, Is.False);
            Assert.That(AudioKitDebugWindow.HasInstance, Is.False);
            var window = ScriptableObject.CreateInstance<AudioKitDebugEditorWindow>();
            try
            {
                window.CreateGUI();
                window.CreateGUI();
                var root = window.rootVisualElement;
                var body = root.Query<ScrollView>("audio-body").ToList();
                Assert.That(body.Count, Is.EqualTo(1));
                Assert.That(root.Q<Button>("audio-overlay").enabledSelf, Is.False);
                Assert.That(root.Q<Button>("audio-help").enabledSelf, Is.True);
                Assert.That(root.Q<Button>("audio-reset").enabledSelf, Is.True);
                Assert.That(root.Q<Label>("audio-empty").text, Does.Contain("进入 Play Mode"));
                Assert.That(root.Q<Label>("audio-status").text, Is.EqualTo("编辑模式"));
                Assert.That(root.Q<Label>("audio-status").tooltip, Does.Contain("Play Mode"));
                foreach (int width in new[] { 360, 639, 640, 641, 639 })
                {
                    window.GetType().GetMethod("SetWidth", InstanceMembers).Invoke(window, new object[] { (float)width });
                    Assert.That(body[0].ClassListContains("audio-wide"), Is.EqualTo(width >= 640));
                }

                window.GetType().GetMethod("OnFocus", InstanceMembers).Invoke(window, null);
                Assert.That(root.Q<ScrollView>("audio-body"), Is.SameAs(body[0]));
                Assert.That(root.Q<Foldout>("audio-request"), Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(window);
            }

            Assert.That(AudioManager.HasInstance, Is.False);
            Assert.That(AudioKitDebugWindow.HasInstance, Is.False);
            Assert.That(AudioKit.CurrentSettings, Is.SameAs(settings));
            Assert.That(AudioKit.SoundSession, Is.EqualTo(session));
            Assert.That(AudioKit.SoundStats, Is.EqualTo(stats));
        }

        [Test]
        public void DuplicateRequestsKeepTheirOwnMarkerAfterReorderingAndReuse()
        {
            var window = ScriptableObject.CreateInstance<AudioKitDebugEditorWindow>();
            try
            {
                window.CreateGUI();
                var root = window.rootVisualElement;
                var type = window.GetType();
                var snapshot = (AudioDiagnosticsSnapshot)type.GetField("_snapshot", InstanceMembers).GetValue(window);
                var rows = (List<AudioDiagnosticsSnapshot.PlaybackRow>)snapshot.Rows;
                var update = type.GetMethod("UpdatePlayback", InstanceMembers);
                var voices = new[] { new AudioVoice(null, AudioVoice.Kind.Voice), new AudioVoice(null, AudioVoice.Kind.Voice) };
                foreach (var voice in voices)
                {
                    rows.Add(new AudioDiagnosticsSnapshot.PlaybackRow(new AudioHandle(voice),
                        AudioDiagnosticsSnapshot.PlaybackKind.Voice, null, null));
                }
                update.Invoke(window, null);
                var requests = root.Query<Foldout>("audio-request").ToList();
                Assert.That(requests.Count, Is.EqualTo(2));
                var markers = root.Query<Label>("audio-counter").ToList();
                Assert.That(markers.Count, Is.EqualTo(2));
                var caption = requests[0].Q<Label>(className: "unity-foldout__text");
                Assert.That(markers[0].parent, Is.SameAs(caption.parent));
                Assert.That(caption.parent.IndexOf(markers[0]), Is.EqualTo(caption.parent.IndexOf(caption) + 1));
                string first = markers[0].text;
                string second = markers[1].text;
                Assert.That(first, Does.StartWith("#"));
                Assert.That(second, Is.Not.EqualTo(first));
                Assert.That(requests[0].Q("audio-progress").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(requests[0].Q<Label>(className: "audio-state").ClassListContains("yl-warning"), Is.True);
                // 未挂到面板时设置折叠值不会派发 ChangeEvent。按实际采样路径刷新已展开的行。
                requests[0].value = true;
                update.Invoke(window, null);
                Assert.That(requests[0].Q<Label>("AudioSource").text, Is.EqualTo("音源不可用"));
                Assert.That(requests[0].Q<Label>("AudioSource").ClassListContains("yl-warning"), Is.True);
                requests[0].value = false;

                rows.Reverse();
                update.Invoke(window, null);
                var reversed = root.Query<Foldout>("audio-request").ToList();
                Assert.That(reversed[0], Is.SameAs(requests[1]));
                Assert.That(reversed[0].Q<Label>("audio-counter").text, Is.EqualTo(second));
                Assert.That(reversed[1].Q<Label>("audio-counter").text, Is.EqualTo(first));

                typeof(AudioVoice).GetProperty("Generation", InstanceMembers).SetValue(voices[0], voices[0].Generation + 1);
                rows[1] = new AudioDiagnosticsSnapshot.PlaybackRow(new AudioHandle(voices[0]),
                    AudioDiagnosticsSnapshot.PlaybackKind.Voice, null, null);
                update.Invoke(window, null);
                Assert.That(requests[0].parent, Is.Null);
                var changed = root.Query<Label>("audio-counter").ToList();
                Assert.That(changed[1].text, Is.Not.EqualTo(first).And.Not.EqualTo(second));
                Assert.That(changed[0].text, Is.EqualTo(second));

                rows.RemoveAt(1);
                update.Invoke(window, null);
                var remaining = root.Q<Label>("audio-counter");
                Assert.That(remaining.text, Is.EqualTo(second));
                Assert.That(remaining.style.display.value, Is.EqualTo(DisplayStyle.Flex));

                typeof(AudioVoice).GetProperty("Generation", InstanceMembers).SetValue(voices[1], voices[1].Generation + 1);
                rows[0] = new AudioDiagnosticsSnapshot.PlaybackRow(new AudioHandle(voices[1]),
                    AudioDiagnosticsSnapshot.PlaybackKind.Voice, null, null);
                update.Invoke(window, null);
                Assert.That(remaining.panel, Is.Null);
                Assert.That(root.Q<Label>("audio-counter"), Is.Not.SameAs(remaining));
                Assert.That(root.Q<Label>("audio-counter").style.display.value, Is.EqualTo(DisplayStyle.None));
            }
            finally
            {
                Object.DestroyImmediate(window);
            }
        }

        [Test]
        public void ReusedVoiceDoesNotInheritPreviousRequestOrReactToItsLateToggle()
        {
            var window = ScriptableObject.CreateInstance<AudioKitDebugEditorWindow>();
            try
            {
                window.CreateGUI();
                var root = window.rootVisualElement;
                var type = window.GetType();
                var snapshot = (AudioDiagnosticsSnapshot)type.GetField("_snapshot", InstanceMembers).GetValue(window);
                var rows = (List<AudioDiagnosticsSnapshot.PlaybackRow>)snapshot.Rows;
                var update = type.GetMethod("UpdatePlayback", InstanceMembers);

                // 只向窗口提供不持有音源的快照，模拟一次相同声部的代次变化，不启动播放宿主。
                var voice = new AudioVoice(null, AudioVoice.Kind.Voice);
                rows.Add(new AudioDiagnosticsSnapshot.PlaybackRow(new AudioHandle(voice),
                    AudioDiagnosticsSnapshot.PlaybackKind.Voice, null, null));
                update.Invoke(window, null);
                var oldRequest = root.Q<Foldout>("audio-request");
                oldRequest.value = true;
                update.Invoke(window, null);
                Assert.That(root.Q<Foldout>("audio-request"), Is.SameAs(oldRequest));
                Assert.That(oldRequest.value, Is.True);
                Assert.That(oldRequest.Q<Label>("播放位置 / 时长").text, Is.EqualTo("—"));

                typeof(AudioVoice).GetProperty("Generation", InstanceMembers).SetValue(voice, voice.Generation + 1);
                rows[0] = new AudioDiagnosticsSnapshot.PlaybackRow(new AudioHandle(voice),
                    AudioDiagnosticsSnapshot.PlaybackKind.Voice, null, null);
                update.Invoke(window, null);
                var newRequest = root.Q<Foldout>("audio-request");
                Assert.That(newRequest, Is.Not.SameAs(oldRequest));
                Assert.That(oldRequest.parent, Is.Null);
                oldRequest.value = false;
                oldRequest.value = true;
                Assert.That(newRequest.value, Is.False);
                Assert.That(root.Query<Foldout>("audio-request").ToList().Count, Is.EqualTo(1));

                rows.Clear();
                update.Invoke(window, null);
                Assert.That(root.Q<Foldout>("audio-request"), Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(window);
            }
        }
    }
}
