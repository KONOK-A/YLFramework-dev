using System;
using System.Collections.Generic;
using System.IO;

namespace YLFramework.RedDots
{
    /// <summary>可序列化的已读快照，只保存命名空间及已确认的键和版本，不含来源绑定。</summary>
    /// <remarks>通过 <see cref="ReddotReadState.Export"/> 获取独立副本。修改快照不会自动更新运行状态。</remarks>
    [Serializable]
    public sealed class ReddotReadSnapshot
    {
        /// <summary>当前支持版本 1。缺失字段时默认值 0 不能通过校验。</summary>
        public int schemaVersion;
        /// <summary>账号或槽位的非空白标识，导入时须与目标状态命名空间逐字符一致。</summary>
        public string readNamespace;
        /// <summary>每个键至多一条记录。空数组表示清空确认集合，null 无效。</summary>
        public ReddotReadRecord[] records;

        /// <summary>完整检查快照，不访问 Unity、不导入状态，也不补齐缺失字段。</summary>
        /// <exception cref="InvalidDataException">版本不受支持、命名空间或记录无效、键重复，或同一键下有重复版本。</exception>
        public void Validate() => CopyRecords();

        internal Dictionary<string, HashSet<string>> CopyRecords()
        {
            if (schemaVersion != 1)
            {
                throw new InvalidDataException("Unsupported Reddot read snapshot schema: " + schemaVersion);
            }
            if (string.IsNullOrWhiteSpace(readNamespace) || records == null)
            {
                throw new InvalidDataException("Reddot read snapshot requires a namespace and records.");
            }
            var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var record in records)
            {
                if (record == null || string.IsNullOrWhiteSpace(record.key) || record.versions == null ||
                    record.versions.Length == 0 || result.ContainsKey(record.key))
                {
                    throw new InvalidDataException("Invalid or duplicate Reddot read record.");
                }
                var versions = new HashSet<string>(StringComparer.Ordinal);
                foreach (var version in record.versions)
                {
                    if (string.IsNullOrWhiteSpace(version) || !versions.Add(version))
                    {
                        throw new InvalidDataException("Invalid or duplicate Reddot read version.");
                    }
                }
                result.Add(record.key, versions);
            }
            return result;
        }
    }

    /// <summary>单个内容键的已读记录。各版本独立确认，无先后顺序。</summary>
    [Serializable]
    public sealed class ReddotReadRecord
    {
        /// <summary>非空白的内容键。区分大小写，保留首尾空白。</summary>
        public string key;
        /// <summary>至少包含一个非空白版本，同一记录中不得重复，也不按数值推断较早版本已读。</summary>
        public string[] versions;
    }
}
