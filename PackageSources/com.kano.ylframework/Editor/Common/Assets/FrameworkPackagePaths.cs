using System;
using System.IO;
using System.Reflection;

namespace YLFramework.Editor.Common
{
    /// <summary>按实际安装身份区分 Unity 资产路径与包的只读磁盘路径，不猜测缓存目录。</summary>
    public static class FrameworkPackagePaths
    {
        /// <summary>使用工程拥有的配置与生成输出根，不属于安装包。</summary>
        public const string UserDataRoot = "Assets/YLFrameworkData";

        /// <summary>取得供 AssetDatabase 使用的包内虚拟资产路径，统一使用正斜杠。</summary>
        /// <param name="ownerAssembly">由目标 UPM 包提供的程序集，用它定位实际安装的包。</param>
        /// <param name="relativePath">包内相对路径。空串表示包根目录。</param>
        /// <returns>以包的 Unity 资产目录为根的路径，不检查资产是否存在或已导入。</returns>
        /// <exception cref="ArgumentNullException">程序集或相对路径为 null。</exception>
        /// <exception cref="InvalidOperationException">无法定位程序集所属的 UPM 包。</exception>
        /// <exception cref="ArgumentException">路径带根目录、冒号，或包含单独的 <c>.</c> 或 <c>..</c> 路径段。</exception>
        public static string AssetPath(Assembly ownerAssembly, string relativePath)
        {
            var package = Package(ownerAssembly);
            return Combine(package.assetPath, relativePath, false);
        }

        /// <summary>取得包内文件的磁盘路径，可用于读取未导入的手册和样例。</summary>
        /// <param name="ownerAssembly">由目标 UPM 包提供的程序集，用它定位实际安装的包。</param>
        /// <param name="relativePath">包内相对路径。空串表示包根目录。</param>
        /// <returns>以包的实际安装目录为根的绝对路径，不检查文件是否存在。</returns>
        /// <exception cref="ArgumentNullException">程序集或相对路径为 null。</exception>
        /// <exception cref="InvalidOperationException">无法定位程序集所属的 UPM 包。</exception>
        /// <exception cref="ArgumentException">路径带根目录、冒号，或包含单独的 <c>.</c> 或 <c>..</c> 路径段。</exception>
        public static string FullPath(Assembly ownerAssembly, string relativePath)
        {
            var package = Package(ownerAssembly);
            return Combine(package.resolvedPath, relativePath, true);
        }

        private static UnityEditor.PackageManager.PackageInfo Package(Assembly assembly)
        {
            if (assembly == null)
            {
                throw new ArgumentNullException(nameof(assembly));
            }
            return UnityEditor.PackageManager.PackageInfo.FindForAssembly(assembly) ??
                throw new InvalidOperationException("Assembly is not installed as a UPM package: " + assembly.GetName().Name);
        }

        private static string Combine(string root, string relative, bool physical)
        {
            if (relative == null)
            {
                throw new ArgumentNullException(nameof(relative));
            }
            var path = relative.Replace('\\', '/');
            if (Path.IsPathRooted(relative) || path.StartsWith("/", StringComparison.Ordinal) || path.Contains(":"))
            {
                throw new ArgumentException("A package-relative path is required.", nameof(relative));
            }
            foreach (var segment in path.Split('/'))
            {
                if (segment == "." || segment == "..")
                {
                    throw new ArgumentException("Package paths must not escape their owner.", nameof(relative));
                }
            }
            return physical ? Path.GetFullPath(Path.Combine(root, path)) : root.TrimEnd('/') + (path.Length == 0 ? "" : "/" + path);
        }
    }
}
