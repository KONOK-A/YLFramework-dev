using System;
using System.IO;
using YLFramework.Utilities.ZipTool.GZip;

namespace YLFramework.Compression
{
    /// <summary>使用 GZip 压缩或解压字节数组与流，不接管调用方提供的流。</summary>
    /// <remarks>解压不限制输出大小。可连续读取多个有效数据块，完整块之后无法解析的尾随数据可能被忽略，不能用来严格校验整段输入。</remarks>
    public static class GZipUtility
    {
        private const int BufferSize = 81920;

        /// <summary>将全部数据压缩为一个 GZip 数据块。</summary>
        /// <param name="data">原始数据，允许空数组。</param>
        /// <returns>包含 GZip 头和尾的压缩结果，空输入也生成有效数据块。</returns>
        /// <exception cref="ArgumentNullException">数据数组为 null。</exception>
        public static byte[] Compress(byte[] data)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            using (var input = new MemoryStream(data))
            using (var output = new MemoryStream())
            {
                Compress(input, output);
                return output.ToArray();
            }
        }

        /// <summary>将 GZip 数据完整解压到内存。</summary>
        /// <param name="data">要解压的字节数组。</param>
        /// <returns>解压后的全部内容，空输入返回空数组。</returns>
        /// <exception cref="ArgumentNullException">数据数组为 null。</exception>
        /// <exception cref="GZipException">GZip 格式或校验信息无效。</exception>
        /// <exception cref="EndOfStreamException">读取时遇到意外的输入结束。</exception>
        public static byte[] Decompress(byte[] data)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            using (var input = new MemoryStream(data))
            using (var output = new MemoryStream())
            {
                Decompress(input, output);
                return output.ToArray();
            }
        }

        /// <summary>从输入流当前位置压缩到输出流，完成后两个流均保留打开状态。</summary>
        /// <param name="input">提供原始数据的可读流，读取至末尾。</param>
        /// <param name="output">从当前位置开始写入的流，不清空原内容，失败时可能已部分写入。</param>
        /// <exception cref="ArgumentNullException">输入流或输出流为 null。</exception>
        public static void Compress(Stream input, Stream output)
        {
            if (input == null)
            {
                throw new ArgumentNullException(nameof(input));
            }

            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }

            using (var gzipStream = new GZipOutputStream(output) { IsStreamOwner = false })
            {
                CopyStream(input, gzipStream);
            }
        }

        /// <summary>从输入流当前位置解压到输出流，不关闭任一流。</summary>
        /// <param name="input">提供 GZip 数据的可读流，空输入不写出内容。</param>
        /// <param name="output">从当前位置开始写入的流，不清空原内容，失败时可能已部分写入。</param>
        /// <exception cref="ArgumentNullException">输入流或输出流为 null。</exception>
        /// <exception cref="GZipException">GZip 格式或校验信息无效。</exception>
        /// <exception cref="EndOfStreamException">读取时遇到意外的输入结束。</exception>
        public static void Decompress(Stream input, Stream output)
        {
            if (input == null)
            {
                throw new ArgumentNullException(nameof(input));
            }

            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }

            using (var gzipStream = new GZipInputStream(input) { IsStreamOwner = false })
            {
                CopyStream(gzipStream, output);
            }
        }

        /// <summary>使用固定大小缓冲区复制到输入结束，不关闭流，也不限制累计输出量。</summary>
        private static void CopyStream(Stream input, Stream output)
        {
            var buffer = new byte[BufferSize];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
            }
        }
    }
}
