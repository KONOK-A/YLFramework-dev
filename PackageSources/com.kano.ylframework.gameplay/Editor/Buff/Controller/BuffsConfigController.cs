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
        /// <returns>当前可加载的根资产。需要跨调用保留结果时请复制列表。</returns>
        public static List<BuffsConfig> GetAllConfigs() =>
            DomainAssetOwnership.FindConfigs(_allConfigs);

        /// <summary>在配表起始 ID 和已有最大 ID 后分配，超出整数范围时拒绝创建。</summary>
        /// <param name="config">提供起始 ID 和已有 Buff 条目的配表。</param>
        /// <returns>当前表内有效 ID 和起始值中的最大值加一，不检查其他配表。</returns>
        /// <exception cref="OverflowException">已达到 int 上限。</exception>
        public static int GenerateId(BuffsConfig config) =>
            checked(config.buffs.Where(row => row).Select(row => row.id).Append(config.startId).Max() + 1);

        /// <summary>以绑定允许的数据类型创建空白条目。</summary>
        /// <param name="type">配表允许创建的具体 Buff 数据类型。</param>
        /// <param name="buffsConfig">要写入并保存的配表。</param>
        /// <returns>创建的 Buff ID。配表为空时返回 -1。</returns>
        /// <exception cref="InvalidOperationException">数据类型不符合绑定、配表不可写或输入不是独立的新对象。</exception>
        /// <exception cref="OverflowException">已无可分配的更大 ID。</exception>
        /// <exception cref="System.IO.IOException">目录、条目创建或配表保存失败。</exception>
        /// <exception cref="AggregateException">创建失败且部分新文件无法安全清理。</exception>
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

            return Append(root, 1, _ => (BuffConfigData)ScriptableObject.CreateInstance(type),
                copy: false, script: script)[0];
        }

        /// <summary>接收尚未保存的独立定义，写入本根的目录并保存。禁止借用已持久化的条目。</summary>
        /// <param name="buff">未持久化的独立对象。会重写 ID、名称和父根，失败清理可能销毁它。</param>
        /// <param name="buffsConfig">接收该定义的可写配表。</param>
        /// <returns>保存的 Buff ID。配表为空时返回 -1。</returns>
        /// <exception cref="InvalidOperationException">数据类型不符合绑定、配表不可写或输入不是独立的新对象。</exception>
        /// <exception cref="OverflowException">已无可分配的更大 ID。</exception>
        /// <exception cref="System.IO.IOException">目录、条目创建或配表保存失败。</exception>
        /// <exception cref="AggregateException">创建失败且部分新文件无法安全清理。</exception>
        public static int CreateBuffConfigData(BuffConfigData buff, BuffsConfig buffsConfig) =>
            buffsConfig ? Append(buffsConfig, 1, _ => buff, copy: false, script: default)[0] : -1;

        internal static int[] Copy(BuffsConfig root, IReadOnlyList<BuffConfigData> sources) =>
            Append(root, sources.Count, i => UnityEngine.Object.Instantiate(sources[i]), copy: true, script: default);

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
        /// <param name="buffsConfig">用于解析根资产 GUID 的配表。</param>
        /// <returns>该根的独立条目目录，无法取得 GUID 时为空字符串。</returns>
        public static string GetBuffConfigDataPath(BuffsConfig buffsConfig)
        {
            string assetPath = AssetDatabase.GetAssetPath(buffsConfig);
            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            return GetBuffConfigDataPath(guid);
        }

        /// <summary>按配表 GUID 组成条目目录；GUID 为空时返回空字符串。</summary>
        /// <param name="guid">Buff 配表根的资产 GUID。</param>
        /// <returns>项目相对目录。只计算路径，不创建目录。</returns>
        public static string GetBuffConfigDataPath(string guid)
        {
            if (string.IsNullOrEmpty(guid))
            {
                return string.Empty;
            }

            return string.Format(BuffConfigDataPath, guid);
        }

        /// <summary>在指定目录创建并选中独立资产，使用类型名生成不重复的文件名。</summary>
        /// <param name="scriptableObject">尚未持久化的对象。</param>
        /// <param name="path">Assets 或其下的目录，缺失的层级会尝试创建。</param>
        /// <param name="ping">默认在 Project 中高亮新资产，关闭高亮仍会选中它。</param>
        /// <exception cref="InvalidOperationException">对象无效或已经持久化。</exception>
        /// <exception cref="ArgumentException">目录不在 Assets 下或包含非法层级。</exception>
        /// <exception cref="System.IO.IOException">目录无法创建或目标已被占用。</exception>
        public static void CreateAsset(ScriptableObject scriptableObject, string path, bool ping = true) =>
            DomainAssetOwnership.CreateAsset(scriptableObject, path, ping, select: true);
    }
}
