using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Localization;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Tables;
using YLFramework.Localization;

namespace YLFramework.Editor.Localization
{
    /// <summary>在编辑器中校验和定位本地化表项，不创建译文，也不要求所有语言都已有翻译。</summary>
    public static class LocalizationReferenceAuthoring
    {
        /// <summary>检查直接序列化字段，诊断包含对象和字段上下文；不修改对象。</summary>
        /// <param name="target">待检查的对象，包含其基类声明的可序列化引用字段，不递归检查嵌套对象。</param>
        /// <returns>逐字段汇总的问题。对象缺失时返回缺失提示，无问题时为空。</returns>
        public static IReadOnlyList<string> ValidateObject(UnityEngine.Object target)
        {
            if (!target)
            {
                return new[] { "配置对象缺失。" };
            }
            var errors = new List<string>();
            foreach (var field in EnumerateReferenceFields(target.GetType()))
            {
                try
                {
                    Resolve(field.GetValue(target) as LocalizedReference, field.FieldType, AllowsEmpty(field));
                }
                catch (Exception error)
                {
                    errors.Add(target.name + "." + field.Name + ": " + error.Message);
                }
            }
            return errors;
        }

        /// <summary>在调用方持有的暂存副本上，将表和条目名称转换为集合 GUID 和条目 ID。</summary>
        /// <param name="staged">调用方持有的暂存副本。按字段原地更新，后续字段解析失败时不会回滚已处理字段。</param>
        /// <exception cref="ArgumentNullException">暂存对象缺失或已销毁。</exception>
        /// <exception cref="InvalidOperationException">某字段的引用无法解析、资产类型不匹配或更新失败。</exception>
        public static void NormalizeObject(UnityEngine.Object staged)
        {
            if (!staged)
            {
                throw new ArgumentNullException(nameof(staged));
            }
            foreach (var field in EnumerateReferenceFields(staged.GetType()))
            {
                try
                {
                    var reference = field.GetValue(staged) as LocalizedReference;
                    var resolved = Resolve(reference, field.FieldType, AllowsEmpty(field));
                    if (resolved.Collection)
                    {
                        reference.SetReference(resolved.Collection.SharedData.TableCollectionNameGuid, resolved.Key);
                    }
                }
                catch (Exception error)
                {
                    throw new InvalidOperationException(staged.name + "." + field.Name + ": " + error.Message, error);
                }
            }
        }

        /// <summary>将官方表项引用转换为可粘贴到 Excel 的稳定 JSON 文本，不写剪贴板或修改原引用。</summary>
        /// <param name="reference">已选择表和条目的官方字符串或类型化资产引用。</param>
        /// <returns>含集合 GUID 和十进制字符串条目 ID 的 JSON 文本。</returns>
        /// <exception cref="ArgumentException">引用为 null 或未选择表项。</exception>
        /// <exception cref="InvalidOperationException">不能唯一确定集合、条目不存在或资产类型不匹配。</exception>
        public static string CopyReference(LocalizedReference reference)
        {
            if (reference == null || reference.IsEmpty)
            {
                throw new ArgumentException("请选择官方本地化表项。");
            }
            var resolved = Resolve(reference, reference.GetType(), allowEmpty: false);
            return "{\"tableGuid\":\"" + resolved.Collection.SharedData.TableCollectionNameGuid.ToString("N") +
                "\",\"entryId\":\"" + resolved.Key.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"}";
        }

        /// <summary>选中并高亮表项所属的官方表集合。</summary>
        /// <param name="reference">需要定位的字符串或类型化资产引用。</param>
        /// <exception cref="InvalidOperationException">引用为空、不能唯一解析表项或资产类型不匹配。</exception>
        public static void PingReference(LocalizedReference reference)
        {
            var resolved = Resolve(reference, reference?.GetType(), allowEmpty: false);
            EditorGUIUtility.PingObject(resolved.Collection);
            Selection.activeObject = resolved.Collection;
        }

        internal static bool HasReferences(Type type) => EnumerateReferenceFields(type).Any();

        private static IEnumerable<FieldInfo> EnumerateReferenceFields(Type type)
        {
            // 逐层读取声明，才能找到基类的私有序列化字段。先处理基类，再处理派生类。
            const BindingFlags DeclaredFields = BindingFlags.Instance | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var hierarchy = new Stack<Type>();
            for (var current = type; current != null && current != typeof(UnityEngine.Object); current = current.BaseType)
            {
                hierarchy.Push(current);
            }
            while (hierarchy.Count != 0)
            {
                foreach (var field in hierarchy.Pop().GetFields(DeclaredFields))
                {
                    if (IsSerializedReferenceField(field))
                    {
                        yield return field;
                    }
                }
            }
        }

        private static bool IsSerializedReferenceField(FieldInfo field) =>
            !field.IsStatic && !field.IsInitOnly && !field.IsNotSerialized &&
            (field.IsPublic || field.IsDefined(typeof(SerializeField), true)) &&
            typeof(LocalizedReference).IsAssignableFrom(field.FieldType);

        // 普通官方字段允许暂未选项，标记了工作簿转换特性的字段才采用该特性的必填规则。
        private static bool AllowsEmpty(FieldInfo field) => field.GetCustomAttribute<LocalizedExcelReferenceAttribute>()?.AllowEmpty ?? true;

        private static (LocalizationTableCollection Collection, long Key) Resolve(LocalizedReference reference, Type type, bool allowEmpty)
        {
            if (reference == null || reference.IsEmpty)
            {
                if (allowEmpty)
                {
                    return default;
                }
                throw new InvalidOperationException("必填的本地化引用为空。");
            }
            bool isStringReference = reference is LocalizedString;
            var candidates = isStringReference
                ? LocalizationEditorSettings.GetStringTableCollections().Cast<LocalizationTableCollection>()
                : LocalizationEditorSettings.GetAssetTableCollections().Cast<LocalizationTableCollection>();
            var table = reference.TableReference;
            var matches = candidates.Where(collection => collection && collection.SharedData &&
                (table.ReferenceType == TableReference.Type.Guid
                    ? collection.SharedData.TableCollectionNameGuid == table.TableCollectionNameGuid
                    : string.Equals(collection.TableCollectionName, table.TableCollectionName, StringComparison.Ordinal))).ToArray();
            if (matches.Length != 1)
            {
                string tableKind = isStringReference ? "字符串" : "资产";
                throw new InvalidOperationException("缺少或无法唯一确定" + tableKind + "表集合：" + table);
            }
            var collection = matches[0];
            var key = reference.TableEntryReference;
            var entry = key.ReferenceType == TableEntryReference.Type.Id
                ? collection.SharedData.GetEntry(key.KeyId) : collection.SharedData.GetEntry(key.Key);
            if (entry == null)
            {
                throw new InvalidOperationException("找不到表项「" + key + "」，表集合为「" + collection.TableCollectionName + "」。");
            }
            if (!isStringReference)
            {
                var baseType = type;
                while (baseType != null && (!baseType.IsGenericType || baseType.GetGenericTypeDefinition() != typeof(LocalizedAsset<>)))
                {
                    baseType = baseType.BaseType;
                }
                if (baseType == null)
                {
                    throw new InvalidOperationException("请使用指定资产类型的官方 LocalizedAsset 引用。");
                }
                var expected = baseType.GetGenericArguments()[0];
                var actual = ((AssetTableCollection)collection).GetEntryAssetType(entry.Id);
                if (actual != null && actual != typeof(UnityEngine.Object) && !expected.IsAssignableFrom(actual))
                {
                    throw new InvalidOperationException($"表项资产类型为 {actual.Name}，需要 {expected.Name}。");
                }
            }
            return (collection, entry.Id);
        }
    }
}
