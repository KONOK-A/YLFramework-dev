using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Domain;
using YLFramework.Buff;

namespace YLFramework.Editor.Buff
{
    /// <summary>提供 Buff 配表与定义资产的查找、ID 分配和创建操作，不创建运行 Buff。</summary>
    public class BuffsConfigController
    {
        private const string BuffConfigDataPath = "Assets/YLFrameworkData/Buff/Buffs/{0}";

        private static readonly List<BuffsConfig> _allConfigs = new();

        /// <summary>扫描配表并返回下次调用时会清空重填的共享列表。</summary>
        public static List<BuffsConfig> GetAllConfigs() =>
            DomainAssetOwnership.FindConfigs(_allConfigs);

        /// <summary>在配表起始 ID 和已有最大 ID 后分配，超出整数范围时拒绝创建。</summary>
        public static int GenerateId(BuffsConfig config) =>
            checked(config.buffs.Where(row => row).Select(row => row.id).Append(config.startId).Max() + 1);

        /// <summary>以绑定允许的数据类型创建空白条目。</summary>
        public static int CreateBuffConfigData(Type type, BuffsConfig buffsConfig) =>
            Create(type, buffsConfig, default);

        internal static int Create(Type type, BuffsConfig root, (string Guid, string FullName) script)
        {
            if (!root)
            {
                return -1;
            }
            if (!DomainTypeRules.IsConcrete(root.GetDataType(), type))
            {
                throw new InvalidOperationException($"配表不允许创建该类型: {type}");
            }

            return Append(root, 1, _ => (BuffConfigData)ScriptableObject.CreateInstance(type), false, script)[0];
        }

        /// <summary>接收尚未保存的独立定义，写入本根的目录并保存。禁止借用已持久化的条目。</summary>
        public static int CreateBuffConfigData(BuffConfigData buff, BuffsConfig buffsConfig) =>
            buffsConfig ? Append(buffsConfig, 1, _ => buff, false, default)[0] : -1;

        internal static int[] Copy(BuffsConfig root, IReadOnlyList<BuffConfigData> sources) =>
            Append(root, sources.Count, i => UnityEngine.Object.Instantiate(sources[i]), true, default);

        private static int[] Append(BuffsConfig root, int count, Func<int, BuffConfigData> create, bool copy,
            (string Guid, string FullName) script)
        {
            var names = copy ? root.buffs.Where(row => row).Select(row => row.buffName).ToHashSet() : null;
            return DomainAssetOwnership.Append(root, root.buffs, GetBuffConfigDataPath(root),
                root.GetDataType(), GenerateId(root), count, create, Initialize, root.ClearCache);

            void Initialize(BuffConfigData data, int id)
            {
                data.id = id;
                data.parent = root;
                var source = string.IsNullOrWhiteSpace(data.buffName) ? "（未命名 Buff）" : data.buffName;
                data.buffName = copy ? DomainAssetOwnership.CopyName(source, names) : $"Buff:{id}";
                if (!string.IsNullOrEmpty(script.Guid))
                {
                    data.buffClassFullName = script.FullName;
                    data.buffClassGuid = script.Guid;
                }
            }
        }

        /// <summary>按配表资产 GUID 取得独立条目目录。</summary>
        public static string GetBuffConfigDataPath(BuffsConfig buffsConfig)
        {
            string assetPath = AssetDatabase.GetAssetPath(buffsConfig);
            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            return GetBuffConfigDataPath(guid);
        }

        /// <summary>按配表 GUID 组成条目目录；GUID 为空时返回空字符串。</summary>
        public static string GetBuffConfigDataPath(string guid)
        {
            if (string.IsNullOrEmpty(guid))
            {
                return string.Empty;
            }

            return string.Format(BuffConfigDataPath, guid);
        }

        /// <summary>在指定目录创建独立资产，可定位新建对象。</summary>
        public static void CreateAsset(ScriptableObject scriptableObject, string path, bool ping = true) =>
            DomainAssetOwnership.CreateAsset(scriptableObject, path, ping, true);
    }
}
