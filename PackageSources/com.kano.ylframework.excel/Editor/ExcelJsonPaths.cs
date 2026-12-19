using System;
using System.IO;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>校验工作簿与 JSON 目标路径，不创建目录或修改文件。</summary>
    internal static class ExcelJsonPaths
    {
        internal static string CheckWorkbook(string workbook, out string fullPath)
        {
            var issue = ResolvePath(workbook, ".xlsx", "请从顶栏选择或填写工作簿。", out fullPath);
            return issue == null && !File.Exists(fullPath) ? "工作簿不存在或无法访问。" : issue;
        }

        internal static string CheckDestination(string destination, out string fullPath)
        {
            var issue = ResolvePath(destination, ".json", "请选择或填写 JSON 文件路径。", out fullPath);
            if (issue != null)
            {
                return issue;
            }
            if (!Directory.Exists(Path.GetDirectoryName(fullPath)))
            {
                return "输出目录不存在或无法访问。";
            }
            return Directory.Exists(fullPath) ? "JSON 输出路径应指向文件。" : null;
        }

        private static string ResolvePath(string path, string extension, string emptyHint, out string fullPath)
        {
            fullPath = string.Empty;
            if (string.IsNullOrWhiteSpace(path))
            {
                return emptyHint;
            }

            try
            {
                if (!string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
                {
                    return $"文件扩展名必须为 {extension}。";
                }

                fullPath = Path.GetFullPath(path);
                return null;
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return "文件路径无效\n" + error.Message;
            }
        }
    }
}
