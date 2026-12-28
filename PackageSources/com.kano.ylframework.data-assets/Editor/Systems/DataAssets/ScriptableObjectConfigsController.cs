using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;
using YLFramework.DataAssets;

namespace YLFramework.Editor.DataAssets
{
    /// <summary>配置条目列表支持的排序依据。</summary>
    public enum DataAssetSort
    {
        /// <summary>按条目的业务 ID 排序。</summary>
        Id,
        /// <summary>按配置名称进行 Ordinal 排序。</summary>
        Name
    }

    /// <summary>描述根或单个列表槽位的作者数据问题，不执行数据修复。</summary>
    public readonly struct DataAssetDiagnostic
    {
        /// <summary>问题所在的零基列表槽位；根级问题使用 -1。</summary>
        public int Row
        {
            get;
        }
        /// <summary>用于定位问题的条目，根级问题或缺失引用返回空引用。</summary>
        public ScriptableObjectData Asset
        {
            get;
        }
        // 诊断命令按引用比较槽位，即使 Unity 将已销毁的对象视为空引用。
        internal ScriptableObjectData SlotAsset
        {
            get;
        }

        /// <summary>供作者窗口和检查器显示的问题说明。</summary>
        public string Message
        {
            get;
        }
        /// <summary>保存问题槽位、关联条目及说明的诊断快照。</summary>
        internal DataAssetDiagnostic(int row, ScriptableObjectData asset, string message)
        {
            Row = row;
            Asset = asset ? asset : null;
            SlotAsset = asset;
            Message = message;
        }
    }

    /// <summary>集中执行配置根的显式作者操作，按根身份和资产位置限制修改及物理删除范围。</summary>
    public static class ScriptableObjectConfigsController
    {
        /// <summary>扫描 Assets 下的配置根，不登记到运行时管理器。</summary>
        /// <returns>按资产路径进行 Ordinal 排序的新列表，未找到根时为空。</returns>
        public static List<ScriptableObjectConfigs> GetAllConfigs()
        {
            var result = new List<ScriptableObjectConfigs>();
            foreach (var guid in AssetDatabase.FindAssets("t:" + typeof(ScriptableObjectConfigs).FullName, new[] { "Assets" }))
            {
                var root = AssetDatabase.LoadAssetAtPath<ScriptableObjectConfigs>(AssetDatabase.GUIDToAssetPath(guid));
                if (root)
                {
                    result.Add(root);
                }
            }
            return result.OrderBy(root => AssetDatabase.GetAssetPath(root), StringComparer.Ordinal).ToList();
        }

        /// <summary>解析配表允许使用的条目基类。</summary>
        /// <param name="root">保存基类脚本 GUID 的配表根。</param>
        /// <returns>绑定的类型，GUID 为空时返回 ScriptableObjectData。</returns>
        /// <exception cref="ArgumentNullException">配表根为空或已销毁。</exception>
        /// <exception cref="InvalidOperationException">绑定的脚本无法解析、类型不兼容或仍有开放泛型参数。</exception>
        public static Type GetDataType(this ScriptableObjectConfigs root)
        {
            if (!root)
            {
                throw new ArgumentNullException(nameof(root));
            }

            if (string.IsNullOrEmpty(root.typeScriptGuid))
            {
                return typeof(ScriptableObjectData);
            }

            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(root.typeScriptGuid));
            var type = script ? script.GetClass() : null;
            if (type == null || !typeof(ScriptableObjectData).IsAssignableFrom(type) || type.ContainsGenericParameters)
            {
                string reason = type == null
                    ? "无法解析绑定的脚本或 C# 类型。"
                    : $"{type.FullName} 无法用作条目基类。";
                throw new InvalidOperationException(
                    $"{reason} 配表「{root.name}」的 typeScriptGuid 为 {root.typeScriptGuid}。");
            }

            return type;
        }

        /// <summary>列出与当前基类兼容的可实例化条目类型。</summary>
        /// <param name="root">决定候选范围的配表根。</param>
        /// <returns>按完整类型名进行 Ordinal 排序的类型列表，基类本身可实例化时也会列入。</returns>
        /// <exception cref="ArgumentNullException">配表根为空或已销毁。</exception>
        /// <exception cref="InvalidOperationException">绑定的脚本无法解析、类型不兼容或仍有开放泛型参数。</exception>
        public static IReadOnlyList<Type> GetDataTypes(ScriptableObjectConfigs root)
        {
            var parent = root.GetDataType();
            var types = TypeCache.GetTypesDerivedFrom<ScriptableObjectData>()
                .Where(type => parent.IsAssignableFrom(type) && !type.IsAbstract && !type.ContainsGenericParameters).ToList();
            if (!parent.IsAbstract && !parent.ContainsGenericParameters && !types.Contains(parent))
            {
                types.Add(parent);
            }

            return types.OrderBy(type => type.FullName, StringComparer.Ordinal).ToArray();
        }

        /// <summary>更新条目基类绑定并记录 Undo；若会排除已有条目则拒绝，成功后标脏但不保存。</summary>
        /// <param name="root">已保存于 Assets 下的配置主资产。</param>
        /// <param name="script">条目基类脚本；空引用表示清除绑定并采用默认基类。</param>
        /// <exception cref="ArgumentNullException">配表根为空或已销毁。</exception>
        /// <exception cref="ArgumentException">脚本不是已保存的有效条目基类，或含有未绑定的泛型参数。</exception>
        /// <exception cref="InvalidOperationException">根未保存为 Assets 下的主资产，或新基类会排除已有条目。</exception>
        public static void SetDataType(ScriptableObjectConfigs root, MonoScript script)
        {
            RequireRoot(root);
            var type = script ? script.GetClass() : typeof(ScriptableObjectData);
            if (type == null || !typeof(ScriptableObjectData).IsAssignableFrom(type) || type.ContainsGenericParameters)
            {
                throw new ArgumentException(
                    "请选择定义 ScriptableObjectData 或其派生类的 C# 脚本。类型须不含未绑定的泛型参数。", nameof(script));
            }

            if (root.configs != null && root.configs.Any(item => item && !type.IsInstanceOfType(item)))
            {
                throw new InvalidOperationException(
                    $"部分现有条目与基类 {type.FullName} 不兼容。请先解除这些条目在当前配表中的引用。");
            }

            var guid = script ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(script)) : string.Empty;
            if (script && string.IsNullOrEmpty(guid))
            {
                throw new ArgumentException("基类脚本必须是已保存的资产。", nameof(script));
            }

            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(root, "修改通用数据类型");
            root.typeScriptGuid = guid;
            EditorUtility.SetDirty(root);
        }

        /// <summary>按根 GUID 计算条目目录，根移动或改名不改变该路径。</summary>
        /// <param name="root">已保存的配表主资产。</param>
        /// <returns>Assets/YLFrameworkData/DataAssets 下以根 GUID 命名的路径，不创建目录。</returns>
        /// <exception cref="ArgumentNullException">配表根为空或已销毁。</exception>
        /// <exception cref="InvalidOperationException">根未保存为 Assets 下的主资产。</exception>
        public static string GetDataPath(ScriptableObjectConfigs root)
        {
            var path = RequireRoot(root);
            return "Assets/YLFrameworkData/DataAssets/" + AssetDatabase.AssetPathToGUID(path);
        }

        /// <summary>创建兼容绑定的新条目，以未占用正 ID 持久化并加入根列表；不注册创建 Undo。</summary>
        /// <param name="type">非抽象、无开放泛型参数的具体条目类型。</param>
        /// <param name="root">接收新条目并拥有其资产的配置根。</param>
        /// <returns>新建的独立条目资产，已加入根列表，根的修改仍需保存。</returns>
        /// <exception cref="ArgumentNullException">配表根为空或已销毁。</exception>
        /// <exception cref="ArgumentException">条目类型为空、与绑定不兼容或不可实例化。</exception>
        /// <exception cref="InvalidOperationException">根不可编辑、类型绑定失效、ID 重复或已无可用正 ID。</exception>
        /// <exception cref="IOException">无法创建条目目录。</exception>
        public static ScriptableObjectData CreateData(Type type, ScriptableObjectConfigs root)
        {
            RequireType(root, type);
            var id = root.GenerateId();
            var data = (ScriptableObjectData)ScriptableObject.CreateInstance(type);
            return PersistNew(root, data, id, "Config " + id);
        }

        /// <summary>复制根列表中的条目，以新 ID 和不冲突的副本名称走新条目持久化流程。</summary>
        /// <param name="root">接收副本的配置根，源条目必须在其列表内。</param>
        /// <param name="source">要复制的条目，副本保留其具体类型及可复制数据。</param>
        /// <returns>具有新 ID 和副本名称的独立资产，已追加到根列表，创建不支持 Undo。</returns>
        /// <exception cref="ArgumentNullException">配表根为空或已销毁。</exception>
        /// <exception cref="ArgumentException">源条目无效、不在列表中或类型不兼容。</exception>
        /// <exception cref="InvalidOperationException">根不可编辑、绑定失效、ID 重复或无法生成新 ID 或名称。</exception>
        /// <exception cref="IOException">无法创建条目目录。</exception>
        public static ScriptableObjectData CopyData(ScriptableObjectConfigs root, ScriptableObjectData source)
        {
            RequireMember(root, source);
            RequireType(root, source.GetType());
            var id = root.GenerateId();
            var copyName = GetCopyName(source.configName, root);
            var copy = Object.Instantiate(source);
            return PersistNew(root, copy, id, copyName);
        }

        /// <summary>将新条目保存为独立资产并连接根列表，仅在文件尚未创建时销毁失败的临时对象。</summary>
        private static ScriptableObjectData PersistNew(ScriptableObjectConfigs root, ScriptableObjectData data, int id, string displayName)
        {
            var created = false;
            try
            {
                var folder = GetDataPath(root);
                EnsureFolder(folder);
                data.id = id;
                data.name = id.ToString();
                data.configName = displayName;
                data.parent = root;
                var path = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + id + ".asset");
                AssetDatabase.CreateAsset(data, path);
                created = true;
                if (root.configs == null)
                {
                    root.configs = new List<ScriptableObjectData>();
                }

                root.configs.Add(data);
                root.ClearCache();
                EditorUtility.SetDirty(root);
                EditorUtility.SetDirty(data);
                return data;
            }
            finally
            {
                if (!created && data)
                {
                    Object.DestroyImmediate(data);
                }
            }
        }

        /// <summary>为副本选择尚未使用的最小正数后缀，不预留名称。</summary>
        /// <param name="name">原名称，null 按空串处理，去掉末尾括号数字后缀和尾随空白。</param>
        /// <param name="root">用于按 Ordinal 检查已有配置名称的配表根。</param>
        /// <returns>名称主体后加空格和括号数字，从 (1) 开始尝试。</returns>
        /// <exception cref="InvalidOperationException">没有可用的副本名称。</exception>
        public static string GetCopyName(string name, ScriptableObjectConfigs root)
        {
            var stem = Regex.Replace(name ?? string.Empty, @"\s*\([0-9]+\)$", string.Empty).TrimEnd();
            for (var number = 1; number < int.MaxValue; number++)
            {
                var candidate = stem + " (" + number + ")";
                if (root.configs == null || !root.configs.Any(item => item && StringComparer.Ordinal.Equals(item.configName, candidate)))
                {
                    return candidate;
                }
            }
            throw new InvalidOperationException("无法生成可用的副本名称。");
        }

        /// <summary>仅改变条目字段，不移动文件或GUID；已有引用保持稳定。</summary>
        /// <param name="root">拥有条目的配置根。</param>
        /// <param name="data">需要修改且由根拥有的条目。</param>
        /// <param name="id">新的根内唯一 ID，重复时在修改前报错。</param>
        /// <param name="displayName">新的配置名称；变更记录 Undo 并标脏，不自动保存。</param>
        /// <exception cref="ArgumentNullException">配表根为空或已销毁。</exception>
        /// <exception cref="ArgumentException">条目无效或已不在列表中。</exception>
        /// <exception cref="InvalidOperationException">根不可编辑、条目不归该根所有或新 ID 与其他条目重复。</exception>
        public static void RenameData(ScriptableObjectConfigs root, ScriptableObjectData data, int id, string displayName)
        {
            RequireOwned(root, data);
            if (root.configs.Any(item => item && !ReferenceEquals(item, data) && item.id == id))
            {
                throw new InvalidOperationException($"通用数据配置「{root.name}」中存在重复 ID {id}。");
            }

            if (data.id == id && data.configName == displayName)
            {
                return;
            }

            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(data, "编辑通用数据条目标识");
            data.id = id;
            data.configName = displayName;
            root.ClearCache();
            EditorUtility.SetDirty(data);
        }

        /// <summary>同时核对列表、声明的父根和资产位置，判断当前根能否管理条目。</summary>
        /// <param name="root">待核对的配表主资产。</param>
        /// <param name="data">目标条目，可为空或已销毁。</param>
        /// <returns>条目声明此根且仍在列表中，并属于根文件中的非主对象或根 GUID 目录直属的独立主资产时为 true。</returns>
        /// <remarks>不会扫描其他资产对该条目的引用，也不检查文件系统权限。</remarks>
        public static bool IsOwned(ScriptableObjectConfigs root, ScriptableObjectData data)
        {
            if (!root || !data || data.parent != root || root.configs == null || !root.configs.Contains(data))
            {
                return false;
            }

            var rootPath = AssetDatabase.GetAssetPath(root);
            if (!IsWritableAssetPath(rootPath))
            {
                return false;
            }

            var path = AssetDatabase.GetAssetPath(data);
            // AddObjectToAsset 后首次保存前 IsSubAsset 可能仍为 false，因此核对同一文件中的持久对象身份。
            if (path == rootPath)
            {
                return AssetDatabase.Contains(data) && !AssetDatabase.IsMainAsset(data);
            }

            return AssetDatabase.IsMainAsset(data) &&
                StringComparer.Ordinal.Equals(Path.GetDirectoryName(path)?.Replace('\\', '/'), GetDataPath(root));
        }

        /// <summary>确认后删除本根拥有的条目及列表中对它的所有引用。</summary>
        /// <param name="root">拥有目标条目的配表主资产。</param>
        /// <param name="data">根内子资产或独立条目主资产。</param>
        /// <param name="confirmed">传 false 直接取消，不进行校验或修改。</param>
        /// <returns>已删除返回 true，取消返回 false。</returns>
        /// <remarks>子资产删除可以撤销，独立文件物理删除不可撤销。删除后将根标脏，不自动保存。</remarks>
        /// <exception cref="ArgumentNullException">确认后发现根为空或已销毁。</exception>
        /// <exception cref="ArgumentException">条目无效或已不在列表中。</exception>
        /// <exception cref="InvalidOperationException">根不可编辑、条目不归此根所有或独立文件包含其他对象。</exception>
        /// <exception cref="IOException">独立条目文件删除失败。</exception>
        public static bool DeleteData(ScriptableObjectConfigs root, ScriptableObjectData data, bool confirmed)
        {
            if (!confirmed)
            {
                return false;
            }

            RequireOwned(root, data);
            var path = AssetDatabase.GetAssetPath(data);
            if (path == AssetDatabase.GetAssetPath(root))
            {
                Undo.IncrementCurrentGroup();
                var group = Undo.GetCurrentGroup();
                Undo.RegisterCompleteObjectUndo(root, "删除通用数据子资产");
                root.configs.RemoveAll(item => ReferenceEquals(item, data));
                Undo.DestroyObjectImmediate(data);
                Undo.CollapseUndoOperations(group);
            }
            else
            {
                RequireSingleObjectFile(data);
                if (!AssetDatabase.DeleteAsset(path))
                {
                    throw new IOException("无法删除通用数据条目：" + path);
                }

                root.configs.RemoveAll(item => ReferenceEquals(item, data));
            }
            root.ClearCache();
            EditorUtility.SetDirty(root);
            return true;
        }

        /// <summary>只移除指定槽引用，永不删除被引用资产；快照不匹配时拒绝陈旧窗口操作。</summary>
        /// <param name="root">需要移除引用的配置根，修改记录 Undo 并标脏。</param>
        /// <param name="row">目标零基列表槽位。</param>
        /// <param name="expected">调用时预期的槽位对象引用，允许为缺失引用。</param>
        /// <exception cref="ArgumentNullException">配表根为空或已销毁。</exception>
        /// <exception cref="InvalidOperationException">根不可编辑、列表缺失、槽位越界或当前引用与预期不一致。</exception>
        public static void RemoveReference(ScriptableObjectConfigs root, int row, ScriptableObjectData expected)
        {
            RequireRoot(root);
            if (root.configs == null || row < 0 || row >= root.configs.Count || !ReferenceEquals(root.configs[row], expected))
            {
                throw new InvalidOperationException("条目列表已变更。请刷新后再解除引用。");
            }

            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(root, "解除通用数据条目引用");
            root.configs.RemoveAt(row);
            root.ClearCache();
            EditorUtility.SetDirty(root);
        }

        /// <summary>确认后依次删除独立自有条目、撤销根的全部登记并删除根文件。</summary>
        /// <param name="root">待删除的配表主资产。列表中借用的其他独立资产不会被删除。</param>
        /// <param name="confirmed">传 false 直接取消，物理删除不支持撤销。</param>
        /// <returns>根文件删除成功时为 true，取消或根文件删除返回失败时为 false，已执行的步骤不回滚。</returns>
        /// <remarks>归属按当前根、条目和资产位置判断。不会检查其他资产是否仍引用即将删除的自有条目。</remarks>
        /// <exception cref="ArgumentNullException">确认后发现根为空或已销毁。</exception>
        /// <exception cref="InvalidOperationException">根不可编辑、根文件包含归属不明的子资产或独立条目文件含其他对象。</exception>
        /// <exception cref="IOException">独立条目文件删除失败。</exception>
        public static bool DeleteRoot(ScriptableObjectConfigs root, bool confirmed)
        {
            if (!confirmed)
            {
                return false;
            }

            var rootPath = RequireRoot(root);
            // 只处理列表中已确认归此根所有的独立文件，不能递归删除可能含有其他资产的目录。
            var owned = root.configs == null ? Array.Empty<ScriptableObjectData>() :
                root.configs.Where(item => IsOwned(root, item) && AssetDatabase.IsMainAsset(item)).Distinct().ToArray();
            foreach (var item in AssetDatabase.LoadAllAssetsAtPath(rootPath))
            {
                if (item && !ReferenceEquals(item, root) && (!(item is ScriptableObjectData data) || !IsOwned(root, data)))
                {
                    throw new InvalidOperationException("此配表文件含有归属不明的子资产。请先移出这些子资产，再删除配表。");
                }
            }

            foreach (var item in owned)
            {
                RequireSingleObjectFile(item);
            }

            foreach (var item in owned)
            {
                DeleteData(root, item, true);
            }

            ScriptableObjectManager.RemoveConfig(root);
            return AssetDatabase.DeleteAsset(rootPath);
        }

        /// <summary>稳定排序有效条目并将缺失项置后，保留重复引用；顺序变化时记录 Undo 并标脏。</summary>
        /// <param name="root">需要排序的配置根。</param>
        /// <param name="field">按 ID 或配置名称排序。</param>
        /// <param name="ascending">是否升序；相同键和缺失项保持原相对顺序。</param>
        /// <exception cref="ArgumentNullException">配表根为空或已销毁。</exception>
        /// <exception cref="InvalidOperationException">根未保存为 Assets 下的主资产。</exception>
        public static void Sort(ScriptableObjectConfigs root, DataAssetSort field, bool ascending)
        {
            RequireRoot(root);
            if (root.configs == null || root.configs.Count < 2)
            {
                return;
            }

            var sorted = root.configs.Select((item, index) => new { item, index }).ToList();
            sorted.Sort((left, right) =>
            {
                int comparison = CompareEntries(left.item, right.item, field, ascending);
                return comparison == 0 ? left.index.CompareTo(right.index) : comparison;
            });
            if (sorted.Select(row => row.item).SequenceEqual(root.configs))
            {
                return;
            }

            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(root, "排序通用数据条目");
            root.configs = sorted.Select(row => row.item).ToList();
            root.ClearCache();
            EditorUtility.SetDirty(root);
        }

        // 排序与表头共用比较规则。缺失引用始终在最后，同键时由调用方保持原顺序。
        internal static int CompareEntries(ScriptableObjectData left, ScriptableObjectData right,
            DataAssetSort field, bool ascending)
        {
            if (!left || !right)
            {
                if (left)
                {
                    return -1;
                }
                return right ? 1 : 0;
            }

            int comparison = field == DataAssetSort.Id
                ? left.id.CompareTo(right.id)
                : StringComparer.Ordinal.Compare(left.configName, right.configName);
            return ascending ? comparison : -comparison;
        }

        /// <summary>收集绑定、缺失引用、重复 ID、父根与类型问题，不修复数据。</summary>
        /// <param name="root">待诊断的配表根。</param>
        /// <returns>带原槽位的诊断列表。根为空或已销毁时也返回空列表，不能据此认定根有效。</returns>
        public static IReadOnlyList<DataAssetDiagnostic> Validate(ScriptableObjectConfigs root)
        {
            var errors = new List<DataAssetDiagnostic>();
            if (!root)
            {
                return errors;
            }

            Type type = null;
            try
            {
                type = root.GetDataType();
            }
            catch (InvalidOperationException error)
            {
                errors.Add(new DataAssetDiagnostic(-1, null, error.Message));
            }
            if (root.configs == null)
            {
                errors.Add(new DataAssetDiagnostic(-1, null, "缺少条目列表。"));
                return errors;
            }
            var ids = new Dictionary<int, int>();
            for (var row = 0; row < root.configs.Count; row++)
            {
                var item = root.configs[row];
                if (!item)
                {
                    errors.Add(new DataAssetDiagnostic(row, item, "缺少条目引用。"));
                    continue;
                }
                if (ids.TryGetValue(item.id, out var previous))
                {
                    errors.Add(new DataAssetDiagnostic(row, item, $"ID {item.id} 重复，首次出现在第 {previous + 1} 行。"));
                }
                else
                {
                    ids.Add(item.id, row);
                }

                if (item.parent != root)
                {
                    errors.Add(new DataAssetDiagnostic(row, item, "条目声明的所属配表与当前配表不同。此引用在这里只读。"));
                }

                if (type != null && !type.IsInstanceOfType(item))
                {
                    errors.Add(new DataAssetDiagnostic(row, item,
                        $"条目类型 {item.GetType().FullName} 与基类 {type.FullName} 不兼容。"));
                }
            }
            return errors;
        }

        /// <summary>仅对本根及自有条目调用 SaveAssetIfDirty，不触发全局保存。</summary>
        /// <param name="root">要保存的配表主资产，外部引用不单独保存。</param>
        /// <exception cref="ArgumentNullException">配表根为空或已销毁。</exception>
        /// <exception cref="InvalidOperationException">根未保存为 Assets 下的主资产。</exception>
        public static void Save(ScriptableObjectConfigs root)
        {
            RequireRoot(root);
            if (root.configs != null)
            {
                foreach (var item in root.configs)
                {
                    if (IsOwned(root, item))
                    {
                        AssetDatabase.SaveAssetIfDirty(item);
                    }
                }
            }

            AssetDatabase.SaveAssetIfDirty(root);
        }

        /// <summary>仅按路径前缀限定 Assets 范围，不检查文件系统或版本控制的可写状态。</summary>
        private static bool IsWritableAssetPath(string path) => !string.IsNullOrEmpty(path) && path.StartsWith("Assets/", StringComparison.Ordinal);

        internal static bool CanEditRoot(ScriptableObjectConfigs root) =>
            root && IsWritableAssetPath(AssetDatabase.GetAssetPath(root)) && AssetDatabase.IsMainAsset(root) &&
            CanWriteAsset(root);

        // 归属由路径与引用决定，不随检出状态改变。编辑条目还需配表与条目都可写。
        internal static bool CanEditEntry(ScriptableObjectConfigs root, ScriptableObjectData data) =>
            CanEditRoot(root) && IsOwned(root, data) && CanWriteAsset(data);

        private static bool CanWriteAsset(Object asset) =>
            (asset.hideFlags & HideFlags.NotEditable) == 0 && AssetDatabase.IsOpenForEdit(asset);

        /// <summary>要求目标为 Assets 下已保存的根主资产，并返回其路径。</summary>
        private static string RequireRoot(ScriptableObjectConfigs root)
        {
            if (!root)
            {
                throw new ArgumentNullException(nameof(root));
            }

            var path = AssetDatabase.GetAssetPath(root);
            if (!IsWritableAssetPath(path) || !AssetDatabase.IsMainAsset(root))
            {
                throw new InvalidOperationException("编辑前请先将配表保存为 Assets/ 下的主资产。");
            }

            return path;
        }

        /// <summary>要求根可编辑且候选类型是兼容绑定的具体非开放泛型类型。</summary>
        private static void RequireType(ScriptableObjectConfigs root, Type type)
        {
            RequireRoot(root);
            if (type == null || !root.GetDataType().IsAssignableFrom(type) || type.IsAbstract || type.ContainsGenericParameters)
            {
                throw new ArgumentException("请选择与条目基类兼容且可实例化的 C# 类型。", nameof(type));
            }
        }

        /// <summary>要求目标条目仍在当前根列表中，不将列表成员身份等同于资产所有权。</summary>
        private static void RequireMember(ScriptableObjectConfigs root, ScriptableObjectData data)
        {
            RequireRoot(root);
            if (!data || root.configs == null || !root.configs.Contains(data))
            {
                throw new ArgumentException("该条目不属于当前列表。", nameof(data));
            }
        }

        /// <summary>在列表成员校验后进一步要求根拥有条目，拒绝编辑或删除外部引用。</summary>
        private static void RequireOwned(ScriptableObjectConfigs root, ScriptableObjectData data)
        {
            RequireMember(root, data);
            if (!IsOwned(root, data))
            {
                throw new InvalidOperationException("目标资产不归当前配表所有。请使用「解除引用」。");
            }
        }

        /// <summary>拒绝物理删除还包含其他对象的条目文件，避免连带删除非目标对象。</summary>
        private static void RequireSingleObjectFile(ScriptableObjectData data)
        {
            if (AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(data)).Any(item => item && !ReferenceEquals(item, data)))
            {
                throw new InvalidOperationException("条目文件包含其他对象。请解除引用以保留该文件。");
            }
        }

        /// <summary>递归创建缺失的资产目录，创建失败时报告目标路径。</summary>
        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path))
            {
                return;
            }

            var parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            if (string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent, Path.GetFileName(path))))
            {
                throw new IOException("无法创建通用数据目录：" + path);
            }
        }
    }
}
