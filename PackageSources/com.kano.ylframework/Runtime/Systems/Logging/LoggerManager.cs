using System;
using System.IO;
using UnityEngine;
using YLFramework.Singletons;

namespace YLFramework.Logging
{
    /// <summary>显式主线程启用。仅持有自己的日志处理器和宿主，默认无自动创建、写盘或接管。</summary>
    public sealed class LoggerManager : MonoBehaviour
    {
        private static LoggerManager _host;
        private static LoggerSession _current;
        private LoggerSession _session;
        private ILogHandler _previous;

        /// <summary>注册执行会话重置清理，不在静态初始化时自动安装日志处理器。</summary>
        static LoggerManager() => SingletonSessionState.RegisterSessionReset(ResetSession);

        private static void ResetSession() => Disable(_current);

        /// <summary>是否仍登记着当前会话；不保证其他代码尚未替换 Unity 当前日志处理器。</summary>
        public static bool IsEnabled => _current != null;
        /// <summary>供观察者借用的已登记会话，未启用时为 null。读取不创建宿主，只有启用者负责关闭。</summary>
        public static LoggerSession Current => _current;

        /// <summary>在主线程显式安装日志处理器。启用者负责按本次会话身份关闭，观察者只借用 Current。</summary>
        /// <param name="session">新建的会话，未启用时为 null。</param>
        /// <param name="options">创建时复制的配置。默认不写文件。目录为 null 时使用应用持久化路径下的 YLFramework/Logs。</param>
        /// <returns>成功安装时为 true。已有会话或无法运行时返回 false，不替换处理器。安装过程中发生的异常仍会向外传播。</returns>
        /// <exception cref="ArgumentException">开启写盘却显式传入空字符串或纯空白目录。</exception>
        public static bool TryEnable(out LoggerSession session, LoggerOptions options = null)
        {
            session = null;
            if (_current != null || !SingletonSessionState.CanRunExecution)
            {
                return false;
            }

            options ??= new LoggerOptions();
            var resolved = new LoggerOptions
            {
                WriteToFile = options.WriteToFile,
                Directory = options.Directory ?? Path.Combine(Application.persistentDataPath, "YLFramework", "Logs"),
                ConsoleFilter = options.ConsoleFilter,
                FileFilter = options.FileFilter
            };
            var previous = Debug.unityLogger.logHandler;
            var created = new LoggerSession(previous, resolved, isManaged: true);
            GameObject obj = null;
            try
            {
                obj = new GameObject("YLFramework.Logging.LoggerManager");
                var host = obj.AddComponent<LoggerManager>();
                host._previous = previous;
                host._session = created;
                DontDestroyOnLoad(obj);
                Debug.unityLogger.logHandler = created;
                _host = host;
                _current = created;
                session = created;
                return true;
            }
            catch
            {
                created.Close();
                if (obj)
                {
                    Destroy(obj);
                }

                throw;
            }
        }

        /// <summary>在主线程关闭本方会话并销毁本方宿主；仅当 Unity 仍使用本方处理器时恢复前一个处理器。</summary>
        /// <param name="session">本次启用成功时取得的会话。</param>
        /// <returns>已关闭本次登记时为 true。传入 null、旧会话或独立会话时返回 false，不影响当前登记。</returns>
        public static bool Disable(LoggerSession session)
        {
            if (session == null || !ReferenceEquals(_current, session))
            {
                return false;
            }

            var host = _host;
            _host = null;
            if (host)
            {
                host.Release();
                Destroy(host.gameObject);
            }
            else
            {
                session.Close();
                _current = null;
            }
            return true;
        }

        /// <summary>释放本宿主的会话并清理匹配的静态引用，不覆盖其他代码后来安装的处理器。</summary>
        private void Release()
        {
            var session = _session;
            if (session == null)
            {
                return;
            }

            _session = null;
            if (ReferenceEquals(Debug.unityLogger.logHandler, session))
            {
                Debug.unityLogger.logHandler = _previous;
            }

            session.Close();
            if (ReferenceEquals(_current, session))
            {
                _current = null;
            }

            if (ReferenceEquals(_host, this))
            {
                _host = null;
            }
        }

        /// <summary>宿主停用时立即释放本方日志会话。</summary>
        private void OnDisable() => Release();
        /// <summary>宿主销毁时补做幂等释放。</summary>
        private void OnDestroy() => Release();
        /// <summary>应用退出时关闭文件句柄并交还仍由本方持有的处理器位置。</summary>
        private void OnApplicationQuit() => Release();
    }
}
