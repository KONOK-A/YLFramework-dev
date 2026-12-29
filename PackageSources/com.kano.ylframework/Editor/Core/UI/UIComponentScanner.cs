using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using YLFramework.Core;

namespace YLFramework.Editor.Core
{
    internal static class UIComponentScanner
    {
        internal static IReadOnlyList<Component> Scan(GameObject root, Transform itemRoot = null, Transform excluded = null)
        {
            var components = new List<Component>();
            Visit(root.transform);
            return components;

            void Visit(Transform node)
            {
                if (node == excluded)
                {
                    return;
                }

                components.AddRange(node.GetComponents<Component>().Where(component => component));
                if (node != root.transform && (node == itemRoot || node.TryGetComponent<View>(out _)))
                {
                    return;
                }

                foreach (Transform child in node)
                {
                    Visit(child);
                }
            }
        }

        // DropdownField 按字符串回查索引。同名业务类型、节点原名与自动序号都可能产生相同路径。
        internal static string[] DescribeChoices<T>(IReadOnlyList<T> choices, Func<T, string> describe)
            where T : UnityEngine.Object
        {
            var labels = choices.Select(describe).ToArray();
            var seen = new HashSet<string>();
            var duplicates = new HashSet<string>();
            foreach (string label in labels)
            {
                if (!seen.Add(label))
                {
                    duplicates.Add(label);
                }
            }

            for (int i = 0; i < labels.Length; i++)
            {
                if (duplicates.Contains(labels[i]))
                {
                    var type = choices[i].GetType();
                    string scope = choices[i] is MonoBehaviour && !string.IsNullOrEmpty(type.Namespace)
                        ? type.Namespace + "." : "";
                    labels[i] = $"[{i + 1}] {scope}{labels[i]}";
                }
            }
            return labels;
        }

        // 路径只用于展示。提交时以原对象身份和当下的扫描结果为准。
        internal static string Describe(GameObject root, Component component)
        {
            var segments = new Stack<string>();
            for (var node = component.transform; node; node = node.parent)
            {
                if (node == root.transform)
                {
                    segments.Push(node.name);
                    break;
                }

                bool duplicate = node.parent && node.parent.Cast<Transform>().Any(
                    sibling => sibling != node && sibling.name == node.name);
                segments.Push(duplicate ? $"{node.name} [{node.GetSiblingIndex() + 1}]" : node.name);
            }

            var type = component.GetType();
            var siblings = component.GetComponents(type);
            string suffix = siblings.Length > 1 ? $" #{Array.IndexOf(siblings, component) + 1}" : string.Empty;
            return $"{type.Name}{suffix}  ·  {string.Join("/", segments)}";
        }
    }
}
