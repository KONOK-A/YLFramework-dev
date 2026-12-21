using System;
using System.IO;
using YLFramework.Utilities.ZipTool;
using YLFramework.Utilities.ZipTool.Zip;
using YLFramework.Utilities.ZipTool.Zip.Compression;

namespace YLFramework.Compression
{
    /// <summary>按路径打包目录、解压文件或查询 ZIP 归档，每次读取独立打开并关闭归档。</summary>
    /// <remarks>
    /// <para>指定条目名代码页会临时改变进程级设置，方法退出时恢复，请勿并发切换。需要连续访问时可使用 <see cref="ZipArchiveReader"/>。</para>
    /// <para>普通解压不校验 CRC，也不支持传入密码。批量解压仅检查规范化后的路径，不解析链接，目标目录应由调用方控制。</para>
    /// <para>文件替换不保证原子性，中途失败不回滚已写出的文件。进度为 1 时最后一个文件可能尚未提交，请以正常返回为准。</para>
    /// </remarks>
    public class ZipUtility
    {
        private static readonly StringComparison _pathComparison =
            Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>按默认压缩级别递归打包所有文件，不生成目录条目。</summary>
        /// <param name="folderPathToZip">要打包的现有目录。</param>
        /// <param name="outputZipFileName">输出 ZIP 文件路径，父目录须已存在，允许覆盖旧文件。</param>
        /// <remarks>源目录中已存在的旧输出也可能被打包，需要排除时使用带过滤器的重载。</remarks>
        /// <exception cref="ArgumentNullException">任一路径为 null。</exception>
        /// <exception cref="DirectoryNotFoundException">源目录或输出文件的父目录不存在。</exception>
        public static void ZipFolder(string folderPathToZip, string outputZipFileName)
        {
            ZipFolder(folderPathToZip, outputZipFileName, recurse: true, fileFilter: string.Empty);
        }

        /// <summary>按目录和文件过滤规则打包文件，不生成目录条目。</summary>
        /// <param name="folderPathToZip">要打包的现有目录。</param>
        /// <param name="outputZipFileName">输出 ZIP 文件路径，父目录须已存在，允许覆盖旧文件。</param>
        /// <param name="recurse">是否扫描子目录。</param>
        /// <param name="fileFilter">分号分隔的正则表达式，前缀 + 表示包含，- 表示排除，null 或空串不过滤。</param>
        /// <param name="directoryFilter">子目录过滤表达式，语法同文件过滤器，默认不过滤。</param>
        /// <param name="compressionLevel">可选压缩级别，默认沿用底层库设置。</param>
        /// <remarks>
        /// <para>输出在源目录内或已存在时，先在系统临时目录打包，再复制覆盖。打包失败保留旧输出，复制失败可能损坏旧文件。</para>
        /// <para>源目录内的旧输出仍会参与扫描，需要时请显式过滤。</para>
        /// </remarks>
        /// <exception cref="ArgumentNullException">任一路径为 null。</exception>
        /// <exception cref="DirectoryNotFoundException">源目录或输出文件的父目录不存在。</exception>
        public static void ZipFolder(string folderPathToZip, string outputZipFileName, bool recurse,
            string fileFilter, string directoryFilter = null, Deflater.CompressionLevel? compressionLevel = null)
        {
            if (folderPathToZip == null)
            {
                throw new ArgumentNullException(nameof(folderPathToZip));
            }

            if (outputZipFileName == null)
            {
                throw new ArgumentNullException(nameof(outputZipFileName));
            }

            if (!Directory.Exists(folderPathToZip))
            {
                throw new DirectoryNotFoundException("待压缩目录不存在：" + folderPathToZip);
            }

            var fastZip = new FastZip();
            if (compressionLevel.HasValue)
            {
                fastZip.CompressionLevel = compressionLevel.Value;
            }

            string outputFullPath = Path.GetFullPath(outputZipFileName);
            bool outputInsideSource = IsPathInside(outputFullPath, Path.GetFullPath(folderPathToZip));
            // 暂存可以隔离打包失败，并避免扫描到本次正在写入的目标 ZIP。最终复制仍可能失败。
            if (outputInsideSource || File.Exists(outputFullPath))
            {
                string tempPath = Path.Combine(Path.GetTempPath(), "ylfw_zip_" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    fastZip.CreateZip(tempPath, folderPathToZip, recurse, fileFilter ?? string.Empty, directoryFilter);
                    File.Copy(tempPath, outputFullPath, true);
                }
                finally
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
            }
            else
            {
                fastZip.CreateZip(outputFullPath, folderPathToZip, recurse, fileFilter ?? string.Empty, directoryFilter);
            }
        }

        /// <summary>预检路径后逐项解压到目录，不限制条目数或解压大小。</summary>
        /// <param name="zipFilePath">要打开的 ZIP 文件路径。</param>
        /// <param name="destDirectory">由调用方控制的输出目录，预检查通过后按需创建。</param>
        /// <param name="overwrite">默认覆盖已有文件，设为 false 时跳过并按元数据计入进度。</param>
        /// <param name="onProgress">可选的同步回调，按已处理字节与声明总量报告 0 到 1 的比例。抛错会中断解压。</param>
        /// <param name="nameCodePage">可选的条目名解码代码页，指定时会临时改变进程级设置。</param>
        /// <returns>实际写出的文件数，不含目录与跳过的文件。</returns>
        /// <remarks>正常完成时最后一次进度为 1，空包也通知一次。逐文件先写临时文件再删旧文件并改名，失败后不回滚。</remarks>
        /// <exception cref="ArgumentNullException">归档或目标路径为 null。</exception>
        /// <exception cref="InvalidDataException">条目路径无效或越出目标目录。</exception>
        public static int UnzipToDirectory(string zipFilePath, string destDirectory, bool overwrite = true,
            Action<float> onProgress = null, int? nameCodePage = null)
        {
            using (var reader = new ZipArchiveReader(zipFilePath, nameCodePage))
            {
                return reader.ExtractAll(destDirectory, null, overwrite, onProgress);
            }
        }

        /// <summary>先按元数据预检路径和配额，再在复制时复核实际解压字节数。</summary>
        /// <param name="zipFilePath">要打开的 ZIP 文件路径。</param>
        /// <param name="destDirectory">由调用方控制的输出目录，预检查通过后按需创建。</param>
        /// <param name="options">批量解压配额，null 表示不限制，解压期间请勿修改。</param>
        /// <param name="overwrite">默认覆盖已有文件，设为 false 时跳过并按元数据计入进度。</param>
        /// <param name="onProgress">可选的同步回调，按已处理字节与声明总量报告 0 到 1 的比例。抛错会中断解压。</param>
        /// <param name="nameCodePage">可选的条目名解码代码页，指定时会临时改变进程级设置。</param>
        /// <returns>实际写出的文件数，不含目录与跳过的文件。</returns>
        /// <remarks>预检失败不创建目标目录。跳过的文件按声明大小计入总量。正常完成时最后一次进度为 1，失败时保留已提交的文件。</remarks>
        /// <exception cref="ArgumentNullException">归档或目标路径为 null。</exception>
        /// <exception cref="ArgumentOutOfRangeException">任一配额为负数。</exception>
        /// <exception cref="InvalidDataException">条目路径无效、越出目标目录或超出配额。</exception>
        public static int UnzipToDirectory(string zipFilePath, string destDirectory, UnzipOptions options,
            bool overwrite = true, Action<float> onProgress = null, int? nameCodePage = null)
        {
            using (var reader = new ZipArchiveReader(zipFilePath, nameCodePage))
            {
                return reader.ExtractAll(destDirectory, options, overwrite, onProgress);
            }
        }

        /// <summary>将单个文件解压到调用方指定的路径，不应用批量配额。</summary>
        /// <param name="zipFilePath">要打开的 ZIP 文件路径。</param>
        /// <param name="entryName">归档内的条目名，查找时不区分大小写。</param>
        /// <param name="destFilePath">调用方指定的最终文件路径，不与条目名拼接，按需创建父目录。</param>
        /// <param name="overwrite">默认覆盖，设为 false 时保留已存在的文件。</param>
        /// <param name="nameCodePage">可选的条目名解码代码页，指定时会临时改变进程级设置。</param>
        /// <returns>写出文件时为 true，条目缺失、为目录或跳过已有文件时为 false。</returns>
        /// <remarks>请自行确认目标路径及链接。先写同目录临时文件，再删旧文件并改名，改名失败可能已失去旧文件。</remarks>
        /// <exception cref="ArgumentNullException">归档路径为 null。</exception>
        public static bool ExtractEntry(string zipFilePath, string entryName, string destFilePath,
            bool overwrite = true, int? nameCodePage = null)
        {
            using (var reader = new ZipArchiveReader(zipFilePath, nameCodePage))
            {
                return reader.ExtractEntry(entryName, destFilePath, overwrite);
            }
        }

        /// <summary>按归档顺序列出所有条目名，包含目录。</summary>
        /// <param name="zipFilePath">要打开的 ZIP 文件路径。</param>
        /// <param name="nameCodePage">可选的条目名解码代码页，指定时会临时改变进程级设置。</param>
        /// <returns>保留原分隔符的名称数组，空归档返回空数组。</returns>
        /// <exception cref="ArgumentNullException">归档路径为 null。</exception>
        public static string[] GetEntryNames(string zipFilePath, int? nameCodePage = null)
        {
            using (var reader = new ZipArchiveReader(zipFilePath, nameCodePage))
            {
                return reader.GetEntryNames();
            }
        }

        /// <summary>按名称检查归档中的文件或目录条目。</summary>
        /// <param name="zipFilePath">要打开的 ZIP 文件路径。</param>
        /// <param name="entryName">归档内的条目名，查找时不区分大小写。</param>
        /// <param name="nameCodePage">可选的条目名解码代码页，指定时会临时改变进程级设置。</param>
        /// <returns>找到指定条目时为 true，不验证内容能否解压。</returns>
        /// <exception cref="ArgumentNullException">归档路径为 null。</exception>
        public static bool ContainsEntry(string zipFilePath, string entryName, int? nameCodePage = null)
        {
            using (var reader = new ZipArchiveReader(zipFilePath, nameCodePage))
            {
                return reader.ContainsEntry(entryName);
            }
        }

        /// <summary>将指定条目完整读入内存，不应用批量配额。</summary>
        /// <param name="zipFilePath">要打开的 ZIP 文件路径。</param>
        /// <param name="entryName">归档内的条目名，查找时不区分大小写。</param>
        /// <param name="nameCodePage">可选的条目名解码代码页，指定时会临时改变进程级设置。</param>
        /// <returns>由调用方持有的解压数据。</returns>
        /// <exception cref="ArgumentNullException">归档路径为 null。</exception>
        /// <exception cref="FileNotFoundException">归档文件或指定条目不存在。</exception>
        public static byte[] ReadEntryBytes(string zipFilePath, string entryName, int? nameCodePage = null)
        {
            using (var reader = new ZipArchiveReader(zipFilePath, nameCodePage))
            {
                return reader.ReadEntryBytes(entryName);
            }
        }

        /// <summary>尝试读取条目，归档本身打开失败仍会抛错。</summary>
        /// <param name="zipFilePath">要打开的 ZIP 文件路径。</param>
        /// <param name="entryName">归档内的条目名，查找时不区分大小写。</param>
        /// <param name="bytes">成功时为完整的解压数据，未找到条目时为 null。</param>
        /// <param name="nameCodePage">可选的条目名解码代码页，指定时会临时改变进程级设置。</param>
        /// <returns>读取成功时为 true，捕获 FileNotFoundException 时为 false，其他错误仍会传播。</returns>
        /// <exception cref="ArgumentNullException">归档路径为 null。</exception>
        /// <exception cref="FileNotFoundException">打开归档时文件不存在。</exception>
        public static bool TryReadEntryBytes(string zipFilePath, string entryName, out byte[] bytes, int? nameCodePage = null)
        {
            using (var reader = new ZipArchiveReader(zipFilePath, nameCodePage))
            {
                return reader.TryReadEntryBytes(entryName, out bytes);
            }
        }

        /// <summary>先将完整条目读入内存，再打开不依赖归档的只读流。</summary>
        /// <param name="zipFilePath">要打开的 ZIP 文件路径。</param>
        /// <param name="entryName">归档内的条目名，查找时不区分大小写。</param>
        /// <param name="nameCodePage">可选的条目名解码代码页，指定时会临时改变进程级设置。</param>
        /// <returns>从位置 0 开始的只读内存流，由调用方释放。</returns>
        /// <remarks>需要按需读取大条目时使用 <see cref="ZipArchiveReader.OpenEntryStream"/>。</remarks>
        /// <exception cref="ArgumentNullException">归档路径为 null。</exception>
        /// <exception cref="FileNotFoundException">归档文件或指定条目不存在。</exception>
        public static Stream OpenEntryReadStream(string zipFilePath, string entryName, int? nameCodePage = null)
        {
            return new MemoryStream(ReadEntryBytes(zipFilePath, entryName, nameCodePage), false);
        }

        /// <summary>验证 ZIP 结构和可选的数据完整性，返回首条错误说明。</summary>
        /// <param name="zipFilePath">要打开的 ZIP 文件路径。</param>
        /// <param name="error">校验成功时为 null，失败时为首条错误说明或异常消息。</param>
        /// <param name="testData">默认解压数据并验证 CRC，设为 false 时只检查头部和结构。</param>
        /// <param name="nameCodePage">可选的条目名解码代码页，指定时会临时改变进程级设置。</param>
        /// <returns>通过校验时为 true，归档错误、无效数据或 IO 异常返回 false，其他异常仍可传播。</returns>
        /// <remarks>完整校验的工作量与解压相近。CRC 不能验证发布者身份。</remarks>
        /// <exception cref="ArgumentNullException">归档路径为 null。</exception>
        public static bool VerifyArchive(string zipFilePath, out string error, bool testData = true, int? nameCodePage = null)
        {
            error = null;
            using (new CodePageScope(nameCodePage))
            {
                try
                {
                    using (var zipFile = new ZipFile(zipFilePath))
                    {
                        string firstError = null;
                        bool result = zipFile.TestArchive(testData, TestStrategy.FindFirstError, (status, message) =>
                        {
                            if (message != null && firstError == null)
                            {
                                firstError = message;
                            }
                        });

                        error = firstError;
                        if (!result && string.IsNullOrEmpty(error))
                        {
                            error = "zip 校验失败。";
                        }

                        return result;
                    }
                }
                catch (Exception ex) when (ex is SharpZipBaseException || ex is IOException || ex is InvalidDataException)
                {
                    error = ex.Message;
                    return false;
                }
            }
        }

        /// <summary>验证 ZIP 完整性，只返回是否通过。</summary>
        /// <param name="zipFilePath">要打开的 ZIP 文件路径。</param>
        /// <param name="testData">默认解压数据并验证 CRC，设为 false 时只检查头部和结构。</param>
        /// <param name="nameCodePage">可选的条目名解码代码页，指定时会临时改变进程级设置。</param>
        /// <returns>通过校验时为 true，归档错误、无效数据或 IO 异常返回 false，其他异常仍可传播。</returns>
        /// <exception cref="ArgumentNullException">归档路径为 null。</exception>
        public static bool VerifyArchive(string zipFilePath, bool testData = true, int? nameCodePage = null)
        {
            return VerifyArchive(zipFilePath, out _, testData, nameCodePage);
        }

        /// <summary>以带末尾分隔符的目录前缀判断规范化路径是否位于其下，不解析文件系统链接。</summary>
        private static bool IsPathInside(string candidateFullPath, string directoryFullPath)
        {
            return candidateFullPath.StartsWith(AppendDirectorySeparator(directoryFullPath), _pathComparison);
        }

        /// <summary>补齐目录末尾分隔符，避免目录前缀比较误认名称相近的同级目录。</summary>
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
    }
}
