using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Domain;
using YLFramework.Mission;

namespace YLFramework.Editor.Mission
{
    /// <summary>窗口与公开参数树共用的配表操作。运行值从登记的副本读取，不写入源参数。</summary>
    internal sealed class MissionParameters
    {
        private readonly MissionsConfig _missionsConfig;
        private readonly List<MissionParameter> _runtimeParameters = new();
        private readonly Dictionary<string, MissionParameter> _runtimeByName = new(StringComparer.Ordinal);

        internal MissionParameters(MissionsConfig config) => _missionsConfig = config;

        // 条件只保存名称。即使搜索隐藏了另一条同名项，也无法确定唯一绑定。
        internal static MissionParameter Resolve(MissionsConfig config, string name)
        {
            if (!config || string.IsNullOrWhiteSpace(name))
            {
                return null;
            }
            var match = FindDefinition(config, name);
            return match != null && Enum.IsDefined(typeof(MissionParamType), match.type) ? match : null;
        }

        // 修正存量定义时允许原名称或类型无效。只有条件绑定才要求两者都合法。
        internal static MissionParameter FindDefinition(MissionsConfig config, string name)
        {
            MissionParameter match = null;
            foreach (var item in config.parameters)
            {
                if (item == null || item.name != name)
                {
                    continue;
                }
                if (match != null)
                {
                    return null;
                }
                match = item;
            }
            return match;
        }

        internal static IEnumerable<(MissionConfigData Mission, MissionCondition Condition, int Index)> FindReferences(
            MissionsConfig table, string name)
        {
            return FindReferences(table, candidate => candidate == name);
        }

        internal static IEnumerable<(MissionConfigData Mission, MissionCondition Condition, int Index)> FindReferences(
            MissionsConfig table, Func<string, bool> matches)
        {
            foreach (var mission in table.missions.Where(mission => mission).Distinct())
            {
                for (int i = 0; i < mission.conditions.Count; i++)
                {
                    var condition = mission.conditions[i];
                    if (!string.IsNullOrWhiteSpace(condition?.paramName) && matches(condition.paramName))
                    {
                        yield return (mission, condition, i);
                    }
                }
            }
        }

        // 两个修改入口共用相同的确认范围，确认期间若换了对象、改了名称或影响范围则丢弃请求。
        internal sealed class ParameterChange
        {
            private readonly MissionsConfig _table;
            private readonly MissionParameter _parameter;
            private readonly int _slot;
            private readonly string _name;
            private readonly string _referenceName;
            private readonly MissionParamType _previous;
            private readonly (MissionConfigData Mission, MissionCondition Condition,
                string Name, CompareType Comparison, float Target)[] _references;

            internal ParameterChange(MissionsConfig table, MissionParameter parameter, int slot, MissionParamType next,
                string restoreName = null)
            {
                _table = table;
                _parameter = parameter;
                _slot = slot;
                _name = parameter?.name;
                _previous = parameter?.type ?? next;
                _referenceName = restoreName ?? _name;
                _references = Capture();
                Impact = DescribeImpact(next, restoreName != null);
            }

            internal string Impact
            {
                get;
            }

            internal bool IsCurrent()
            {
                if (!DomainRootInspectorGUI.CanEdit(_table))
                {
                    return false;
                }
                if (_parameter != null && (_slot < 0 || _slot >= _table.parameters.Count ||
                    _table.parameters[_slot] != _parameter || _parameter.name != _name || _parameter.type != _previous ||
                    FindDefinition(_table, _name) != _parameter))
                {
                    return false;
                }
                return (_referenceName == _name || !_table.parameters.Any(item => item?.name == _referenceName)) &&
                    _references.SequenceEqual(Capture());
            }

            internal bool CanRestore(MissionsConfig table, MissionParameter parameter, string name, MissionParamType type) =>
                _table == table && _parameter == parameter && _referenceName == name && _previous == type && IsCurrent();

            private (MissionConfigData Mission, MissionCondition Condition,
                string Name, CompareType Comparison, float Target)[] Capture() =>
                FindReferences(_table, name => name == _referenceName || name == _name)
                    .Select(entry => (entry.Mission, entry.Condition, entry.Condition.paramName,
                        entry.Condition.compareType, entry.Condition.target))
                    .ToArray();

            private string DescribeImpact(MissionParamType next, bool isRestore)
            {
                // 普通改名只同步旧引用。仅当新名称确实会恢复缺失引用时，才须确认两组影响。
                if (!_references.Any(entry => entry.Name == _referenceName))
                {
                    return null;
                }

                string rule = next switch
                {
                    MissionParamType.Bool => "Bool 忽略比较符，取整后的目标须为 0 或 1。",
                    MissionParamType.Int => "Int 取整后比较，使用已存的比较符。",
                    _ => "Float 按原数值和已存比较符判断，不取整。"
                };
                int count = _references.Select(entry => entry.Mission).Distinct().Count();
                string title = isRestore ? $"恢复同名引用 · {next}" :
                    $"{MissionParameterInspector.GetTypeLabel(_previous)} → {next}";
                var message = new StringBuilder($"{title} · {count} 个任务，{_references.Length} 条条件\n");
                message.Append(rule).Append("保留已存的比较符和目标值。");
                foreach (var (mission, _, name, comparison, target) in _references)
                {
                    message.Append($"\n{mission.missionName} · ID {mission.id}    ");
                    if (isRestore)
                    {
                        message.Append(name == _referenceName ? "恢复引用 · " : $"跟随改名 · {name} → ");
                    }
                    message.Append(_referenceName).Append(' ');
                    if (!isRestore)
                    {
                        message.Append(Expression(_previous, comparison, target)).Append(" → ");
                    }
                    message.Append(Expression(next, comparison, target));
                    if (next != MissionParamType.Float && Mathf.RoundToInt(target) != target)
                    {
                        message.Append($"（原值 {target:R}）");
                    }
                    if (next == MissionParamType.Bool && !IsBooleanTarget(target))
                    {
                        message.Append("（目标无效）");
                    }
                }
                return message.ToString();
            }

            private static string Expression(MissionParamType type, CompareType comparison, float target) => type switch
            {
                MissionParamType.Bool => $"== {Mathf.RoundToInt(target)}",
                MissionParamType.Int => $"{ComparisonLabel(comparison)} {Mathf.RoundToInt(target)}",
                MissionParamType.Float => $"{ComparisonLabel(comparison)} {target:R}",
                _ => "无效类型"
            };
        }

        internal static bool IsBooleanTarget(float target) => Mathf.RoundToInt(target) is 0 or 1;

        private static string ComparisonLabel(CompareType comparison) => comparison switch
        {
            CompareType.Less => "<",
            CompareType.LessEqual => "<=",
            CompareType.Greater => ">",
            CompareType.GreaterEqual => ">=",
            CompareType.Equals => "==",
            CompareType.NotEquals => "!=",
            _ => "?"
        };

        internal void RefreshRuntimeValues()
        {
            _runtimeByName.Clear();
            _runtimeParameters.Clear();
            // 同名的另一份配表也可能已登记，只有源根一致时才能把运行值显示在当前定义旁。
            if (!Application.isPlaying || MissionManager.GetConfig(_missionsConfig.name) != _missionsConfig)
            {
                return;
            }
            MissionManager.GetAllParametersNonAlloc(_missionsConfig.name, _runtimeParameters);
            foreach (var parameter in _runtimeParameters)
            {
                _runtimeByName.Add(parameter.name, parameter);
            }
        }

        internal string GetRuntimeValue(MissionParameter parameter)
        {
            if (string.IsNullOrEmpty(parameter.name) || !_runtimeByName.TryGetValue(parameter.name, out var runtime) ||
                runtime.type != parameter.type)
            {
                return null;
            }
            return runtime.type switch
            {
                MissionParamType.Int => ((int)Math.Round(runtime.Value)).ToString(),
                MissionParamType.Float => runtime.Value.ToString("G"),
                MissionParamType.Bool => runtime.Value == 1f ? "true" : "false",
                _ => null
            };
        }

        internal static void Copy(MissionParameter[] targets) =>
            GUIUtility.systemCopyBuffer = ParamListTree.ParameterCopyFlag + JsonConvert.SerializeObject(targets);

        internal static List<MissionParameter> ReadClipboard()
        {
            var parameters = MissionAuthoring.ReadClipboard<MissionParameter>(ParamListTree.ParameterCopyFlag);
            return parameters?.Count > 0 && parameters.All(item => !string.IsNullOrWhiteSpace(item?.name) &&
                Enum.IsDefined(typeof(MissionParamType), item.type))
                ? parameters : null;
        }

        internal MissionParameter Create(MissionParamType type)
        {
            int count = 1;
            while (IsReserved($"New {type} {count}"))
            {
                count++;
            }
            return Create(type, $"New {type} {count}", null);
        }

        internal MissionParameter Create(MissionParamType type, string name, ParameterChange recovery)
        {
            if (!DomainRootInspectorGUI.CanEdit(_missionsConfig) || string.IsNullOrWhiteSpace(name) ||
                IsParameterNameTaken(name) || !CanClaimName(null, name, type, recovery))
            {
                return null;
            }
            var item = new MissionParameter { name = name, type = type };
            Undo.RecordObject(_missionsConfig, "新建任务参数");
            Append(item);
            AssetDatabase.SaveAssetIfDirty(_missionsConfig);
            return item;
        }

        internal MissionParameter Duplicate(MissionParameter source)
        {
            var item = source.CloneConfiguration();
            item.name = GetCopyParamName(source.name);
            Append(item);
            return item;
        }

        private void Append(MissionParameter item)
        {
            _missionsConfig.parameters.Add(item);
            _missionsConfig.ClearCache();
            EditorUtility.SetDirty(_missionsConfig);
        }

        private bool IsParameterNameTaken(string name) =>
            _missionsConfig.parameters.Any(item => item != null && item.name == name);

        // 自动名称和粘贴副本均不能悄悄恢复同表中已失效的条件。
        private bool IsReserved(string name) => IsParameterNameTaken(name) || FindReferences(_missionsConfig, name).Any();

        private bool CanClaimName(MissionParameter item, string name, MissionParamType type, ParameterChange recovery) =>
            recovery != null ? recovery.CanRestore(_missionsConfig, item, name, type) :
                !FindReferences(_missionsConfig, name).Any();

        private string GetCopyParamName(string name)
        {
            if (!IsReserved(name))
            {
                return name;
            }

            int count = 1;
            int opening = name.LastIndexOf('(');
            if (opening >= 0 && name.EndsWith(")", StringComparison.Ordinal) &&
                int.TryParse(name.Substring(opening + 1, name.Length - opening - 2), out int suffix) &&
                suffix >= 0 && suffix < int.MaxValue)
            {
                count = suffix;
                name = name.Substring(0, opening);
            }
            name = name.TrimEnd();
            while (IsReserved($"{name} ({count})"))
            {
                count++;
            }
            return $"{name} ({count})";
        }

        internal bool ConfirmDelete(MissionParameter[] targets, Func<string, string, string, string, bool> confirm,
            Func<bool> isCurrent)
        {
            if (!isCurrent())
            {
                return false;
            }

            var originalNames = targets.Select(parameter => parameter.name).ToArray();
            var names = new HashSet<string>(originalNames, StringComparer.Ordinal);
            var references = FindReferences(_missionsConfig, names.Contains).ToArray();
            var missions = references.Select(entry => entry.Mission).Distinct().ToArray();
            var message = new StringBuilder($"删除所选 {targets.Length} 个参数？");
            foreach (var target in targets.Take(8))
            {
                message.Append("\n• ").Append(target.name);
            }
            if (targets.Length > 8)
            {
                message.Append("\n另有 ").Append(targets.Length - 8).Append(" 项");
            }
            if (missions.Length > 0)
            {
                message.Append("\n\n以下任务仍引用这些参数，删除后请修复对应条件：\n");
                message.Append(string.Join("、", missions.Take(8).Select(mission => $"{mission.missionName} (ID {mission.id})")));
                if (missions.Length > 8)
                {
                    message.Append(" 等 ").Append(missions.Length).Append(" 项。可取消并展开「关联任务」查看全部。");
                }
            }
            if (!confirm("删除参数", message.ToString(), "删除", "取消") || !isCurrent() ||
                !targets.Select(parameter => parameter.name).SequenceEqual(originalNames) ||
                !references.SequenceEqual(FindReferences(_missionsConfig, names.Contains)))
            {
                return false;
            }

            // 删除只改配表的参数列表，任务仍保留原条件名，供作者按确认框列出的任务逐一修复。
            Undo.RecordObject(_missionsConfig, "删除任务参数");
            foreach (var target in targets)
            {
                _missionsConfig.parameters.Remove(target);
            }
            _missionsConfig.ClearCache();
            EditorUtility.SetDirty(_missionsConfig);
            AssetDatabase.SaveAssetIfDirty(_missionsConfig);
            return true;
        }

        internal bool Rename(MissionParameter param, string newName, ParameterChange recovery = null)
        {
            if (param == null || !_missionsConfig || FindDefinition(_missionsConfig, param.name) != param ||
                string.IsNullOrWhiteSpace(newName) || IsParameterNameTaken(newName) ||
                !CanClaimName(param, newName, param.type, recovery))
            {
                return false;
            }

            string originalName = param.name;
            var changedMissions = FindReferences(_missionsConfig, originalName)
                .Select(entry => entry.Mission).Distinct().ToArray();
            if (!DomainRootInspectorGUI.CanEdit(_missionsConfig) ||
                changedMissions.Any(m => !DomainInspectorFields.CanEditEntry(m, _missionsConfig)))
            {
                return false;
            }

            const string Operation = "重命名任务参数";
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(Operation);
            Undo.RecordObject(_missionsConfig, Operation);
            foreach (var mission in changedMissions)
            {
                Undo.RecordObject(mission, Operation);
                foreach (var condition in mission.conditions)
                {
                    if (condition != null && condition.paramName == originalName)
                    {
                        condition.paramName = newName;
                    }
                }
                EditorUtility.SetDirty(mission);
            }
            param.name = newName;
            _missionsConfig.ClearCache();
            EditorUtility.SetDirty(_missionsConfig);
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(undoGroup);
            AssetDatabase.SaveAssetIfDirty(_missionsConfig);
            foreach (var mission in changedMissions)
            {
                AssetDatabase.SaveAssetIfDirty(mission);
            }
            return true;
        }
    }
}
