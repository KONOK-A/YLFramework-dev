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
        /// <returns>当前可加载的根资产。需要跨调用保留结果时请复制列表。</returns>
        public static List<SkillsConfig> GetAllConfigs() =>
            DomainAssetOwnership.FindConfigs(_allConfigs);

        /// <summary>在配表起始 ID 和已有最大 ID 后分配，超出整数范围时拒绝创建。</summary>
        /// <param name="config">提供起始 ID 和已有技能列表的配表。</param>
        /// <returns>表内有效 ID 与起始 ID 的最大值加一，不检查其他配表。</returns>
        /// <exception cref="OverflowException">最大值已达到 int 上限。</exception>
        public static int GenerateId(SkillsConfig config) =>
            checked(config.skills.Where(row => row).Select(row => row.id).Append(config.startId).Max() + 1);

        /// <summary>以绑定允许的数据类型创建空白条目。</summary>
        /// <param name="type">配表绑定的数据类型或其具体子类。</param>
        /// <param name="skillsConfig">要追加并保存的目标配表。</param>
        /// <returns>新条目的 ID。配表为空时返回 -1。</returns>
        /// <exception cref="InvalidOperationException">数据类型不符合绑定、配表不可写或输入不是独立的新对象。</exception>
        /// <exception cref="OverflowException">已无可分配的更大 ID。</exception>
        /// <exception cref="System.IO.IOException">目录、条目创建或配表保存失败。</exception>
        /// <exception cref="AggregateException">创建失败且部分新文件无法安全清理。</exception>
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

            return Append(root, 1, _ => (SkillConfigData)ScriptableObject.CreateInstance(type),
                copy: false, script: script)[0];
        }

        /// <summary>接收尚未保存的独立定义，写入本根的目录并保存。禁止借用已持久化的条目。</summary>
        /// <param name="skillConfigData">未保存的新对象。会重写 ID、所属根和技能名，失败清理可能销毁该对象。</param>
        /// <param name="skillsConfig">接收条目的可写配表。</param>
        /// <returns>保存的技能 ID。配表为空时返回 -1。</returns>
        /// <exception cref="InvalidOperationException">数据类型不符合绑定、配表不可写或输入不是独立的新对象。</exception>
        /// <exception cref="OverflowException">已无可分配的更大 ID。</exception>
        /// <exception cref="System.IO.IOException">目录、条目创建或配表保存失败。</exception>
        /// <exception cref="AggregateException">创建失败且部分新文件无法安全清理。</exception>
        public static int CreateSkillConfigData(SkillConfigData skillConfigData, SkillsConfig skillsConfig) =>
            skillsConfig ? Append(skillsConfig, 1, _ => skillConfigData, copy: false, script: default)[0] : -1;

        internal static int[] Copy(SkillsConfig root, IReadOnlyList<SkillConfigData> sources) =>
            Append(root, sources.Count, i => UnityEngine.Object.Instantiate(sources[i]), copy: true, script: default);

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
        /// <param name="skillsConfig">提供资产 GUID 的技能配表。</param>
        /// <returns>根专属的条目目录。解析不到 GUID 时返回空字符串。</returns>
        public static string GetSkillConfigDataPath(SkillsConfig skillsConfig)
        {
            string assetPath = AssetDatabase.GetAssetPath(skillsConfig);
            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            return GetSkillConfigDataPath(guid);
        }

        /// <summary>按配表 GUID 生成条目目录；GUID 为空时返回空字符串。</summary>
        /// <param name="guid">技能配表根的资产 GUID。</param>
        /// <returns>项目相对目录。只计算路径，不创建目录。</returns>
        public static string GetSkillConfigDataPath(string guid)
        {
            if (string.IsNullOrEmpty(guid))
            {
                return string.Empty;
            }

            return string.Format(SkillConfigDataPath, guid);
        }

        /// <summary>为技能副本生成未占用的显示名称。</summary>
        /// <param name="skillName">源技能名。已有数字后缀可作为起始编号。</param>
        /// <param name="skillsConfig">用于排除已占名称的目标配表。</param>
        /// <returns>带括号编号的新名称。此调用不占用名称。</returns>
        public static string GetCopyName(string skillName, SkillsConfig skillsConfig) =>
            DomainAssetOwnership.CopyName(skillName,
                skillsConfig.skills.Where(row => row).Select(row => row.skillName).ToHashSet());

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
