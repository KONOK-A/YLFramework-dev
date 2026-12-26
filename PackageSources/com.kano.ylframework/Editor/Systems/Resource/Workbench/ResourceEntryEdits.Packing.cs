using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using PackingMode = UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema.BundlePackingMode;

namespace YLFramework.Editor.Resource
{
    internal static partial class ResourceEntryEdits
    {
        /// <summary>沿用发布键检查的有效成员。只估计显式条目形成的分包单位，不预测隐式依赖或物理文件。</summary>
        internal sealed class PackingPreview
        {
            private readonly AddressableAssetGroup _target;
            private readonly Dictionary<AddressableAssetGroup, (ResourceGroupPolicyEdits.Draft Policy,
                string BuildPath, string LoadPath, Hash128? FallbackHash)> _policies = new();
            private readonly HashSet<(bool After, AddressableAssetGroup Group, string Owner, string Guid, string Path)>
                _members = new();
            private readonly Dictionary<string, string[]> _labelOrders = new(StringComparer.Ordinal);
            private readonly List<string> _lines = new();
            private HashSet<string> _newBundleEntries;
            private string _unavailable;

            internal string Summary
            {
                get; private set;
            }

            internal IReadOnlyList<string> Lines => _lines;

            internal bool CreatesBundle(string guid) => _newBundleEntries?.Contains(guid) == true;

            internal PackingPreview(AddressableAssetGroup target, IReadOnlyList<Row> rows)
            {
                _target = target;
                foreach (var group in rows.Select(row => row.OldGroup).Where(group => group).Append(target).Distinct())
                {
                    ResourceGroupPolicyEdits.Draft policy = null;
                    (string Build, string Load) paths = default;
                    Hash128? fallbackHash = null;
                    try
                    {
                        policy = new ResourceGroupPolicyEdits.Draft(group);
                        paths = policy.PackingPaths();
                    }
                    catch (InvalidOperationException error)
                    {
                        _unavailable ??= "无法准确预计分包 · " + error.Message;
                        // 特殊组或路径解析失败时，仍需核对原生策略、Profile 变量和构建平台。
                        fallbackHash = FallbackHash(group);
                    }
                    _policies.Add(group, (policy, paths.Build, paths.Load, fallbackHash));
                    bool packsByLabel = policy != null
                        ? policy.Packing == PackingMode.PackTogetherByLabel
                        : group.Schemas?.Any(item => item && item is BundledAssetGroupSchema schema &&
                            schema.BundleMode == PackingMode.PackTogetherByLabel) == true;
                    if (packsByLabel)
                    {
                        foreach (var entry in group.entries)
                        {
                            if (entry != null && !string.IsNullOrEmpty(entry.guid))
                            {
                                _labelOrders[entry.guid] = entry.labels.ToArray();
                            }
                        }
                    }
                }
            }

            private static Hash128 FallbackHash(AddressableAssetGroup group)
            {
                var settings = ResourceGroupPolicyEdits.ReadGroupSettings(group);
                var hash = ResourceGroupPolicyEdits.GroupHash(group);
                if (settings)
                {
                    var settingsHash = ResourceGroupPolicyEdits.ConfigurationHash(settings);
                    hash.Append(ref settingsHash);
                }
                hash.Append((int)EditorUserBuildSettings.activeBuildTarget);
                return hash;
            }

            // 配置通知只检查涉及的分组。目录成员和发布键仍在正式确认前统一核对。
            internal bool PoliciesAreCurrent()
            {
                foreach (var (group, snapshot) in _policies)
                {
                    if (!group || snapshot.Policy?.IsCurrent() == false ||
                        (snapshot.FallbackHash.HasValue && snapshot.FallbackHash.Value != FallbackHash(group)))
                    {
                        return false;
                    }
                }
                return true;
            }

            internal void MarkCollection(AddressableAssetGroup group)
            {
                if (_policies.ContainsKey(group))
                {
                    _unavailable ??= "存在旧版条目集合，请在构建后核对实际分包。";
                }
            }

            internal void Include(EntryState entry, EntryState folder, bool after)
            {
                if (_policies.ContainsKey(entry.Group))
                {
                    _members.Add((after, entry.Group, folder?.Guid ?? entry.Guid, entry.Guid, entry.Path));
                    if (entry.HomeFolderGuid != null)
                    {
                        _unavailable ??= "存在跨分组文件夹成员，请在构建后核对实际分包。";
                    }
                }
            }

            internal bool Matches(PackingPreview other)
            {
                if (other == null || other._target != _target || other._unavailable != _unavailable ||
                    !_members.SetEquals(other._members) ||
                    _labelOrders.Count != other._labelOrders.Count || _policies.Count != other._policies.Count)
                {
                    return false;
                }
                foreach (var (group, previous) in _policies)
                {
                    if (!other._policies.TryGetValue(group, out var next) ||
                        (previous.Policy == null) != (next.Policy == null) || previous.Policy?.IsCurrent() == false ||
                        previous.FallbackHash != next.FallbackHash ||
                        previous.BuildPath != next.BuildPath || previous.LoadPath != next.LoadPath)
                    {
                        return false;
                    }
                }
                return _labelOrders.All(pair => other._labelOrders.TryGetValue(pair.Key, out var labels) &&
                    pair.Value.SequenceEqual(labels, StringComparer.Ordinal));
            }

            internal void Describe(Dictionary<string, EntryState> before, Dictionary<string, EntryState> after,
                IReadOnlyList<Row> rows, int skipped)
            {
                var policy = _policies[_target].Policy;
                if (policy != null && (!policy.InBuild ||
                    !ResourceAddressablesAuthoring.IsBundleSchemaEnabled(_target.GetSchema<BundledAssetGroupSchema>())))
                {
                    _unavailable = "目标组未参与构建或打包规则已禁用，预计不生成内容。";
                }
                if (policy?.Packing == PackingMode.PackTogetherByLabel &&
                    before.Values.Concat(after.Values).Any(entry => entry.Group == _target && entry.Labels.Length > 1))
                {
                    // SDK 按枚举顺序无分隔拼接。相同集合可能顺序不同，不同集合也可能拼成相同字符串。
                    _unavailable ??= "多标签的顺序与拼接可能影响分包，具体包数请在构建后核对。";
                }

                var original = new HashSet<(string Unit, bool Scene)>();
                var byOwner = new Dictionary<string, (bool Assets, bool Scenes)>(StringComparer.Ordinal);
                foreach (var member in _members)
                {
                    if (member.Group != _target || !(member.After ? after : before).TryGetValue(member.Owner, out var entry))
                    {
                        continue;
                    }
                    bool scene = member.Path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase);
                    if (member.After)
                    {
                        byOwner.TryGetValue(entry.Guid, out var types);
                        byOwner[entry.Guid] = (types.Assets || !scene, types.Scenes || scene);
                    }
                    else if (_unavailable == null)
                    {
                        original.Add((Unit(entry), scene));
                    }
                }

                var created = new HashSet<(string Unit, bool Scene)>();
                var merged = new HashSet<(string Unit, bool Scene)>();
                int moved = 0;
                foreach (var row in rows)
                {
                    if (!row.Changed)
                    {
                        _lines.Add(row.Path + "\n保持原条目");
                        continue;
                    }
                    var entry = row.After;
                    string move = "";
                    if (row.OldGroup && row.OldGroup != _target)
                    {
                        moved++;
                        move = "移出 " + ResourceAddressablesAuthoring.ReadGroupIdentity(row.OldGroup).Name + " · ";
                    }
                    string labels = policy?.Packing == PackingMode.PackTogetherByLabel
                        ? (entry.Labels.Length == 0 ? "无标签" : string.Join(" + ", entry.Labels)) + " · " : "";
                    var details = _unavailable;
                    if (details == null)
                    {
                        if (byOwner.TryGetValue(entry.Guid, out var types))
                        {
                            details = types.Assets ? DescribeUnit(entry, scene: false) : "";
                            if (types.Scenes)
                            {
                                details += (types.Assets ? "、" : "") + DescribeUnit(entry, scene: true);
                            }
                        }
                        else
                        {
                            details = entry.IsFolder ? "空文件夹或没有可打包成员" : "无法确认有效成员";
                        }
                    }
                    _lines.Add($"{entry.Path}\n{move}{labels}{details}");
                }
                var parts = new List<string>();
                if (_unavailable != null)
                {
                    parts.Add(_unavailable);
                }
                else
                {
                    if (created.Count > 0)
                    {
                        parts.Add($"预计新增 {created.Count} 份资源包");
                    }
                    if (merged.Count > 0)
                    {
                        parts.Add($"预计合入已有包 {merged.Count} 份");
                    }
                    if (parts.Count == 0)
                    {
                        parts.Add("预计不新增包");
                    }
                }
                if (moved != 0)
                {
                    parts.Add($"移出原组 {moved} 项");
                }
                if (skipped != 0)
                {
                    parts.Add($"跳过 {skipped} 项已登记条目");
                }
                Summary = string.Join(" · ", parts);

                string DescribeUnit(EntryState entry, bool scene)
                {
                    var key = (Unit(entry), scene);
                    bool exists = original.Contains(key);
                    (exists ? merged : created).Add(key);
                    if (!exists)
                    {
                        _newBundleEntries ??= new HashSet<string>(StringComparer.Ordinal);
                        _newBundleEntries.Add(entry.Guid);
                    }
                    return (scene ? "场景" : "普通资产") + (exists ? "合入已有包" : "进入新包");
                }

                string Unit(EntryState entry) => policy.Packing switch
                {
                    PackingMode.PackSeparately => entry.Guid,
                    PackingMode.PackTogetherByLabel => entry.Labels.FirstOrDefault() ?? "",
                    _ => ""
                };
            }
        }
    }
}
