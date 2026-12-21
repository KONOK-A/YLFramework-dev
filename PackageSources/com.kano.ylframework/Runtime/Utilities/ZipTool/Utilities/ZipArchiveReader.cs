using System;
using System.IO;
using YLFramework.Utilities.ZipTool.Zip;

namespace YLFramework.Compression
{
    /// <summary>打开一次 ZIP 归档供多次查询和提取，使用完由创建者释放。</summary>
    /// <remarks>
    /// <para>请串行使用。指定代码页时全进程共享修改，直到释放读取器才恢复，嵌套使用应按创建顺序逆序释放。</para>
    /// <para>普通读取不校验 CRC，也没有密码入口。能列出名称不代表能读取条目。仅批量解压支持配额。</para>
    /// </remarks>
    public sealed class ZipArchiveReader : IDisposable
    {
        private const int BufferSize = 81920;

        private static readonly StringComparison _pathComparison =
            Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private ZipFile _zipFile;
        private CodePageScope _codePageScope;

        /// <summary>打开 ZIP 文件，由读取器持有并在关闭时释放内部文件流。</summary>
        /// <param name="zipFilePath">要打开的 ZIP 文件路径。</param>
        /// <param name="nameCodePage">可选的条目名解码代码页，指定时会临时改变进程级设置。</param>
        /// <exception cref="ArgumentNullException">归档路径为 null。</exception>
        /// <exception cref="IOException">文件不存在或读取失败。</exception>
        /// <exception cref="ZipException">文件不是有效的 ZIP 归档。</exception>
        public ZipArchiveReader(string zipFilePath, int? nameCodePage = null)
        {
            _codePageScope = new CodePageScope(nameCodePage);
            try
            {
                _zipFile = new ZipFile(zipFilePath);
            }
            catch
            {
                _codePageScope.Dispose();
                throw;
            }
        }

        /// <summary>从可寻址流打开 ZIP 归档，自行定位目录，不恢复原流位置。</summary>
        /// <param name="zipStream">可读、可寻址的归档流，使用期间请勿从外部移动位置。</param>
        /// <param name="leaveOpen">默认随读取器关闭输入流，设为 true 时正常释放读取器后仍由调用方关闭。</param>
        /// <param name="nameCodePage">可选的条目名解码代码页，指定时会临时改变进程级设置。</param>
        /// <remarks>目录读取发生在设置流所有权之前，构造失败时即使指定 leaveOpen 也可能关闭输入流。</remarks>
        /// <exception cref="ArgumentNullException">输入流为 null。</exception>
        /// <exception cref="ArgumentException">输入流不可寻址。</exception>
        /// <exception cref="ZipException">归档格式无效。</exception>
        public ZipArchiveReader(Stream zipStream, bool leaveOpen = false, int? nameCodePage = null)
        {
            if (zipStream == null)
            {
                throw new ArgumentNullException(nameof(zipStream));
            }

            _codePageScope = new CodePageScope(nameCodePage);
            try
            {
                _zipFile = new ZipFile(zipStream);
                _zipFile.IsStreamOwner = !leaveOpen;
            }
            catch
            {
                _codePageScope.Dispose();
                throw;
            }
        }

        /// <summary>归档的全部条目数，含目录。</summary>
        /// <exception cref="ObjectDisposedException">读取器已关闭。</exception>
        public int EntryCount
        {
            get
            {
                ThrowIfDisposed();
                return (int)_zipFile.Count;
            }
        }

        /// <summary>按归档顺序复制所有条目名。</summary>
        /// <returns>包含目录的名称数组，保留条目名中的分隔符，关闭读取器后仍可用。</returns>
        /// <exception cref="ObjectDisposedException">读取器已关闭。</exception>
        public string[] GetEntryNames()
        {
            ThrowIfDisposed();

            var names = new string[EntryCount];
            int index = 0;
            foreach (ZipEntry entry in _zipFile)
            {
                names[index++] = entry.Name;
            }

            return names;
        }

        /// <summary>检查归档中是否有指定名称的条目。</summary>
        /// <param name="entryName">归档内的条目名，查找时不区分大小写。</param>
        /// <returns>找到文件或目录条目时为 true。</returns>
        /// <exception cref="ObjectDisposedException">读取器已关闭。</exception>
        public bool ContainsEntry(string entryName)
        {
            ThrowIfDisposed();
            return _zipFile.GetEntry(entryName) != null;
        }

        /// <summary>查询条目声明的解压大小，不读取内容验证。</summary>
        /// <param name="entryName">归档内的条目名，查找时不区分大小写。</param>
        /// <param name="size">声明的字节数，缺失、未知或负值时为 0。</param>
        /// <returns>存在条目时为 true，包含目录及大小未知的条目。</returns>
        /// <exception cref="ObjectDisposedException">读取器已关闭。</exception>
        public bool TryGetEntrySize(string entryName, out long size)
        {
            ThrowIfDisposed();

            ZipEntry entry = _zipFile.GetEntry(entryName);
            if (entry == null)
            {
                size = 0;
                return false;
            }

            size = Math.Max(entry.Size, 0);
            return true;
        }

        /// <summary>将条目完整解压到内存，不使用批量解压配额。</summary>
        /// <param name="entryName">归档内的条目名，查找时不区分大小写。</param>
        /// <returns>由调用方持有的字节数组，关闭读取器后仍可使用。</returns>
        /// <exception cref="FileNotFoundException">未找到指定条目。</exception>
        /// <exception cref="ObjectDisposedException">读取器已关闭。</exception>
        public byte[] ReadEntryBytes(string entryName)
        {
            ThrowIfDisposed();

            ZipEntry entry = GetRequiredEntry(entryName);
            using (Stream entryStream = _zipFile.GetInputStream(entry))
            using (var memoryStream = new MemoryStream())
            {
                CopyStream(entryStream, memoryStream, new byte[BufferSize]);
                return memoryStream.ToArray();
            }
        }

        /// <summary>尝试将条目完整解压到内存，不使用批量解压配额。</summary>
        /// <param name="entryName">归档内的条目名，查找时不区分大小写。</param>
        /// <param name="bytes">成功时为完整的解压数据，未找到条目时为 null。</param>
        /// <returns>读取成功时为 true，捕获 FileNotFoundException 时为 false，其他错误仍会传播。</returns>
        /// <exception cref="ObjectDisposedException">读取器已关闭。</exception>
        public bool TryReadEntryBytes(string entryName, out byte[] bytes)
        {
            try
            {
                bytes = ReadEntryBytes(entryName);
                return true;
            }
            catch (FileNotFoundException)
            {
                bytes = null;
                return false;
            }
        }

        /// <summary>打开依赖当前归档的条目流，按需读取，读取量由调用方控制。</summary>
        /// <param name="entryName">归档内的条目名，查找时不区分大小写。</param>
        /// <returns>调用方必须先释放此流再关闭读取器，关闭读取器后不可再读。</returns>
        /// <exception cref="FileNotFoundException">未找到指定条目。</exception>
        /// <exception cref="ObjectDisposedException">读取器已关闭。</exception>
        public Stream OpenEntryStream(string entryName)
        {
            ThrowIfDisposed();

            ZipEntry entry = GetRequiredEntry(entryName);
            return _zipFile.GetInputStream(entry);
        }

        /// <summary>提取单个文件到指定路径，不套用批量解压配额。</summary>
        /// <param name="entryName">归档内的条目名，查找时不区分大小写。</param>
        /// <param name="destFilePath">调用方指定的最终文件路径，不与条目名拼接，按需创建父目录。</param>
        /// <param name="overwrite">默认覆盖，设为 false 时保留已存在的文件。</param>
        /// <returns>写出文件时为 true，条目缺失、为目录或跳过已有文件时为 false。</returns>
        /// <remarks>请自行确认目标路径及链接。先写同目录临时文件，再删旧文件并改名，改名失败可能已失去旧文件。</remarks>
        /// <exception cref="ObjectDisposedException">读取器已关闭。</exception>
        public bool ExtractEntry(string entryName, string destFilePath, bool overwrite = true)
        {
            ThrowIfDisposed();

            ZipEntry entry = _zipFile.GetEntry(entryName);
            if (entry == null || entry.IsDirectory)
            {
                return false;
            }

            if (!overwrite && File.Exists(destFilePath))
            {
                return false;
            }

            string parentDirectory = Path.GetDirectoryName(destFilePath);
            if (!string.IsNullOrEmpty(parentDirectory))
            {
                Directory.CreateDirectory(parentDirectory);
            }

            string tempPath = CreateTempPath(destFilePath);
            try
            {
                using (Stream entryStream = _zipFile.GetInputStream(entry))
                using (FileStream outputStream = File.Create(tempPath))
                {
                    CopyStream(entryStream, outputStream, new byte[BufferSize]);
                }

                ReplaceFile(tempPath, destFilePath);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }

            return true;
        }

        /// <summary>预检全部路径与配额后，逐项创建目录并解压文件。</summary>
        /// <param name="destDirectory">由调用方控制的输出目录，预检查通过后按需创建。</param>
        /// <param name="options">批量解压配额，null 表示不限制，解压期间请勿修改。</param>
        /// <param name="overwrite">默认覆盖已有文件，设为 false 时跳过并按元数据计入进度。</param>
        /// <param name="onProgress">可选的同步回调，按已处理字节与声明总量报告 0 到 1 的比例。抛错会中断解压。</param>
        /// <returns>实际写出的文件数，不含目录与跳过的文件。</returns>
        /// <remarks>
        /// <para>只检查规范化路径，不解析符号链接或重解析点。预检失败不创建目录，复制时再按实际字节复核配额。</para>
        /// <para>正常结束时最后一次进度为 1，空包也通知一次。进度到达 1 时文件可能尚未改名，应以正常返回为准。</para>
        /// <para>按 <see cref="ExtractEntry"/> 的方式逐文件替换。出错时尝试删除当前临时文件，不回滚已提交的文件和目录。</para>
        /// </remarks>
        /// <exception cref="ArgumentNullException">目标目录为 null。</exception>
        /// <exception cref="ArgumentOutOfRangeException">任一配额为负数。</exception>
        /// <exception cref="InvalidDataException">条目路径无效、越出目标目录或超出配额。</exception>
        /// <exception cref="ObjectDisposedException">读取器已关闭。</exception>
        public int ExtractAll(string destDirectory, UnzipOptions options = null,
            bool overwrite = true, Action<float> onProgress = null)
        {
            ThrowIfDisposed();

            if (destDirectory == null)
            {
                throw new ArgumentNullException(nameof(destDirectory));
            }

            ValidateOptions(options);

            string destRoot = Path.GetFullPath(destDirectory);
            string destRootWithSeparator = AppendDirectorySeparator(destRoot);

            // 整个归档预检通过后才创建目标目录，复制时再按实际字节复核配额。
            long declaredBytes = ValidateArchiveEntries(destRoot, destRootWithSeparator, options);

            Directory.CreateDirectory(destRoot);

            var buffer = new byte[BufferSize];
            long processedBytes = 0;
            int writtenCount = 0;

            foreach (ZipEntry entry in _zipFile)
            {
                string targetPath = GetSafeTargetPath(destRoot, destRootWithSeparator, entry.Name);

                if (entry.IsDirectory)
                {
                    Directory.CreateDirectory(targetPath);
                    continue;
                }

                if (!entry.IsFile)
                {
                    continue;
                }

                if (!overwrite && File.Exists(targetPath))
                {
                    processedBytes += Math.Max(entry.Size, 0);
                    ReportProgress(onProgress, processedBytes, declaredBytes);
                    continue;
                }

                string parentDirectory = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parentDirectory))
                {
                    Directory.CreateDirectory(parentDirectory);
                }

                long entryBytesWritten = 0;
                string tempPath = CreateTempPath(targetPath);
                try
                {
                    using (Stream entryStream = _zipFile.GetInputStream(entry))
                    using (FileStream outputStream = File.Create(tempPath))
                    {
                        int read;
                        while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            // 元数据可能低估实际大小，每次写入前再按剩余配额检查。累计量还包含按声明大小跳过的文件。
                            if (options != null && options.MaxEntryUncompressedBytes > 0
                                && read > options.MaxEntryUncompressedBytes - entryBytesWritten)
                            {
                                throw new InvalidDataException("zip 条目实际解压大小超过限制：" + entry.Name + "。");
                            }

                            if (options != null && options.MaxTotalUncompressedBytes > 0
                                && read > options.MaxTotalUncompressedBytes - processedBytes)
                            {
                                throw new InvalidDataException("zip 实际解压总量超过限制。");
                            }

                            entryBytesWritten += read;
                            processedBytes += read;
                            outputStream.Write(buffer, 0, read);
                            ReportProgress(onProgress, processedBytes, declaredBytes);
                        }
                    }

                    ReplaceFile(tempPath, targetPath);
                }
                finally
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }

                writtenCount++;
            }

            // 空归档没有可用的分母，声明总量偏大时也可能未报满进度，两种情况都在全部提交后补报。
            if (onProgress != null && (declaredBytes == 0 || processedBytes < declaredBytes))
            {
                onProgress(1f);
            }

            return writtenCount;
        }

        /// <summary>
        /// 关闭归档并在 finally 中恢复编码；成功关闭后可重复调用，调用方仍须先释放自行打开的条目流。
        /// </summary>
        public void Dispose()
        {
            try
            {
                if (_zipFile != null)
                {
                    _zipFile.Close();
                    _zipFile = null;
                }
            }
            finally
            {
                _codePageScope.Dispose();
            }
        }

        /// <summary>在归档关闭后拒绝继续查询、读取或解压。</summary>
        private void ThrowIfDisposed()
        {
            if (_zipFile == null)
            {
                throw new ObjectDisposedException(nameof(ZipArchiveReader));
            }
        }

        /// <summary>按名称取得必需条目，不存在时抛出包含条目名的文件未找到异常。</summary>
        private ZipEntry GetRequiredEntry(string entryName)
        {
            ZipEntry entry = _zipFile.GetEntry(entryName);
            if (entry == null)
            {
                throw new FileNotFoundException("zip 中不存在条目：" + entryName, _zipFile.Name);
            }

            return entry;
        }

        /// <summary>校验所有条目路径、条目数和声明大小，返回文件声明的解压总字节数。</summary>
        private long ValidateArchiveEntries(string destRoot, string destRootWithSeparator, UnzipOptions options)
        {
            long declaredBytes = 0;
            long entryCount = 0;
            // 目录也计入条目数，但只有文件的已知大小计入声明总量。
            foreach (ZipEntry entry in _zipFile)
            {
                entryCount++;
                if (options != null && options.MaxEntryCount > 0 && entryCount > options.MaxEntryCount)
                {
                    throw new InvalidDataException("zip 条目数超过限制：" + entryCount + " > " + options.MaxEntryCount + "。");
                }

                GetSafeTargetPath(destRoot, destRootWithSeparator, entry.Name);

                if (!entry.IsFile || entry.Size <= 0)
                {
                    continue;
                }

                if (options != null && options.MaxEntryUncompressedBytes > 0
                    && entry.Size > options.MaxEntryUncompressedBytes)
                {
                    throw new InvalidDataException("zip 条目解压后大小超过限制：" + entry.Name + " " + entry.Size
                        + " > " + options.MaxEntryUncompressedBytes + "。");
                }

                if (options != null && options.MaxTotalUncompressedBytes > 0
                    && entry.Size > options.MaxTotalUncompressedBytes - declaredBytes)
                {
                    throw new InvalidDataException("zip 解压后总大小超过限制：" + (declaredBytes + entry.Size)
                        + " > " + options.MaxTotalUncompressedBytes + "。");
                }

                declaredBytes += entry.Size;
            }

            return declaredBytes;
        }

        /// <summary>允许缺省配额，拒绝任一负数限制，保留 0 表示不限制的约定。</summary>
        private static void ValidateOptions(UnzipOptions options)
        {
            if (options == null)
            {
                return;
            }

            if (options.MaxTotalUncompressedBytes < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(options), options.MaxTotalUncompressedBytes,
                    "MaxTotalUncompressedBytes 不能为负数，0 表示不限制。");
            }

            if (options.MaxEntryUncompressedBytes < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(options), options.MaxEntryUncompressedBytes,
                    "MaxEntryUncompressedBytes 不能为负数，0 表示不限制。");
            }

            if (options.MaxEntryCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(options), options.MaxEntryCount,
                    "MaxEntryCount 不能为负数，0 表示不限制。");
            }
        }

        /// <summary>在目标路径后附加随机后缀，生成同目录临时文件名，不在此创建文件。</summary>
        private static string CreateTempPath(string targetPath)
        {
            return targetPath + ".tmp-" + Guid.NewGuid().ToString("N");
        }

        /// <summary>将已写完的临时文件提交到最终目标位置。</summary>
        private static void ReplaceFile(string tempPath, string targetPath)
        {
            // 替换实现为"删除旧文件 + 改名"，不是原子操作；若改名失败，旧文件已删除，临时文件由调用方 finally 清理
            if (File.Exists(targetPath))
            {
                File.Delete(targetPath);
            }

            File.Move(tempPath, targetPath);
        }

        /// <summary>规范化根目录与条目名组合后的路径，并要求结果为根目录下的字面子路径。</summary>
        private static string GetSafeTargetPath(string destRoot, string destRootWithSeparator, string entryName)
        {
            if (string.IsNullOrEmpty(entryName))
            {
                throw new InvalidDataException("zip 条目名为空。");
            }

            string targetPath;
            try
            {
                targetPath = Path.GetFullPath(Path.Combine(destRoot, entryName));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                throw new InvalidDataException("zip 条目名非法：" + entryName, ex);
            }

            if (!targetPath.StartsWith(destRootWithSeparator, _pathComparison))
            {
                throw new InvalidDataException("zip 条目路径越界（Zip Slip）：" + entryName);
            }

            return targetPath;
        }

        /// <summary>补齐目录末尾分隔符，供子路径前缀比较区分同级的相似目录名。</summary>
        private static string AppendDirectorySeparator(string directoryPath)
        {
            if (directoryPath.Length > 0)
            {
                char last = directoryPath[directoryPath.Length - 1];
                if (last == Path.DirectorySeparatorChar || last == Path.AltDirectorySeparatorChar)
                {
                    return directoryPath;
                }
            }

            return directoryPath + Path.DirectorySeparatorChar;
        }

        /// <summary>在总量为正时同步报告处理比例，并把超出元数据总量的进度截到 1。</summary>
        private static void ReportProgress(Action<float> onProgress, long processedBytes, long totalBytes)
        {
            if (onProgress == null || totalBytes <= 0)
            {
                return;
            }

            float value = (float)processedBytes / totalBytes;
            onProgress(value > 1f ? 1f : value);
        }

        /// <summary>使用调用方提供的缓冲区复制至输入结束，不关闭流，也不执行 CRC 或配额校验。</summary>
        private static void CopyStream(Stream input, Stream output, byte[] buffer)
        {
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
            }
        }
    }
}
