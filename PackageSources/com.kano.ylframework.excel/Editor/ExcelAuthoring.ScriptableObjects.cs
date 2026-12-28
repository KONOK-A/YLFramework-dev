using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using YLFramework.Excel;

namespace YLFramework.Integrations.Excel.Editor
{
    public static partial class ExcelAuthoring
    {
        private const int RollbackWaitBudgetMs = 150;

        /// <summary>导出包含具体类型列的资产工作簿，逐行检查 ID 文本非空且不重复。</summary>
        /// <typeparam name="T">允许导出的 ScriptableObject 基类型。</typeparam>
        /// <param name="values">与绑定兼容的行资产，无数据时仍可生成表头。</param>
        /// <param name="path">父目录已存在的 .xlsx 输出路径，替换整个工作簿。</param>
        /// <param name="sheetName">要写入的工作表名，默认为 Sheet1。</param>
        /// <param name="dataType">兼容 T 的可选绑定类型，默认使用 T，空表也会导出其字段列。</param>
        /// <remarks>回导时还会校验 ID 的列类型，只接受未配置自定义转换的字符串、枚举或整数 ID。空表也要满足此要求。</remarks>
        /// <exception cref="ArgumentNullException">集合为 null。</exception>
        /// <exception cref="ArgumentException">绑定类型与 T 不兼容或含未绑定的泛型参数。</exception>
        /// <exception cref="InvalidOperationException">条目为空、类型不匹配、ID 缺失或重复，或列类型冲突。</exception>
        /// <exception cref="FormatException">扩展名不符或字段中存在无法稳定定位的资产引用。</exception>
        /// <exception cref="DirectoryNotFoundException">目标目录不存在。</exception>
        public static void ScriptableObjectToExcel<T>(IEnumerable<T> values, string path,
            string sheetName = "Sheet1", Type dataType = null) where T : ScriptableObject =>
            ExportScriptableObjects(values, new ExcelOutput(path), sheetName, dataType);

        internal static void ExportScriptableObjects<T>(IEnumerable<T> values, ExcelOutput output,
            string sheetName = "Sheet1", Type dataType = null) where T : ScriptableObject
        {
            if (values == null)
            {
                throw new ArgumentNullException(nameof(values));
            }

            var rows = values.Cast<object>().ToList();
            dataType = ValidateDataType<T>(dataType);
            if (rows.Any(item => item != null && !dataType.IsInstanceOfType(item)))
            {
                throw new InvalidOperationException("条目与绑定的数据类型不匹配：" + dataType.FullName);
            }

            Snapshots(rows, requireId: true);
            Export(rows, dataType, output, sheetName, includeType: true);
        }

        /// <summary>按稳定 ID 预览资产更新、创建和删除，支持在字段转换前初始化暂存行。</summary>
        /// <typeparam name="T">列表声明的 ScriptableObject 基类型。</typeparam>
        /// <param name="path">待读取的 .xlsx 工作簿路径。</param>
        /// <param name="values">所有者实际持有的序列化列表字段，不接受副本。</param>
        /// <param name="owner">已保存到 Assets 下的主资产，根及相关条目均须先保存修改。</param>
        /// <param name="assetFolder">默认仅管理同文件的子资产。指定专属目录后也可管理其直属的独立主资产，新建项写入该目录。</param>
        /// <param name="sheetName">指定工作表，null 读取首张表。</param>
        /// <param name="initialize">每行转换前调用的可选初始化函数，只能修改暂存行。</param>
        /// <param name="dataType">限制导入类型的可选基类，默认为 T。</param>
        /// <returns>持有暂存对象及预检错误的一次性计划，调用方须确认、取消或释放。</returns>
        /// <remarks>
        /// <para>在编辑模式预览。确认后同 ID 同类型原位更新，换型时创建新资产。未出现在表中的自有旧条目会被删除，包含合法空表的情形。</para>
        /// <para>提交前复核资产、文件、列表和暂存引用。写入失败尝试恢复，无法完整恢复时从 Errors 获取备份目录。导入不保证整批可撤销。</para>
        /// </remarks>
        public static ExcelImportPlan PreviewScriptableObjects<T>(string path, List<T> values, ScriptableObject owner,
            string assetFolder = null, string sheetName = null, Action<T> initialize = null, Type dataType = null) where T : ScriptableObject
            => PreviewScriptableObjects(path, values, owner, assetFolder, sheetName, initialize, dataType, null);

        /// <summary>预览按 ID 匹配的资产变更，允许在字段转换前初始化、转换后规范化暂存行。</summary>
        /// <typeparam name="T">列表声明的 ScriptableObject 基类型。</typeparam>
        /// <param name="path">待读取的 .xlsx 工作簿路径。</param>
        /// <param name="values">所有者实际持有的序列化列表字段，不接受副本。</param>
        /// <param name="owner">已保存到 Assets 下的主资产，根及相关条目均须先保存修改。</param>
        /// <param name="assetFolder">null 仅管理同文件的子资产，指定专属目录后还可管理其直属独立主资产，新建项写入该目录。</param>
        /// <param name="sheetName">指定工作表，null 读取首张表。</param>
        /// <param name="initialize">字段转换之前初始化暂存对象的可选回调。</param>
        /// <param name="dataType">限制导入类型的基类，null 使用 T。</param>
        /// <param name="afterImport">转换尝试后、生成差异前调用，可为空。仅调整暂存对象，不得更改 ID 或外部状态。</param>
        /// <returns>持有暂存对象、诊断和差异的一次性计划，调用方须确认、取消或释放。</returns>
        /// <remarks>
        /// <para>在编辑模式预览。同 ID 同类型在暂存副本上导入，确认后原位更新。新增或换型时创建新资产，缺失的旧条目会被删除。</para>
        /// <para>字段按 Unity 序列化规则保存。提交前复核对象、文件与目标路径。写入失败尝试恢复文件和内存，恢复不完整时在 Errors 中报告备份位置。</para>
        /// <para>不保证跨文件原子性，也不回滚回调修改的外部状态。列转换错误可能已记入计划，行后处理仍须能处理不完整数据。</para>
        /// </remarks>
        public static ExcelImportPlan PreviewScriptableObjects<T>(string path, List<T> values, ScriptableObject owner,
            string assetFolder, string sheetName, Action<T> initialize, Type dataType, Action<T> afterImport) where T : ScriptableObject
        {
            var plan = new ExcelImportPlan();
            var staged = new List<T>();
            // 预检可能提前返回。计划从这里开始负责释放本次创建的暂存行。
            plan.Prepare(null, ReleaseStagedRows);
            try
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    throw new InvalidOperationException("请退出播放模式后再用 Excel 编辑资产。");
                }

                if (owner == null || values == null)
                {
                    throw new ArgumentNullException(owner == null ? nameof(owner) : nameof(values));
                }

                dataType = ValidateDataType<T>(dataType);
                string ownerPath = AssetDatabase.GetAssetPath(owner);
                if (!AssetDatabase.IsMainAsset(owner) || !IsAssetPath(ownerPath))
                {
                    throw new InvalidOperationException("所属的 ScriptableObject 必须是已保存到 Assets/ 下的主资产。");
                }

                var listField = OwnerListField(owner, values);
                string folder = assetFolder == null ? null : NormalizeFolder(assetFolder);
                var previous = values.ToArray();
                if (previous.Any(item => item != null && !dataType.IsInstanceOfType(item)))
                {
                    throw new InvalidOperationException("现有条目与绑定的数据类型不匹配：" + dataType.FullName);
                }

                ValidateOwnedAssets(owner, ownerPath, previous, folder);
                var before = Snapshots(previous.Cast<object>(), requireId: true);
                string ownerState = EditorJsonUtility.ToJson(owner);
                var originalStates = previous.ToDictionary(item => item, item => EditorJsonUtility.ToJson(item));
                var files = CaptureAssetFiles(previous.Select(AssetDatabase.GetAssetPath).Concat(new[] { ownerPath }));
                var table = ReadImportTable(path, sheetName, plan);
                if (table == null)
                {
                    return plan;
                }

                var existing = previous.ToDictionary(item => ExcelValues.Key(item, 0, requireId: true));
                var importedKeys = new HashSet<string>(StringComparer.Ordinal);
                var typeColumn = table.Columns.FirstOrDefault(c => c.Name == DataTypeColumn);
                // 空表或单一类型表按绑定类型校验。多态行可显式指定不同于基类约定的 ID。
                var boundIdentity = typeColumn == null || table.Rows.Count == 0
                    ? ImportIdentity(table, dataType, requireId: true)
                    : default;
                var allowedTypes = TypeCache.GetTypesDerivedFrom<T>().Concat(new[] { typeof(T) })
                    .Where(type => dataType.IsAssignableFrom(type) && !type.IsAbstract && !type.ContainsGenericParameters)
                    .ToArray();
                foreach (var row in table.Rows)
                {
                    try
                    {
                        string typeName = typeColumn == null
                            ? dataType.FullName
                            : ExcelTable.Text(table.Value(row.Value, typeColumn));
                        var candidates = allowedTypes
                            .Where(candidate => candidate.FullName == typeName || candidate.AssemblyQualifiedName == typeName)
                            .ToArray();
                        if (candidates.Length != 1)
                        {
                            throw new InvalidOperationException("ScriptableObject 类型缺失、重名或不兼容：" + typeName);
                        }

                        var type = candidates[0];
                        var identity = typeColumn == null ? boundIdentity : ImportIdentity(table, type, requireId: true);
                        string key = RawIdentity(table.Value(row.Value, identity.Column), identity.Field);
                        if (!importedKeys.Add(key))
                        {
                            throw new InvalidOperationException("ID 重复：" + key);
                        }

                        // 同类型副本保留工作簿未覆盖的原字段。换型时从新类型默认值开始，旧资产随后按移除项处理。
                        T target = existing.TryGetValue(key, out var old) && old.GetType() == type
                            ? Object.Instantiate(old)
                            : (T)ScriptableObject.CreateInstance(type);
                        staged.Add(target);
                        if (old != null && old.GetType() == type)
                        {
                            target.name = old.name;
                        }

                        target.hideFlags = HideFlags.HideAndDontSave;
                        initialize?.Invoke(target);
                        ImportRow(table, row, target, plan);
                        afterImport?.Invoke(target);
                        if (ExcelValues.Key(target, 0, requireId: true) != key)
                        {
                            throw new InvalidOperationException("转换器改变了原 ID：" + key);
                        }
                    }
                    catch (Exception e)
                    {
                        plan.Error($"{table.Source} 第 {row.Key} 行：{e.Message}");
                    }
                }
                // 删除或换型都会让旧资产引用失效。提交前先检查暂存行的直接引用字段，包括未导入的字段。
                var removed = previous.Where(old => !staged.Any(item =>
                    item.GetType() == old.GetType() &&
                    ExcelValues.Key(item, 0, requireId: true) == ExcelValues.Key(old, 0, requireId: true))).ToArray();
                foreach (var item in staged)
                {
                    foreach (var field in ExcelValues.Fields(item.GetType(), includeIgnored: true)
                        .Where(candidate => typeof(Object).IsAssignableFrom(candidate.FieldType)))
                    {
                        var reference = field.GetValue(item) as T;
                        if (reference != null && removed.Contains(reference))
                        {
                            plan.Error($"{table.Source} 中 ID 为 {ExcelValues.Key(item, 0, requireId: true)} 的条目，" +
                                $"字段 {field.Name} 引用了待删除的资产。");
                        }
                    }
                }

                if (plan.Errors.Count == 0)
                {
                    plan.Diff(before, Snapshots(staged.Cast<object>(), requireId: true));
                }

                var stagedStates = staged.Select(item => ExcelValues.State(item)).ToArray();
                var destinations = new Dictionary<string, string>();
                foreach (var item in staged)
                {
                    string key = ExcelValues.Key(item, 0, requireId: true);
                    string suffix = existing.TryGetValue(key, out var old) && old.GetType() != item.GetType()
                        ? "-" + item.GetType().Name
                        : string.Empty;
                    destinations.Add(key, folder == null ? ownerPath : folder + "/" + SafeAssetName(key + suffix) + ".asset");
                }
                ValidateDestinations(staged, existing, destinations, folder);
                plan.Prepare(() =>
                {
                    table.AssertUnchanged();
                    if (owner == null || !ReferenceEquals(listField.GetValue(owner), values) ||
                        !values.SequenceEqual(previous) || ownerState != EditorJsonUtility.ToJson(owner) ||
                        previous.Any(item => item == null || originalStates[item] != EditorJsonUtility.ToJson(item)))
                    {
                        throw new InvalidOperationException("资产在预览后已变更。请重新生成预览。");
                    }

                    if (!staged.Select(item => ExcelValues.State(item)).SequenceEqual(stagedStates))
                    {
                        throw new InvalidOperationException("暂存数据或资产引用在预览后已变更。请重新生成预览。");
                    }

                    ValidateOwnedAssets(owner, ownerPath, previous, folder);
                    AssertAssetFilesUnchanged(files);
                    ValidateDestinations(staged, existing, destinations, folder);
                    ApplyAssets(values, owner, listField, previous, staged, existing, destinations, files, folder);
                }, ReleaseStagedRows);
            }
            catch (Exception e)
            {
                plan.Error(path + ": " + e.Message);
            }
            return plan;

            void ReleaseStagedRows()
            {
                foreach (var item in staged)
                {
                    if (item != null)
                    {
                        Object.DestroyImmediate(item);
                    }
                }
            }
        }

        // 解析默认绑定类型并拒绝不兼容或包含未闭合泛型参数的类型。
        private static Type ValidateDataType<T>(Type type) where T : ScriptableObject
        {
            type = type ?? typeof(T);
            if (!typeof(T).IsAssignableFrom(type) || type.ContainsGenericParameters)
            {
                throw new ArgumentException("数据类型必须兼容 " + typeof(T).FullName, nameof(type));
            }

            return type;
        }

        // 表头和字段类型已经校验，此处仅归一化当前行的非空 ID。
        private static string RawIdentity(object value, FieldInfo field)
        {
            string raw = ExcelTable.Text(value);
            if (string.IsNullOrWhiteSpace(raw))
            {
                throw new FormatException("ID 为空。");
            }

            if (field.FieldType == typeof(string))
            {
                return raw;
            }

            if (field.FieldType.IsEnum)
            {
                return Enum.Parse(field.FieldType, raw, true).ToString();
            }

            return ExcelTable.Text(Convert.ChangeType(raw, field.FieldType, CultureInfo.InvariantCulture));
        }

        // 内嵌列表和根共用一个资产文件。只在通用工作簿、目标列表及领域校验全部通过后进入写入阶段。
        internal static ExcelImportPlan PreviewOwnedList<T>(ScriptableObject owner, List<T> values, string path,
            string sheetName, Action invalidate) where T : class, new()
        {
            var ownerPath = AssetDatabase.GetAssetPath(owner);
            var field = OwnerListField(owner, values);
            var state = EditorJsonUtility.ToJson(owner);
            var previous = values.ToArray();
            RequireTarget();
            var files = CaptureAssetFiles(new[] { ownerPath });
            return PreviewList(path, values, sheetName, Apply);

            void RequireTarget()
            {
                if (!owner || !AssetDatabase.IsMainAsset(owner) || !IsAssetPath(ownerPath) ||
                    AssetDatabase.GetAssetPath(owner) != ownerPath || !AssetDatabase.IsOpenForEdit(owner) ||
                    (owner.hideFlags & HideFlags.NotEditable) != 0 || !ReferenceEquals(field.GetValue(owner), values) ||
                    EditorApplication.isPlayingOrWillChangePlaymode || EditorUtility.IsDirty(owner) ||
                    EditorJsonUtility.ToJson(owner) != state || AssetDatabase.LoadAllAssetsAtPath(ownerPath).Any(EditorUtility.IsDirty))
                {
                    throw new InvalidOperationException("配表或列表已更改、未保存或不可写，请重新预览。");
                }
            }

            void Apply(List<T> staged)
            {
                RequireTarget();
                AssertAssetFilesUnchanged(files);
                Undo.IncrementCurrentGroup();
                int group = Undo.GetCurrentGroup();
                Undo.RegisterCompleteObjectUndo(owner, "导入配表参数");
                try
                {
                    values.Clear();
                    values.AddRange(staged);
                    invalidate();
                    EditorUtility.SetDirty(owner);
                    AssetDatabase.SaveAssetIfDirty(owner);
                    if (EditorUtility.IsDirty(owner) || !ReferenceEquals(field.GetValue(owner), values))
                    {
                        throw new IOException("未能保存配表参数: " + ownerPath);
                    }
                }
                catch (Exception failure)
                {
                    try
                    {
                        // Undo 可能替换整个列表，恢复原内容后还要把调用方持有的同一列表重新绑定给所有者。
                        Undo.RevertAllDownToGroup(group);
                        values.Clear();
                        values.AddRange(previous);
                        field.SetValue(owner, values);
                        invalidate();
                        int remainingWaitMs = RollbackWaitBudgetMs;
                        RestoreAssetFile(ownerPath, files[ownerPath], ref remainingWaitMs);
                        EditorUtility.ClearDirty(owner);
                    }
                    catch (Exception rollback)
                    {
                        throw new AggregateException("配表参数导入失败且回滚未完成: " + ownerPath, failure, rollback);
                    }
                    throw;
                }
                finally
                {
                    Undo.IncrementCurrentGroup();
                }
            }
        }

        // 找出直接持有目标列表引用的可写序列化字段，防止提交到列表副本。
        private static FieldInfo OwnerListField<T>(ScriptableObject owner, List<T> values)
        {
            for (var type = owner.GetType(); type != typeof(ScriptableObject); type = type.BaseType)
            {
                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!field.IsInitOnly && !field.IsNotSerialized && (field.IsPublic || field.GetCustomAttribute<SerializeField>() != null)
                        && ReferenceEquals(field.GetValue(owner), values))
                    {
                        return field;
                    }
                }
            }

            throw new InvalidOperationException("请传入所有者的序列化 List 字段本身。");
        }
        // 检查 Assets/ 前缀并拒绝相对目录段，不据此认领资产所有权。
        private static bool IsAssetPath(string path) => path.StartsWith("Assets/", StringComparison.Ordinal) && !path.Split('/').Any(p => p == "." || p == "..");
        // 规范显式目标目录并检查沿途文件或孤立 meta 冲突，不在预览时创建目录。
        private static string NormalizeFolder(string folder)
        {
            folder = folder.Replace('\\', '/').TrimEnd('/');
            if (!IsAssetPath(folder))
            {
                throw new InvalidOperationException("请选择位于 Assets/ 下的受管资产目录：" + folder);
            }

            string current = "Assets";
            foreach (var part in folder.Substring("Assets/".Length).Split('/'))
            {
                if (string.IsNullOrWhiteSpace(part))
                {
                    throw new InvalidOperationException("资产目录无效：" + folder);
                }

                current += "/" + part;
                if (File.Exists(current) || !Directory.Exists(current) && File.Exists(current + ".meta"))
                {
                    throw new IOException("目录路径与现有资产或 .meta 文件冲突：" + current);
                }
            }
            return folder;
        }
        // 拒绝不能原样用作资产文件名的 ID，避免静默清洗造成身份碰撞。
        private static string SafeAssetName(string key)
        {
            if (key == "." || key == ".." || key.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || key.TrimEnd('.', ' ') != key)
            {
                throw new FormatException("ID 无法用作合法的资产文件名：" + key);
            }

            return key;
        }
        // 拒绝脏资产及所有权边界外的旧条目，只允许根内子资产或显式目录中的单对象主资产。
        private static void ValidateOwnedAssets<T>(ScriptableObject owner, string ownerPath, IEnumerable<T> previous, string folder) where T : ScriptableObject
        {
            if (EditorUtility.IsDirty(owner))
            {
                throw new InvalidOperationException("预览或导入前请先保存所有者资产：" + ownerPath);
            }

            foreach (var item in previous)
            {
                if (item == null || ReferenceEquals(item, owner))
                {
                    throw new InvalidOperationException("列表含缺失条目，或引用了所有者本身。");
                }

                string path = AssetDatabase.GetAssetPath(item);
                bool owned = path == ownerPath && AssetDatabase.IsSubAsset(item)
                    || folder != null && IsAssetPath(path) && Path.GetDirectoryName(path).Replace('\\', '/') == folder && AssetDatabase.IsMainAsset(item)
                      && AssetDatabase.LoadAllAssetsAtPath(path).Length == 1;
                if (!owned)
                {
                    throw new InvalidOperationException("更新和删除仅适用于明确归属的资产。请检查条目路径：" + path);
                }

                if (EditorUtility.IsDirty(item))
                {
                    throw new InvalidOperationException("预览或导入前请先保存条目：" + path);
                }
            }

            // Unity 按文件保存。根内不在目标列表中的子资产也不能带着未保存的改动一起写入。
            if (AssetDatabase.LoadAllAssetsAtPath(ownerPath).Any(asset => asset && EditorUtility.IsDirty(asset)))
            {
                throw new InvalidOperationException("预览或导入前请先保存根文件中的其他子资产：" + ownerPath);
            }
        }
        // 检查独立资产新增或换型路径，拒绝忽略大小写的重名及已有文件或 meta 冲突。
        private static void ValidateDestinations<T>(IEnumerable<T> staged, IDictionary<string, T> existing, IDictionary<string, string> paths, string folder) where T : ScriptableObject
        {
            if (folder == null)
            {
                return;
            }

            var newPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in staged)
            {
                string key = ExcelValues.Key(item, 0, requireId: true);
                if (existing.TryGetValue(key, out var old) && old.GetType() == item.GetType())
                {
                    continue;
                }

                string destination = paths[key];
                if (!newPaths.Add(destination))
                {
                    throw new IOException("资产路径冲突：" + destination);
                }

                if (File.Exists(destination) || File.Exists(destination + ".meta"))
                {
                    throw new IOException("目标路径已被占用，无法覆盖其他资产或类型：" + destination);
                }
            }
        }

        // 捕获去重后的资产及配套 meta 原始字节，供提交复核和失败恢复使用。
        private static Dictionary<string, byte[]> CaptureAssetFiles(IEnumerable<string> assetPaths)
        {
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in assetPaths.Distinct())
            {
                files[path] = File.ReadAllBytes(path);
                files[path + ".meta"] = File.ReadAllBytes(path + ".meta");
            }
            return files;
        }
        // 逐文件核对捕获字节，拒绝文件丢失或预览后发生改写。
        private static void AssertAssetFilesUnchanged(IDictionary<string, byte[]> files)
        {
            foreach (var file in files)
            {
                if (!File.Exists(file.Key) || !File.ReadAllBytes(file.Key).SequenceEqual(file.Value))
                {
                    throw new IOException("资产文件在预览后已变更：" + file.Key);
                }
            }
        }

        // 提交已校验的自有条目与根列表，失败时尝试恢复捕获状态并保留未完整回滚的证据。
        private static void ApplyAssets<T>(List<T> values, ScriptableObject owner, FieldInfo listField,
            T[] previous, List<T> staged, IDictionary<string, T> existing, IDictionary<string, string> destinations,
            IDictionary<string, byte[]> files, string folder) where T : ScriptableObject
        {
            var created = new List<T>();
            var detached = new List<T>();
            var current = new List<T>();
            var createdFolders = new List<string>();
            var originalObjects = previous.Cast<ScriptableObject>().Append(owner).Distinct()
                .ToDictionary(item => item, item => EditorJsonUtility.ToJson(item));
            // 磁盘备份用于恢复 GUID 和子资产身份，内存快照用于恢复 Unity 仍持有的对象。两者都准备好后才能开始写入。
            string recovery = CreateRecovery(files);
            bool keepRecovery = false;
            try
            {
                if (folder != null)
                {
                    EnsureFolder(folder, createdFolders);
                }

                foreach (var item in staged)
                {
                    string key = ExcelValues.Key(item, 0, requireId: true);
                    T target;
                    if (existing.TryGetValue(key, out var old) && old.GetType() == item.GetType())
                    {
                        target = old;
                        var flags = target.hideFlags;
                        var name = target.name;
                        EditorUtility.CopySerialized(item, target);
                        target.hideFlags = flags;
                        target.name = name;
                    }
                    else
                    {
                        target = Object.Instantiate(item);
                        target.name = key;
                        target.hideFlags = HideFlags.None;
                        created.Add(target);
                        if (folder == null)
                        {
                            AssetDatabase.AddObjectToAsset(target, owner);
                        }
                        else
                        {
                            AssetDatabase.CreateAsset(target, destinations[key]);
                        }
                    }
                    EditorUtility.SetDirty(target);
                    current.Add(target);
                }
                // 同文件的旧子资产须先从根文件摘出，暂不销毁。独立旧文件则保留到新内容保存成功后再删。
                foreach (var item in previous.Where(item => !current.Contains(item)))
                {
                    if (AssetDatabase.IsSubAsset(item))
                    {
                        AssetDatabase.RemoveObjectFromAsset(item);
                        detached.Add(item);
                    }
                }
                values.Clear();
                values.AddRange(current);
                EditorUtility.SetDirty(owner);
                foreach (var item in current)
                {
                    AssetDatabase.SaveAssetIfDirty(item);
                }

                AssetDatabase.SaveAssetIfDirty(owner);
                if (EditorUtility.IsDirty(owner) || current.Any(EditorUtility.IsDirty))
                {
                    throw new IOException("Unity 未保存全部导入资产。");
                }

                foreach (var item in previous.Where(item => !current.Contains(item) && !detached.Contains(item)))
                {
                    string path = AssetDatabase.GetAssetPath(item);
                    if (!AssetDatabase.DeleteAsset(path))
                    {
                        throw new IOException("无法删除所属资产：" + path);
                    }
                }
            }
            catch (Exception failure)
            {
                var rollbackErrors = new List<Exception> { failure };
                // 先移除本次新增的资产，再恢复原文件和内存状态。单项失败时继续处理其余资产。
                foreach (var item in created)
                {
                    try
                    {
                        RemoveCreatedAsset(item);
                    }
                    catch (Exception error)
                    {
                        rollbackErrors.Add(error);
                    }
                }

                var unrestored = RestoreAssetFiles(files, rollbackErrors);
                RestoreObjectSnapshots(originalObjects, rollbackErrors);
                ReimportRestoredAssets(files.Keys, unrestored, rollbackErrors);
                RemoveCreatedFolders(createdFolders, rollbackErrors);

                try
                {
                    RebindRestoredRows(owner, listField, values);
                    AssertAssetFilesUnchanged(files);
                    foreach (var item in detached)
                    {
                        if (item != null && !AssetDatabase.Contains(item))
                        {
                            Object.DestroyImmediate(item);
                        }
                    }
                }
                catch (Exception e)
                {
                    rollbackErrors.Add(e);
                }
                if (rollbackErrors.Count > 1)
                {
                    keepRecovery = true;
                    throw new AggregateException("导入失败，回滚未完整结束。原始文件和清单已保留在：" + recovery, rollbackErrors);
                }
                throw;
            }
            finally
            {
                if (!keepRecovery)
                {
                    try
                    {
                        Directory.Delete(recovery, recursive: true);
                    }
                    catch (IOException e)
                    {
                        Debug.LogWarning("Excel 恢复目录清理失败：" + recovery + "\n" + e.Message);
                    }
                    catch (UnauthorizedAccessException e)
                    {
                        Debug.LogWarning("Excel 恢复目录无法清理，访问被拒绝：" + recovery + "\n" + e.Message);
                    }
                }
            }
            foreach (var item in detached)
            {
                if (item != null)
                {
                    Object.DestroyImmediate(item);
                }
            }
        }

        private static void RemoveCreatedAsset(ScriptableObject item)
        {
            if (item == null)
            {
                return;
            }
            if (AssetDatabase.IsSubAsset(item))
            {
                AssetDatabase.RemoveObjectFromAsset(item);
                Object.DestroyImmediate(item);
                return;
            }

            string path = AssetDatabase.GetAssetPath(item);
            if (!string.IsNullOrEmpty(path))
            {
                bool deleted = AssetDatabase.DeleteAsset(path);
                if (!deleted)
                {
                    throw new IOException("无法移除本次创建的资产。");
                }
            }

            // 创建失败可能只留下临时对象，删除文件也可能已销毁对象。仅清理仍存活且未持久化的实例。
            if (item != null && !AssetDatabase.Contains(item))
            {
                Object.DestroyImmediate(item);
            }
        }

        private static HashSet<string> RestoreAssetFiles(IDictionary<string, byte[]> files, List<Exception> errors)
        {
            int remainingWaitMs = RollbackWaitBudgetMs;
            var unrestored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                try
                {
                    RestoreAssetFile(file.Key, file.Value, ref remainingWaitMs);
                }
                catch (Exception e)
                {
                    unrestored.Add(file.Key);
                    errors.Add(new IOException("无法恢复资产文件：" + file.Key, e));
                }
            }
            return unrestored;
        }

        // 文件可能尚未写过，仅重导入无法覆盖 Unity 仍缓存的脏对象，须先恢复原始内存状态。
        private static void RestoreObjectSnapshots(Dictionary<ScriptableObject, string> originalObjects,
            List<Exception> errors)
        {
            foreach (var original in originalObjects)
            {
                try
                {
                    if (original.Key == null)
                    {
                        continue;
                    }

                    EditorJsonUtility.FromJsonOverwrite(original.Value, original.Key);
                    EditorUtility.ClearDirty(original.Key);
                }
                catch (Exception e)
                {
                    errors.Add(e);
                }
            }
        }

        private static void ReimportRestoredAssets(IEnumerable<string> paths, HashSet<string> unrestored,
            List<Exception> errors)
        {
            foreach (var path in paths.Where(p => !p.EndsWith(".meta", StringComparison.Ordinal)))
            {
                // 不将冲突文件或未恢复的 GUID 再导入刚恢复的内存对象。
                if (unrestored.Contains(path) || unrestored.Contains(path + ".meta"))
                {
                    continue;
                }
                try
                {
                    AssetDatabase.ImportAsset(path,
                        ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                }
                catch (Exception e)
                {
                    errors.Add(e);
                }
            }
        }

        private static void RemoveCreatedFolders(List<string> createdFolders, List<Exception> errors)
        {
            foreach (var directory in createdFolders.AsEnumerable().Reverse())
            {
                try
                {
                    if (Directory.GetFileSystemEntries(directory).Length != 0)
                    {
                        continue;
                    }
                    if (!AssetDatabase.DeleteAsset(directory))
                    {
                        throw new IOException("无法移除本次创建的目录：" + directory);
                    }
                }
                catch (Exception error)
                {
                    errors.Add(error);
                }
            }
        }

        // 重导入后对象引用可能改变。重填原列表，保持调用方手中的列表引用有效。
        private static void RebindRestoredRows<T>(ScriptableObject owner, FieldInfo listField, List<T> values)
        {
            var restored = ((IEnumerable)listField.GetValue(owner)).Cast<T>().ToArray();
            values.Clear();
            values.AddRange(restored);
            listField.SetValue(owner, values);
        }

        // 刚保存的条目可能仍被读者占用。仅共享冲突可重试，整批共用等待预算。
        private static void RestoreAssetFile(string path, byte[] original, ref int remainingWaitMs)
        {
            byte[] observed = null;
            for (int delayMs = 10; ; delayMs *= 2)
            {
                try
                {
                    var current = File.Exists(path) ? File.ReadAllBytes(path) : null;
                    if (current != null && current.SequenceEqual(original))
                    {
                        return;
                    }

                    if (observed != null && (current == null || !current.SequenceEqual(observed)))
                    {
                        throw new IOException("等待回滚时文件被改写，已停止覆盖：" + path);
                    }

                    observed = current;
                    // 已删除的资产只允许新建，拒绝覆盖检查后才出现的同名文件。
                    ExcelFiles.WriteStaged(path, temporary => File.WriteAllBytes(temporary, original),
                        replaceExisting: current != null);
                    return;
                }
                // 首次读取即被拒绝时没有比较基准，不能把解锁后读到的外部写入当作本次产物。
                catch (IOException error) when (observed != null && delayMs <= remainingWaitMs &&
                    (error.HResult & 0xffff) is 32 or 33)
                {
                    remainingWaitMs -= delayMs;
                    System.Threading.Thread.Sleep(delayMs);
                }
            }
        }

        // 递归创建缺少的资产目录，并只登记本次创建的目录以便失败时清理。
        private static void EnsureFolder(string folder, List<string> created)
        {
            if (AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent, created);
            if (string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent, Path.GetFileName(folder))))
            {
                throw new IOException("无法创建 Excel 目标目录：" + folder);
            }

            created.Add(folder);
        }

        // 在独占恢复目录保存原文件字节及路径清单，供提交失败时追溯。
        private static string CreateRecovery(IDictionary<string, byte[]> files)
        {
            string directory = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp/Extensions.Data.Excel/Recovery", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var manifest = new Dictionary<string, string>();
            int index = 0;
            foreach (var file in files)
            {
                string backup = (index++).ToString("D4", CultureInfo.InvariantCulture) + ".bin";
                File.WriteAllBytes(Path.Combine(directory, backup), file.Value);
                manifest.Add(file.Key, backup);
            }
            File.WriteAllText(Path.Combine(directory, "manifest.json"), JsonConvert.SerializeObject(manifest, Formatting.Indented));
            return directory;
        }
    }
}
