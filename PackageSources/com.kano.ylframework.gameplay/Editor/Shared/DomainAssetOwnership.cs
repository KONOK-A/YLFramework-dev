using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Common;

namespace YLFramework.Editor.Domain
{
    /// <summary>领域作者工具共用的资产身份边界，不把文件路径当作subasset身份。</summary>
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

        /// <summary>移除配表引用，仅销毁同文件子资产或删除指定目录下独占的主资产文件，然后保存配表。</summary>
        internal static void DeleteEntry<T>(ScriptableObject owner, IList<T> values, T data, string folder) where T : ScriptableObject
        {
            var ownerPath = OwnerPath(owner);
            var index = values.IndexOf(data);
            if (index < 0)
            {
                return;
            }

            var path = AssetDatabase.GetAssetPath(data);
            Undo.RecordObject(owner, "移除配置条目");
            values.RemoveAt(index);
            // 子资产销毁进入 Undo；独立文件走 DeleteAsset，不具备同等的撤销保证。
            if (AssetDatabase.IsSubAsset(data) && path == ownerPath)
            {
                Undo.DestroyObjectImmediate(data);
            }
            else if (OwnedFile(data, path, folder) && !AssetDatabase.DeleteAsset(path))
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
        private static bool OwnedFile(ScriptableObject data, string path, string folder) =>
            AssetDatabase.IsMainAsset(data) && path.StartsWith(folder.TrimEnd('/') + "/", StringComparison.Ordinal) &&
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

    /// <summary>共用类型判定，配置由 Unity 创建，运行脚本还需要公开无参构造器。</summary>
    internal static class DomainTypeRules
    {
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

        internal (string Guid, string FullName) Resolve(string guid, string fullName)
        {
            if (!string.IsNullOrEmpty(guid) && _names.TryGetValue(guid, out string currentName))
            {
                return (guid, currentName);
            }
            if (!string.IsNullOrEmpty(fullName) && _guids.TryGetValue(fullName, out string replacement) && replacement != null)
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
