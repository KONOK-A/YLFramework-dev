using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Domain;
using YLFramework.Skill;

namespace YLFramework.Editor.Skill
{

    /// <summary>检索技能源配表，维护条目创建、ID 分配、受管路径和副本名称。</summary>
    public class SkillsConfigController
    {

        private const string SkillConfigDataPath = "Assets/YLFrameworkData/Skill/Skills/{0}";

        private static readonly List<SkillsConfig> _allConfigs = new();

        /// <summary>扫描配表并返回下次调用时会清空重填的共享列表。</summary>
        public static List<SkillsConfig> GetAllConfigs() =>
            DomainAssetOwnership.FindConfigs(_allConfigs);

        /// <summary>在配表起始 ID 和已有最大 ID 后分配，超出整数范围时拒绝创建。</summary>
        public static int GenerateId(SkillsConfig config) =>
            checked(config.skills.Where(row => row).Select(row => row.id).Append(config.startId).Max() + 1);

        /// <summary>以绑定允许的数据类型创建空白条目。</summary>
        public static int CreateSkillConfigData(Type type, SkillsConfig skillsConfig) =>
            Create(type, skillsConfig, default);

        internal static int Create(Type type, SkillsConfig root, (string Guid, string FullName) script)
        {
            if (!root)
            {
                return -1;
            }
            if (!DomainTypeRules.IsConcrete(root.GetDataType(), type))
            {
                throw new InvalidOperationException($"配表不允许创建该类型: {type}");
            }

            return Append(root, 1, _ => (SkillConfigData)ScriptableObject.CreateInstance(type), false, script)[0];
        }

        /// <summary>接收尚未保存的独立定义，写入本根的目录并保存。禁止借用已持久化的条目。</summary>
        public static int CreateSkillConfigData(SkillConfigData skillConfigData, SkillsConfig skillsConfig) =>
            skillsConfig ? Append(skillsConfig, 1, _ => skillConfigData, false, default)[0] : -1;

        internal static int[] Copy(SkillsConfig root, IReadOnlyList<SkillConfigData> sources) =>
            Append(root, sources.Count, i => UnityEngine.Object.Instantiate(sources[i]), true, default);

        private static int[] Append(SkillsConfig root, int count, Func<int, SkillConfigData> create, bool copy,
            (string Guid, string FullName) script)
        {
            var names = copy ? root.skills.Where(row => row).Select(row => row.skillName).ToHashSet() : null;
            return DomainAssetOwnership.Append(root, root.skills, GetSkillConfigDataPath(root),
                root.GetDataType(), GenerateId(root), count, create, Initialize, root.ClearCache);

            void Initialize(SkillConfigData data, int id)
            {
                data.id = id;
                data.parent = root;
                data.skillName = copy ? DomainAssetOwnership.CopyName(data.skillName, names) : $"技能:{id}";
                if (!string.IsNullOrEmpty(script.Guid))
                {
                    data.skillClassFullName = script.FullName;
                    data.skillClassGuid = script.Guid;
                }
            }
        }

        /// <summary>按配表资产 GUID 取得独立条目目录。</summary>
        public static string GetSkillConfigDataPath(SkillsConfig skillsConfig)
        {
            string assetPath = AssetDatabase.GetAssetPath(skillsConfig);
            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            return GetSkillConfigDataPath(guid);
        }

        /// <summary>按配表 GUID 生成条目目录；GUID 为空时返回空字符串。</summary>
        public static string GetSkillConfigDataPath(string guid)
        {
            if (string.IsNullOrEmpty(guid))
            {
                return string.Empty;
            }

            return string.Format(SkillConfigDataPath, guid);
        }

        /// <summary>为技能副本生成未占用的显示名称。</summary>
        public static string GetCopyName(string skillName, SkillsConfig skillsConfig) =>
            DomainAssetOwnership.CopyName(skillName, skillsConfig.skills.Where(row => row).Select(row => row.skillName).ToHashSet());

        /// <summary>在指定目录创建独立资产，可定位新建对象。</summary>
        public static void CreateAsset(ScriptableObject scriptableObject, string path, bool ping = true) =>
            DomainAssetOwnership.CreateAsset(scriptableObject, path, ping, true);
    }
}
