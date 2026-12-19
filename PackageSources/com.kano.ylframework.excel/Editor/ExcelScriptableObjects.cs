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
    /// <summary>提供按稳定 ID 预览、提交及导出 ScriptableObject 定义资产的作者流程。</summary>
    public static partial class ExcelAuthoring
    {
        /// <summary>导出带具体类型列的 ScriptableObject 工作簿，拒绝缺失或重复 ID。</summary>
        /// <typeparam name="T">行资产的基类型。</typeparam>
        /// <param name="values">非空资产集合，各行须与绑定数据类型兼容。</param>
        /// <param name="path">父目录已存在的 .xlsx 输出路径，替换整个目标工作簿。</param>
        /// <param name="sheetName">生成的工作表名。</param>
        /// <param name="dataType">可选绑定数据类型，须兼容 T；空集合也据此生成派生字段列。</param>
        public static void ScriptableObjectToExcel<T>(IEnumerable<T> values, string path, string sheetName = "Sheet1", Type dataType = null) where T : ScriptableObject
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

            Snapshots(rows, true);
            Export(rows, dataType, path, sheetName, true);
        }

        /// <summary>
        /// 默认只管理owner同文件的子资产；assetFolder显式选择独占目录下的独立主资产。
        /// initialize仅作用于暂存副本，可用于绑定领域parent；不得修改其他资产或全局状态。
        /// </summary>
        /// <typeparam name="T">行资产的基类型。</typeparam>
        /// <param name="path">待读取的 .xlsx 工作簿路径。</param>
        /// <param name="values">owner 的实际序列化列表字段，不接受列表副本。</param>
        /// <param name="owner">位于 Assets/ 下、已保存且无未保存改动的主 ScriptableObject 资产。</param>
        /// <param name="assetFolder">显式拥有的独立主资产目录；null 仅管理 owner 同文件的子资产。</param>
        /// <param name="sheetName">工作表名；null 使用后端默认的首张工作表。</param>
        /// <param name="initialize">字段转换前仅初始化暂存对象的回调，可为空。</param>
        /// <param name="dataType">可选绑定数据类型，限制允许导入的具体派生类型。</param>
        /// <returns>持有暂存对象的一次性计划，调用方须确认、取消或释放。</returns>
        public static ExcelImportPlan PreviewScriptableObjects<T>(string path, List<T> values, ScriptableObject owner,
            string assetFolder = null, string sheetName = null, Action<T> initialize = null, Type dataType = null) where T : ScriptableObject
            => PreviewScriptableObjects(path, values, owner, assetFolder, sheetName, initialize, dataType, null);

        /// <summary>afterImport在转换完成后、生成差异和提交快照前，仅调整暂存对象的派生元数据。</summary>
        /// <typeparam name="T">行资产的基类型。</typeparam>
        /// <param name="path">待读取的 .xlsx 工作簿路径。</param>
        /// <param name="values">owner 的实际序列化列表字段，不接受列表副本。</param>
        /// <param name="owner">位于 Assets/ 下、已保存且无未保存改动的主 ScriptableObject 资产。</param>
        /// <param name="assetFolder">显式拥有的独立主资产目录；null 仅管理 owner 同文件的子资产。</param>
        /// <param name="sheetName">工作表名；null 使用后端默认的首张工作表。</param>
        /// <param name="initialize">字段转换前仅初始化暂存对象的回调，可为空。</param>
        /// <param name="dataType">可选绑定数据类型，限制允许导入的具体派生类型。</param>
        /// <param name="afterImport">字段转换后仅调整暂存对象的回调，可为空，不得修改外部状态。</param>
        /// <returns>持有暂存对象、错误及差异的一次性计划。</returns>
        /// <remarks>
        /// 同 ID 同类型条目在暂存副本上导入，提交时原位复制；新增或换型条目创建新资产。
        /// 资产写入使用 Unity 序列化，反射可转换的字段不一定能被 Unity 持久化。
        /// 提交前复核对象、文件及目标路径；写入失败尝试恢复本次捕获的文件和内存状态，
        /// 回滚不完整时保留恢复目录并报告异常，不保证跨文件原子性或回滚外部回调副作用。
        /// </remarks>
        public static ExcelImportPlan PreviewScriptableObjects<T>(string path, List<T> values, ScriptableObject owner,
            string assetFolder, string sheetName, Action<T> initialize, Type dataType, Action<T> afterImport) where T : ScriptableObject
        {
            var plan = new ExcelImportPlan();
            var staged = new List<T>();
            plan.Prepare(null, () =>
            {
                foreach (var item in staged)
                {
                    if (item != null)
                    {
                        Object.DestroyImmediate(item);
                    }
                }
            });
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
                var before = Snapshots(previous.Cast<object>(), true);
                string ownerState = EditorJsonUtility.ToJson(owner);
                var originalStates = previous.ToDictionary(item => item, item => EditorJsonUtility.ToJson(item));
                var files = CaptureAssetFiles(previous.Select(AssetDatabase.GetAssetPath).Concat(new[] { ownerPath }));
                var table = ReadImportTable(path, sheetName, plan);
                if (table == null)
                {
                    return plan;
                }

                var existing = previous.ToDictionary(item => ExcelValues.Key(item, 0, true));
                var importedKeys = new HashSet<string>(StringComparer.Ordinal);
                var typeColumn = table.Columns.FirstOrDefault(c => c.Name == DataTypeColumn);
                // 空表或单一类型表按绑定类型校验。多态行可显式指定不同于基类约定的 ID。
                var boundIdentity = typeColumn == null || table.Rows.Count == 0
                    ? ImportIdentity(table, dataType, true)
                    : default;
                var allowedTypes = TypeCache.GetTypesDerivedFrom<T>().Concat(new[] { typeof(T) }).Where(t => dataType.IsAssignableFrom(t) && !t.IsAbstract && !t.ContainsGenericParameters).ToArray();
                foreach (var row in table.Rows)
                {
                    try
                    {
                        string typeName = typeColumn == null ? dataType.FullName : ExcelTable.Text(table.Value(row.Value, typeColumn));
                        var candidates = allowedTypes.Where(t => t.FullName == typeName || t.AssemblyQualifiedName == typeName).ToArray();
                        if (candidates.Length != 1)
                        {
                            throw new InvalidOperationException("ScriptableObject 类型缺失、重名或不兼容：" + typeName);
                        }

                        var type = candidates[0];
                        var identity = typeColumn == null ? boundIdentity : ImportIdentity(table, type, true);
                        string key = RawIdentity(table.Value(row.Value, identity.Column), identity.Field);
                        if (!importedKeys.Add(key))
                        {
                            throw new InvalidOperationException("ID 重复：" + key);
                        }

                        T target = existing.TryGetValue(key, out var old) && old.GetType() == type ? Object.Instantiate(old) : (T)ScriptableObject.CreateInstance(type);
                        staged.Add(target);
                        if (old != null && old.GetType() == type)
                        {
                            target.name = old.name;
                        }

                        target.hideFlags = HideFlags.HideAndDontSave;
                        initialize?.Invoke(target);
                        ImportRow(table, row, target, plan);
                        afterImport?.Invoke(target);
                        if (ExcelValues.Key(target, 0, true) != key)
                        {
                            throw new InvalidOperationException("转换器改变了原 ID：" + key);
                        }
                    }
                    catch (Exception e)
                    {
                        plan.Error($"{table.Source} 第 {row.Key} 行：{e.Message}");
                    }
                }
                var removed = previous.Where(old => !staged.Any(item => item.GetType() == old.GetType() && ExcelValues.Key(item, 0, true) == ExcelValues.Key(old, 0, true))).ToArray();
                foreach (var item in staged)
                {
                    foreach (var field in ExcelValues.Fields(item.GetType(), true).Where(f => typeof(Object).IsAssignableFrom(f.FieldType)))
                    {
                        var reference = field.GetValue(item) as T;
                        if (reference != null && removed.Contains(reference))
                        {
                            plan.Error($"{table.Source} 中 ID 为 {ExcelValues.Key(item, 0, true)} 的条目，" +
                                $"字段 {field.Name} 引用了待删除的资产。");
                        }
                    }
                }

                if (plan.Errors.Count == 0)
                {
                    plan.Diff(before, Snapshots(staged.Cast<object>(), true));
                }

                var stagedStates = staged.Select(item => ExcelValues.State(item)).ToArray();
                var destinations = new Dictionary<string, string>();
                foreach (var item in staged)
                {
                    string key = ExcelValues.Key(item, 0, true);
                    string suffix = existing.TryGetValue(key, out var old) && old.GetType() != item.GetType() ? "-" + item.GetType().Name : string.Empty;
                    destinations.Add(key, folder == null ? ownerPath : folder + "/" + SafeAssetName(key + suffix) + ".asset");
                }
                ValidateDestinations(staged, existing, destinations, folder);
                plan.Prepare(() =>
                {
                    table.AssertUnchanged();
                    if (owner == null || !ReferenceEquals(listField.GetValue(owner), values) || !values.SequenceEqual(previous)
                        || ownerState != EditorJsonUtility.ToJson(owner) || previous.Any(item => item == null || originalStates[item] != EditorJsonUtility.ToJson(item)))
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
                }, () =>
                {
                    foreach (var item in staged)
                    {
                        if (item != null)
                        {
                            Object.DestroyImmediate(item);
                        }
                    }
                });
            }
            catch (Exception e)
            {
                plan.Error(path + ": " + e.Message);
            }
            return plan;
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
                        Undo.RevertAllDownToGroup(group);
                        values.Clear();
                        values.AddRange(previous);
                        field.SetValue(owner, values);
                        invalidate();
                        int remainingWaitMs = 150;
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
                string key = ExcelValues.Key(item, 0, true);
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
            var originalObjects = previous.Cast<ScriptableObject>().Append(owner).Distinct().ToDictionary(item => item, item => EditorJsonUtility.ToJson(item));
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
                    string key = ExcelValues.Key(item, 0, true);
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
                // 恢复的是原始备份字节而非重写序列化格式，GUID/localFileID均由原文件保留。
                foreach (var item in created)
                {
                    try
                    {
                        if (item == null)
                        {
                            continue;
                        }

                        if (AssetDatabase.IsSubAsset(item))
                        {
                            AssetDatabase.RemoveObjectFromAsset(item);
                            Object.DestroyImmediate(item);
                        }
                        else if (!string.IsNullOrEmpty(AssetDatabase.GetAssetPath(item)) && !AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(item)))
                        {
                            throw new IOException("无法移除本次创建的资产。");
                        }
                        else if (item != null && !AssetDatabase.Contains(item))
                        {
                            Object.DestroyImmediate(item);
                        }
                    }
                    catch (Exception e)
                    {
                        rollbackErrors.Add(e);
                    }
                }
                int remainingWaitMs = 150;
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
                        rollbackErrors.Add(new IOException("无法恢复资产文件：" + file.Key, e));
                    }
                }
                // 文件可能尚未写过；仅重导入不会覆盖Unity仍缓存的dirty实例，必须先恢复原始内存状态。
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
                        rollbackErrors.Add(e);
                    }
                }
                foreach (var path in files.Keys.Where(p => !p.EndsWith(".meta", StringComparison.Ordinal)))
                {
                    // 不将冲突文件或未恢复的 GUID 再导入刚恢复的内存对象。
                    if (unrestored.Contains(path) || unrestored.Contains(path + ".meta"))
                    {
                        continue;
                    }
                    try
                    {
                        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                    }
                    catch (Exception e)
                    {
                        rollbackErrors.Add(e);
                    }
                }
                foreach (var directory in createdFolders.AsEnumerable().Reverse())
                {
                    try
                    {
                        if (Directory.GetFileSystemEntries(directory).Length == 0 && !AssetDatabase.DeleteAsset(directory))
                        {
                            throw new IOException("无法移除本次创建的目录：" + directory);
                        }
                    }
                    catch (Exception e)
                    {
                        rollbackErrors.Add(e);
                    }
                }
                try
                {
                    var restored = ((IEnumerable)listField.GetValue(owner)).Cast<T>().ToArray();
                    values.Clear();
                    values.AddRange(restored);
                    listField.SetValue(owner, values);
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
                        Directory.Delete(recovery, true);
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
