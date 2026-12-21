using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace YLFramework.Save
{
    /// <summary>
    /// 统一处理存档文件。读取不改盘，无法原子替换时保留原件并报告失败。
    /// </summary>
    /// <remarks>
    /// 每次写入独占临时文件，flush 后检查取消。File.Replace / File.Move 为提交点；
    /// 提交后不再检查取消，调用方必须按已成功提交处理。修复备份是显式操作。
    /// </remarks>
    internal static class SaveFileIO
    {
        /// <summary>备份文件后缀；写入替换时旧内容保留于此。</summary>
        public const string BackupSuffix = ".bak";

        /// <summary>临时文件名中追加唯一标识前的固定片段，正常提交后移走该临时文件。</summary>
        public const string TempSuffix = ".tmp";
        private const string CorruptSuffix = ".corrupt-";
        private const int MaxFileNameLength = 200;
        private static readonly UTF8Encoding _utf8NoBom = new UTF8Encoding(
            encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        // Windows 保留设备名（不区分大小写，带扩展名同样保留）
        private static readonly HashSet<string> _reservedDeviceNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        /// <summary>
        /// 校验对象 / 设置文件名（不含扩展名）是否合法。
        /// 约束：非空且非全空白；长度不超过 200；不含路径分隔符与非法字符；不为 <c>"." / ".."</c>；
        /// 末尾不是点或空白（Windows 会忽略这类字符，避免不同名称互相覆盖）；不是 Windows 保留设备名
        /// （如 <c>CON</c>、<c>COM1</c>，带扩展名的形式同样拒绝）。
        /// </summary>
        /// <param name="fileName">待校验的文件名。</param>
        /// <returns>合法返回 true，否则返回 false（不抛异常）。</returns>
        public static bool IsValidFileName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return false;
            }

            if (fileName.Length > MaxFileNameLength)
            {
                return false;
            }

            if (fileName == "." || fileName == "..")
            {
                return false;
            }

            if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return false;
            }

            if (fileName.IndexOfAny(new[] { '<', '>', ':', '"', '|', '?', '*' }) >= 0)
            {
                return false;
            }

            foreach (var character in fileName)
            {
                if (char.IsControl(character))
                {
                    return false;
                }
            }

            if (fileName.IndexOf('/') >= 0 || fileName.IndexOf('\\') >= 0)
            {
                return false;
            }

            var last = fileName[fileName.Length - 1];
            if (last == '.' || char.IsWhiteSpace(last))
            {
                return false;
            }

            var baseName = fileName.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            return !_reservedDeviceNames.Contains(baseName);
        }

        /// <summary>将文件名校验失败转为参数异常，阻止对象或设置名称携带路径穿越内容。</summary>
        internal static void ValidateFileName(string name)
        {
            if (!IsValidFileName(name))
            {
                throw new ArgumentException("Invalid save file name: " + name, nameof(name));
            }
        }

        /// <summary>以显式 JsonSerializer 配置生成 JSON 文本，不使用全局默认配置。</summary>
        internal static string Serialize(object value, JsonSerializerSettings settings, Formatting formatting)
        {
            using (var text = new StringWriter(CultureInfo.InvariantCulture))
            using (var writer = new JsonTextWriter(text) { Formatting = formatting })
            {
                JsonSerializer.Create(settings ?? new JsonSerializerSettings()).Serialize(writer, value);
                return text.ToString();
            }
        }

        /// <summary>
        /// 读取 JSON：主件缺失或 JSON / UTF-8 内容无效时尝试备份；其他 IO 与权限错误直接向外传播。
        /// </summary>
        /// <typeparam name="T">反序列化目标类型（引用类型）。</typeparam>
        /// <param name="path">主文件路径。</param>
        /// <param name="settings">JSON 序列化设置。</param>
        /// <param name="value">读取成功时的结果；失败为 null。</param>
        /// <param name="error">主件失败原因；主件成功为 null，备份成功时仍可能保留主件错误，两者失败时合并可用原因。</param>
        /// <returns>读取状态，见 <see cref="SaveReadStatus"/>。</returns>
        /// <remarks>
        /// 读取备份不修改任何文件，避免读操作消耗唯一良好备份或覆盖损坏证据。
        /// </remarks>
        public static SaveReadStatus ReadJson<T>(string path, JsonSerializerSettings settings, out T value, out string error)
            where T : class
        {
            var primary = ReadJsonFile(path, typeof(T), settings, out var data, out error, out _);
            value = (T)data;
            if (primary == SaveReadStatus.Success)
            {
                return primary;
            }

            var backupPath = path + BackupSuffix;
            var backup = ReadJsonFile(backupPath, typeof(T), settings, out data, out var backupError, out _);
            value = (T)data;
            if (backup == SaveReadStatus.Success)
            {
                return SaveReadStatus.RecoveredFromBackup;
            }

            error = string.IsNullOrEmpty(error) ? backupError : error + " | backup: " + backupError;
            return primary == SaveReadStatus.Missing && backup == SaveReadStatus.Missing ? SaveReadStatus.Missing : SaveReadStatus.Failed;
        }

        /// <summary>
        /// 尝试清理临时文件。忽略 IO 和权限错误，以免掩盖先前的写入异常。
        /// </summary>
        /// <param name="path">要删除的文件路径。</param>
        public static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        /// <summary>严格读取单个 UTF-8 JSON 文件，拒绝重复属性与 JSON null；内容错误返回失败，其他 IO 错误抛出。</summary>
        private static SaveReadStatus ReadJsonFile(string path, Type type, JsonSerializerSettings settings,
            out object value, out string error, out string json)
        {
            value = null;
            error = null;
            json = null;
            try
            {
                json = File.ReadAllText(path, _utf8NoBom);
                // 先检查文档结构，再按原文反序列化。避免重复属性被覆盖，也避免用解析树重新生成 JSON 改变日期等字符串。
                var document = JToken.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (document.Type == JTokenType.Null)
                {
                    throw new JsonSerializationException("JSON null is not save data.");
                }

                using (var text = new StringReader(json))
                using (var reader = new JsonTextReader(text))
                {
                    value = JsonSerializer.Create(settings ?? new JsonSerializerSettings()).Deserialize(reader, type);
                }

                if (type.IsInstanceOfType(value))
                {
                    return SaveReadStatus.Success;
                }

                error = value == null ? "反序列化结果为空" : "反序列化结果与目标类型不匹配：" + type;
                value = null;
                return SaveReadStatus.Failed;
            }
            catch (JsonException e)
            {
                error = e.Message;
                return SaveReadStatus.Failed;
            }
            catch (DecoderFallbackException e)
            {
                error = e.Message;
                return SaveReadStatus.Failed;
            }
            catch (FileNotFoundException)
            {
                // 仅真实的文件或目录缺失按 Missing 处理，不能用 File.Exists 隐藏权限或其他 IO 失败。
                return SaveReadStatus.Missing;
            }
            catch (DirectoryNotFoundException)
            {
                return SaveReadStatus.Missing;
            }
        }

        /// <summary>覆盖前确认主件可读或主备均缺失，拒绝覆盖需要显式恢复的数据。</summary>
        internal static void ValidateWritableJson(string path, Type valueType = null, JsonSerializerSettings settings = null)
        {
            // 重开 Store 后没有上次的回退记录。即将替换唯一备份时，必须先按本次业务类型验证主件。
            if (valueType != null && File.Exists(path + BackupSuffix))
            {
                if (ReadJsonFile(path, valueType, settings, out _, out var detail, out _) != SaveReadStatus.Success)
                {
                    throw new SaveRecoveryRequiredException(path, detail);
                }
                return;
            }

            var status = ReadJson<JToken>(path, null, out _, out var error);
            if (status == SaveReadStatus.Failed || status == SaveReadStatus.RecoveredFromBackup)
            {
                throw new SaveRecoveryRequiredException(path, error);
            }
        }

        /// <summary>校验备份后显式替换主件，先另存已有主件并保留原备份，返回被保留主件的路径或 null。</summary>
        internal static string RestoreBackup(string path, Type type, JsonSerializerSettings settings,
            CancellationToken cancellationToken, Action<object> validate = null)
        {
            var backup = path + BackupSuffix;
            if (ReadJsonFile(backup, type, settings, out var value, out var error, out var json) != SaveReadStatus.Success)
            {
                throw new InvalidDataException("Invalid backup: " + backup + " | " + error);
            }

            validate?.Invoke(value);
            cancellationToken.ThrowIfCancellationRequested();
            string preserved = null;
            if (File.Exists(path))
            {
                preserved = path + CorruptSuffix + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N");
                File.Copy(path, preserved, false);
            }
            WriteTextAtomic(path, json, cancellationToken, overwrite: true, keepBackup: false);
            return preserved;
        }

        /// <summary>独占写入并刷新唯一临时文件，再以替换或移动提交单文件；失败只尝试清理本次临时文件。</summary>
        /// <remarks>不提供多文件崩溃事务；取消只在提交前检查，提交完成后不会将成功改报取消。</remarks>
        internal static void WriteTextAtomic(string path, string content,
            CancellationToken cancellationToken = default, bool overwrite = true, bool keepBackup = true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = path + TempSuffix + "-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, _utf8NoBom))
                {
                    var buffer = new char[4096];
                    for (var offset = 0; offset < content.Length; offset += buffer.Length)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var count = Math.Min(buffer.Length, content.Length - offset);
                        content.CopyTo(offset, buffer, 0, count);
                        writer.Write(buffer, 0, count);
                    }
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (overwrite && File.Exists(path))
                {
                    File.Replace(tempPath, path, keepBackup ? path + BackupSuffix : null);
                }
                else
                {
                    File.Move(tempPath, path);
                }
            }
            catch
            {
                TryDelete(tempPath);
                throw;
            }
        }

        /// <summary>取得显式根目录的绝对路径并拒绝文件系统根及已有链接，不创建目录。</summary>
        internal static string NormalizeRoot(string root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                throw new ArgumentException("An explicit save root is required.", nameof(root));
            }

            var full = Path.GetFullPath(root);
            EnsureNoLinks(full);
            var normalized = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (normalized.Length <= Path.GetPathRoot(full).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length)
            {
                throw new ArgumentException("A filesystem root cannot be used as a save directory.", nameof(root));
            }

            return normalized;
        }

        /// <summary>向上检查已有路径及祖先，拒绝符号链接或目录联接；缺失节点留待后续操作创建。</summary>
        /// <remarks>这是操作前的路径检查，不是抵御并发替换路径的文件系统沙箱。</remarks>
        internal static void EnsureNoLinks(string path)
        {
            for (var current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            {
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(current);
                }
                catch (FileNotFoundException)
                {
                    continue;
                }
                catch (DirectoryNotFoundException)
                {
                    continue;
                }
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("Save paths cannot traverse symbolic links or junctions: " + current);
                }
            }
        }
    }
}
