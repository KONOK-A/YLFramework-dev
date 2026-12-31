using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace YLFramework.Testing.Editor
{
#if !YL_STANDALONE_PROBE
    // 仅随 -Window 投放到自有宿主。UTF 负责每项测试和 TearDown，跨用例残留会使本轮失败。
    public static partial class YLTestEntry
    {
        private static string _windowTest;
        private static int[] _openWindows;
        private static int[] _selection;
        private static (Scene scene, bool dirty, int roots)[] _sceneState;
        private static Scene _activeScene;
        private static int _caseNumber;

        static partial void BeginWindowTest(string fullName)
        {
            WindowCapture.RequireIsolatedDesktop();
            if (_windowTest != null || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                throw new InvalidOperationException("Unexpected window test or Play Mode transition.");
            }
            _windowTest = fullName;
            _caseNumber++;
            _openWindows = OpenWindows();
            _selection = Selection.instanceIDs;
            _sceneState = SceneState();
            _activeScene = SceneManager.GetActiveScene();
        }

        static partial void CaptureCurrentWindow(EditorWindow window, string name)
        {
            if (string.IsNullOrEmpty(name) || _windowTest == null || !window || _openWindows.Contains(window.GetInstanceID()))
            {
                throw new InvalidOperationException("Capture a window opened by the current test.");
            }
            string file = $"window-{_caseNumber:D3}-{name}";
            WindowCapture.Save(window, _request.output, file);
            WriteProgress("Capture:" + file, _windowTest);
        }

        static partial void EndWindowTest(string fullName)
        {
            if (_windowTest != fullName || EditorApplication.isPlayingOrWillChangePlaymode ||
                !_openWindows.SequenceEqual(OpenWindows()) || !_selection.SequenceEqual(Selection.instanceIDs) ||
                _activeScene != SceneManager.GetActiveScene() || !_sceneState.SequenceEqual(SceneState()))
            {
                throw new InvalidOperationException("Window test left a window, selection or scene change: " + fullName);
            }
            WriteProgress("WindowClean", fullName);
            _windowTest = null;
        }

        private static int[] OpenWindows() => Resources.FindObjectsOfTypeAll<EditorWindow>()
            .Where(window => window && window.rootVisualElement.panel != null)
            .Select(window => window.GetInstanceID()).OrderBy(id => id).ToArray();

        private static (Scene, bool, int)[] SceneState() => Enumerable.Range(0, SceneManager.sceneCount)
            .Select(SceneManager.GetSceneAt).Select(scene => (scene, scene.isDirty, scene.rootCount)).ToArray();
    }

#endif

    internal static class WindowCapture
    {
        private const BindingFlags InstanceMembers =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        internal static void Save(EditorWindow window, string directory, string name)
        {
            RequireIsolatedDesktop();
            string path = GetOutputPrefix(directory, name);
            RequireSelectedWindow(window);
            Rect position = window.position;
            float scale = EditorGUIUtility.pixelsPerPoint;
            int width = Mathf.RoundToInt(position.width * scale);
            int height = Mathf.RoundToInt(position.height * scale);
            if (width < 2 || height < 2 || width > SystemInfo.maxTextureSize || height > SystemInfo.maxTextureSize)
            {
                throw new InvalidOperationException($"Invalid window size {width}x{height}.");
            }

            byte[] png = CaptureView(window, width, height);
            var root = window.rootVisualElement;
            var metadata = new Metadata
            {
                pid = GetCurrentProcessId(),
                unityVersion = Application.unityVersion,
                windowType = window.GetType().FullName,
                position = position,
                pixelsPerPoint = scale,
                width = width,
                height = height,
                isProSkin = EditorGUIUtility.isProSkin,
                hasFocus = EditorWindow.focusedWindow == window,
                focusedElementType = root.focusController?.focusedElement?.GetType().Name,
                elements = root.Query<VisualElement>().ToList()
                    .Where(v => v.visible && v.resolvedStyle.display != DisplayStyle.None &&
                        v.worldBound.width > 0 && v.worldBound.height > 0)
                    .Select(v => new Element
                    {
                        type = v.GetType().Name,
                        bounds = v.worldBound,
                        isEnabled = v.enabledInHierarchy,
                        isElided = v is TextElement label && label.isElided
                    }).ToArray()
            };
            WriteCapture(path, png, Encoding.UTF8.GetBytes(JsonUtility.ToJson(metadata, true)));
        }

        internal static void RequireIsolatedDesktop()
        {
            const int UserObjectName = 2;
            var name = new StringBuilder(256);
            if (Application.platform != RuntimePlatform.WindowsEditor || Application.isBatchMode ||
                !GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), UserObjectName,
                    name, name.Capacity * 2, out _) ||
                !Regex.IsMatch(name.ToString(), @"^YLTest-[0-9a-fA-F]{32}\z"))
            {
                throw new InvalidOperationException("Window capture requires an isolated graphical test desktop.");
            }
        }

        private static string GetOutputPrefix(string directory, string name)
        {
            if (string.IsNullOrEmpty(name) || !Regex.IsMatch(name, @"^[A-Za-z0-9_-]+\z") ||
                Regex.IsMatch(name, @"^(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                throw new ArgumentException("Invalid capture name.", nameof(name));
            }
            var output = new DirectoryInfo(directory);
            for (var folder = output; folder != null; folder = folder.Parent)
            {
                if (!folder.Exists || (folder.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("Capture output must be an existing directory without links.");
                }
            }
            return Path.Combine(output.FullName, name);
        }

        private static void RequireSelectedWindow(EditorWindow window)
        {
            // 两版 Editor 的 hasFocus 表示当前 HostView 实际显示的标签，键盘焦点另记。
            if (!window || !window.hasFocus || window.rootVisualElement.panel == null)
            {
                throw new InvalidOperationException("The target window must be attached and selected.");
            }
        }

        private static byte[] CaptureView(EditorWindow window, int width, int height)
        {
            // 只读取目标 EditorWindow 的本进程 GUIView，不截桌面或按窗口标题匹配。
            var parent = typeof(EditorWindow).GetField("m_Parent", InstanceMembers)
                ?? throw new MissingFieldException("EditorWindow.m_Parent");
            var view = parent.GetValue(window);
            var viewType = typeof(EditorWindow).Assembly.GetType("UnityEditor.GUIView", true);
            var grab = viewType.GetMethod("GrabPixels", InstanceMembers)
                ?? throw new MissingMethodException("GUIView.GrabPixels");
            var area = new Rect(0, 0, width, height);
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(width, height, 0,
                RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Texture2D image = null;
            try
            {
                // 临时纹理可能复用旧帧。先清空，避免读取失败时发布无关内容。
                RenderTexture.active = target;
                GL.Clear(false, true, Color.clear);
                RenderTexture.active = previous;
                image = new Texture2D(width, height, TextureFormat.RGBA32, false);
                var repaint = typeof(EditorWindow).GetMethod("RepaintImmediately", InstanceMembers)
                    ?? throw new MissingMethodException("EditorWindow.RepaintImmediately");
                repaint.Invoke(window, null);
                RequireSelectedWindow(window);
                grab.Invoke(view, new object[] { target, area });
                RenderTexture.active = target;
                image.ReadPixels(area, 0, 0);
                image.Apply();
                byte[] pixels = image.GetRawTextureData();
                // 窗口合成不使用透明度，未定义的 alpha 也不能参与空帧判定。
                for (int i = 3; i < pixels.Length; i += 4)
                {
                    pixels[i] = 255;
                }
                const int MinChannelValues = 32;
                if (pixels.Distinct().Take(MinChannelValues).Count() < MinChannelValues)
                {
                    throw new InvalidOperationException("The captured window is empty or nearly flat.");
                }

                // GUIView 首行是顶部，Texture2D 编码从底部开始。
                int stride = width * 4;
                var flipped = new byte[pixels.Length];
                for (int row = 0; row < height; row++)
                {
                    Buffer.BlockCopy(pixels, row * stride, flipped, (height - 1 - row) * stride, stride);
                }
                image.LoadRawTextureData(flipped);
                image.Apply();
                byte[] png = image.EncodeToPNG();
                if (png == null || png.Length == 0)
                {
                    throw new InvalidOperationException("Failed to encode the captured window.");
                }
                return png;
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(image);
                RenderTexture.ReleaseTemporary(target);
            }
        }

        private static void WriteCapture(string path, byte[] png, byte[] json)
        {
            string imagePath = path + ".png";
            string metadataPath = path + ".json";
            bool createdImage = false;
            bool createdMetadata = false;
            try
            {
                using var image = File.Open(imagePath, FileMode.CreateNew, FileAccess.Write);
                createdImage = true;
                using var metadata = File.Open(metadataPath, FileMode.CreateNew, FileAccess.Write);
                createdMetadata = true;
                image.Write(png, 0, png.Length);
                metadata.Write(json, 0, json.Length);
            }
            catch
            {
                if (createdImage)
                {
                    File.Delete(imagePath);
                }
                if (createdMetadata)
                {
                    File.Delete(metadataPath);
                }
                throw;
            }
        }

        [Serializable]
        private sealed class Metadata
        {
            public uint pid;
            public string unityVersion;
            public string windowType;
            public Rect position;
            public float pixelsPerPoint;
            public int width;
            public int height;
            public bool isProSkin;
            public bool hasFocus;
            public string focusedElementType;
            public Element[] elements;
        }

        [Serializable]
        private sealed class Element
        {
            public string type;
            public Rect bounds;
            public bool isEnabled;
            public bool isElided;
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern IntPtr GetThreadDesktop(uint threadId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetUserObjectInformation(IntPtr desktop, int index, StringBuilder text,
            int length, out int needed);
    }
}
