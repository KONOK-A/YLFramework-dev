using System.IO;

namespace YLFramework.Extensions
{
    /// <summary>
    /// 文件、目录操作与路径处理扩展；路径解析和拼接遵循运行平台的 <see cref="System.IO.Path"/> 规则。
    /// 创建、删除和清空方法会实际修改文件系统，未捕获其 IO 异常；其余方法只处理路径文本。
    /// </summary>
    public static class SystemIOExtension
    {
        /// <summary>创建缺失的目录及其父目录，已有目录保持原样。</summary>
        /// <param name="dirFullPath">要确保存在的目录路径。</param>
        /// <returns>原路径文本，不做绝对路径转换。</returns>
        /// <exception cref="System.ArgumentNullException">路径为 null。</exception>
        public static string CreateDirIfNotExists(this string dirFullPath)
        {
            if (!Directory.Exists(dirFullPath))
            {
                Directory.CreateDirectory(dirFullPath);
            }

            return dirFullPath;
        }

        /// <summary>目录存在时递归删除目录及全部内容。</summary>
        /// <param name="dirFullPath">待删除目录的路径，Directory.Exists 返回 false 时跳过。</param>
        public static void DeleteDirIfExists(this string dirFullPath)
        {
            if (Directory.Exists(dirFullPath))
            {
                Directory.Delete(dirFullPath, true);
            }
        }

        /// <summary>递归删除已有目录后重建，目录不存在时直接创建。</summary>
        /// <param name="dirFullPath">要得到空目录的路径。</param>
        /// <remarks>删除与创建分步执行，重建失败不会恢复已删除的内容。</remarks>
        /// <exception cref="System.ArgumentNullException">路径为 null。</exception>
        public static void EmptyDirIfExists(this string dirFullPath)
        {
            if (Directory.Exists(dirFullPath))
            {
                Directory.Delete(dirFullPath, true);
            }

            Directory.CreateDirectory(dirFullPath);
        }

        /// <summary>检查文件是否存在，存在时调用 File.Delete。</summary>
        /// <param name="fileFullPath">待删除文件的路径。</param>
        /// <returns>执行删除并正常返回时为 true，File.Exists 返回 false 时为 false。</returns>
        public static bool DeleteFileIfExists(this string fileFullPath)
        {
            if (File.Exists(fileFullPath))
            {
                File.Delete(fileFullPath);
                return true;
            }

            return false;
        }

        /// <summary>按当前平台规则拼接两段路径。</summary>
        /// <param name="selfPath">起始路径。</param>
        /// <param name="toCombinePath">后续路径，带根路径会取代起始路径。</param>
        /// <returns>Path.Combine 的结果，不检查文件或目录是否存在。</returns>
        /// <exception cref="System.ArgumentNullException">任一路径为 null。</exception>
        public static string CombinePath(this string selfPath, string toCombinePath)
        {
            return Path.Combine(selfPath, toCombinePath);
        }

        /// <summary>提取路径末段，保留扩展名。</summary>
        /// <param name="filePath">按当前平台规则解析的路径。</param>
        /// <returns>文件名，路径以分隔符结尾时为空串，输入 null 时为 null。</returns>
        public static string GetFileName(this string filePath)
        {
            return Path.GetFileName(filePath);
        }


        /// <summary>提取文件名并去掉最后一个扩展名。</summary>
        /// <param name="filePath">按当前平台规则解析的路径。</param>
        /// <returns>不含最后一个扩展名的文件名，输入 null 时为 null。</returns>
        public static string GetFileNameWithoutExtend(this string filePath)
        {
            return Path.GetFileNameWithoutExtension(filePath);
        }

        /// <summary>读取路径末段的扩展名。</summary>
        /// <param name="filePath">按当前平台规则解析的路径。</param>
        /// <returns>带前导点的扩展名，无扩展名时为空串，输入 null 时为 null。</returns>
        public static string GetFileExtendName(this string filePath)
        {
            return Path.GetExtension(filePath);
        }



        /// <summary>提取路径的目录部分，不检查磁盘内容。</summary>
        /// <param name="path">文件或目录路径，允许 null 或空串。</param>
        /// <returns>输入 null 或空串时返回空串，其他情况按 Path.GetDirectoryName 解析，根路径可能返回 null。</returns>
        public static string GetFolderPath(this string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return string.Empty;
            }
            return Path.GetDirectoryName(path);
        }
    }
}
