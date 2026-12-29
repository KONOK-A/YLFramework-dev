using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Core
{
    internal sealed class UIBindingPreview
    {
        internal readonly MonoBehaviour Target;
        internal readonly Transform ItemRoot;
        internal readonly Transform Excluded;
        internal readonly string Location;
        internal readonly List<UIBindingField> Fields = new();

        internal UIBindingPreview(MonoBehaviour target, Transform itemRoot = null, Transform excluded = null)
        {
            Target = target;
            ItemRoot = itemRoot;
            Excluded = excluded;
            var root = target.gameObject;
            string path = EditorUtility.IsPersistent(root)
                ? AssetDatabase.GetAssetPath(root)
                : PrefabStageUtility.GetPrefabStage(root)?.assetPath ?? root.scene.path;
            Location = $"{(string.IsNullOrEmpty(path) ? "(未保存场景)" : path)} / " +
                AnimationUtility.CalculateTransformPath(root.transform, null);
            var local = UIComponentScanner.Scan(root, itemRoot, excluded);
            var descriptions = new Dictionary<Object, string>();

            using var data = new SerializedObject(target);
            using var property = data.GetIterator();
            for (bool enter = true; property.NextVisible(enter); enter = false)
            {
                var field = FindField(target.GetType(), property.name);
                if (field == null || field.IsInitOnly || !property.editable ||
                    field.DeclaringType.Assembly == typeof(Button).Assembly || IsAssetField(target, field.Name))
                {
                    continue;
                }

                var type = ElementType(field.FieldType);
                bool collection = type != field.FieldType;
                if ((type == typeof(GameObject) || typeof(Component).IsAssignableFrom(type)) &&
                    (collection ? property.isArray : property.propertyType == SerializedPropertyType.ObjectReference))
                {
                    Fields.Add(new UIBindingField(property, type, collection, local, Describe));
                }
            }

            string Describe(Object candidate)
            {
                if (!descriptions.TryGetValue(candidate, out string description))
                {
                    var component = candidate is GameObject node ? node.transform : (Component)candidate;
                    description = UIComponentScanner.Describe(root, component);
                    descriptions.Add(candidate, description);
                }
                return description;
            }
        }

        private static bool IsAssetField(MonoBehaviour target, string name) =>
            (target is UITipsPresenter && name == "uiTipItemPrefab") ||
            (target is YLFramework.UI.UIList && name == "itemPrefab");

        internal static FieldInfo FindField(Type type, string name)
        {
            const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public |
                BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (; type != null && type != typeof(MonoBehaviour); type = type.BaseType)
            {
                var field = type.GetField(name, Flags);
                if (field != null)
                {
                    return field;
                }
            }
            return null;
        }

        internal static Type ElementType(Type type)
        {
            if (type.IsArray && type.GetArrayRank() == 1)
            {
                return type.GetElementType();
            }
            return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)
                ? type.GetGenericArguments()[0]
                : type;
        }
    }

    internal sealed class UIBindingField
    {
        internal readonly string Name;
        internal readonly Type Type;
        internal readonly bool IsCollection;
        internal readonly Object[] Candidates;
        internal readonly Object[] Current;
        internal readonly bool IsLocked;
        internal readonly string[] Paths;
        internal Object[] Proposed = Array.Empty<Object>();
        internal bool IsSelected;
        internal bool HasChange => Proposed.Length > 0 && !Proposed.SequenceEqual(Current);

        internal UIBindingField(SerializedProperty property, Type type, bool collection,
            IReadOnlyList<Component> local, Func<Object, string> describe)
        {
            Name = property.name;
            Type = type;
            IsCollection = collection;
            Candidates = type == typeof(GameObject)
                ? local.OfType<Transform>().Select(node => (Object)node.gameObject).ToArray()
                : local.Where(type.IsInstanceOfType).Cast<Object>().ToArray();
            Paths = UIComponentScanner.DescribeChoices(Candidates, describe);

            Current = new Object[collection ? property.arraySize : 1];
            for (int i = 0; i < Current.Length; i++)
            {
                var entry = collection ? property.GetArrayElementAtIndex(i) : property;
                Current[i] = entry.objectReferenceValue;
                // 丢失的对象与未赋值不同。含外部或失效引用的集合也交给 Inspector。
                if (Current[i] ? !Candidates.Contains(Current[i]) : entry.objectReferenceInstanceIDValue != 0)
                {
                    IsLocked = true;
                }
            }

            if (IsLocked || collection || Current[0] || type == typeof(GameObject) ||
                Name.IndexOf("prefab", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return;
            }

            string key = Key(Name);
            string suffix = Key(type.Name);
            var matches = Candidates.Where(candidate =>
            {
                string node = Key(candidate.name);
                return node.Length > 0 && (node == key || node + suffix == key);
            }).ToArray();
            if (matches.Length == 1)
            {
                Proposed = matches;
                // 业务组件可能是外部资源。只为普通本地 UI 和容器预勾选。
                IsSelected = type.Assembly == typeof(Button).Assembly || typeof(Transform).IsAssignableFrom(type);
            }
        }

        private static string Key(string name) =>
            new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

        internal void Collect(IEnumerable<Object> selected)
        {
            var chosen = new HashSet<Object>(selected);
            Proposed = Candidates.Where(chosen.Contains).ToArray();
            IsSelected = HasChange;
        }
    }
}
