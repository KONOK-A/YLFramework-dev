#if YL_UI_ACCEPTANCE && UNITY_STANDALONE_WIN && DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using YLFramework.Diagnostics;
using YLFramework.Logging;
using YLFramework.Resource;
using Object = UnityEngine.Object;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace YLFramework.Core.Tests
{
    // 只向隔离桌面上属于当前进程的 Unity 窗口投递鼠标消息，不移动系统指针。
    internal sealed class DebuggerAcceptance
    {
        [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Vector2Int point);

        private static Component _wheelReceiver;
        private static Vector2? _wheelTarget;
        private static bool _wheelReceived;
        private static bool _wheelPositionSupplied;

        internal static void RouteWheel(Event evt)
        {
            if (evt.rawType != EventType.ScrollWheel || !_wheelTarget.HasValue)
            {
                return;
            }

            _wheelReceived = evt.delta.y < 0;
            // 在非活动桌面系统指针不可用。只补本次 WM_MOUSEWHEEL 的投递坐标，不改变实际滚动量。
            if (!new Rect(0, 0, Screen.width, Screen.height).Contains(evt.mousePosition))
            {
                _wheelPositionSupplied = true;
                // 每个 IMGUI 宿主独立派发。把收到的增量和本次窗口坐标一起交给实际控件。
                var wheel = new Event(evt) { mousePosition = _wheelTarget.Value, type = EventType.ScrollWheel };
                try
                {
                    Event.current = wheel;
                    _wheelReceiver.SendMessage("OnGUI", SendMessageOptions.RequireReceiver);
                    _wheelReceived &= Event.current.type == EventType.Used;
                }
                finally
                {
                    Event.current = evt;
                }
            }
            _wheelTarget = null;
        }

        private readonly IntPtr _handle = GetActiveWindow();
        private int _pid;
        private string _output;
        private Keyboard _keyboard;
        private RuntimeDebugger _debugger;
        private LoggerSession _session;
        private Component _window;

        private static void Require(bool valid, string condition)
        {
            if (!valid)
            {
                throw new InvalidOperationException("Debugger acceptance: " + condition);
            }
        }

        private void RequireOwnWindow()
        {
            Require(_handle != IntPtr.Zero && IsWindowVisible(_handle) &&
                GetWindowThreadProcessId(_handle, out uint pid) != 0 && pid == _pid, "visible owned window");
        }

        private T Read<T>(string field) => (T)_window.GetType().GetField(field,
            BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_window);

        private IEnumerator PressF3()
        {
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.F3));
            yield return null;
            InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
            yield return null;
            yield return null;
        }

        private IEnumerator VerifyManualShortcut()
        {
            // 只切换本测试 Player 的输入节奏，确认 IL2CPP 下能取得输入步且不会重复消费。
            var mode = InputSystem.settings.updateMode;
            try
            {
                InputSystem.settings.updateMode = InputSettings.UpdateMode.ProcessEventsManually;
                InputSystem.QueueStateEvent(_keyboard, new KeyboardState(Key.F3));
                InputSystem.Update();
                yield return null;
                InputSystem.QueueStateEvent(_keyboard, new KeyboardState());
                InputSystem.Update();
                yield return null;
                Require(!RuntimeDebugger.IsVisible, "manual F3 release hides the debugger");
                yield return null;
                Require(!RuntimeDebugger.IsVisible, "a held input step cannot toggle the debugger twice");
            }
            finally
            {
                InputSystem.settings.updateMode = mode;
            }
            yield return PressF3();
            Require(RuntimeDebugger.IsVisible, "F3 works again after restoring the input mode");
            Debug.Log("UI34 DEBUGGER_MANUAL_STEP_PASS");
        }

        private void Post(uint message, int x, int y, int flags = 0)
        {
            RequireOwnWindow();
            var point = new Vector2Int(x, y);
            if (message == 0x020A)
            {
                _wheelTarget = point;
                _wheelReceiver = _window;
                Require(ClientToScreen(_handle, ref point), "wheel coordinates");
            }
            Require(PostMessageW(_handle, message, new IntPtr(flags), new IntPtr((point.y << 16) | (point.x & 0xffff))),
                "send to Player window");
        }

        private IEnumerator Click(int x, int y)
        {
            Post(0x0200, x, y);
            yield return null;
            Post(0x0201, x, y, 1);
            yield return null;
            Post(0x0202, x, y);
            yield return null;
            yield return null;
        }

        private IEnumerator Capture(string name)
        {
            yield return null;
            yield return new WaitForEndOfFrame();
            RequireOwnWindow();
            int width = Screen.width;
            int height = Screen.height;
            var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = null;
                image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                image.Apply();
                byte[] png = image.EncodeToPNG();
                using var file = new FileStream(Path.Combine(_output, name + ".png"), FileMode.CreateNew);
                file.Write(png, 0, png.Length);
                _evidence.shots.Add(new Shot { name = name, width = width, height = height, frame = Time.frameCount });
            }
            finally
            {
                RenderTexture.active = previous;
                Object.Destroy(image);
            }
        }


        [Serializable]
        private sealed class Shot
        {
            public string name;
            public int width;
            public int height;
            public int frame;
        }

        [Serializable]
        private sealed class Evidence
        {
            public string resultId;
            public int pid;
            public bool suppliedWheelPosition;
            public string clipboard = "ConfirmationOnly";
            public int[] blockers;
            public List<Shot> shots = new();
            public List<ResourceSample> resourceInputs = new();
            public List<ResourceSample> rowInputs = new();
            public List<string> checks = new();
        }

        private readonly Evidence _evidence = new();
        private ResourceStartup _startup;
        private AssetLease<TextAsset> _retained;

        private void Verified(string check)
        {
            _evidence.checks.Add(check);
            Debug.Log("UI34 DEBUGGER_" + check + "_PASS");
        }

        private static T Value<T>(object instance, string property)
        {
            return (T)instance.GetType().GetProperty(property, BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(instance);
        }

        private IEnumerator Resize(int width, int height)
        {
            Screen.SetResolution(width, height, false);
            for (int i = 0; i < 12; i++)
            {
                yield return null;
                if (Screen.width == width && Screen.height == height)
                {
                    break;
                }
            }
            yield return null;
            Require(Screen.width == width && Screen.height == height,
                $"requested {width}x{height}, actual {Screen.width}x{Screen.height}");
        }

        private IEnumerator Tap(float localX, float localY)
        {
            var window = Read<Rect>("_window");
            float scale = Screen.width < Screen.height || Screen.width > Screen.height * 2
                ? Mathf.Min(Screen.width, Screen.height) / 520f : Mathf.Clamp(Mathf.Min(Screen.width, Screen.height) / 900f, 1, 2);
            yield return Click(Mathf.RoundToInt((window.x + localX) * scale), Mathf.RoundToInt((window.y + localY) * scale));
        }

        internal static Action<EventType> ObserveDraw;

        private IEnumerator VerifyFrameIsolation()
        {
            int changedAt = -1;
            bool repainted = false;
            object displayed = null;
            ObserveDraw = type =>
            {
                if (type == EventType.Layout && changedAt < 0)
                {
                    // Unity 对每个宿主分别分发 Layout。让被测窗口在这一帧的真实 Layout 事件中先读到显示快照。
                    if (Read<int>("_preparedFrame") != Time.frameCount)
                    {
                        _window.SendMessage("OnGUI", SendMessageOptions.RequireReceiver);
                    }
                    Require(Read<int>("_preparedFrame") == Time.frameCount, "window layout prepared the current frame");
                    displayed = Read<object>("_logFrame");
                    changedAt = Time.frameCount;
                    for (int i = 0; i < 513; i++)
                    {
                        _session.LogFormat(LogType.Log, null, "refresh {0}", i);
                    }
                }
                if (type == EventType.Repaint && changedAt == Time.frameCount)
                {
                    repainted = displayed != null && ReferenceEquals(Read<object>("_logFrame"), displayed);
                }
            };
            try
            {
                for (int i = 0; i < 6 && changedAt < 0; i++)
                {
                    yield return null;
                }
                yield return new WaitForEndOfFrame();
                Require(changedAt >= 0 && repainted, $"log frame remains stable between layout and paint: {changedAt}, {repainted}");
            }
            finally
            {
                ObserveDraw = null;
            }
            yield return null;
            yield return null;
            Require(!ReferenceEquals(displayed, Read<object>("_logFrame")) && Read<long>("_detailSequence") == 0,
                "expired row has no stale detail");
            yield return Capture("eviction");
            Verified("FRAME");
        }

        private IEnumerator PressWindowKey(int key)
        {
            RequireOwnWindow();
            Require(PostMessageW(_handle, 0x0100, new IntPtr(key), new IntPtr(1)), "key down");
            yield return null;
            Require(PostMessageW(_handle, 0x0101, new IntPtr(key), new IntPtr(unchecked((int)0xC0000001))), "key up");
            yield return null;
            yield return null;
        }

        private IEnumerator VerifyToolbar(Rect window)
        {
            // 按住页签后拖出并释放，不应切页或把点击传给列表。
            int x = (int)window.x + 158;
            int y = (int)window.y + 61;
            Post(0x0200, x, y);
            yield return null;
            Post(0x0201, x, y, 1);
            yield return null;
            Post(0x0200, x, y + 200, 1);
            yield return null;
            Post(0x0202, x, y + 200);
            yield return null;
            yield return null;
            Require(Read<object>("_page").ToString() == "Logs" && Read<long>("_detailSequence") == 0,
                "release outside the tab cancels the click");

            yield return Tap(150, 107);
            yield return PressWindowKey(9); // 收起时先到筛选入口，不能进入隐藏的级别或采集控件。
            yield return PressWindowKey(32);
            Require(Read<bool>("_showOptions") && !Read<bool>("_captureErrorStack"), "keyboard opens options only");
            yield return Capture("log-options");
            // 暂停、清空、五个级别、折叠，再到采集错误栈。
            for (int i = 0; i < 9; i++)
            {
                yield return PressWindowKey(9);
            }
            yield return PressWindowKey(32);
            Require(Read<bool>("_captureErrorStack"), "keyboard toggles the error stack option");
            yield return PressWindowKey(32);
            Require(!Read<bool>("_captureErrorStack"), "second Space releases the option");
            yield return Tap(514, 107);
            Require(!Read<bool>("_showOptions") && CountDisplayedMatches() == 46, "closing options preserves results");
            yield return Tap(window.width - 72, 61);
            Require(Read<bool>("_sharing"), "share from toolbar");
            yield return PressWindowKey(27); // Esc
            Require(!Read<bool>("_sharing"), "escape closes the share page");
        }

        private IEnumerator VerifySelection(int x, int y)
        {
            // 在实际的文本控件上从第一行起点拖出选区，只记录是否有选区。
            int start = x + 642;
            int line = y + 198;
            Post(0x0200, start, line);
            yield return null;
            Post(0x0201, start, line, 1);
            yield return null;
            Post(0x0200, start + 122, line, 1);
            yield return null;
            Post(0x0202, start + 122, line);
            yield return null;
            bool selected = false;
            ObserveDraw = phase =>
            {
                if (phase != EventType.Repaint || GUIUtility.keyboardControl == 0)
                {
                    return;
                }
                var editor = GUIUtility.QueryStateObject(typeof(TextEditor), GUIUtility.keyboardControl) as TextEditor;
                selected |= editor != null && editor.hasSelection;
            };
            yield return Capture("text-selection");
            ObserveDraw = null;
            Require(selected, "detail text has a mouse selection");
        }

        private int CountDisplayedMatches()
        {
            var frame = Value<object>(Read<object>("_logs"), "Displayed");
            var matches = (ICollection)frame.GetType().GetField("Matches", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(frame);
            return matches.Count;
        }

        private IEnumerator VerifyPauseAndFollow(Rect window)
        {
            var logs = Read<object>("_logs");
            float latest = Read<float>("_logScroll");
            int x = (int)window.x + 211;
            int y = (int)window.y + 259;
            Post(0x0200, x, y);
            yield return null;
            Post(0x020A, x, y, 120 << 16);
            for (int i = 0; i < 5; i++)
            {
                yield return null;
            }
            float paused = Read<float>("_logScroll");
            Require(_wheelReceived && paused < latest && Value<bool>(logs, "Paused"),
                $"wheel pauses and moves the list: {_wheelReceived}, {_wheelPositionSupplied}, {latest} -> {paused}");
            yield return Capture("log-wheel");

            // 用真实点击记住阅读位置，并先选中另一条，防止未收到下一次点击也能通过。
            yield return Click(x, y);
            long anchor = Read<long>("_detailSequence");
            yield return Click(x, y + 28);
            Require(anchor > 1 && Read<long>("_detailSequence") == anchor + 1, "two adjacent log entries");
            _session.LogFormat(LogType.Log, null, "后台仍在记录");
            yield return Capture("paused");
            Require(Value<long>(logs, "Arrivals") == 1 && Mathf.Approximately(Read<float>("_logScroll"), paused),
                "paused list counts arrivals without moving");

            // 保持可见行和待搜索的 #45 仍在历史内，同时使最早的一批记录被淘汰。
            const int Additional = 480;
            for (int i = 0; i < Additional; i++)
            {
                _session.LogFormat(LogType.Log, null, "后台批次 {0}", i);
            }
            yield return null;
            yield return null;
            yield return Click(x, y);
            Require(Read<long>("_detailSequence") == anchor && Value<long>(logs, "Arrivals") == Additional + 1 &&
                Read<float>("_logScroll") < paused, "visible entry stays anchored during eviction");

            yield return Tap(window.width - 140, 107);
            Require(!Value<bool>(logs, "Paused") && Value<long>(logs, "Arrivals") == 0, "resume button");
            const string Marker = "已恢复，跟随最新日志";
            _session.LogFormat(LogType.Log, null, Marker);
            yield return null;
            yield return null;
            yield return Tap(205, window.height - 32);
            Require(Read<string>("_detail")?.Contains(Marker) == true && Read<float>("_logScroll") > paused,
                "resume follows the most recent entry");
            yield return Capture("resumed");
            Verified("FOLLOW");
        }

        private IEnumerator VerifyExport(int x, int y)
        {
            // 打开含日志确认后继续写入并淘汰原行，导出只允许使用确认所指的记录。
            int centerX = x + 560;
            int centerY = y + 392;
            yield return Tap(1048, 69);
            Require(!Read<bool>("_showOriginal"), "new share starts with safe actions");
            yield return Click(centerX, centerY + 51);
            Require(Read<bool>("_showOriginal") && Read<object>("_pending") == null, "open raw actions only");
            yield return Click(centerX - 104, centerY + 44);
            var pending = Read<object>("_pending");
            Require(pending != null, "export requires confirmation");
            yield return Click(centerX - 104, centerY + 44);
            Require(ReferenceEquals(pending, Read<object>("_pending")) && Read<string>("_notice") == null,
                "a second click at the original position cannot confirm or export");
            string fixedText = (string)pending.GetType().GetField("_text", BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(pending);
            Require(fixedText.Contains("level-42") && fixedText.Contains("level private-late"), "original filter matches");
            for (int i = 0; i < 515; i++)
            {
                _session.LogFormat(LogType.Log, null, "level new-private {0}", i);
            }
            yield return null;
            yield return Click(centerX + 104, centerY + 103);
            ArchiveExport("filtered.txt", fixedText);
            yield return Click(centerX + 104, centerY + 103);
            yield return Tap(1048, 69);
            yield return Click(centerX - 104, centerY + 1);
            ArchiveExport("summary.txt", null);
            yield return Click(centerX + 104, centerY + 103);
            yield return Tap(1048, 69);

            // 用本次自有的普通文件作为目标目录，走真实写入失败反馈，不改操作系统权限。
            string invalid = Path.Combine(_output, "summary.txt");
            _window.GetType().GetMethod("WriteReport", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(_window, new object[] { invalid, "should never overwrite a file" });
            Require(!Read<bool>("_succeeded") && Read<string>("_notice").Contains("导出失败"), "failed export feedback");
            yield return Capture("export-error");
            yield return Click(centerX + 104, centerY + 103);
            Verified("SHARE");
        }

        private void ArchiveExport(string name, string expected)
        {
            string path = Read<string>("_notice");
            string directory = Path.GetFullPath(Path.Combine(Application.persistentDataPath, "YLFramework", "Diagnostics"));
            Require(Read<bool>("_succeeded") && Path.GetDirectoryName(Path.GetFullPath(path)) == directory &&
                Path.GetFileName(path).StartsWith("diagnostic_", StringComparison.Ordinal) &&
                Path.GetExtension(path) == ".txt" && File.Exists(path), "new diagnostic file");
            var bytes = File.ReadAllBytes(path);
            string text = new System.Text.UTF8Encoding(false, true).GetString(bytes);
            Require(text.StartsWith("YLFramework 诊断摘要", StringComparison.Ordinal) && !text.Contains("new-private"),
                "UTF-8 and no later text");
            if (expected != null)
            {
                Require(text == expected, "export changed after confirmation");
            }
            else
            {
                Require(!text.Contains("private") && !text.Contains("level-42") && !text.Contains("ownership/"),
                    "summary contains no synthetic marker");
            }
            using (var saved = new FileStream(Path.Combine(_output, name), FileMode.CreateNew, FileAccess.Write))
            {
                saved.Write(bytes, 0, bytes.Length);
            }
            // 只清理本次由成功写入回执返回且内容仍一致的新文件。
            Require(bytes.SequenceEqual(File.ReadAllBytes(path)), "export changed before cleanup");
            File.Delete(path);
        }

        private IEnumerator VerifyInterruptedPointer(int x, int y)
        {
            var previous = _session;
            Post(0x0200, x + 170, y + 168);
            yield return null;
            Post(0x0201, x + 170, y + 168, 1);
            yield return null;
            yield return null;
            Require(Read<int>("_pointer") != 0, "pressed row owns the pointer");
            Require(LoggerManager.Disable(previous), "unbind logger while row is pressed");
            yield return null;
            yield return null;
            Require(Read<int>("_pointer") == 0, "release pointer on rebinding");
            Post(0x0202, x + 170, y + 168);
            yield return null;
            Require(LoggerManager.TryEnable(out _session), "replace logger after row press");
            yield return null;
            yield return Tap(158, 61);
            Require(Read<object>("_page").ToString() == "Resources", "tab click after pointer loss");
            yield return Tap(74, 68);
            Verified("REBIND");
        }

        [Serializable]
        private sealed class ResourceSample
        {
            public string step;
            public int matches;
            public int frames;
            public long microseconds;
            public long resultFrameBytes;
            public long nextFrameBytes;
        }

        // 记录投递到自有窗口至首个有效帧末的时间。整帧分配另列，不混入后台采集的基准。
        private IEnumerator MeasureResourceInput(string step, int matches, float x, float y, bool typeLetter = false,
            Func<bool> rowReady = null)
        {
            var resources = Value<object>(_window, "ResourceView");
            bool Ready() => Value<int>(resources, "Matches") == matches && (rowReady == null || rowReady());
            var window = Read<Rect>("_window");
            int targetX = (int)(window.x + x);
            int targetY = (int)(window.y + y);
            if (!typeLetter)
            {
                Post(0x0200, targetX, targetY);
                yield return null;
                Post(0x0201, targetX, targetY, 1);
                yield return null;
            }
            var endOfFrame = new WaitForEndOfFrame();
            using var gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 1);
            yield return null;
            Require(gc.Valid && !Ready(), "distinct starting state " + step);
            int startFrame = Time.frameCount;
            long start = Stopwatch.GetTimestamp();
            if (typeLetter)
            {
                Require(PostMessageW(_handle, 0x0102, new IntPtr('z'), new IntPtr(1)), "resource search input");
            }
            else
            {
                Post(0x0202, targetX, targetY);
            }
            do
            {
                yield return null;
                yield return endOfFrame;
                if (Time.frameCount - startFrame > 20)
                {
                    throw new InvalidOperationException("Resource input timed out: " + step);
                }
            }
            while (!Ready());
            long elapsed = Stopwatch.GetTimestamp() - start;
            var sample = new ResourceSample
            {
                step = step,
                matches = Value<int>(resources, "Matches"),
                frames = Time.frameCount - startFrame,
                microseconds = (long)Math.Round(elapsed * 1e6 / Stopwatch.Frequency)
            };
            yield return null;
            Require(gc.Count == 1, "missing resource result frame allocation");
            sample.resultFrameBytes = gc.LastValue;
            yield return null;
            sample.nextFrameBytes = gc.LastValue;
            Require(sample.resultFrameBytes >= 0 && sample.nextFrameBytes >= 0 &&
                Ready(), "resource frame unstable " + step);
            var samples = rowReady == null ? _evidence.resourceInputs : _evidence.rowInputs;
            samples.Add(sample);
        }

        private IEnumerator VerifyResourceSearch(ResourceSystem system, AssetLease<TextAsset> retained)
        {
            // 一份已领取的资产、511 份独立持有和一份仍由请求保管的成功结果。
            var leases = new List<AssetLease<TextAsset>>(511);
            RuntimeDebugger debugger = null;
            system.ClearDiagnosticsHistory();
            var earlier = system.GetDiagnostics();
            Require(earlier.LeaseCount == 1 && earlier.RequestCount == 0, "one original lease");
            try
            {
                for (int i = 0; i < 511; i++)
                {
                    leases.Add(retained.Retain((i < 128 ? "zone-" : "group-") + i));
                }
                using var request = system.AcquireAssetAsync<TextAsset>("ownership/message");
                yield return request;
                Require(request.Status == ResourceRequestStatus.Succeeded && RuntimeDebugger.TryEnable(out debugger),
                    "ready resource workload");
                _window = GameObject.Find("YLFramework.Diagnostics.RuntimeDebugger").GetComponent<MonoBehaviour>();
                debugger.Show();
                yield return null;
                yield return Tap(158, 61);
                var resources = Value<object>(_window, "ResourceView");
                yield return MeasureResourceInput("capture", 514, 61, 107);
                var snapshot = Value<ResourceDiagnosticsReport>(resources, "Selected");
                Require(snapshot.LeaseCount == 513 && snapshot.RequestCount == 1, "manual capture with unclaimed result");
                float foldedHeight = Read<float>("_resourceHeight");
                yield return MeasureResourceInput("expand", 514, 110, 335, rowReady: () =>
                    Read<object>("_openGroup") != null && Read<int>("_openIndex") == 0 &&
                    Read<float>("_resourceHeight") > foldedHeight);
                yield return MeasureResourceInput("fold", 514, 110, 335, rowReady: () =>
                    Read<object>("_openGroup") == null && Mathf.Approximately(Read<float>("_resourceHeight"), foldedHeight));
                for (int i = 0; i < 5; i++)
                {
                    yield return Tap(110, 231);
                    yield return MeasureResourceInput("partial", 128, 0, 0, typeLetter: true);
                    yield return MeasureResourceInput("empty", 0, 0, 0, typeLetter: true);
                    yield return MeasureResourceInput("clear", 514, 434, 233);
                    yield return MeasureResourceInput("previous", 1, 144, 107);
                    Require(ReferenceEquals(Value<ResourceDiagnosticsReport>(resources, "Selected"), earlier), "prior snapshot");
                    yield return MeasureResourceInput("latest", 514, 270, 107);
                    Require(ReferenceEquals(Value<ResourceDiagnosticsReport>(resources, "Selected"), snapshot) &&
                        system.GetDiagnosticsHistory().Count == 2, "filter or history sampled again");
                }
                yield return VerifyResourceResize(snapshot);
                Require(ReferenceEquals(Value<ResourceDiagnosticsReport>(resources, "Selected"), snapshot) &&
                    system.GetDiagnosticsHistory().Count == 2, "resize must not sample again");
            }
            finally
            {
                debugger?.Disable();
                foreach (var lease in leases)
                {
                    lease.Dispose();
                }
            }
            yield return null;
            Require(!_window && !RuntimeDebugger.IsEnabled && system.GetDiagnostics().LeaseCount == 1,
                "resource input measurements released all extra leases");
        }

        private IEnumerator VerifyResourceResize(ResourceDiagnosticsReport report)
        {
            // 复用 513 份租约的实际列表。只设置一次起始滚动位置，后续重排由窗口自行处理。
            var lines = Read<IList>("_resourceLines");
            int middle = report.LeaseCount / 2;
            var target = (ITuple)lines[middle + 1];
            var bounds = (Rect)target[0];
            Require((int)target[3] == middle, "expected a middle lease");
            var scroll = _window.GetType().GetField("_resourceScroll", BindingFlags.Instance | BindingFlags.NonPublic);
            scroll.SetValue(_window, new Vector2(0, bounds.y + 6));
            yield return Capture("resources-middle");

            int TopLease()
            {
                float y = Read<Vector2>("_resourceScroll").y;
                foreach (ITuple line in lines)
                {
                    if (((Rect)line[0]).yMax > y && (int)line[3] >= 0)
                    {
                        return report.Leases[(int)line[3]].Id;
                    }
                }
                throw new InvalidOperationException("No visible lease");
            }

            int expected = report.Leases[middle].Id;
            Require(TopLease() == expected, "middle scroll position");
            yield return Resize(480, 480);
            yield return Capture("resources-middle-compact");
            int compact = TopLease();
            yield return Resize(1280, 720);
            yield return Capture("resources-middle-return");
            int restored = TopLease();
            Debug.Log($"UI34 DEBUGGER_RESIZE ids={expected}/{compact}/{restored}");
            Require(compact == expected && restored == expected, "resize retains the first visible lease");
        }

        private IEnumerator VerifyResources()
        {
            yield return Resize(1920, 1080);
            yield return Tap(158, 61);
            var resources = Value<object>(_window, "ResourceView");
            Require(Value<ResourceDiagnosticsReport>(resources, "Selected") == null, "no automatic resource samples");
            yield return Capture("resources-off");
            _startup = new ResourceStartup(new ResourceConfiguration(diagnosticHistoryCapacity: 4),
                bindCoreResourceProvider: false);
            using var start = _startup.StartAsync();
            yield return start;
            var system = start.TakeResult().Resources;
            using var acquire = system.AcquireAssetAsync<TextAsset>("ownership/message");
            yield return acquire;
            _retained = acquire.TakeResult();
            using var scope = system.CreateScope("演示场景");
            scope.Own(_retained.Retain("演示场景"));
            using var extra = _retained.Retain("窗口示例");
            using var unclaimed = system.AcquireAssetAsync<TextAsset>("ownership/message");
            yield return unclaimed;
            Require(unclaimed.Status == ResourceRequestStatus.Succeeded && system.GetDiagnosticsHistory().Count == 0,
                "explicit capture only");
            yield return Capture("resources-pending");
            yield return Tap(358, 61);
            Require(Read<object>("_page").ToString() == "UI" && Value<object>(_window, "UIView") == null,
                "opening the UI tab does not capture");
            yield return Tap(64, 107);
            var empty = Value<object>(_window, "UIView");
            Require(empty != null && Value<int>(empty, "RootCount") == 0 && !EventSystem.current &&
                !Object.FindFirstObjectByType<UIRootContext>(FindObjectsInactive.Include),
                "empty UI capture does not create a root or input host");
            yield return Tap(158, 61);
            Require(Value<ResourceDiagnosticsReport>(resources, "Selected") == null &&
                system.GetDiagnosticsHistory().Count == 0, "ready service waits for manual capture");
            yield return Tap(61, 107);
            var before = Value<ResourceDiagnosticsReport>(resources, "Selected");
            Require(before != null && before.LeaseCount == 4 && system.GetDiagnosticsHistory().Count == 1,
                "capture shows four real leases");
            yield return Capture("resources-ready");
            // 只替换日志会话。资源搜索框仍在编辑，当前快照、输入焦点和筛选不应丢失。
            yield return Tap(110, 231);
            Require(PostMessageW(_handle, 0x0102, new IntPtr('m'), new IntPtr(1)), "type first resource character");
            yield return null;
            yield return null;
            Require(Value<string>(resources, "Search") == "m", "resource search has focus");
            Require(LoggerManager.Disable(_session), "unbind logger while typing a resource query");
            yield return null;
            Require(LoggerManager.TryEnable(out _session), "replace logger during a resource search");
            yield return null;
            yield return null;
            Require(PostMessageW(_handle, 0x0102, new IntPtr('e'), new IntPtr(1)), "type second resource character");
            yield return null;
            yield return null;
            Require(Value<string>(resources, "Search") == "me", "resource search retains focus on logger replacement");
            yield return Tap(434, 233);
            Require(Value<string>(resources, "Search") == "", "clear resource search");
            yield return Tap(125, 298);
            var groups = Value<IList>(resources, "Groups");
            bool LeasesOpen() => (bool)groups[0].GetType().GetField("Expanded", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(groups[0]);
            Require(!LeasesOpen(), "collapse lease rows");
            yield return Tap(125, 298);
            Require(LeasesOpen() &&
                ReferenceEquals(before, Value<ResourceDiagnosticsReport>(resources, "Selected")) &&
                system.GetDiagnosticsHistory().Count == 1, "reopening lease rows does not resample");
            using var busy = _startup.StopAsync();
            yield return busy;
            Require(busy.Error?.Kind == ResourceError.Busy, "owned resource stop reported Busy");
            yield return Tap(61, 107);
            yield return Tap(515, 233);
            var stopped = Value<ResourceDiagnosticsReport>(resources, "Selected");
            _evidence.blockers = stopped.Leases.Where(lease => lease.BlocksShutdown).Select(lease => lease.Id).ToArray();
            Require(before.State == ResourceSystemState.Ready && stopped.State == ResourceSystemState.ShuttingDown &&
                _evidence.blockers.Length == 2 && Value<int>(resources, "Matches") == 2 &&
                Value<bool>(resources, "OnlyBlockers") && system.GetDiagnosticsHistory().Count == 2,
                "blocker filter matches the two active owners");
            yield return Capture("resources-busy");
            float firstRow = 284 + 36 + 15;
            yield return Tap(110, firstRow);
            Require(Read<object>("_openGroup") == groups[0] &&
                stopped.Leases[Read<int>("_openIndex")].Id == _evidence.blockers[0], "expanded actual first blocker");
            yield return Capture("resources-row");
            yield return Tap(110, firstRow);
            Require(Read<object>("_openGroup") == null, "folding a row keeps the section");
            yield return Tap(1048, 143);
            Require(Read<bool>("_showResourceStats") && LeasesOpen(), "secondary snapshot metrics");
            yield return Capture("resources-stats");
            yield return Tap(1048, 143);
            yield return Tap(110, firstRow);
            Require(Read<object>("_openGroup") != null && system.GetDiagnosticsHistory().Count == 2,
                "opening metrics and a row does not sample again");
            yield return Tap(144, 107);
            Require(ReferenceEquals(Value<ResourceDiagnosticsReport>(resources, "Selected"), before) &&
                Read<object>("_openGroup") == null, "earlier snapshot drops expanded row");
            yield return Tap(270, 107);
            Require(ReferenceEquals(Value<ResourceDiagnosticsReport>(resources, "Selected"), stopped), "latest snapshot");
            extra.Dispose();
            _retained.Dispose();
            _retained = null;
            using var closed = _startup.StopAsync();
            yield return closed;
            Require(closed.TakeResult() && ResourceSystem.Current == null &&
                ReferenceEquals(Value<ResourceDiagnosticsReport>(resources, "Selected"), stopped),
                "closed service retains detached UI snapshot");
            yield return Capture("resources-closed");
            yield return Resize(480, 480);
            Require(Value<int>(resources, "Matches") == 2 && ReferenceEquals(
                Value<ResourceDiagnosticsReport>(resources, "Selected"), stopped), "compact resource layout");
            yield return Capture("resources-compact");
            yield return Resize(1920, 1080);
            Verified("RESOURCE");
            yield return Tap(258, 61);
            yield return new WaitForSecondsRealtime(0.65f);
            var metrics = Value<object>(_window, "SystemView");
            Require(Value<bool>(metrics, "HasFrameRate") && Value<long>(metrics, "ManagedBytes") > 0 &&
                Value<string>(metrics, "ScreenSize") == "1920 × 1080", "system sample");
            Require(!Read<bool>("_showApplication") && !Read<bool>("_showDisplay") && !Read<bool>("_showDevice"),
                "initial system overview");
            yield return Capture("system");
            float applicationY = 92 + 74 + 2 * 34 + 18;
            yield return Tap(120, applicationY);
            yield return Tap(120, applicationY + 36 + 4 * 34);
            yield return Tap(120, applicationY + 2 * 36 + 6 * 34);
            Require(Read<bool>("_showApplication") && Read<bool>("_showDisplay") && Read<bool>("_showDevice") &&
                Read<float>("_systemHeight") <= Read<Rect>("_window").height - 182, "all system fields fit");
            yield return Capture("system-expanded");
            yield return Tap(120, applicationY);
            Require(!Read<bool>("_showApplication") && Read<bool>("_showDevice"), "independent groups");
            Verified("SYSTEM");
            yield return Tap(71, 70);
        }

        private sealed class DiagnosticModule : Module
        {
        }

        private IEnumerator VerifyUI(Camera background)
        {
            var owner = new DiagnosticModule();
            var entry = Object.FindFirstObjectByType<UIAcceptanceEntry>();
            var rootObject = Object.Instantiate(entry.rootPrefab);
            var template = new GameObject("UI snapshot source", typeof(RectTransform));
            template.SetActive(false);
            object snapshot;
            try
            {
                var startup = ModuleManager.StartUpModule(owner);
                yield return startup;
                Require(startup.Exception == null && owner.State == ModuleState.Running, "UI snapshot owner started");
                var root = rootObject.GetComponentInChildren<UIRootContext>();
                var prefab = template.AddComponent<UIAcceptanceNestedPanel>();
                var options = new PanelOverrides { InstanceMode = PanelInstanceMode.Multiple, CacheOnClose = false };
                var top = owner.OpenPanel(prefab, 1, root, options);
                var hidden = owner.OpenPanel(prefab, 2, root, options);
                hidden.Hide();
                options.Modal = true;
                options.ParticipatesInTop = false;
                options.Layer = 1;
                var modal = owner.OpenPanel(prefab, 3, root, options);
                var handle = modal.CaptureHandle();
                yield return Tap(358, 61);
                Require(Value<int>(Value<object>(_window, "UIView"), "RootCount") == 0, "UI waits for recapture");
                yield return Tap(64, 107);
                snapshot = Value<object>(_window, "UIView");
                Require(Value<int>(snapshot, "RootCount") == 1 && Value<int>(snapshot, "PanelCount") == 3 &&
                    PanelManager.GetTopPanel(root) == top && PanelManager.GetModalPanel(root) == modal &&
                    PanelManager.GetFocusedPanel(root) == modal && handle.IsValid && top.IsInputBlocked &&
                    !hidden.IsVisible && !modal.IsInputBlocked, "UI reads the live modal and hidden sessions");
                yield return Capture("ui-panels");
            }
            finally
            {
                owner.Close();
                Object.Destroy(template);
                Object.Destroy(rootObject);
            }

            background.backgroundColor = new Color(0.67f, 0.74f, 0.83f);
            yield return Resize(464, 444);
            var compact = Read<Rect>("_window");
            Require(!rootObject && !EventSystem.current && compact.width == 440 && compact.height == 420,
                "minimum UI window");
            yield return Tap(46, 61);
            Require(Read<object>("_page").ToString() == "Logs", "compact logs tab");
            yield return Tap(120, 61);
            Require(Read<object>("_page").ToString() == "Resources", "compact resources tab");
            yield return Tap(194, 61);
            Require(Read<object>("_page").ToString() == "System", "compact system tab");
            yield return Tap(267, 61);
            Require(Read<object>("_page").ToString() == "UI" && ReferenceEquals(snapshot, Value<object>(_window, "UIView")),
                "compact UI tab retains the detached snapshot");
            yield return Capture("ui-compact");
            yield return Tap(368, 61);
            Require(Read<bool>("_sharing"), "compact UI share");
            yield return Tap(368, 61);
            Require(!Read<bool>("_sharing") && Read<object>("_page").ToString() == "UI", "return to compact UI");
            yield return Tap(389, 21);
            Require(!RuntimeDebugger.IsVisible, "hide from compact UI");
            yield return PressF3();
            Require(RuntimeDebugger.IsVisible && ReferenceEquals(snapshot, Value<object>(_window, "UIView")),
                "restoring UI does not rescan");
            // 标题栏两个按钮、四个页签、分享，再到采集按钮。
            for (int i = 0; i < 8; i++)
            {
                yield return PressWindowKey(9);
            }
            yield return PressWindowKey(32);
            Require(Value<int>(Value<object>(_window, "UIView"), "RootCount") == 0, "keyboard recaptures after exit");
            yield return Tap(46, 61);
            background.backgroundColor = new Color(0.06f, 0.07f, 0.09f);
        }

        private IEnumerator VerifyReading()
        {
            yield return Resize(800, 600);
            float width = Read<Rect>("_window").width;
            yield return Tap(width - 45, 107);
            var logs = Read<object>("_logs");
            Require(Value<object>(_window, "History") != null && !Value<bool>(logs, "Paused"), "clear with active session");
            yield return Capture("empty");
            yield return Tap(width - 270, 107);
            yield return Tap(202, 176);
            Require(Read<bool>("_captureErrorStack"), "capture the long entry stack");
            yield return Tap(width - 270, 107);
            string longText = "长文本演示   ·   <b>原样显示</b>   ·   assets/demo/scene/market/level42\n" +
                new string('路', 100) + "\n" + new string('x', 196) + "\n" + new string('栈', 16700);
            _session.LogFormat(LogType.Error, null, "{0}", longText);
            yield return null;
            Debug.developerConsoleVisible = false;
            yield return null;
            yield return Tap(172, 204);
            Require(Read<long>("_detailSequence") > 0 && Read<string>("_detail").Contains("已截断"),
                "selected truncated entry");
            yield return Capture("long-text");
            long selected = Read<long>("_detailSequence");
            yield return Tap(width - 58, 112);
            Require(!Value<bool>(logs, "IsDetailOpen"), "compact back to list");
            yield return Capture("compact-list");
            yield return Tap(172, 204);
            Require(Value<bool>(logs, "IsDetailOpen") && Read<long>("_detailSequence") == selected,
                "compact return to the same entry");
            yield return Tap(80, Read<Rect>("_window").height - 40);
            Require(Read<bool>("_showStack") && Read<string>("_detail").Contains("观察时调用栈"), "reveal captured stack");
            yield return Capture("log-stack");
            yield return Tap(80, Read<Rect>("_window").height - 40);
            Require(!Read<bool>("_showStack") && Read<string>("_detail").Contains("已截断"), "return to the message");
            yield return Tap(width - 162, 26);
            yield return Tap(width - 51, 27);
            Require(!RuntimeDebugger.IsVisible && !Read<bool>("_shortcuts"), "shortcuts hidden");
            yield return PressF3();
            Require(!RuntimeDebugger.IsVisible, "disabled shortcut ignored");
            yield return Capture("restore");
            yield return Click(752, 32);
            Require(RuntimeDebugger.IsVisible, "restore button");
            yield return Tap(width - 162, 26);
            Require(Read<bool>("_shortcuts"), "shortcuts restored");
            Verified("RECOVERY");
            yield return Resize(480, 480);
            yield return Capture("small-square");
            yield return Resize(1080, 2400);
            Require(Read<long>("_detailSequence") > 0, "portrait selection");
            yield return Capture("phone-portrait");
            yield return Resize(2400, 1080);
            Require(Read<long>("_detailSequence") > 0, "landscape selection");
            yield return Capture("phone-landscape");
            yield return Resize(1920, 1080);
            yield return Capture("log-detail");
            Verified("SIZES");
            yield return Resize(1280, 720);
        }

        internal IEnumerator Run()
        {
            string[] args = Environment.GetCommandLineArgs();
            int outputIndex = Array.IndexOf(args, "-ylDebuggerOutput");
            if (outputIndex < 0)
            {
                yield break;
            }
            using (var process = System.Diagnostics.Process.GetCurrentProcess())
            {
                _pid = process.Id;
            }
            _output = Path.GetFullPath(args[outputIndex + 1]);
            _evidence.pid = _pid;
            _evidence.resultId = args[Array.IndexOf(args, "-ylUIResult") + 1];
            Require(Directory.Exists(_output) && Directory.GetFileSystemEntries(_output).Length == 0,
                "fresh evidence folder");
            RequireOwnWindow();
            Require(!Application.isBatchMode && Screen.width == 1280 && Screen.height == 720, "window profile");

            var background = new GameObject("Diagnostic backdrop").AddComponent<Camera>();
            background.clearFlags = CameraClearFlags.SolidColor;
            background.cullingMask = 0;
            background.depth = 100;
            background.backgroundColor = new Color(0.67f, 0.74f, 0.83f);
            try
            {
                _keyboard = InputSystem.AddDevice<Keyboard>("YL.Debugger.Keyboard");
                Require(RuntimeDebugger.TryEnable(out _debugger) && !RuntimeDebugger.IsVisible, "initially hidden");
                _window = GameObject.Find("YLFramework.Diagnostics.RuntimeDebugger").GetComponent<MonoBehaviour>();
                yield return null;
                // 仅向自有宿主派发焦点和暂停回调，不切换系统焦点或改变用户桌面。
                _window.SendMessage("OnApplicationFocus", false, SendMessageOptions.RequireReceiver);
                yield return PressF3();
                Require(!RuntimeDebugger.IsVisible, "unfocused host ignores F3");
                _window.SendMessage("OnApplicationFocus", true, SendMessageOptions.RequireReceiver);
                _window.SendMessage("OnApplicationPause", true, SendMessageOptions.RequireReceiver);
                yield return PressF3();
                Require(!RuntimeDebugger.IsVisible, "suspended host ignores F3");
                _window.SendMessage("OnApplicationPause", false, SendMessageOptions.RequireReceiver);
                yield return PressF3();
                Require(RuntimeDebugger.IsVisible, "F3 opens the window");
                yield return VerifyManualShortcut();
                yield return Capture("no-logger");
                Require(LoggerManager.TryEnable(out _session), "application owns Logging");
                yield return null;
                for (int i = 0; i < 42; i++)
                {
                    _session.LogFormat(LogType.Log, null, "合成数据   ·   地图分区 {0:00} 已就绪", i);
                }
                _session.LogFormat(LogType.Warning, null, "贴图尚未完成加载，使用临时材质");
                _session.LogFormat(LogType.Assert, null, "校验队列超出预期长度");
                _session.LogFormat(LogType.Error, null, "未找到配置   ·   level-42");
                _session.LogFormat(LogType.Exception, null, "示例异常   ·   MissingScene\n  at Demo.LoadScene()\n  at Demo.Start()");
                // 合成错误会自动弹出 Unity Development Console。仅收起本次测试窗口的覆盖层，保留原始 Player 日志。
                yield return null;
                Debug.developerConsoleVisible = false;
                yield return Capture("log-list");
                var window = Read<Rect>("_window");
                Require(window.width > 900 && window.height > 500, "rendered bounds");
                yield return VerifyToolbar(window);
                int x = (int)window.x;
                int y = (int)window.y;
                yield return Click(x + 205, y + (int)window.height - 32);
                yield return Capture("log-selected");
                Require(Read<long>("_detailSequence") == 46 && Read<string>("_detail").Contains("MissingScene"),
                    "mouse selects the last exception");
                yield return Tap(window.width - 64, 148);
                Require(!Value<bool>(Read<object>("_logs"), "IsDetailOpen"), "wide detail folds");
                yield return Capture("log-return");
                yield return Tap(205, window.height - 32);
                Require(Read<long>("_detailSequence") == 46 && Value<bool>(Read<object>("_logs"), "IsDetailOpen"),
                    "reopen the same log");
                yield return VerifySelection(x, y);
                yield return Tap(window.width - 83, window.height - 40);
                Require(Read<object>("_pending") != null, "selected detail requires confirmation");
                yield return Tap(window.width / 2 - 104, window.height / 2 + 147);
                Require(!Read<bool>("_sharing") && Read<object>("_pending") == null, "selected detail copy cancelled");
                yield return VerifyPauseAndFollow(window);
                yield return Click(x + 150, y + 107);
                foreach (char letter in "level")
                {
                    Require(PostMessageW(_handle, 0x0102, new IntPtr(letter), new IntPtr(1)), "type query");
                    yield return null;
                }
                // 只有一条错误符合关键字。切换级别实际验证无命中提示，再恢复以验证分享范围。
                yield return Tap(514, 107);
                yield return Tap(265, 143);
                yield return Capture("no-matches");
                Require(CountDisplayedMatches() == 0, "hidden level has no matches");
                yield return Tap(265, 143);
                yield return Tap(514, 107);
                yield return Capture("search");
                Require(CountDisplayedMatches() == 1, "restored level shows the original match");
                var logs = Read<object>("_logs");
                var query = (string)logs.GetType().GetProperty("Search", BindingFlags.NonPublic | BindingFlags.Instance)
                    .GetValue(logs);
                Require(query == "level", "text input reached IMGUI");
                int shareX = x + (int)window.width - 72;
                Post(0x0200, shareX, y + 68);
                yield return null;
                Post(0x0201, shareX, y + 68, 1);
                yield return null;
                yield return new WaitForEndOfFrame();
                _session.LogFormat(LogType.Log, null, "level click-private");
                Post(0x0202, shareX, y + 68);
                yield return null;
                yield return null;
                Require(Read<bool>("_sharing"), "share menu opened");
                yield return Capture("share-menu");
                _session.LogFormat(LogType.Log, null, "level private-late");
                yield return null;
                yield return null;
                int centerX = x + (int)window.width / 2;
                int centerY = y + (int)window.height / 2 + 44;
                yield return Click(centerX, centerY + 51);
                Require(Read<bool>("_showOriginal") && Read<object>("_pending") == null && CountDisplayedMatches() == 1,
                    "raw menu preserves the last painted result");
                yield return Capture("share-original");
                yield return Click(centerX + 104, centerY + 44);
                var prompt = Read<object>("_pending");
                Require(prompt != null, "filtered copy prompt");
                int count = (int)prompt.GetType().GetField("Count", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(prompt);
                yield return Capture("confirm");
                Require(count == 1, $"only the last displayed records may enter the share prompt, got {count}");
                yield return Click(centerX - 104, centerY + 103);
                Require(!Read<bool>("_sharing") && Read<object>("_pending") == null, "cancel discarded frozen records");
                yield return VerifyExport(x, y);
                yield return VerifyInterruptedPointer(x, y);
                yield return Click(x + 158, y + 61);
                Require(Read<object>("_page").ToString() == "Resources", "resource tab");
                yield return Click(x + 75, y + 67);
                Require(Read<object>("_page").ToString() == "Logs", "logs tab");
                Post(0x0200, x + 130, y + 24);
                yield return null;
                Post(0x0201, x + 130, y + 24, 1);
                yield return null;
                Post(0x0200, x + 166, y + 28, 1);
                yield return null;
                Post(0x0202, x + 166, y + 28);
                yield return null;
                yield return null;
                Require(Read<Rect>("_window").x > x + 20, "title drag moves the window");
                yield return Capture("log-dragged");
                Verified("LOG");
                background.backgroundColor = new Color(0.06f, 0.07f, 0.09f);
                yield return VerifyResources();
                yield return VerifyUI(background);
                yield return VerifyReading();
                yield return VerifyFrameIsolation();
                yield return PressF3();
                Require(!RuntimeDebugger.IsVisible, "F3 hides the window");
            }
            finally
            {
                ObserveDraw = null;
                _wheelReceiver = null;
                _wheelTarget = null;
                _retained?.Dispose();
                _startup?.Dispose();
                _debugger?.Disable();
                LoggerManager.Disable(_session);
                if (_keyboard != null)
                {
                    InputSystem.RemoveDevice(_keyboard);
                }
                Object.Destroy(background.gameObject);
            }
            yield return null;
            Require(!RuntimeDebugger.IsEnabled && !LoggerManager.IsEnabled && !_window, "owned hosts released");
            _evidence.suppliedWheelPosition = _wheelPositionSupplied;
            using var measurement = new ResourceStartup(new ResourceConfiguration(diagnosticHistoryCapacity: 4),
                bindCoreResourceProvider: false);
            using var init = measurement.StartAsync();
            yield return init;
            var system = init.TakeResult().Resources;
            using var source = system.AcquireAssetAsync<TextAsset>("ownership/message");
            yield return source;
            using (var asset = source.TakeResult())
            {
                yield return DebuggerBenchmark.Run(_output, _evidence.resultId, system, asset);
                yield return VerifyResourceSearch(system, asset);
            }
            using var stop = measurement.StopAsync();
            yield return stop;
            Require(stop.TakeResult(), "benchmark releases all leases");
            Verified("MEASURED");
            using var receipt = new FileStream(Path.Combine(_output, "window.json"), FileMode.CreateNew);
            using var writer = new StreamWriter(receipt, new System.Text.UTF8Encoding(false));
            writer.Write(JsonUtility.ToJson(_evidence, true));
            Debug.Log("UI34 DEBUGGER_WINDOW_PASS");
        }
    }
}
#endif
