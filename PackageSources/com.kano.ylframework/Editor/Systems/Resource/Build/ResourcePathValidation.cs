using System;
using System.IO;
using UnityEngine;

namespace YLFramework.Editor.Resource
{
    /// <summary>检查构建、发布和代码生成路径的目录边界及链接，避免写入重定向的目标。</summary>
    internal static class ResourcePathValidation
    {
        /// <summary>构建、封存和读取回执时统一匹配内容状态扩展名，保留磁盘文件名的实际大小写。</summary>
        internal static bool HasContentStateExtension(string path) =>
            path?.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>取得去掉末尾分隔符的绝对路径，供边界比较使用。</summary>
        private static string FullPath(string path) => Path.GetFullPath(path).TrimEnd('\\', '/');
        /// <summary>要求目标严格位于 Assets 根目录内，并拒绝路径或目录树中的链接。</summary>
        internal static void ValidateAssetPath(string path)
        {
            if (!FullPath(path).StartsWith(FullPath(Application.dataPath) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("资产路径越界：" + path);
            }

            RejectLinks(path);
        }
        /// <summary>检查目标文件、现有祖先及目录后代，拒绝符号链接和 junction。</summary>
        internal static void RejectLinks(string path)
        {
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException("拒绝符号链接文件：" + path);
            }

            for (var directory = new DirectoryInfo(FullPath(path)); directory != null; directory = directory.Parent)
            {
                if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException("拒绝符号链接/junction 输出路径：" + directory.FullName);
                }
            }

            if (!Directory.Exists(path))
            {
                return;
            }

            Walk(path);
            void Walk(string folder)
            {
                foreach (var entry in Directory.GetFileSystemEntries(folder))
                {
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidOperationException("拒绝含符号链接/junction 的产物：" + entry);
                    }

                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        Walk(entry);
                    }
                }
            }
        }
    }
}
