using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using MiniExcelLibs;
using MiniExcelLibs.OpenXml;
using YLFramework.Excel;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>保留工作表单元格列号、协议字段名、列型及描述的列定义。</summary>
    internal sealed class ExcelColumn
    {
        internal string Cell;
        internal string Name;
        internal ExcelFieldsType Type;
        internal string Notes;
    }

    /// <summary>读取三行表头的 .xlsx 快照，并保留原行号和源文件哈希。</summary>
    internal sealed class ExcelTable
    {
        internal readonly List<ExcelColumn> Columns = new List<ExcelColumn>();
        internal readonly List<KeyValuePair<int, IDictionary<string, object>>> Rows = new List<KeyValuePair<int, IDictionary<string, object>>>();
        internal string Source;
        internal string Hash;

        // 表头筛选只决定保留哪些列。空行判断仍看原行的全部值，只有 null 或空串才算空单元格。
        internal static ExcelTable Read(string path, string sheetName, string excludePrefix = "")
        {
            if (!string.Equals(Path.GetExtension(path), ".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                throw new FormatException("仅支持 .xlsx 工作簿：" + path);
            }

            var table = new ExcelTable { Source = Path.GetFullPath(path), Hash = ExcelFiles.Hash(path) };
            var rows = MiniExcel.Query(path, false, sheetName, ExcelType.XLSX, configuration: new OpenXmlConfiguration { EnableSharedStringCache = false })
                .Cast<IDictionary<string, object>>().ToList();
            if (rows.Count < 3)
            {
                throw new FormatException(path + " 的第 1 至 3 行应依次填写字段名、类型和说明。");
            }

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in rows[0])
            {
                string name = Text(item.Value);
                if (name.Length == 0 || (!string.IsNullOrEmpty(excludePrefix) && name.StartsWith(excludePrefix, StringComparison.Ordinal)))
                {
                    continue;
                }

                if (!names.Add(name))
                {
                    throw new FormatException(path + "!" + item.Key + "1：字段重复：" + name);
                }

                rows[1].TryGetValue(item.Key, out var rawType);
                string typeText = Text(rawType);
                if (typeText.Equals("boolean", StringComparison.OrdinalIgnoreCase))
                {
                    typeText = "Bool";
                }

                if (typeText.Equals("int64", StringComparison.OrdinalIgnoreCase))
                {
                    typeText = "Long";
                }

                if (!Enum.TryParse(typeText, true, out ExcelFieldsType type) || type == ExcelFieldsType.None || !Enum.IsDefined(typeof(ExcelFieldsType), type))
                {
                    throw new FormatException(path + "!" + item.Key + "2：字段类型无效：" + typeText);
                }

                rows[2].TryGetValue(item.Key, out var notes);
                table.Columns.Add(new ExcelColumn { Cell = item.Key, Name = name, Type = type, Notes = Text(notes) });
            }
            if (table.Columns.Count == 0)
            {
                throw new FormatException(path + " 中没有可用字段。");
            }

            for (int i = 3; i < rows.Count; i++)
            {
                if (rows[i].Values.All(v => v == null || Text(v).Length == 0))
                {
                    continue;
                }

                table.Rows.Add(new KeyValuePair<int, IDictionary<string, object>>(i + 1, rows[i]));
            }
            // 首次取哈希和工作簿读取之间没有持续持锁，返回快照前再检查一次源文件。
            table.AssertUnchanged();
            return table;
        }

        // 在校验时点比较文件哈希以拒绝过期预览，不锁定后续写入期间的源文件。
        internal void AssertUnchanged()
        {
            if (Hash != ExcelFiles.Hash(Source))
            {
                throw new InvalidOperationException("工作簿在预览后已变更。请重新生成预览：" + Source);
            }
        }
        // 统一使用不随区域变化的文本表示，将空值表示为空字符串。
        internal static string Text(object value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        // 按原单元格列号读取值，缺失单元格返回 null。
        internal object Value(IDictionary<string, object> row, ExcelColumn column) => row.TryGetValue(column.Cell, out var value) ? value : null;
        // 生成含源路径、单元格和字段名的诊断位置。
        internal string Location(int row, ExcelColumn column) => Source + "!" + column.Cell + row + " (" + column.Name + ")";

        // 将三行表头与数据写入一个新工作簿，不保留目标文件原有工作表和格式。
        internal static void Write(ExcelOutput output, IReadOnlyList<ExcelColumn> columns,
            IEnumerable<IDictionary<string, object>> data, string sheetName)
        {
            if (!string.Equals(Path.GetExtension(output.Path), ".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                throw new FormatException("工作簿的扩展名必须为 .xlsx。");
            }

            var rows = new List<IDictionary<string, object>>();
            rows.Add(columns.ToDictionary(c => c.Name, c => (object)c.Name));
            rows.Add(columns.ToDictionary(c => c.Name, c => (object)c.Type.ToString().ToLowerInvariant()));
            rows.Add(columns.ToDictionary(c => c.Name, c => (object)(c.Notes ?? string.Empty)));
            rows.AddRange(data);
            output.Write(temporary => MiniExcel.SaveAs(temporary, rows, false, sheetName, ExcelType.XLSX,
                new OpenXmlConfiguration { AutoFilter = false, TableStyles = TableStyles.None }));
        }
    }

    // 窗口确认绑定当时的路径和文件内容。直接导出的调用方仍允许替换整个文件。
    internal sealed class ExcelOutput
    {
        internal readonly string Path;
        internal bool ExistedAtCapture => _originalHash != null;
        private readonly string _originalHash;
        private readonly string _changedMessage;

        internal ExcelOutput(string path)
        {
            Path = path;
        }

        private ExcelOutput(string path, string changedMessage) : this(System.IO.Path.GetFullPath(path))
        {
            _changedMessage = changedMessage ?? throw new ArgumentNullException(nameof(changedMessage));
            _originalHash = ExcelFiles.Hash(Path);
        }

        internal static ExcelOutput Capture(string path, string changedMessage) => new ExcelOutput(path, changedMessage);

        internal void Write(Action<string> writer)
        {
            if (_changedMessage == null)
            {
                ExcelFiles.WriteAtomic(Path, writer);
                return;
            }

            ExcelFiles.WriteStaged(Path, temporary =>
            {
                writer(temporary);
                if (ExistedAtCapture ? ExcelFiles.Hash(Path) != _originalHash : File.Exists(Path))
                {
                    throw new InvalidOperationException(_changedMessage);
                }
            }, replaceExisting: ExistedAtCapture);
        }
    }

    /// <summary>为 Excel 作者流程提供文件哈希与同目录临时文件替换，不协调多文件事务。</summary>
    internal static class ExcelFiles
    {
        // 计算存在文件的 SHA-256，文件不存在时返回 null。
        internal static string Hash(string path)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(stream));
            }
        }

        // 先写同目录临时文件，再替换或移动到目标，并清理本次临时文件。
        internal static void WriteAtomic(string path, Action<string> writer) =>
            WriteStaged(path, writer, replaceExisting: true);

        internal static void WriteStaged(string path, Action<string> writer, bool replaceExisting)
        {
            path = Path.GetFullPath(path);
            string parent = Path.GetDirectoryName(path);
            if (!Directory.Exists(parent))
            {
                throw new DirectoryNotFoundException(parent);
            }

            string temporary = Path.Combine(parent, "." + Path.GetFileNameWithoutExtension(path) + "." + Guid.NewGuid().ToString("N") + ".tmp" + Path.GetExtension(path));
            try
            {
                writer(temporary);
                // 新建时只允许 Move，保留复核后才出现的同名文件。
                if (replaceExisting && File.Exists(path))
                {
                    File.Replace(temporary, path, null);
                }
                else
                {
                    File.Move(temporary, path);
                }
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
        }
    }
}
