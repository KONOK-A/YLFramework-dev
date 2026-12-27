using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using YLFramework.Buff;
using YLFramework.Editor.Domain;

namespace YLFramework.Editor.Buff
{
    /// <summary>效果登记、分类和组内顺序的写入命令。调用方负责可见范围、当前选择和刷新。</summary>
    internal static class EffectAuthoring
    {
        private const string EffectsFolder = "Assets/YLFrameworkData/Buff/Effects";

        internal static bool CanEditAsset(EffectData effect)
        {
            if (!effect)
            {
                return false;
            }

            string path = AssetDatabase.GetAssetPath(effect);
            return path.StartsWith("Assets/", StringComparison.Ordinal) && DomainRootInspectorGUI.CanEdit(effect);
        }

        internal static string Rename(EffectData effect, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "请填写效果名称。";
            }
            if (BuffSystemSettings.Instance.AllEffectDatas.Any(data => data && data != effect && data.effectName == name))
            {
                return "已有同名效果，请使用不同的名称。";
            }
            if (AssetDatabase.IsMainAsset(effect))
            {
                string error = AssetDatabase.RenameAsset(AssetDatabase.GetAssetPath(effect), name);
                if (!string.IsNullOrEmpty(error))
                {
                    return $"无法重命名效果资产。{error}";
                }
            }
            using var serialized = new SerializedObject(effect);
            using var property = serialized.FindProperty(nameof(EffectData.effectName));
            property.stringValue = name;
            serialized.ApplyModifiedProperties();
            AssetDatabase.SaveAssetIfDirty(effect);
            return null;
        }

        internal static string ValidateId(EffectData effect, int id)
        {
            if (id == 0)
            {
                return "效果 ID 不能为 0。";
            }
            return BuffSystemSettings.Instance.AllEffectDatas.Any(data => data && data != effect && data.id == id)
                ? $"效果 ID {id} 已被占用。"
                : null;
        }

        internal static void SetCategory(EffectData effect, int category, Action onChanged, string expectedCaption = null)
        {
            if (!CanEditAsset(effect) || effect.type == category)
            {
                return;
            }

            var settings = BuffSystemSettings.Instance;
            settings.VerifyFileVersion();
            if (!settings.ContainsEffect(effect))
            {
                return;
            }
            // 菜单显示后，同一分类编号可能已被删除或重新分配。
            if (category != 0 && (settings.AllEffectType.Count(item => item != null && item.type == category) != 1 ||
                expectedCaption != null && EffectGroups.CategoryName(category) != expectedCaption))
            {
                throw new InvalidOperationException("分类已变化，请重新选择。");
            }

            Undo.RecordObject(effect, "修改效果分类");
            effect.type = category;
            EditorUtility.SetDirty(effect);
            AssetDatabase.SaveAssetIfDirty(effect);
            onChanged();
        }

        internal static List<Type> DerivedTypes() => DomainScriptIndex.DerivedTypes(typeof(EffectData));

        internal static IEnumerable<(string Caption, Type Type)> CreationOptions()
        {
            yield return ("基础效果", typeof(EffectData));
            var names = new HashSet<string> { "基础效果" };
            foreach (var type in DerivedTypes().Where(DomainTypeRules.IsConcrete))
            {
                string name = type.GetCustomAttribute<EffectName>()?.Name;
                if (string.IsNullOrEmpty(name) || !names.Add(name))
                {
                    name = type.FullName ?? type.Name;
                }
                yield return (name.Replace('/', '／'), type);
            }
        }

        internal static EffectData Create(Type type)
        {
            BuffSystemSettings.Instance.VerifyFileVersion();
            var data = (EffectData)ScriptableObject.CreateInstance(type);
            CreateEffect(data, null);
            return data;
        }

        internal static List<EffectData> Copy(EffectData[] effects, Func<EffectData, bool> isCurrent)
        {
            var copies = new List<EffectData>();
            foreach (var source in effects)
            {
                if (source && isCurrent(source) && BuffSystemSettings.Instance.AllEffectDatas.Contains(source))
                {
                    BuffSystemSettings.Instance.VerifyFileVersion();
                    var copy = UnityEngine.Object.Instantiate(source);
                    CreateEffect(copy, source.effectName);
                    copies.Add(copy);
                }
            }
            return copies;
        }

        private static void CreateEffect(EffectData effect, string name)
        {
            var settings = BuffSystemSettings.Instance;
            var effects = settings.AllEffectDatas;
            int previousId = effects.Where(item => item).Select(item => item.id).DefaultIfEmpty().Max();
            effect.id = Math.Max(0, previousId) + 1;
            if (!string.IsNullOrWhiteSpace(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                name = null;
            }

            EffectsDataController.CreateAsset(effect, EffectsFolder, true, name);
            effect.effectName = effect.name;
            EditorUtility.SetDirty(effect);
            AssetDatabase.SaveAssetIfDirty(effect);
            settings.ClearCache();
        }

        internal static bool CanDeleteFile(EffectData effect)
        {
            if (!CanEditAsset(effect) || !AssetDatabase.IsMainAsset(effect))
            {
                return false;
            }

            return AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(effect)).Length == 1;
        }

        internal static bool ConfirmDelete(EffectData[] targets, Func<EffectData, bool> isCurrent,
            Func<string, string, string, string, bool> confirm)
        {
            var settings = BuffSystemSettings.Instance;
            var registered = settings.AllEffectDatas;
            if (targets.Length == 0 || !targets.All(effect => CanDeleteFile(effect) && isCurrent(effect) &&
                registered.Contains(effect)))
            {
                return false;
            }
            var paths = targets.Select(AssetDatabase.GetAssetPath).ToArray();
            string names = string.Join("\n", targets.Take(8).Select(effect =>
                $"• {effect.effectName}（ID {effect.id}）\n  {AssetDatabase.GetAssetPath(effect)}"));
            if (targets.Length > 8)
            {
                names += $"\n另有 {targets.Length - 8} 项";
            }
            if (!confirm("删除效果资产",
                $"即将删除 {targets.Length} 项效果。删除后无法通过 Undo 恢复，Buff 中已有的引用可能失效。\n\n{names}",
                "删除资产", "取消"))
            {
                return false;
            }

            // 确认期间可能换表、重命名、移除登记或出现未知子资产，不能把旧确认套给新文件。
            if (BuffSystemSettings.Instance != settings || !targets.All(isCurrent) ||
                !targets.All(registered.Contains) || !ReferenceEquals(registered, settings.AllEffectDatas) ||
                !targets.Select(AssetDatabase.GetAssetPath).SequenceEqual(paths) || !targets.All(CanDeleteFile))
            {
                return false;
            }
            settings.VerifyFileVersion();
            var failed = new List<string>();
            for (int i = 0; i < targets.Length; i++)
            {
                var effect = targets[i];
                string path = paths[i];
                if (CanDeleteFile(effect) && isCurrent(effect) && registered.Contains(effect) &&
                    AssetDatabase.GetAssetPath(effect) == path && AssetDatabase.DeleteAsset(path))
                {
                    registered.RemoveAll(item => ReferenceEquals(item, effect));
                }
                else
                {
                    failed.Add(path);
                }
            }

            if (failed.Count < targets.Length)
            {
                settings.UpdateAllEffectDataWithType();
                settings.ClearCache();
                BuffSystemSettings.Save();
            }
            if (failed.Count > 0)
            {
                EditorUtility.DisplayDialog("删除效果资产",
                    $"已删除 {targets.Length - failed.Count} 项。以下 {failed.Count} 项已变更或删除失败。\n" +
                    string.Join("\n", failed), "确定");
            }
            return true;
        }

        internal static void SortEffects(int column, bool ascending, Func<EffectData, bool> include)
        {
            if (column < 0 || column > 2)
            {
                return;
            }

            var settings = BuffSystemSettings.Instance;
            var all = settings.AllEffectDatas;
            var changes = new List<GroupOrder>();
            var comparer = Comparer<EffectData>.Create((left, right) => CompareEffects(left, right, column, ascending));
            foreach (var group in settings.AllEffectDataWithType)
            {
                var order = group.effectDatas.ToArray();
                // 筛选时只排列匹配的资产，隐藏资产保留自己的槽位。
                var slots = Enumerable.Range(0, order.Length).Where(index => include(order[index])).ToArray();
                var visible = slots.Select(index => order[index]);
                // 只在原槽位间稳定排序，同名或同分类的条目维持既有顺序。
                var sorted = visible.OrderBy(effect => effect, comparer);
                int next = 0;
                foreach (var effect in sorted)
                {
                    order[slots[next++]] = effect;
                }
                var change = PrepareGroupOrder(all, group, order);
                if (change != null)
                {
                    changes.Add(change);
                }
            }

            if (changes.Count > 0)
            {
                CommitGroupOrders(settings, all, changes, BuffSystemSettings.SortEffectUndoName);
            }
        }

        internal static int CompareEffects(EffectData left, EffectData right, int column, bool ascending)
        {
            if (!ascending)
            {
                (left, right) = (right, left);
            }
            return column switch
            {
                0 => StringComparer.OrdinalIgnoreCase.Compare(left ? left.effectName : null, right ? right.effectName : null),
                1 => (left ? left.id : 0).CompareTo(right ? right.id : 0),
                _ => (left ? left.type : 0).CompareTo(right ? right.type : 0)
            };
        }

        private sealed class GroupOrder
        {
            internal GroupEffectData Group;
            internal EffectData[] Original;
            internal IReadOnlyList<EffectData> Effects;
            internal int[] Slots;
        }

        private static GroupOrder PrepareGroupOrder(List<EffectData> all, GroupEffectData group, IReadOnlyList<EffectData> order)
        {
            if (order.SequenceEqual(group.effectDatas))
            {
                return null;
            }

            // 同一脚本类型的效果在总表中可能不相邻。先定位其原始槽位，再同步改写总表和分组，才能在重建分组时保留顺序。
            var members = new HashSet<EffectData>(group.effectDatas);
            var slots = Enumerable.Range(0, all.Count).Where(index => members.Contains(all[index])).ToArray();
            if (slots.Length != order.Count || members.Count != order.Count || members.Any(effect => !effect))
            {
                return null;
            }

            return new GroupOrder { Group = group, Original = group.effectDatas.ToArray(), Effects = order, Slots = slots };
        }

        private static void CommitGroupOrders(BuffSystemSettings settings, List<EffectData> all, IEnumerable<GroupOrder> changes,
            string undoName)
        {
            settings.VerifyFileVersion();
            settings.RecordEffectOrderUndo(undoName);
            try
            {
                ApplyOrder(restore: false);
                BuffSystemSettings.Save();
            }
            catch
            {
                // 写盘失败时同步还原缓存和分组，不把失败的操作留给下一次无关保存。
                ApplyOrder(restore: true);
                throw;
            }
            finally
            {
                Undo.IncrementCurrentGroup();
            }

            void ApplyOrder(bool restore)
            {
                foreach (var change in changes)
                {
                    var order = restore ? change.Original : change.Effects;
                    for (int i = 0; i < change.Slots.Length; i++)
                    {
                        all[change.Slots[i]] = order[i];
                        change.Group.effectDatas[i] = order[i];
                    }
                }
                settings.ClearCache();
            }
        }

        // 拖拽入口已按快照校验分组、目标槽位及升序源索引。
        internal static void MoveEffects(GroupEffectData group, int[] indices, int insertAtIndex)
        {
            var ordered = new List<EffectData>(group.effectDatas);
            var moved = indices.Select(index => ordered[index]).ToArray();
            for (int i = indices.Length - 1; i >= 0; i--)
            {
                ordered.RemoveAt(indices[i]);
            }

            ordered.InsertRange(insertAtIndex - indices.Count(index => index < insertAtIndex), moved);
            var settings = BuffSystemSettings.Instance;
            var all = settings.AllEffectDatas;
            var change = PrepareGroupOrder(all, group, ordered);
            if (change != null)
            {
                CommitGroupOrders(settings, all, new[] { change }, BuffSystemSettings.MoveEffectUndoName);
            }
        }
    }
}
