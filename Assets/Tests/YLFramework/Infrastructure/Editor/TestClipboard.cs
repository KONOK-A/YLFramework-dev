using System;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;

namespace YLFramework.Testing.Editor
{
    /// <summary>测试真实文本复制时只恢复仍属于本次命令的内容。断言和日志不得输出剪贴板原文。</summary>
    public sealed class TestClipboard : IDisposable
    {
        private static bool Windows => Application.platform == RuntimePlatform.WindowsEditor;
        private static uint Sequence => Windows ? GetClipboardSequenceNumber() : 0;

        private readonly string _original;
        private string _owned;
        private uint _sequence;
        private bool _disposed;

        public TestClipboard()
        {
            _sequence = Sequence;
            if (Windows)
            {
                CheckTextFormats();
            }
            _original = EditorGUIUtility.systemCopyBuffer;
            if (Windows && string.IsNullOrEmpty(_original))
            {
                // 其他应用持锁时 Unity 可能暂时读到空串，序号却没有变化。空值要在锁内确认后才能用来恢复。
                CheckTextFormats(confirmEmpty: true);
            }
            RequireCurrent();
        }

        public void Write(Action copy) => Write(copy, null);

        /// <summary>复制命令自行读回时，登记前还要核对预期文本，避免认领期间其他应用的写入。</summary>
        public void Write(Action copy, string expected)
        {
            RequireCurrent();
            copy();
            RecordWrite(expected);
        }

        /// <summary>在延迟命令真正执行时写入一次。登记本次序号后，反馈回调中的新复制不再归夹具所有。</summary>
        public void WriteText(string text)
        {
            RequireCurrent();
            EditorGUIUtility.systemCopyBuffer = text;
            RecordWrite(text);
        }

        /// <summary>只在当前命令同步写完时登记。异步菜单在自己的成功事件里调用，不能靠轮询文本认领。</summary>
        public void RecordWrite() => RecordWrite(null);

        private void RecordWrite(string expected)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(TestClipboard));
            }
            uint written = Sequence;
            if (Windows && _sequence == written)
            {
                throw new InvalidOperationException("未观察到本次测试的剪贴板写入。");
            }
            string actual = EditorGUIUtility.systemCopyBuffer;
            if (!string.IsNullOrEmpty(expected) && string.IsNullOrEmpty(actual))
            {
                // 系统监听器可能短暂占用剪贴板。只在写入时的序号下重试空读，绝不重新复制。
                System.Threading.SpinWait.SpinUntil(() => Sequence != written ||
                    !string.IsNullOrEmpty(actual = EditorGUIUtility.systemCopyBuffer), 200);
            }
            if (Sequence != written || (expected != null && actual != expected))
            {
                throw new InvalidOperationException("无法确认本次复制，保留当前剪贴板。");
            }
            _sequence = written;
            _owned = actual;
        }

        public string ReadText()
        {
            RequireCurrent();
            if (_owned == null)
            {
                throw new InvalidOperationException("未建立测试剪贴板内容，拒绝读取。");
            }
            string text = EditorGUIUtility.systemCopyBuffer;
            RequireCurrent();
            return text;
        }

        public void RequireCurrent()
        {
            if (_disposed || !IsCurrent())
            {
                throw new InvalidOperationException("剪贴板已变更，停止后续操作。");
            }
        }

        private bool IsCurrent()
        {
            // Windows 上再次复制相同文字也属于新内容。其他平台沿用文本比对。
            return Windows ? Sequence == _sequence : EditorGUIUtility.systemCopyBuffer == (_owned ?? _original);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            if (_owned == null || !IsCurrent())
            {
                return;
            }
            if (Windows)
            {
                // 系统监听器可能仍在读取上一条命令。取得空闲时机后再核对一次，不覆盖新复制。
                CheckTextFormats();
                if (!IsCurrent())
                {
                    return;
                }
            }
            EditorGUIUtility.systemCopyBuffer = _original;
            uint restored = Sequence;
            if (!System.Threading.SpinWait.SpinUntil(() =>
                Sequence == restored && EditorGUIUtility.systemCopyBuffer == _original, 200))
            {
                throw new InvalidOperationException("未能确认剪贴板已恢复。");
            }
        }

        private static void CheckTextFormats(bool confirmEmpty = false)
        {
            // 系统监听器可能短暂持锁。只重试打开，不重复派发命令。
            if (!System.Threading.SpinWait.SpinUntil(() => OpenClipboard(IntPtr.Zero), 150))
            {
                throw new InvalidOperationException("剪贴板被占用，未执行复制。");
            }
            try
            {
                // 允许系统合成的 ANSI、OEM、Unicode 和区域设置，图片、文件及富文本不读取。
                int count = CountClipboardFormats();
                uint format = 0;
                for (int i = 0; i < count; i++)
                {
                    format = EnumClipboardFormats(format);
                    if (format is not (1 or 7 or 13 or 16))
                    {
                        throw new InvalidOperationException("剪贴板格式无法仅用文本保留，未执行复制。");
                    }
                }
                if (confirmEmpty && count > 0)
                {
                    ConfirmEmptyText();
                }
            }
            finally
            {
                CloseClipboard();
            }
        }

        private static void ConfirmEmptyText()
        {
            const uint UnicodeText = 13;
            IntPtr data = GetClipboardData(UnicodeText);
            IntPtr text = data == IntPtr.Zero ? IntPtr.Zero : GlobalLock(data);
            if (text == IntPtr.Zero)
            {
                throw new InvalidOperationException("无法核对原剪贴板内容，未执行复制。");
            }
            try
            {
                if (Marshal.ReadInt16(text) != 0)
                {
                    throw new InvalidOperationException("原剪贴板文本未完整读取，未执行复制。");
                }
            }
            finally
            {
                GlobalUnlock(data);
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetClipboardData(uint format);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalLock(IntPtr data);
        [DllImport("kernel32.dll")]
        private static extern bool GlobalUnlock(IntPtr data);
        [DllImport("user32.dll")]
        private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")]
        private static extern bool CloseClipboard();
        [DllImport("user32.dll")]
        private static extern int CountClipboardFormats();
        [DllImport("user32.dll")]
        private static extern uint EnumClipboardFormats(uint format);
        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();
    }
}
