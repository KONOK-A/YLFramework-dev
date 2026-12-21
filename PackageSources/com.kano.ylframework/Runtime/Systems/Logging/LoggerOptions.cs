using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Logging
{
    /// <summary>创建日志会话时复制的配置。控制台与文件分别过滤，之后修改配置或字典不会影响当前会话。</summary>
    public sealed class LoggerOptions
    {
        /// <summary>是否写入文件，默认关闭；开启后也要等首条通过文件过滤的日志才创建文件。</summary>
        public bool WriteToFile
        {
            get; set;
        }
        /// <summary>直接创建会话并写盘时须提供非空白目录。通过 LoggerManager 启用时，null 使用默认目录。</summary>
        public string Directory
        {
            get; set;
        }
        /// <summary>转发给原处理器的类别。null 放行全部已知类别，提供字典时只放行值为 true 的项，不影响事件。</summary>
        public Dictionary<LogType, bool> ConsoleFilter
        {
            get; set;
        }
        /// <summary>开启写盘后选取日志类别。null 放行全部已知类别，空字典禁止写入，过滤不影响事件。</summary>
        public Dictionary<LogType, bool> FileFilter
        {
            get; set;
        }
    }
}
