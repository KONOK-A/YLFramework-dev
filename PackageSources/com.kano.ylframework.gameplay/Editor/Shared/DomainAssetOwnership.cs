using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using YLFramework.Buff;
using YLFramework.Editor.Common;
using YLFramework.Equipment;
using YLFramework.Mission;
using YLFramework.Skill;

namespace YLFramework.Editor.Domain
{
    /// <summary>在四域作者工具中区分配表自有条目和外部借用资产。同一文件内的子资产仍须分别校验归属。</summary>
    internal static class DomainAssetOwnership
    {
        /// <summary>控制器传入共享列表，独立校验使用新列表，避免清空正在遍历的配表。</summary>
        internal static List<T> FindConfigs<T>(List<T> results) where T : ScriptableObject
        {
            results.Clear();
            foreach (string guid in AssetDatabase.FindAssets($"t:{typeof(T).FullName}"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!string.IsNullOrEmpty(path))
                {
                    var root = AssetDatabase.LoadAssetAtPath<T>(path);
                    if (root)
                    {
                        results.Add(root);
                    }
                }
            }
            return results;
        }

        /// <summary>校验 Assets 相对目录的层级写法，并通过 AssetDatabase 逐层补建目录。</summary>
        internal static void EnsureFolder(string path)
        {
            if (!path.StartsWith("Assets/", StringComparison.Ordinal))
            {
                throw new ArgumentException("请选择 Assets 下的目录。", nameof(path));
            }

            var current = "Assets";
            foreach (var part in path.Substring(7).Split('/'))
            {
                if (part.Length == 0 || part == "." || part == "..")
                {
                    throw new ArgumentException("资产目录无效。", nameof(path));
                }

                var next = current + "/" + part;
                if (!AssetDatabase.IsValidFolder(next))
                {
                    if (File.Exists(next) || Directory.Exists(next) || File.Exists(next + ".meta") ||
                        string.IsNullOrEmpty(AssetDatabase.CreateFolder(current, part)) || !AssetDatabase.IsValidFolder(next))
                    {
                        throw new IOException("无法创建领域条目目录: " + next);
                    }
                }

                current = next;
            }
        }

        internal static void CreateAsset(ScriptableObject data, string folder, bool ping, bool select)
        {
            if (!data || EditorUtility.IsPersistent(data))
            {
                throw new InvalidOperationException("不能重复保存现有资产。");
            }

            if (folder != "Assets")
            {
                EnsureFolder(folder);
            }
            var path = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{data.GetType().Name}.asset");
            if (File.Exists(path) || File.Exists(path + ".meta") || Directory.Exists(path))
            {
                throw new IOException("目标已占用: " + path);
            }
            AssetDatabase.CreateAsset(data, path);
            if (select)
            {
                Selection.activeObject = data;
            }
            if (ping)
            {
                EditorGUIUtility.PingObject(data);
            }
        }

        internal static string CopyName(string source, HashSet<string> used, bool keepAvailable = false)
        {
            source ??= string.Empty;
            if (keepAvailable && used.Add(source))
            {
                return source;
            }

            int open = source.LastIndexOf('(');
            int suffix = 1;
            if (open >= 0 && source.EndsWith(")", StringComparison.Ordinal) &&
                int.TryParse(source.Substring(open + 1, source.Length - open - 2), out var number) && number >= 0)
            {
                source = source.Substring(0, open);
                suffix = number;
            }

            source = source.TrimEnd();
            string name;
            do
            {
                name = $"{source} ({suffix})";
                suffix = suffix == int.MaxValue ? 1 : suffix + 1;
            } while (!used.Add(name));
            return name;
        }

        // 先准备整批最终值，再创建文件。失败仅清理本次实际创建且仍可确认归属的条目。
        internal static int[] Append<T>(ScriptableObject root, List<T> entries, string folder, Type dataType,
            int firstId, int count, Func<int, T> create, Action<T, int> initialize, Action invalidate)
            where T : ScriptableObject
        {
            if (count == 0)
            {
                return Array.Empty<int>();
            }

            var ownerPath = OwnerPath(root);
            if (!DomainRootInspectorGUI.CanEdit(root) || string.IsNullOrEmpty(folder) ||
                !folder.EndsWith("/" + AssetDatabase.AssetPathToGUID(ownerPath), StringComparison.Ordinal))
            {
                throw new InvalidOperationException("当前领域配表不可写或目录无效。");
            }

            var ids = new int[count];
            var pending = new List<T>(count);
            var created = new List<(T Row, string Path)>();
            bool appended = false;
            try
            {
                for (var i = 0; i < count; i++)
                {
                    ids[i] = checked(firstId + i);
                    var row = create(i);
                    if (!row || EditorUtility.IsPersistent(row))
                    {
                        throw new InvalidOperationException("创建入口只接受未保存的独立配置对象。");
                    }
                    pending.Add(row);
                    if (!dataType.IsInstanceOfType(row))
                    {
                        throw new InvalidOperationException($"配置类型不符合当前配表绑定: {row.GetType()}");
                    }
                    row.name = ids[i].ToString();
                    initialize(row, ids[i]);
                }

                EnsureFolder(folder);
                foreach (var row in pending)
                {
                    string path = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{row.name}.asset");
                    if (File.Exists(path) || File.Exists(path + ".meta") || Directory.Exists(path))
                    {
                        throw new IOException("目标已占用: " + path);
                    }

                    AssetDatabase.CreateAsset(row, path);
                    if (AssetDatabase.GetAssetPath(row) != path || !AssetDatabase.IsMainAsset(row))
                    {
                        throw new IOException("无法创建领域条目: " + path);
                    }
                    created.Add((row, path));
                }

                Undo.IncrementCurrentGroup();
                foreach (var row in pending)
                {
                    Undo.RegisterCreatedObjectUndo(row, "创建领域条目");
                }
                Undo.RegisterCompleteObjectUndo(root, "添加领域条目");
                entries.AddRange(pending);
                appended = true;
                invalidate();
                EditorUtility.SetDirty(root);
                AssetDatabase.SaveAssetIfDirty(root);
                if (EditorUtility.IsDirty(root))
                {
                    throw new IOException("无法保存配表: " + ownerPath);
                }
                return ids;
            }
            catch (Exception failure)
            {
                if (appended)
                {
                    foreach (var row in pending)
                    {
                        entries.Remove(row);
                    }
                    invalidate();
                    EditorUtility.SetDirty(root);
                }

                var errors = new List<Exception> { failure };
                foreach (var (row, path) in created)
                {
                    if (!row || AssetDatabase.GetAssetPath(row) != path || !OwnedFile(row, path, folder) ||
                        !AssetDatabase.DeleteAsset(path))
                    {
                        errors.Add(new IOException("无法安全清理新条目: " + path));
                    }
                }
                if (errors.Count > 1)
                {
                    throw new AggregateException(errors);
                }
                throw;
            }
            finally
            {
                foreach (var row in pending)
                {
                    if (row && !EditorUtility.IsPersistent(row))
                    {
                        UnityEngine.Object.DestroyImmediate(row);
                    }
                }
                if (appended)
                {
                    Undo.IncrementCurrentGroup();
                }
            }
        }

        /// <summary>资产位置不能代替条目声明的父根。脚本绑定可以另行修复，不参与归属判断。</summary>
        internal static bool HasParent(ScriptableObject root, ScriptableObject data) =>
            root && data && (data switch
            {
                SkillConfigData skill => skill.parent == root,
                BuffConfigData buff => buff.parent == root,
                MissionConfigData mission => mission.parent == root,
                EquipmentConfigData equipment => equipment.parent == root,
                _ => false
            });

        /// <summary>移除配表引用，仅销毁本根同文件子资产或删除指定目录下独占的主资产文件，然后保存配表。</summary>
        internal static void DeleteEntry<T>(ScriptableObject owner, IList<T> values, T data, string folder) where T : ScriptableObject
        {
            var ownerPath = OwnerPath(owner);
            var index = values.IndexOf(data);
            if (index < 0)
            {
                return;
            }

            var path = AssetDatabase.GetAssetPath(data);
            var hasParent = HasParent(owner, data);
            Undo.RecordObject(owner, "移除配置条目");
            values.RemoveAt(index);
            // 子资产销毁进入 Undo；独立文件走 DeleteAsset，不具备同等的撤销保证。
            if (hasParent && AssetDatabase.IsSubAsset(data) && path == ownerPath)
            {
                Undo.DestroyObjectImmediate(data);
            }
            else if (hasParent && OwnedFile(data, path, folder) && !AssetDatabase.DeleteAsset(path))
            {
                values.Insert(index, data);
                throw new InvalidOperationException("不能删除领域条目资产: " + path);
            }
            // 外部借用对象只解引用，绝不删除它的文件或同文件中的其他对象。
            EditorUtility.SetDirty(owner);
            AssetDatabase.SaveAssetIfDirty(owner);
        }

        /// <summary>修改并保存同文件子资产名称，或重命名专属目录内的独占主资产；外部借用对象保持原样。</summary>
        internal static void RenameEntry(ScriptableObject owner, ScriptableObject data, string name, string folder)
        {
            var ownerPath = OwnerPath(owner);
            var path = AssetDatabase.GetAssetPath(data);
            if (AssetDatabase.IsSubAsset(data) && path == ownerPath)
            {
                Undo.RecordObject(data, "重命名配置条目");
                data.name = name;
                EditorUtility.SetDirty(data);
                AssetDatabase.SaveAssetIfDirty(data);
            }
            else if (OwnedFile(data, path, folder))
            {
                // 文件重命名直接交给 AssetDatabase，不沿用上方子资产的 Undo 记录。
                var error = AssetDatabase.RenameAsset(path, AssetNameTools.GetName(name, folder));
                if (!string.IsNullOrEmpty(error))
                {
                    throw new InvalidOperationException(error);
                }
            }
        }

        /// <summary>显式刷新只修改可写的配表子资产或本配表目录内的独占条目。</summary>
        internal static bool CanRefresh(ScriptableObject owner, ScriptableObject data, string folder)
        {
            string path = AssetDatabase.GetAssetPath(data);
            if (!AssetDatabase.IsMainAsset(owner) || !AssetDatabase.GetAssetPath(owner).StartsWith("Assets/", StringComparison.Ordinal) ||
                (data.hideFlags & HideFlags.NotEditable) != 0 || !AssetDatabase.IsOpenForEdit(data))
            {
                return false;
            }

            return AssetDatabase.IsSubAsset(data) && path == AssetDatabase.GetAssetPath(owner) ||
                !string.IsNullOrEmpty(folder) && OwnedFile(data, path, folder);
        }

        /// <summary>只认指定目录下且文件内仅有自身的主资产，避免按路径误删其他子资产。</summary>
        internal static bool OwnedFile(ScriptableObject data, string path, string folder) =>
            AssetDatabase.IsMainAsset(data) && !string.IsNullOrEmpty(folder) &&
            Path.GetDirectoryName(path)?.Replace('\\', '/') == folder.TrimEnd('/') &&
            AssetDatabase.LoadAllAssetsAtPath(path).Length == 1;

        /// <summary>确认配表是 Assets 内已保存的主资产，并返回供子资产归属比较使用的路径。</summary>
        private static string OwnerPath(ScriptableObject owner)
        {
            if (!owner || !AssetDatabase.IsMainAsset(owner))
            {
                throw new InvalidOperationException("领域配表必须是已保存的主资产。");
            }

            var path = AssetDatabase.GetAssetPath(owner);
            if (!path.StartsWith("Assets/", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("只允许修改Assets内的领域配表。");
            }

            return path;
        }
    }

    /// <summary>删除前只记录配表直接持有的独占条目，收到 Unity 的删除确认后再清理。</summary>
    internal sealed class DomainRootDeletion : AssetPostprocessor
    {
        private static readonly Dictionary<string, Action> _pending = new(StringComparer.Ordinal);

        internal static AssetDeleteResult Track<TRoot, TRow>(string path, Func<TRoot, List<TRow>> rows,
            Func<TRow, TRoot> parent, Func<TRoot, string> getFolder)
            where TRoot : ScriptableObject where TRow : ScriptableObject
        {
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) ||
                !typeof(TRoot).IsAssignableFrom(AssetDatabase.GetMainAssetTypeAtPath(path)))
            {
                return AssetDeleteResult.DidNotDelete;
            }

            _pending.Remove(path);
            string guid = ExistingGuid(path);
            if (string.IsNullOrEmpty(guid) || !(AssetDatabase.LoadMainAssetAtPath(path) is TRoot root))
            {
                return AssetDeleteResult.DidNotDelete;
            }

            string folder = getFolder(root);
            string folderGuid = ExistingGuid(folder);
            if (string.IsNullOrEmpty(folderGuid) || !folder.EndsWith("/" + guid, StringComparison.Ordinal) ||
                !AssetDatabase.IsValidFolder(folder))
            {
                return AssetDeleteResult.DidNotDelete;
            }

            var candidates = new List<(TRow Row, string Path, string Guid)>();
            foreach (var row in rows(root))
            {
                if (!row || parent(row) != root)
                {
                    continue;
                }

                string entry = AssetDatabase.GetAssetPath(row);
                if (Path.GetDirectoryName(entry)?.Replace('\\', '/') == folder &&
                    DomainAssetOwnership.OwnedFile(row, entry, folder))
                {
                    candidates.Add((row, entry, ExistingGuid(entry)));
                }
            }

            // 其他处理器可以否决删除，未确认的请求不能在稍后同路径的导入中生效。
            if (_pending.Count == 0)
            {
                EditorApplication.delayCall -= _pending.Clear;
                EditorApplication.delayCall += _pending.Clear;
            }

            _pending[path] = () =>
            {
                // Unity 报告的是路径。确认原根未移到别处、同名文件和目录未被替换后，才可处理旧条目。
                if (File.Exists(path) || !string.IsNullOrEmpty(ExistingGuid(path)) ||
                    !string.IsNullOrEmpty(ExistingGuid(AssetDatabase.GUIDToAssetPath(guid))) ||
                    ExistingGuid(folder) != folderGuid)
                {
                    return;
                }

                if (candidates.Count != 0)
                {
                    var otherRows = Resources.FindObjectsOfTypeAll<TRoot>()
                        .Where(other => other && other != root).SelectMany(rows);
                    DeleteUnreferenced(candidates, folder, parent, new HashSet<TRow>(otherRows));
                }

                if (ExistingGuid(folder) == folderGuid && Directory.Exists(folder) &&
                    (Directory.EnumerateFileSystemEntries(folder).Any() || !AssetDatabase.DeleteAsset(folder)))
                {
                    Debug.LogWarning("配表已删除，请核对保留的条目目录 " + folder);
                }
            };
            return AssetDeleteResult.DidNotDelete;
        }

        private static void DeleteUnreferenced<TRoot, TRow>(List<(TRow Row, string Path, string Guid)> candidates,
            string folder, Func<TRow, TRoot> parent, HashSet<TRow> borrowed)
            where TRoot : ScriptableObject where TRow : ScriptableObject
        {
            // 磁盘依赖不包含场景和 Prefab 编辑中的借用。根删除后再收集，避免沿条目的原父根保留整表。
            var roots = new List<GameObject>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded && (scene.isDirty || string.IsNullOrEmpty(scene.path)))
                {
                    roots.AddRange(scene.GetRootGameObjects());
                }
            }
            var prefab = PrefabStageUtility.GetCurrentPrefabStage()?.prefabContentsRoot;
            if (prefab && !roots.Contains(prefab))
            {
                roots.Add(prefab);
            }
            if (roots.Count != 0)
            {
                borrowed.UnionWith(EditorUtility.CollectDependencies(roots.ToArray()).OfType<TRow>());
            }

            var sources = AssetDatabase.GetAllAssetPaths()
                .Where(path => path.StartsWith("Assets/", StringComparison.Ordinal)).ToArray();
            var references = new HashSet<string>(AssetDatabase.GetDependencies(sources, false), StringComparer.Ordinal);
            foreach (var (row, path, guid) in candidates)
            {
                if (!row || parent(row) || string.IsNullOrEmpty(guid) || ExistingGuid(path) != guid ||
                    AssetDatabase.GetAssetPath(row) != path || references.Contains(path) || borrowed.Contains(row) ||
                    !DomainAssetOwnership.OwnedFile(row, path, folder))
                {
                    continue;
                }

                if (!AssetDatabase.DeleteAsset(path))
                {
                    Debug.LogWarning("配表条目未能删除，已保留 " + path);
                }
            }
        }

        private static string ExistingGuid(string path) =>
            string.IsNullOrEmpty(path) ? string.Empty : AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);

        private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets,
            string[] movedAssets, string[] movedFromAssetPaths)
        {
            foreach (string path in deletedAssets)
            {
                if (_pending.Remove(path, out var cleanup))
                {
                    cleanup();
                }
            }
        }
    }

    /// <summary>共用类型判定，配置由 Unity 创建，运行脚本还需要公开无参构造器。</summary>
    internal static class DomainTypeRules
    {
        internal static Type DataType<T>(string guid) where T : ScriptableObject
        {
            if (string.IsNullOrEmpty(guid))
            {
                return typeof(T);
            }

            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(guid));
            var type = script ? script.GetClass() : null;
            if (!IsConcrete(typeof(T), type))
            {
                throw new InvalidOperationException($"领域配表数据类型绑定失效: {typeof(T).Name}, GUID={guid}");
            }
            return type;
        }

        internal static bool IsConcrete(Type type) => !type.IsAbstract && !type.ContainsGenericParameters;

        internal static bool IsConcrete(Type baseType, Type type) =>
            type != null && baseType.IsAssignableFrom(type) && IsConcrete(type);

        // 运行脚本允许可实例化的基类。公开的派生类型枚举仍只列出子类。
        internal static bool CanBind(Type baseType, Type type) =>
            IsConcrete(baseType, type) && type.GetConstructor(Type.EmptyTypes) != null;
    }

    /// <summary>项目脚本候选共用一次扫描，绑定修复按运行基类隔离索引。</summary>
    internal sealed class DomainScriptIndex
    {
        private static List<(string Guid, Type Type)> _scripts;
        private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _guids = new(StringComparer.Ordinal);

        static DomainScriptIndex()
        {
            EditorApplication.projectChanged += () => _scripts = null;
        }

        internal static IEnumerable<(string Guid, Type Type)> Scripts => _scripts ??= Scan();

        private static List<(string Guid, Type Type)> Scan()
        {
            var entries = new List<(string Guid, Type Type)>();
            foreach (var guid in AssetDatabase.FindAssets("t:Script"))
            {
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(guid));
                var type = script ? script.GetClass() : null;
                if (!string.IsNullOrEmpty(type?.FullName))
                {
                    entries.Add((guid, type));
                }
            }
            return entries;
        }

        internal static DomainScriptIndex Rescan(Type baseType)
        {
            _scripts = null;
            return new DomainScriptIndex(baseType, Scripts);
        }

        internal DomainScriptIndex(Type baseType, IEnumerable<(string Guid, Type Type)> scripts)
        {
            foreach (var (guid, type) in scripts)
            {
                if (!DomainTypeRules.CanBind(baseType, type))
                {
                    continue;
                }

                string name = type.FullName;
                _names[guid] = name;
                // 不同程序集或脚本可能声明同名类型；反向查找不能依赖扫描顺序。
                if (_guids.TryGetValue(name, out var previous) && previous != guid)
                {
                    _guids[name] = null;
                }
                else
                {
                    _guids[name] = guid;
                }
            }
        }

        // 显式选择以新类名为准。没有唯一 MonoScript 时保留运行类型，移除失效的旧定位。
        internal string GuidForClass(string fullName) =>
            !string.IsNullOrEmpty(fullName) && _guids.TryGetValue(fullName, out var guid) ? guid ?? "" : "";

        // 维护刷新优先沿用原 GUID，以支持文件移动和类重命名。
        internal (string Guid, string FullName) Resolve(string guid, string fullName)
        {
            if (!string.IsNullOrEmpty(guid) && _names.TryGetValue(guid, out string currentName))
            {
                return (guid, currentName);
            }
            string replacement = GuidForClass(fullName);
            if (replacement.Length != 0)
            {
                return (replacement, fullName);
            }
            return default;
        }

        internal void Repair(ScriptableObject root, ScriptableObject data, string folder,
            ref string guid, ref string fullName)
        {
            var binding = Resolve(guid, fullName);
            if (binding.Guid == null || (guid == binding.Guid && fullName == binding.FullName) ||
                !DomainAssetOwnership.CanRefresh(root, data, folder))
            {
                return;
            }

            Undo.RecordObject(data, "刷新运行脚本绑定");
            guid = binding.Guid;
            fullName = binding.FullName;
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssetIfDirty(data);
        }

        internal static List<MonoScript> DerivedScripts(Type baseType) => Scripts
            .Where(item => item.Type.IsSubclassOf(baseType))
            .Select(item => AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(item.Guid)))
            .Where(script => script && script.GetClass() != null)
            .ToList();

        internal static List<Type> DerivedTypes(Type baseType) => Scripts
            .Where(item => item.Type.IsSubclassOf(baseType))
            .Select(item => item.Type).ToList();

        internal static List<Type> FillTypes(Type parent, List<Type> types)
        {
            types.Clear();
            types.AddRange(Scripts.Select(item => item.Type)
                .Where(type => type == parent || type.IsSubclassOf(parent)).Distinct());
            return types;
        }
    }
}
