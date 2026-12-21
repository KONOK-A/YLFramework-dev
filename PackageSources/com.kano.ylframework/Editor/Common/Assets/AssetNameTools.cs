using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace YLFramework.Editor.Common
{
    /// <summary>为作者工具按资产文件名搜索同名项，生成带递增序号的候选名称，不创建或预留资源。</summary>
    public class AssetNameTools
    {


        /// <summary>检查生成目录及其祖先。允许尚未创建的目录，不接管孤立的 Unity 资产身份。</summary>
        internal static void ValidateOutputDirectory(string directory)
        {
            string assets = Path.GetFullPath(Application.dataPath);
            string path = Path.GetFullPath(directory).TrimEnd('/', '\\');
            var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!string.Equals(path, assets, comparison) && !path.StartsWith(assets + Path.DirectorySeparatorChar, comparison))
            {
                throw new InvalidOperationException("生成目录必须位于 Assets 下：" + directory);
            }

            while (path != null)
            {
                if (File.Exists(path) || (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0))
                {
                    throw new InvalidOperationException("生成目录被文件或链接占用：" + path);
                }

                if (path.Length > assets.Length)
                {
                    string meta = path + ".meta";
                    if (Directory.Exists(meta) || (File.Exists(meta) &&
                        (!Directory.Exists(path) || (File.GetAttributes(meta) & FileAttributes.ReparsePoint) != 0)))
                    {
                        throw new InvalidOperationException("生成目录存在孤立或无效的 meta，拒绝接管：" + meta);
                    }
                }

                path = Path.GetDirectoryName(path);
            }
        }

        /// <summary>在目标目录及其子目录中查找同名资产，重名时从 <c> (1)</c> 开始追加递增序号。</summary>
        /// <param name="name">期望的文件名，不含扩展名。匹配文件名时区分大小写。</param>
        /// <param name="forder">AssetDatabase 使用的项目相对目录。</param>
        /// <returns>未命中同名文件的候选名称。目录无效时原样返回 <paramref name="name"/>。</returns>
        public static string GetName(string name, string forder)
        {
            if (!AssetDatabase.IsValidFolder(forder))
            {
                return name;
            }

            string candidate = name;
            int suffix = 0;
            while (ContainsAssetName(candidate, forder))
            {
                suffix++;
                candidate = string.Format("{0} ({1})", name, suffix);
            }

            return candidate;
        }

        /// <summary>在搜索结果中精确比较不含扩展名的文件名，排除仅部分匹配的结果。</summary>
        private static bool ContainsAssetName(string name, string folder)
        {
            string[] matchingGuids = AssetDatabase.FindAssets(name, new[] { folder });
            foreach (var guid in matchingGuids)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(assetPath))
                {
                    continue;
                }

                if (Path.GetFileNameWithoutExtension(assetPath) == name)
                {
                    return true;
                }
            }

            return false;
        }

    }

}
