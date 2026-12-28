using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;
using YLFramework.Excel;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>提供可选 Editor .xlsx 导出与一次性导入预览，不提供 Runtime 工作簿 IO。</summary>
    /// <remarks>工作表前三行为字段名、列型和描述，数据从第四行开始；表头是独立于 C# 字段改名的协议。</remarks>
    public static partial class ExcelAuthoring
    {
        /// <summary>记录 ScriptableObject 具体 CLR 类型全名的保留列名。</summary>
        public const string DataTypeColumn = "DATA_TYPE_FULL_CLASS_NAME";

        /// <summary>按声明行类型的字段导出单工作表，替换已有工作簿及其格式。</summary>
        /// <typeparam name="T">决定列集合的声明类型，派生类独有字段不会新增列。</typeparam>
        /// <param name="values">允许为空集合，不得包含 null 行。</param>
        /// <param name="path">父目录已存在的 .xlsx 输出路径。</param>
        /// <param name="sheetName">要写入的工作表名，默认为 Sheet1。</param>
        /// <exception cref="ArgumentNullException">行集合为 null。</exception>
        /// <exception cref="InvalidOperationException">存在空行对象、列类型冲突或没有可导出的字段。</exception>
        /// <exception cref="FormatException">输出扩展名不符或引用字段无法表示为稳定资产标识。</exception>
        /// <exception cref="DirectoryNotFoundException">目标目录不存在。</exception>
        public static void ListToExcel<T>(IEnumerable<T> values, string path, string sheetName = "Sheet1") =>
            ExportList(values, new ExcelOutput(path), sheetName);

        internal static void ExportList<T>(IEnumerable<T> values, ExcelOutput output, string sheetName = "Sheet1")
        {
            if (values == null)
            {
                throw new ArgumentNullException(nameof(values));
            }

            Export(values.Cast<object>().ToList(), typeof(T), output, sheetName, includeType: false);
        }

        /// <summary>将工作表转换为新行对象，预览确认后整体替换列表内容。</summary>
        /// <typeparam name="T">可通过公开无参构造创建的引用类型。</typeparam>
        /// <param name="path">待读取的 .xlsx 工作簿路径。</param>
        /// <param name="values">待替换内容的列表，提交时保留容器，行对象全部换新。</param>
        /// <param name="sheetName">指定工作表，null 读取首张表。</param>
        /// <returns>包含错误和差异的一次性计划，调用方须确认、取消或释放。</returns>
        /// <remarks>
        /// <para>有 ID 字段时按 ID 匹配，否则按位置匹配。重复键或缺少所需 ID 列会阻止提交。合法空表可清空列表。</para>
        /// <para>提交前复核源文件、原列表和暂存数据。自定义转换器不应改写外部状态，这些副作用无法回滚。</para>
        /// </remarks>
        public static ExcelImportPlan PreviewList<T>(string path, List<T> values, string sheetName = null) where T : class, new() =>
            PreviewList(path, values, sheetName, null);

        private static ExcelImportPlan PreviewList<T>(string path, List<T> values, string sheetName,
            Action<List<T>> apply) where T : class, new()
        {
            var plan = new ExcelImportPlan();
            try
            {
                if (values == null)
                {
                    throw new ArgumentNullException(nameof(values));
                }

                var table = ReadImportTable(path, sheetName, plan);
                if (table == null)
                {
                    return plan;
                }

                ImportIdentity(table, typeof(T), requireId: false);
                var previous = values.ToArray();
                var previousStates = previous.Select(item => ExcelValues.State(item)).ToArray();
                var before = Snapshots(previous.Cast<object>());
                var staged = new List<T>();
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var row in table.Rows)
                {
                    var target = new T();
                    ImportRow(table, row, target, plan);
                    try
                    {
                        if (!keys.Add(ExcelValues.Key(target, staged.Count)))
                        {
                            plan.Error($"{table.Source} 第 {row.Key} 行：ID 重复。");
                        }
                    }
                    catch (Exception e)
                    {
                        plan.Error($"{table.Source} 第 {row.Key} 行：{e.Message}");
                    }
                    staged.Add(target);
                }
                if (plan.Errors.Count == 0)
                {
                    plan.Diff(before, Snapshots(staged.Cast<object>()));
                }

                var stagedStates = staged.Select(item => ExcelValues.State(item)).ToArray();
                plan.Prepare(() =>
                {
                    table.AssertUnchanged();
                    if (!values.SequenceEqual(previous) || !values.Select(item => ExcelValues.State(item)).SequenceEqual(previousStates))
                    {
                        throw new InvalidOperationException("目标在预览后已变更。请重新生成预览。");
                    }

                    if (!staged.Select(item => ExcelValues.State(item)).SequenceEqual(stagedStates))
                    {
                        throw new InvalidOperationException("暂存数据或资产引用在预览后已变更。请重新生成预览。");
                    }

                    if (apply != null)
                    {
                        apply(staged);
                        return;
                    }

                    // 预先扩容，让容量不足导致的分配失败发生在清空调用方列表之前。
                    if (values.Capacity < staged.Count)
                    {
                        values.Capacity = staged.Count;
                    }

                    values.Clear();
                    values.AddRange(staged);
                });
            }
            catch (Exception e)
            {
                plan.Error(path + ": " + e.Message);
            }
            return plan;
        }

        /// <summary>按列型预览 JSON 数组，确认后通过临时文件替换目标 JSON。</summary>
        /// <param name="path">待读取的 .xlsx 工作簿路径。</param>
        /// <param name="jsonPath">与输入不同且父目录已存在的 .json 输出路径，实际写入时检查目录。</param>
        /// <param name="excludePrefix">按区分大小写的前缀排除列，null 或空串不排除。</param>
        /// <param name="sheetName">指定工作表，null 读取首张表。</param>
        /// <returns>以输出路径为差异键的一次性计划，预检异常记录在 Errors 中，调用方须提交、取消或释放。</returns>
        /// <remarks>
        /// <para>枚举保留文本，资产引用只校验格式，不加载资产。提交前复核输入与输出文件哈希，不持续锁定文件。</para>
        /// <para>即使预览文本与目标相同，直接确认仍会写入 UTF-8 无 BOM 的 JSON 文件。</para>
        /// </remarks>
        public static ExcelImportPlan PreviewJson(string path, string jsonPath, string excludePrefix = "", string sheetName = null)
        {
            var plan = new ExcelImportPlan();
            try
            {
                if (!string.Equals(Path.GetExtension(jsonPath), ".json", StringComparison.OrdinalIgnoreCase))
                {
                    throw new FormatException("JSON 输出文件必须以 .json 结尾。");
                }

                if (Path.GetFullPath(path).Equals(Path.GetFullPath(jsonPath), StringComparison.OrdinalIgnoreCase))
                {
                    throw new FormatException("输入和输出必须使用不同文件。");
                }

                var table = ExcelTable.Read(path, sheetName, excludePrefix);
                var output = ExcelOutput.Capture(jsonPath, "JSON 目标在预览后已变更。请重新生成预览。");
                string original = output.ExistedAtCapture ? File.ReadAllText(output.Path) : null;
                var data = new List<Dictionary<string, object>>();
                foreach (var row in table.Rows)
                {
                    var item = new Dictionary<string, object>();
                    foreach (var column in table.Columns)
                    {
                        try
                        {
                            item.Add(column.Name, ExcelValues.Primitive(table.Value(row.Value, column), column.Type));
                        }
                        catch (Exception e)
                        {
                            plan.Error(table.Location(row.Key, column) + ": " + e.Message);
                        }
                    }
                    data.Add(item);
                }
                string json = JsonConvert.SerializeObject(data, Formatting.Indented);
                var before = original == null
                    ? new Dictionary<string, string>()
                    : new Dictionary<string, string> { [jsonPath] = original };
                plan.Diff(before, new Dictionary<string, string> { [jsonPath] = json });
                plan.Prepare(() => output.Write(temporary =>
                {
                    File.WriteAllText(temporary, json, new UTF8Encoding(false));
                    table.AssertUnchanged();
                }));
            }
            catch (Exception e)
            {
                plan.Error(path + ": " + e.Message);
            }
            return plan;
        }

        private static ExcelTable ReadImportTable(string path, string sheetName, ExcelImportPlan plan)
        {
            try
            {
                return ExcelTable.Read(path, sheetName);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                plan.ReportWorkbookReadError(path + ": " + error.Message);
                return null;
            }
        }

        // 空表也能删除全部已有行，所以读取任何数据行之前就要核对 ID 列。无 ID 的普通列表才按位置匹配。
        private static (FieldInfo Field, ExcelColumn Column) ImportIdentity(ExcelTable table, Type type, bool requireId)
        {
            var id = ExcelValues.Id(type);
            if (id == null)
            {
                if (requireId)
                {
                    throw new InvalidOperationException("缺少 ExcelScriptableObjectId 或 id 字段，类型：" + type.FullName);
                }
                return default;
            }

            string name = ExcelValues.ColumnName(id);
            var column = table.Columns.FirstOrDefault(candidate => candidate.Name == name);
            if (column == null)
            {
                throw new InvalidOperationException("缺少 ID 列：" + name);
            }
            // 自定义转换仅允许普通列表使用，其输入列型由转换器自行解释。
            bool hasConverter = id.IsDefined(typeof(CustomExcelFieldImportAndExport), true);
            var expected = ExcelValues.FieldType(id.FieldType);
            if (requireId && hasConverter)
            {
                throw new InvalidOperationException("ID 字段须使用稳定的标量值，不能配置自定义转换。");
            }
            if (requireId && expected is not (ExcelFieldsType.String or ExcelFieldsType.Enum or
                ExcelFieldsType.Int or ExcelFieldsType.Long))
            {
                throw new FormatException("ID 必须为字符串、枚举或整数，字段：" + id.Name);
            }
            if (!hasConverter && column.Type != expected)
            {
                throw new FormatException($"{column.Cell}2 ({name})：ID 列类型应为 {expected}，实际为 {column.Type}。");
            }
            return (id, column);
        }

        // 将已识别的列写入暂存行，并收集单元格转换和非空未知列的错误。
        private static void ImportRow(ExcelTable table, KeyValuePair<int, IDictionary<string, object>> row, object target, ExcelImportPlan plan)
        {
            var fields = ExcelValues.Fields(target.GetType()).ToDictionary(ExcelValues.ColumnName);
            foreach (var column in table.Columns)
            {
                if (column.Name == DataTypeColumn)
                {
                    continue;
                }

                if (!fields.TryGetValue(column.Name, out var field))
                {
                    if (!string.IsNullOrEmpty(ExcelTable.Text(table.Value(row.Value, column))))
                    {
                        plan.Error($"{table.Location(row.Key, column)}：目标类型 {target.GetType().FullName} 没有此字段，或该字段已忽略。");
                    }

                    continue;
                }
                try
                {
                    ExcelValues.Import(target, field, table.Value(row.Value, column), column.Type);
                }
                catch (Exception e)
                {
                    plan.Error(table.Location(row.Key, column) + ": " + e.Message);
                }
            }
        }

        // 以唯一行键记录具体类型及原字段状态，拒绝重复目标身份。
        private static Dictionary<string, string> Snapshots(IEnumerable<object> values, bool requireId = false)
        {
            var snapshot = new Dictionary<string, string>(StringComparer.Ordinal);
            int index = 0;
            foreach (var value in values)
            {
                string key = ExcelValues.Key(value, index++, requireId);
                if (snapshot.ContainsKey(key))
                {
                    throw new InvalidOperationException("目标 ID 重复：" + key);
                }

                snapshot.Add(key, value.GetType().FullName + ":" + ExcelValues.State(value));
            }
            return snapshot;
        }
        // 合并声明类型与所需具体类型的列定义，拒绝同名异型列后按协议导出各行。
        private static void Export(IReadOnlyList<object> values, Type baseType, ExcelOutput output,
            string sheetName, bool includeType)
        {
            if (values.Any(value => value == null))
            {
                throw new InvalidOperationException("无法导出空条目。");
            }

            var columns = new List<ExcelColumn>();
            if (includeType)
            {
                columns.Add(new ExcelColumn { Name = DataTypeColumn, Type = ExcelFieldsType.String, Notes = "ScriptableObject full type name" });
            }

            var rowTypes = includeType
                ? values.Select(row => row.GetType()).Concat(new[] { baseType }).Distinct()
                : new[] { baseType };
            foreach (var type in rowTypes)
            {
                foreach (var field in ExcelValues.Fields(type))
                {
                    var name = ExcelValues.ColumnName(field);
                    var existing = columns.FirstOrDefault(c => c.Name == name);
                    var fieldType = ExcelValues.FieldType(field.FieldType);
                    if (existing != null && existing.Type != fieldType)
                    {
                        throw new InvalidOperationException("字段类型冲突：" + name);
                    }

                    if (existing == null)
                    {
                        columns.Add(new ExcelColumn { Name = name, Type = fieldType, Notes = field.GetCustomAttribute<TooltipAttribute>()?.tooltip ?? string.Empty });
                    }
                }
            }

            if (columns.Count == 0)
            {
                throw new InvalidOperationException("找不到可序列化字段，类型：" + baseType.FullName);
            }

            var data = new List<IDictionary<string, object>>();
            foreach (var target in values)
            {
                var fields = ExcelValues.Fields(target.GetType()).ToDictionary(ExcelValues.ColumnName);
                var row = new Dictionary<string, object>();
                foreach (var column in columns)
                {
                    string name = column.Name;
                    object cell = null;
                    if (name == DataTypeColumn)
                    {
                        cell = target.GetType().FullName;
                    }
                    else if (fields.TryGetValue(name, out var field))
                    {
                        cell = ExcelValues.Export(target, field);
                    }
                    row.Add(name, cell);
                }

                data.Add(row);
            }
            ExcelTable.Write(output, columns, data, sheetName);
        }
    }
}
